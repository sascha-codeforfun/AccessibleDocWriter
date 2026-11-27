using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using AccessibleDocWriter.Core.Model;

namespace AccessibleDocWriter.Core.Settings;

/// <summary>
/// What the app remembers between runs: the style sheets set up once and reused, which of them a
/// new document starts with, and the language and author a new document starts with. Kept in one
/// file next to the program, so removing the program's folder removes every trace.
/// </summary>
public sealed class AppSettings
{
    public List<StyleSheet> Styles { get; set; } = [new StyleSheet()];

    /// <summary>The name of the style sheet a new document, or a document from elsewhere, gets.</summary>
    public string DefaultStyle { get; set; } = "Default";

    public string Language { get; set; } = "de-DE";

    public string Author { get; set; } = string.Empty;

    /// <summary>
    /// The page's colours on screen: "document" for paper and the style sheet's colours whatever
    /// Windows is set to, "windows" for Windows' own colours while a contrast theme is on, "always"
    /// for Windows' colours at all times. The files are never touched by it.
    /// </summary>
    public string PageColours { get; set; } = "document";

    /// <summary>
    /// False (the start): pictures are taken as PNG, JPEG, GIF and SVG only. True: any format the
    /// picture codecs installed on this computer can read is taken and converted, BMP and TIFF among
    /// them. A choice for someone who knows where their pictures come from; see the README.
    /// </summary>
    public bool OtherPictureFormats { get; set; }

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>A copy of the default style sheet, for a document to own.</summary>
    public StyleSheet NewSheet() => (Find(DefaultStyle) ?? Styles[0]).Clone();

    public StyleSheet? Find(string name) => Styles.FirstOrDefault(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>Stores a style sheet under its name, in place of one of the same name.</summary>
    public void Store(StyleSheet sheet)
    {
        ArgumentNullException.ThrowIfNull(sheet);
        var copy = sheet.Clone();
        int at = Styles.FindIndex(s => string.Equals(s.Name, copy.Name, StringComparison.OrdinalIgnoreCase));
        if (at >= 0)
        {
            Styles[at] = copy;
        }
        else
        {
            Styles.Add(copy);
        }
    }

    /// <summary>Removes a style sheet; the last one stays, so there is always one to start from.</summary>
    public bool Remove(string name)
    {
        if (Styles.Count <= 1 || Find(name) is not { } sheet)
        {
            return false;
        }

        Styles.Remove(sheet);
        if (string.Equals(DefaultStyle, name, StringComparison.OrdinalIgnoreCase))
        {
            DefaultStyle = Styles[0].Name;
        }

        return true;
    }

    /// <summary>The settings in the file, or fresh ones when there is no file or it cannot be read.</summary>
    public static AppSettings Load(string path)
    {
        try
        {
            if (File.Exists(path) && JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path), Json) is { } settings)
            {
                settings.Repair();
                return settings;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
        }

        return new AppSettings();
    }

    /// <summary>False when the folder cannot be written; the settings then last for this run only.</summary>
    public bool Save(string path)
    {
        try
        {
            File.WriteAllText(path, JsonSerializer.Serialize(this, Json));
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return false;
        }
    }

    private void Repair()
    {
        Styles ??= [];
        Styles.RemoveAll(s => s is null);
        foreach (var sheet in Styles)
        {
            sheet.Repair();
            if (string.IsNullOrWhiteSpace(sheet.Name))
            {
                sheet.Name = "Unnamed";
            }
        }

        if (Styles.Count == 0)
        {
            Styles.Add(new StyleSheet());
        }

        if (Find(DefaultStyle ?? string.Empty) is null)
        {
            DefaultStyle = Styles[0].Name;
        }

        if (!LanguageTag.IsValid(Language))
        {
            Language = "de-DE";
        }

        Author ??= string.Empty;
    }
}
