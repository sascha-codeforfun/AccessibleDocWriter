using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Text;
using AccessibleDocWriter.Core.Docx;
using AccessibleDocWriter.Core.Images;
using AccessibleDocWriter.Core.Model;
using AccessibleDocWriter.Core.Svg;

namespace AccessibleDocWriter.Tests;

/// <summary>
/// Files built to break a reader, from the security review of November 2026. Each of them once
/// ended the program, held it for minutes or got something past it; each is now turned away with
/// a reason, and the app goes on.
/// </summary>
public static class HostileTests
{
    private static string Nest(string open, string close, int levels, string inner) =>
        string.Concat(Enumerable.Repeat(open, levels)) + inner + string.Concat(Enumerable.Repeat(close, levels));

    private static byte[] Docx(string body, params (string Name, byte[] Data)[] more)
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            void Add(string name, byte[] data)
            {
                using var entry = zip.CreateEntry(name).Open();
                entry.Write(data);
            }

            Add("[Content_Types].xml", Encoding.UTF8.GetBytes("<?xml version=\"1.0\"?><Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"><Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/><Default Extension=\"xml\" ContentType=\"application/xml\"/></Types>"));
            Add("_rels/.rels", Encoding.UTF8.GetBytes("<?xml version=\"1.0\"?><Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"word/document.xml\"/></Relationships>"));
            Add("word/document.xml", Encoding.UTF8.GetBytes("<?xml version=\"1.0\"?><w:document xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\" xmlns:wp=\"http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing\" xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\" xmlns:pic=\"http://schemas.openxmlformats.org/drawingml/2006/picture\"><w:body>" + body + "<w:sectPr/></w:body></w:document>"));
            foreach (var (name, data) in more)
            {
                Add(name, data);
            }
        }

        return stream.ToArray();
    }

    /// <summary>A PNG that states a size and carries the given data, packed.</summary>
    private static byte[] Png(int width, int height, byte[] unpacked)
    {
        using var stream = new MemoryStream();
        stream.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        void Chunk(string type, byte[] data)
        {
            var length = new byte[4];
            BinaryPrimitives.WriteUInt32BigEndian(length, (uint)data.Length);
            stream.Write(length);
            stream.Write(Encoding.ASCII.GetBytes(type));
            stream.Write(data);
            stream.Write(new byte[4]);
        }

        var header = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header, width);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), height);
        header[8] = 8;
        header[9] = 2;
        Chunk("IHDR", header);
        using var packed = new MemoryStream();
        using (var deflate = new ZLibStream(packed, CompressionLevel.Optimal, leaveOpen: true))
        {
            deflate.Write(unpacked);
        }

        Chunk("IDAT", packed.ToArray());
        Chunk("IEND", []);
        return stream.ToArray();
    }

    private static string Paragraph(string text) => "<w:p><w:r><w:t>" + text + "</w:t></w:r></w:p>";

    private static byte[] Svg(string inner, string size = "width=\"100\" height=\"100\"") =>
        Encoding.UTF8.GetBytes("<svg xmlns=\"http://www.w3.org/2000/svg\" " + size + ">" + inner + "</svg>");

    [Test]
    public static void A_docx_nested_without_end_is_turned_away()
    {
        // Each of these once ran the stack out, which ends a program without a word. (Ordinary nesting still reads.)
        string[] bodies =
        [
            Nest("<w:sdt><w:sdtContent>", "</w:sdtContent></w:sdt>", 60000, Paragraph("x")),
            Nest("<w:tbl><w:tr><w:tc>", "<w:p/></w:tc></w:tr></w:tbl>", 30000, Paragraph("x")),
            "<w:p>" + Nest("<w:smartTag>", "</w:smartTag>", 60000, "<w:r><w:t>x</w:t></w:r>") + "</w:p>",
            "<w:p>" + Nest("<w:hyperlink>", "</w:hyperlink>", 60000, "<w:r><w:t>x</w:t></w:r>") + "</w:p>",
        ];
        foreach (string body in bodies)
        {
            var refused = Assert.Throws<DocxImportException>(() => DocxReader.Read(Docx(body), new StyleSheet()), "a file nested tens of thousands of levels deep");
            Assert.Contains("nested too deeply", refused.Message);
        }

        var fine = DocxReader.Read(Docx(Nest("<w:sdt><w:sdtContent>", "</w:sdtContent></w:sdt>", 40, Paragraph("x"))), new StyleSheet());
        Assert.Equal("x", fine.Document.Blocks.Single().PlainText, "forty levels are nothing unusual");
    }

    [Test]
    public static void A_png_that_unpacks_to_far_more_than_its_size_is_not_unpacked()
    {
        // A 1 × 1 picture whose data unpacks to 300 MB (a few hundred kilobytes in the file).
        byte[] bomb = Png(1, 1, new byte[300 * 1024 * 1024]);
        Assert.True(bomb.Length < 2 * 1024 * 1024, "the file itself is small");
        long before = GC.GetTotalAllocatedBytes(true);
        Assert.Contains("far more data", ImageReader.Problem(bomb) ?? string.Empty);
        Assert.True(GC.GetTotalAllocatedBytes(true) - before < 16 * 1024 * 1024, "and it was stopped early, not after unpacking it all");

        // Inside a .docx it is one picture that cannot be used; the document opens.
        string picture = "<w:p><w:r><w:drawing><wp:inline><wp:extent cx=\"914400\" cy=\"914400\"/><wp:docPr id=\"1\" name=\"x\" descr=\"alt\"/><a:graphic><a:graphicData><pic:pic><pic:blipFill><a:blip r:embed=\"rId9\"/></pic:blipFill></pic:pic></a:graphicData></a:graphic></wp:inline></w:drawing></w:r></w:p>";
        byte[] rels = Encoding.UTF8.GetBytes("<?xml version=\"1.0\"?><Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId9\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/image\" Target=\"media/a.png\"/></Relationships>");
        var result = DocxReader.Read(Docx(Paragraph("Text") + picture, ("word/_rels/document.xml.rels", rels), ("word/media/a.png", bomb)), new StyleSheet());
        Assert.Equal("Text", result.Document.Blocks.Single().PlainText);
        Assert.True(result.Report.Dropped.Any(d => d.Contains("cannot use", StringComparison.Ordinal)), "the report names the picture left behind");

        // An honest picture of that size still reads.
        var row = new byte[1 + (3 * 4)];
        Assert.Equal(null, ImageReader.Problem(Png(4, 2, [.. row, .. row])));
    }

    [Test]
    public static void An_svg_built_to_stall_or_overflow_is_refused()
    {
        string Why(byte[] svg) => SvgPicture.Create(svg).Problem;

        // Groups inside groups, eight thousand deep: this ran the stack out.
        Assert.Contains("nested more than", Why(Svg(Nest("<g>", "</g>", 8000, "<rect width=\"5\" height=\"5\"/>"))));

        // Thousands of faded or blurred parts: each is a sheet of its own to draw, and this took minutes.
        string blur = "<defs><filter id=\"f\"><feGaussianBlur stdDeviation=\"30\"/></filter></defs>";
        Assert.Contains("more than 24 blurred", Why(Svg(blur + string.Concat(Enumerable.Repeat("<g filter=\"url(#f)\"><rect width=\"90\" height=\"90\"/></g>", 25)))));
        Assert.Contains("more than 200 in all", Why(Svg(string.Concat(Enumerable.Repeat("<g opacity=\"0.5\"><rect width=\"9\" height=\"9\"/><rect x=\"4\" width=\"9\" height=\"9\"/></g>", 201)))));

        // A size no picture has: its numbers would not even fit into a PDF.
        foreach (string size in new[]
                 {
                     "width=\"1e300\" height=\"1e-300\" viewBox=\"0 0 1e300 1e-300\"", "viewBox=\"0 0 1000000 5\"", "viewBox=\"0 0 0.001 0.001\"", "viewBox=\"1e12 0 10 10\"", "viewBox=\"0 0 5000 1\"",
                 })
        {
            Assert.Contains("not one a picture can have", Why(Svg("<rect width=\"5\" height=\"5\"/>", size)), size);
        }

        // What a logo has is still drawn: a few blurred and faded parts, an ordinary size.
        var (logo, problem) = SvgPicture.Create(Svg(blur + string.Concat(Enumerable.Repeat("<g filter=\"url(#f)\" opacity=\"0.6\"><rect x=\"20\" y=\"20\" width=\"40\" height=\"40\" fill=\"#1F6F4A\"/></g>", 3)), "width=\"64\" height=\"64\""));
        Assert.True(logo is not null, "a drawing with three glows is drawn: " + problem);
    }

    [Test]
    public static void A_picture_is_known_by_its_first_bytes_and_only_three_kinds_are_everyday()
    {
        byte[] Padded(params byte[] start) => [.. start, .. new byte[64]];
        Assert.Equal("GIF", ImageReader.KindOf(Padded("GIF89a"u8.ToArray())));
        Assert.Equal("TIFF", ImageReader.KindOf(Padded(0x49, 0x49, 0x2A, 0x00)));
        Assert.Equal("TIFF", ImageReader.KindOf(Padded(0x4D, 0x4D, 0x00, 0x2A)));
        Assert.Equal("BMP", ImageReader.KindOf(Padded([(byte)'B', (byte)'M', 0, 0, 0, 0, 0, 0, 0, 0, 54, 0, 0, 0, 40, 0])));
        Assert.Equal("JPEG", ImageReader.KindOf(Padded(0xFF, 0xD8, 0xFF, 0xE0)));
        Assert.Equal("PNG", ImageReader.KindOf(Samples.Png(2, 2, 1, 2, 3)));
        Assert.Equal("WebP", ImageReader.KindOf(Padded("RIFF\0\0\0\0WEBPVP8 "u8.ToArray())));
        Assert.Equal("HEIF", ImageReader.KindOf(Padded(0, 0, 0, 0x18, (byte)'f', (byte)'t', (byte)'y', (byte)'p', (byte)'h', (byte)'e', (byte)'i', (byte)'c')));
        Assert.Equal("ICO", ImageReader.KindOf(Padded(0, 0, 1, 0)));

        // Not a picture the app has a name for, whatever it calls itself: metafiles, programs, text, a "BM" that is no bitmap.
        foreach (byte[] other in new[]
                 {
                     Padded(1, 0, 0, 0), Padded(0xD7, 0xCD, 0xC6, 0x9A), Padded((byte)'M', (byte)'Z'), Padded((byte)'B', (byte)'M', 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 99, 0),
                     Encoding.ASCII.GetBytes("just some text, long enough to count"), [1, 2, 3],
                 })
        {
            Assert.Equal(null, ImageReader.KindOf(other));
        }

        // PNG, JPEG and GIF are taken as a matter of course; the rest only when the settings say so.
        Assert.True(ImageReader.IsEverydayKind("PNG") && ImageReader.IsEverydayKind("JPEG") && ImageReader.IsEverydayKind("GIF"));
        foreach (string? kind in new[] { "BMP", "TIFF", "WebP", "HEIF", "ICO", null })
        {
            Assert.False(ImageReader.IsEverydayKind(kind), kind ?? "unknown");
        }

        Assert.False(new AccessibleDocWriter.Core.Settings.AppSettings().OtherPictureFormats, "other formats are off until someone turns them on");
    }

    [Test]
    public static void The_page_shows_what_the_pdf_will_draw()
    {
        // A downloaded file pairs an SVG (a green square) with a PNG that shows something else (plain red).
        // The PDF draws the SVG, so the picture on the page is drawn from the SVG too, and the red one is let go.
        byte[] svg = Svg("<rect width=\"100\" height=\"100\" fill=\"#00A000\"/>");
        byte[] other = Samples.Png(8, 8, 220, 0, 0);
        string picture = "<w:p><w:r><w:drawing><wp:inline><wp:extent cx=\"914400\" cy=\"914400\"/><wp:docPr id=\"1\" name=\"x\" descr=\"alt\"/><a:graphic><a:graphicData><pic:pic><pic:blipFill><a:blip r:embed=\"rId9\"/></pic:blipFill></pic:pic></a:graphicData></a:graphic></wp:inline></w:drawing></w:r></w:p>";
        byte[] rels = Encoding.UTF8.GetBytes("<?xml version=\"1.0\"?><Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId9\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/image\" Target=\"media/a.png\"/></Relationships>");
        var image = DocxReader.Read(Docx(picture, ("word/_rels/document.xml.rels", rels), ("word/media/a.png", other), ("word/media/a.svg", svg)), new StyleSheet(), strict: true).Document.Blocks.Single().Image!;
        Assert.True(image.Svg is not null, "the SVG is kept");
        var pixels = ImageReader.Read(image.Data);
        Assert.Equal(SvgPicture.CopySide, pixels.Width, "the picture is the app's own drawing of the SVG");
        int middle = ((pixels.Height / 2 * pixels.Width) + (pixels.Width / 2)) * 3;
        Assert.True(pixels.Pixels![middle] < 40 && pixels.Pixels[middle + 1] > 120, "and it is green, as the SVG is, not red");

        // An SVG the app cannot draw is let go instead, and the file's picture stays.
        var kept = DocxReader.Read(Docx(picture, ("word/_rels/document.xml.rels", rels), ("word/media/a.png", other), ("word/media/a.svg", Svg("<text>x</text>"))), new StyleSheet(), strict: true).Document.Blocks.Single().Image!;
        Assert.True(kept.Svg is null && kept.Data.AsSpan().SequenceEqual(other));

        // A file that Windows does not mark as downloaded is spared the drawing: it opens as it was saved.
        var own = DocxReader.Read(Docx(picture, ("word/_rels/document.xml.rels", rels), ("word/media/a.png", other), ("word/media/a.svg", svg)), new StyleSheet());
        Assert.True(own.Document.Blocks.Single().Image is { Svg: not null } spared && spared.Data.AsSpan().SequenceEqual(other), "picture and SVG as the file has them");
        Assert.False(own.Report.Strict);

        // A downloaded file's account says so, and says what to do about a picture that was left behind.
        byte[] tiff = [0x49, 0x49, 0x2A, 0x00, .. new byte[64]];
        var strict = DocxReader.Read(Docx(Paragraph("Text") + picture, ("word/_rels/document.xml.rels", rels), ("word/media/a.png", tiff)), new StyleSheet(), strict: true).Report;
        Assert.True(strict.Strict);
        Assert.True(strict.Dropped.Any(d => d.Contains("(TIFF)", StringComparison.Ordinal) && d.Contains("unblock it", StringComparison.Ordinal)), "the kind is named by its content, and the way out with it");
        var usual = DocxReader.Read(Docx(Paragraph("Text") + picture, ("word/_rels/document.xml.rels", rels), ("word/media/a.png", tiff)), new StyleSheet()).Report;
        Assert.True(usual.Dropped.Any(d => d.Contains("(TIFF)", StringComparison.Ordinal) && d.Contains("under Settings", StringComparison.Ordinal)));
    }

    [Test]
    public static void Whatever_goes_wrong_while_reading_is_a_file_that_was_not_opened()
    {
        // Not a single kind of failure reaches the app as anything but "this file was not opened".
        var random = new Random(20261126);
        byte[] good = Docx(Paragraph("Text") + "<w:tbl><w:tr><w:tc><w:p><w:r><w:t>a</w:t></w:r></w:p></w:tc></w:tr></w:tbl>");
        for (int round = 0; round < 300; round++)
        {
            byte[] broken = (byte[])good.Clone();
            for (int hit = 0; hit < 1 + (round % 6); hit++)
            {
                broken[random.Next(broken.Length)] = (byte)random.Next(256);
            }

            try
            {
                DocxReader.Read(broken, new StyleSheet());
            }
            catch (DocxImportException)
            {
                // the one way a file is refused
            }
        }

        var sheet = new StyleSheet { MarginTop = double.NaN, MarginLeft = double.PositiveInfinity, ListIndent = double.NegativeInfinity };
        sheet.Repair();
        Assert.True(sheet.MarginTop is >= 10 and <= 60 && sheet.MarginLeft is >= 10 and <= 60 && sheet.ListIndent is >= 9 and <= 54, "a number that is none becomes a usable one");
    }
}
