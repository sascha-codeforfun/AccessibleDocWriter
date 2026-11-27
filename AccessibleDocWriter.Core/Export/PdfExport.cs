using System.IO;
using AccessibleDocWriter.Core.Checks;
using AccessibleDocWriter.Core.Fonts;
using AccessibleDocWriter.Core.Layout;
using AccessibleDocWriter.Core.Model;
using AccessibleDocWriter.Core.Pdf;

namespace AccessibleDocWriter.Core.Export;

/// <summary>
/// The document cannot be written as an accessible PDF. <see cref="Issues"/> lists what has to be
/// fixed first, when the document itself is the reason; the message says it in plain words.
/// </summary>
public sealed class PdfExportException : Exception
{
    public PdfExportException()
    {
    }

    public PdfExportException(string message)
        : base(message)
    {
    }

    public PdfExportException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    public PdfExportException(string message, IReadOnlyList<Issue> issues)
        : base(message)
    {
        Issues = issues;
    }

    public IReadOnlyList<Issue> Issues { get; } = [];
}

/// <summary>
/// The one step from a document to a PDF that is PDF/UA-1 and PDF/A-2a: check, lay out, write.
/// A document with something left to fix is not written at all — a file that carries the
/// conformance marks without meeting them would be worse than no file.
/// </summary>
public static class PdfExport
{
    /// <summary>The PDF's bytes. <paramref name="created"/> is the date written into the file; null writes none.</summary>
    public static (byte[] Pdf, PdfReport Report) Build(Document document, FontLibrary fonts, string producer, DateTimeOffset? created)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(fonts);
        var open = DocumentChecks.Run(document, fonts).Where(i => i.Level == IssueLevel.Fix).ToList();
        if (open.Count > 0)
        {
            throw new PdfExportException(
                open.Count == 1 ? "One thing has to be fixed before the PDF can be written." : $"{open.Count} things have to be fixed before the PDF can be written.", open);
        }

        try
        {
            var layout = LayoutEngine.Run(document, fonts);
            if (layout.Missing.Count > 0)
            {
                throw new PdfExportException("No font on this computer can draw " + string.Join(", ", layout.Missing) +
                                             ". Remove the characters or choose a font that has them; a PDF/A file must not show a missing-character box.");
            }

            return TaggedPdfWriter.Write(document, layout, producer, created);
        }
        catch (LayoutException ex)
        {
            throw new PdfExportException(ex.Message, ex);
        }
        catch (Exception ex) when (ex is FormatException or InvalidOperationException or ArgumentException or IOException or OverflowException)
        {
            throw new PdfExportException("The PDF could not be written: " + ex.Message, ex);
        }
    }

    /// <summary>
    /// Writes the PDF to <paramref name="path"/>. The file is replaced only when the whole PDF was
    /// built: a failure leaves what was there.
    /// </summary>
    public static PdfReport Save(Document document, string path, FontLibrary fonts, string producer, DateTimeOffset? created)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var (pdf, report) = Build(document, fonts, producer, created);
        AtomicFile.Write(path, pdf, what: "PDF", fail: (message, ex) => new PdfExportException(message, ex));
        return report;
    }
}

/// <summary>Writes a file whole or not at all: to a neighbour first, then moved over the target.</summary>
public static class AtomicFile
{
    public static void Write(string path, byte[] bytes, string what, Func<string, Exception, Exception> fail)
    {
        string full;
        try
        {
            full = Path.GetFullPath(path);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw fail($"The {what} path is not valid: {path}", ex);
        }

        string partial = full + ".partial";
        try
        {
            File.WriteAllBytes(partial, bytes);
            File.Move(partial, full, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            try
            {
                File.Delete(partial);
            }
            catch (Exception inner) when (inner is IOException or UnauthorizedAccessException)
            {
            }

            throw fail($"Could not write the {what} to {full}: {ex.Message}", ex);
        }
    }
}
