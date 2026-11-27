using System.IO;
using AccessibleDocWriter.Core.Checks;
using AccessibleDocWriter.Core.Images;
using AccessibleDocWriter.Core.Layout;
using AccessibleDocWriter.Core.Model;
using AccessibleDocWriter.Core.Settings;

namespace AccessibleDocWriter.Tests;

public static class ModelTests
{
    [Test]
    public static void Contrast_follows_the_wcag_formula()
    {
        Assert.Near(21.0, Rgb.Contrast(new Rgb(0, 0, 0), Rgb.White), 0.001, "black on white");
        Assert.Near(1.0, Rgb.Contrast(Rgb.White, Rgb.White), 0.001, "white on white");
        Assert.True(Rgb.Contrast(Rgb.Parse("#777777"), Rgb.White) < 4.5, "#777777 just misses 4.5:1");
        Assert.True(Rgb.Contrast(Rgb.Parse("#767676"), Rgb.White) >= 4.5, "#767676 just meets 4.5:1");
        Assert.True(Rgb.Contrast(Rgb.Parse(StyleSheet.Muted), Rgb.White) >= 4.5, "the footer grey passes");
    }

    [Test]
    public static void Colours_parse_and_print()
    {
        Assert.True(Rgb.TryParse("#1A4FA0", out var c));
        Assert.Equal("#1A4FA0", c.ToString());
        Assert.False(Rgb.TryParse("1A4FA0", out _), "no hash");
        Assert.False(Rgb.TryParse("#12345", out _), "too short");
        Assert.False(Rgb.TryParse("#GGGGGG", out _), "not hex");
    }

    [Test]
    public static void Language_tags()
    {
        foreach (var good in new[] { "de", "de-DE", "en-GB", "sr-Latn-RS", "es-419", "la" })
        {
            Assert.True(LanguageTag.IsValid(good), good);
        }

        foreach (var bad in new[] { "", "d", "german", "de_DE", "de-", "de-DEU1", "12" })
        {
            Assert.False(LanguageTag.IsValid(bad), bad);
        }

        Assert.Equal("en", LanguageTag.Primary("en-GB"));
    }

    [Test]
    public static void Links_are_normalised()
    {
        Assert.True(Links.TryNormalize("https://example.org/a b".Replace(" ", "%20"), out var web));
        Assert.Equal("https://example.org/a%20b", web);
        Assert.True(Links.TryNormalize("www.example.org", out var bare));
        Assert.Equal("https://www.example.org/", bare);
        Assert.True(Links.TryNormalize("info@example.org", out var mail));
        Assert.Equal("mailto:info@example.org", mail);
        Assert.True(Links.TryNormalize("https://bücher.example/straße", out var idn));
        Assert.True(idn.All(ch => ch < 128), "an address with umlauts is written in ASCII: " + idn);
        foreach (var bad in new[] { "", "hier", "javascript:alert(1)", "file:///c:/x", "mailto:nobody", "ftp://example.org", "http://", "two words.org" })
        {
            Assert.False(Links.TryNormalize(bad, out _), bad);
        }
    }

    [Test]
    public static void Style_sheet_survives_json()
    {
        var sheet = new StyleSheet { Name = "Hausstil", Font = "Arial", Paper = "Letter", MarginLeft = 30 };
        sheet.Heading(2).Color = "#003366";
        sheet.Bullets[1] = BulletMark.Square;
        sheet.Numbers[0] = NumberMark.UpperRoman;
        var back = StyleSheet.FromJson(sheet.ToJson());
        Assert.NotNull(back);
        Assert.Equal(sheet.ToJson(), back!.ToJson(), "round trip");
        Assert.Equal(612.0, back.PageWidthPt);
        Assert.True(StyleSheet.FromJson("{ not json") is null, "broken JSON gives null");
    }

