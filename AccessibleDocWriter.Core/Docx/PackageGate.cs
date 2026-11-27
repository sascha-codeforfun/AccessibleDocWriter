using System.IO;
using System.IO.Compression;
using System.Xml;
using System.Xml.Linq;

namespace AccessibleDocWriter.Core.Docx;

/// <summary>The file cannot be opened; the message says why, in plain words.</summary>
public sealed class DocxImportException : Exception
{
    public DocxImportException()
    {
    }

    public DocxImportException(string message)
        : base(message)
    {
    }

    public DocxImportException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>
/// The door a .docx from elsewhere comes through. The app only ever reads a handful of XML parts
/// and the pictures; it runs nothing and follows no link out of the file. This check turns away
/// what is not a plain Word document at all, and what is built to exhaust a reader:
/// - old binary and password-protected files (compound files, not ZIP packages),
/// - macro-enabled documents,
/// - archives with entries that climb out of the package, or that name one entry twice,
/// - archives that unpack to far more than a short document could hold.
/// XML is read with DTDs prohibited and nothing fetched from outside. It is a narrow gate for this
/// app's narrow reading, not a malware scanner.
/// </summary>
internal sealed class PackageGate : IDisposable
{
    private const long MaxFileBytes = 100L * 1024 * 1024;
    private const long MaxUnpackedBytes = 300L * 1024 * 1024;
    private const long MaxXmlBytes = 32L * 1024 * 1024;
    private const long MaxPictureBytes = 40L * 1024 * 1024;
    private const int MaxEntries = 3000;

    private readonly ZipArchive zip;
    private readonly Dictionary<string, ZipArchiveEntry> entries = new(StringComparer.OrdinalIgnoreCase);

    public static readonly XmlReaderSettings SafeXml = new()
    {
        DtdProcessing = DtdProcessing.Prohibit,
        XmlResolver = null,
        IgnoreComments = true,
        IgnoreProcessingInstructions = true,
        MaxCharactersInDocument = MaxXmlBytes,
        CloseInput = true,
    };

    /// <summary>Parts that are in the file but are never read: embedded objects, ActiveX controls and the like, by kind.</summary>
    public SortedDictionary<string, int> Ignored { get; } = new(StringComparer.Ordinal);

    public PackageGate(byte[] file)
    {
        ArgumentNullException.ThrowIfNull(file);
        if (file.Length == 0)
        {
            throw new DocxImportException("The file is empty.");
        }

        if (file.Length > MaxFileBytes)
        {
            throw new DocxImportException("The file is larger than 100 MB; this app is for short documents.");
        }

        if (file.Length >= 4 && file[0] == 0xD0 && file[1] == 0xCF && file[2] == 0x11 && file[3] == 0xE0)
        {
            throw new DocxImportException("This is an old binary Word file (.doc) or a password-protected one. Save it as an unprotected .docx first.");
        }

        if (file.Length < 4 || file[0] != (byte)'P' || file[1] != (byte)'K')
        {
            throw new DocxImportException("The file is not a .docx file (it is not a ZIP package).");
        }

        try
        {
            zip = new ZipArchive(new MemoryStream(file, writable: false), ZipArchiveMode.Read);
            if (zip.Entries.Count > MaxEntries)
            {
                throw new DocxImportException("The file holds an unusual number of parts and is not opened.");
            }

            long total = 0;
            foreach (var entry in zip.Entries)
            {
                string name = entry.FullName.Replace('\\', '/');
                if (name.StartsWith('/') || name.Split('/').Any(s => s == "..") || name.Contains(':', StringComparison.Ordinal))
                {
                    throw new DocxImportException("The file holds a part whose name leads out of the package; it is not opened.");
                }

                if (name.EndsWith('/'))
                {
                    continue;
                }

                if (!entries.TryAdd(name, entry))
                {
                    throw new DocxImportException("The file names one of its parts twice, so a check and a reader could see different content; it is not opened.");
                }

                total += entry.Length;
                if (total > MaxUnpackedBytes)
                {
                    throw new DocxImportException("The file unpacks to more than 300 MB; it is not opened.");
                }
            }
        }
        catch (InvalidDataException ex)
        {
            throw new DocxImportException("The file is damaged: its ZIP structure cannot be read.", ex);
        }

        var types = LoadXml("[Content_Types].xml") ?? throw new DocxImportException("The file is not a .docx file (it has no content-type list).");
        foreach (var element in types.Root!.Elements())
        {
            string type = (string?)element.Attribute("ContentType") ?? string.Empty;
            if (type.Contains("macroEnabled", StringComparison.OrdinalIgnoreCase) || type.Contains("vbaProject", StringComparison.OrdinalIgnoreCase))
            {
                throw new DocxImportException("The file contains macros (.docm). This app does not open macro files.");
            }
        }

        foreach (string name in entries.Keys)
        {
            string lower = name.ToLowerInvariant();
            if (lower.EndsWith("vbaproject.bin", StringComparison.Ordinal))
            {
                throw new DocxImportException("The file contains macros. This app does not open macro files.");
            }

            string? kind = lower.StartsWith("word/embeddings/", StringComparison.Ordinal) ? "embedded object"
                : lower.StartsWith("word/activex/", StringComparison.Ordinal) ? "ActiveX control"
                : lower.StartsWith("customxml/", StringComparison.Ordinal) && !lower.Contains("_rels", StringComparison.Ordinal) ? "custom XML part"
                : lower.StartsWith("word/glossary/", StringComparison.Ordinal) ? "building-block part"
                : null;
            if (kind is not null)
            {
                Ignored[kind] = Ignored.GetValueOrDefault(kind) + 1;
            }
        }
    }