    [Test]
    public static void Style_sheet_repairs_what_a_file_broke()
    {
        var sheet = StyleSheet.FromJson("""{ "Font": "", "Paper": "A3", "Headings": [], "Bullets": [], "MarginLeft": 500, "Paragraph": { "Size": 900, "Color": "red" } }""")!;
        Assert.Equal(6, sheet.Headings.Count);
        Assert.Equal(3, sheet.Bullets.Count);
        Assert.Equal("A4", sheet.Paper);
        Assert.Equal(60.0, sheet.MarginLeft);
        Assert.Equal(72.0, sheet.Paragraph.Size);
        Assert.Equal(StyleSheet.Ink, sheet.Paragraph.Color);
        Assert.True(sheet.Font.Length > 0);
    }

    [Test]
    public static void Blocks_tidy_their_runs()
    {
        var block = new Block { Kind = BlockKind.Paragraph, Inlines = [new Inline("a"), new Inline("b"), new Inline(""), new Inline("c") { Strong = true }] };
        block.Tidy();
        Assert.Equal(2, block.Inlines.Count);
        Assert.Equal("ab", block.Inlines[0].Text);
        Assert.Equal("abc", block.PlainText);
        Assert.True(new Block(BlockKind.Paragraph, "   ").IsEmpty);
        Assert.True(new Block { Kind = BlockKind.Image }.IsEmpty);
    }

    [Test]
    public static void A_signature_changes_with_what_would_be_saved_and_with_nothing_else()
    {
        string original = DocumentSignature.Of(Samples.Full());
        Assert.Equal(original, DocumentSignature.Of(Samples.Full()), "the same document, built twice");

        void Differs(string what, Action<Document> change)
        {
            var doc = Samples.Full();
            change(doc);
            Assert.True(DocumentSignature.Of(doc) != original, what + " changes the signature");
        }

        void Same(string what, Action<Document> change)
        {
            var doc = Samples.Full();
            change(doc);
            Assert.Equal(original, DocumentSignature.Of(doc), what + " leaves the signature");
        }

        Differs("a typed character", d => d.Blocks[0].Inlines[0].Text += "!");
        Differs("a title", d => d.Title += " 2");
        Differs("a heading's level", d => d.Blocks[3].Level = 3);
        Differs("a block's kind", d => d.Blocks[1].Kind = BlockKind.Definition);
        Differs("strong", d => d.Blocks[1].Inlines[0].Strong = true);
        Differs("a link's address", d => d.Blocks[1].Inlines.First(i => i.Link is not null).Link = "https://example.org/");
        Differs("an alternative text", d => d.Blocks.First(b => b.Image is not null).Image!.Alt = "anders");
        Differs("a picture's data", d => d.Header.Left!.Data = Samples.Png(5, 5, 1, 1, 1));
        Differs("a footer switch", d => d.Footer.ShowTitle = false);
        Differs("a style's size", d => d.Styles.Heading(2).Size = 18);
        Differs("the paper", d => d.Styles.Paper = "Letter");
        Differs("a removed block", d => d.Blocks.RemoveAt(4));

        Same("an empty paragraph", d => d.Blocks.Insert(2, new Block(BlockKind.Paragraph, "  ")));
        Same("the style sheet's name", d => d.Styles.Name = "Anders benannt");
        Same("a run split in two", d =>
        {
            var run = d.Blocks[0].Inlines[0];
            d.Blocks[0].Inlines = [new Inline(run.Text[..5]), new Inline(run.Text[5..])];
        });
    }

    [Test]
    public static void Settings_keep_named_style_sheets()
    {
        string path = Path.Combine(Path.GetTempPath(), "adw-settings-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var settings = AppSettings.Load(path);
            Assert.Equal(1, settings.Styles.Count);
            settings.Store(new StyleSheet { Name = "Brief", Font = "Arial" });
            settings.DefaultStyle = "Brief";
            settings.Author = "Erika";
            Assert.True(settings.Save(path));

            var back = AppSettings.Load(path);
            Assert.Equal(2, back.Styles.Count);
            Assert.Equal("Arial", back.NewSheet().Font);
            Assert.Equal("Erika", back.Author);
            Assert.True(back.Remove("Brief"));
            Assert.Equal("Default", back.DefaultStyle);
            Assert.False(back.Remove("Default"), "the last sheet stays");

            File.WriteAllText(path, "{ broken");
            Assert.Equal(1, AppSettings.Load(path).Styles.Count, "a broken file gives fresh settings");
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Test]
    public static void List_marks_count_in_letters_and_roman_numerals()
    {
        Assert.Equal("A", LayoutEngine.Letters(1));
        Assert.Equal("Z", LayoutEngine.Letters(26));
        Assert.Equal("AA", LayoutEngine.Letters(27));
        Assert.Equal("IV", LayoutEngine.Roman(4));
        Assert.Equal("XIV", LayoutEngine.Roman(14));
        Assert.Equal("MMXXVI", LayoutEngine.Roman(2026));
        Assert.Equal("Seite 2 von 3", LayoutEngine.PageLabel("de-DE", 2, 3));
        Assert.Equal("Page 2 of 3", LayoutEngine.PageLabel("en-GB", 2, 3));
        Assert.Equal("2 / 3", LayoutEngine.PageLabel("fi-FI", 2, 3));
        Assert.Equal("Seite x von y", LayoutEngine.PageLabelPattern("de-DE"));
        Assert.Equal("x / y", LayoutEngine.PageLabelPattern(""));
    }

    [Test]
    public static void Png_is_decoded_with_and_without_transparency()
    {
        var plain = ImageReader.Read(Samples.Png(20, 10, 200, 100, 50));
        Assert.Equal(20, plain.Width);
        Assert.Equal(10, plain.Height);
        Assert.Equal(3, plain.Channels);
        Assert.True(plain.Alpha is null, "an opaque picture has no mask");
        int centre = (5 * 20 + 10) * 3;
        Assert.Equal((byte)200, plain.Pixels![centre]);
        Assert.Equal((byte)50, plain.Pixels[centre + 2]);
        Assert.Equal((byte)100, plain.Pixels[0], "the frame is half as bright");

        var cut = ImageReader.Read(Samples.Png(40, 40, 10, 20, 30, alpha: true));
        Assert.NotNull(cut.Alpha);
        Assert.Equal((byte)0, cut.Alpha![0], "corner");
        Assert.Equal((byte)255, cut.Alpha[20 * 40 + 20], "centre");
    }

    [Test]
    public static void Jpeg_is_measured_and_cmyk_is_refused()
    {
        Assert.True(ImageReader.TryGetSize(Jpeg(3), out int w, out int h));
        Assert.Equal(64, w);
        Assert.Equal(32, h);
        Assert.Equal(1, ImageReader.Read(Jpeg(1)).Channels);
        var ex = Assert.Throws<FormatException>(() => ImageReader.Read(Jpeg(4)));
        Assert.Contains("CMYK", ex.Message);
        Assert.Throws<FormatException>(() => ImageReader.Read("GIF89a not a picture we take"u8.ToArray()));
        Assert.NotNull(ImageReader.Problem([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0]), "a cut-off PNG");
    }

    /// <summary>The start of a JPEG file up to its frame header: enough to be measured, 64 × 32 pixels.</summary>
    internal static byte[] Jpeg(int channels)
    {
        var bytes = new List<byte> { 0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10 };
        bytes.AddRange("JFIF\0"u8.ToArray());
        bytes.AddRange(new byte[9]);
        bytes.AddRange([0xFF, 0xC0, 0x00, (byte)(8 + channels * 3), 8, 0x00, 32, 0x00, 64, (byte)channels]);
        for (int i = 0; i < channels; i++)
        {
            bytes.AddRange([(byte)(i + 1), 0x11, 0x00]);
        }

        bytes.AddRange([0xFF, 0xD9]);
        return [.. bytes];
    }
}