    public bool Exists(string part) => entries.ContainsKey(Normalize(part));

    public IEnumerable<string> PartNames => entries.Keys;

    /// <summary>A part as XML; null when it is not there. Throws when it is there and is not well-formed XML.</summary>
    public XDocument? LoadXml(string part)
    {
        if (!entries.TryGetValue(Normalize(part), out var entry))
        {
            return null;
        }

        if (entry.Length > MaxXmlBytes)
        {
            throw new DocxImportException($"The part \"{part}\" is larger than a short document's could be; the file is not opened.");
        }

        byte[]? data = ReadBytes(entry, MaxXmlBytes);
        if (data is null)
        {
            throw new DocxImportException($"The part \"{part}\" is damaged or larger than a short document's could be; the file is not opened.");
        }

        try
        {
            return Xml.XmlGuard.Load(data, SafeXml);
        }
        catch (XmlException ex)
        {
            throw new DocxImportException($"The part \"{part}\" of the file is damaged, nested too deeply, or uses a document type definition, which is not read.", ex);
        }
    }

    /// <summary>A picture's bytes; null when the part is missing or too large.</summary>
    public byte[]? ReadBytes(string part)
    {
        return entries.TryGetValue(Normalize(part), out var entry) ? ReadBytes(entry, MaxPictureBytes) : null;
    }

    /// <summary>An entry's bytes, unpacked; null when it is damaged or unpacks to more than the limit, whatever size it states.</summary>
    private static byte[]? ReadBytes(ZipArchiveEntry entry, long limit)
    {
        if (entry.Length > limit)
        {
            return null;
        }

        try
        {
            using var stream = entry.Open();
            using var ms = new MemoryStream();
            var buffer = new byte[81920];
            int read;
            while ((read = stream.Read(buffer)) > 0)
            {
                ms.Write(buffer, 0, read);
                if (ms.Length > limit)
                {
                    return null; // the entry lied about its size
                }
            }

            return ms.ToArray();
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException)
        {
            return null;
        }
    }

    /// <summary>A part's relationships: id → (target, type, whether it points outside the file).</summary>
    public Dictionary<string, (string Target, string Type, bool External)> Relationships(string part)
    {
        var result = new Dictionary<string, (string, string, bool)>(StringComparer.Ordinal);
        string normalized = Normalize(part);
        int slash = normalized.LastIndexOf('/');
        string folder = slash < 0 ? string.Empty : normalized[..slash];
        string file = slash < 0 ? normalized : normalized[(slash + 1)..];
        var doc = LoadXml((folder.Length == 0 ? string.Empty : folder + "/") + "_rels/" + file + ".rels");
        if (doc?.Root is null)
        {
            return result;
        }

        foreach (var rel in doc.Root.Elements().Where(e => e.Name.LocalName == "Relationship"))
        {
            string? id = (string?)rel.Attribute("Id"), target = (string?)rel.Attribute("Target");
            if (id is null || target is null)
            {
                continue;
            }

            bool external = string.Equals((string?)rel.Attribute("TargetMode"), "External", StringComparison.OrdinalIgnoreCase);
            result[id] = (external ? target : Resolve(folder, target), (string?)rel.Attribute("Type") ?? string.Empty, external);
        }

        return result;
    }

    private static string Resolve(string folder, string target)
    {
        target = target.Replace('\\', '/');
        var parts = new List<string>();
        if (!target.StartsWith('/') && folder.Length > 0)
        {
            parts.AddRange(folder.Split('/'));
        }

        foreach (string segment in target.TrimStart('/').Split('/'))
        {
            if (segment == "..")
            {
                if (parts.Count > 0)
                {
                    parts.RemoveAt(parts.Count - 1);
                }
            }
            else if (segment != "." && segment.Length > 0)
            {
                parts.Add(segment);
            }
        }

        return string.Join('/', parts);
    }

    private static string Normalize(string name) => name.Replace('\\', '/').TrimStart('/');

    public void Dispose() => zip.Dispose();
}
