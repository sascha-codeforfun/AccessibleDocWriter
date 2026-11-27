using System.IO;
using System.Text;
using AccessibleDocWriter.Core.Docx;
using AccessibleDocWriter.Core.Export;
using AccessibleDocWriter.Core.Images;
using AccessibleDocWriter.Core.Model;
using AccessibleDocWriter.Core.Svg;

namespace AccessibleDocWriter.Tests;

/// <summary>SVG pictures: what is read and what is refused, how it is drawn into pixels, and what the PDF and the .docx hold.</summary>
public static class SvgTests
{
    private static byte[] Bytes(string svg) => Encoding.UTF8.GetBytes(svg);

    private static string Wrap(string inner, string box = "0 0 100 100") =>
        $"<svg xmlns=\"http://www.w3.org/2000/svg\" xmlns:xlink=\"http://www.w3.org/1999/xlink\" viewBox=\"{box}\">{inner}</svg>";

    /// <summary>A logo in small: gradient fill and stroke, a clip, a group faded as one, and a glow.</summary>
    internal static readonly string Logo = Wrap(
        "<defs><linearGradient id=\"g\" x1=\"0\" y1=\"0\" x2=\"0\" y2=\"1\"><stop offset=\"0\" stop-color=\"#0C2A16\"/><stop offset=\"1\" stop-color=\"#22C55E\"/></linearGradient>" +
        "<radialGradient id=\"r\" cx=\"50\" cy=\"50\" r=\"30\" gradientUnits=\"userSpaceOnUse\"><stop offset=\"0\" stop-color=\"#fff\"/><stop offset=\"1\" stop-color=\"#22C55E\"/></radialGradient>" +
        "<clipPath id=\"c\"><rect x=\"10\" y=\"10\" width=\"80\" height=\"80\" rx=\"16\"/></clipPath>" +
        "<filter id=\"glow\"><feGaussianBlur stdDeviation=\"3\"/></filter></defs>" +
        "<rect x=\"10\" y=\"10\" width=\"80\" height=\"80\" rx=\"16\" fill=\"none\" stroke=\"#22C55E\" stroke-width=\"6\" filter=\"url(#glow)\" opacity=\"0.6\"/>" +
        "<rect x=\"10\" y=\"10\" width=\"80\" height=\"80\" rx=\"16\" fill=\"url(#g)\"/>" +
        "<g clip-path=\"url(#c)\" opacity=\"0.5\"><path d=\"M0 30h100M0 60h100\" stroke=\"#BBF7D0\" stroke-width=\"2\"/><circle cx=\"50\" cy=\"50\" r=\"60\" fill=\"none\" stroke=\"#BBF7D0\"/></g>" +
        "<circle cx=\"50\" cy=\"50\" r=\"22\" fill=\"url(#r)\" stroke=\"url(#g)\" stroke-width=\"4\" stroke-linejoin=\"round\"/>");

    private static SvgDrawing Read(string svg)
    {
        var (drawing, problem) = SvgReader.Read(Bytes(svg));
        Assert.True(drawing is not null, "the SVG should read, but: " + problem);
        return drawing!;
    }

    private static string Refused(string svg)
    {
        var (drawing, problem) = SvgReader.Read(Bytes(svg));
        Assert.True(drawing is null, "the SVG should be refused");
        return problem;
    }

    private static (byte R, byte G, byte B, byte A) Pixel(byte[] rgba, int width, int x, int y)
    {
        int i = ((y * width) + x) * 4;
        return (rgba[i], rgba[i + 1], rgba[i + 2], rgba[i + 3]);
    }

    private static void Colour((byte R, byte G, byte B, byte A) pixel, int r, int g, int b, int a, string what, int tolerance = 3)
    {
        Assert.True(Math.Abs(pixel.R - r) <= tolerance && Math.Abs(pixel.G - g) <= tolerance && Math.Abs(pixel.B - b) <= tolerance && Math.Abs(pixel.A - a) <= tolerance,
            $"{what}: expected {r},{g},{b},{a} but was {pixel.R},{pixel.G},{pixel.B},{pixel.A}");
    }

    // ── Reading ──────────────────────────────────────────────────────────────

    [Test]
    public static void Shapes_are_read_with_their_paint()
    {
        var drawing = Read(Wrap("<g transform=\"translate(10 20)\" fill=\"#f00\"><rect width=\"30\" height=\"10\"/><circle cx=\"5\" cy=\"5\" r=\"5\" style=\"fill:rgb(0,0,255);stroke:black;stroke-width:2\"/></g><line x1=\"0\" y1=\"0\" x2=\"9\" y2=\"9\" stroke=\"green\"/>"));
        Assert.Equal(3, drawing.Root.Children.Count);
        var rect = (SvgShape)drawing.Root.Children[0];
        Assert.Equal(new SvgColor(255, 0, 0), rect.Fill);
        Assert.True(rect.Stroke is null, "no stroke unless one is given");
        Assert.Near(10, rect.Transform.E);
        Assert.Near(20, rect.Transform.F);
        var circle = (SvgShape)drawing.Root.Children[1];
        Assert.Equal(new SvgColor(0, 0, 255), circle.Fill);
        Assert.Equal(new SvgColor(0, 0, 0), circle.Stroke);
        Assert.Near(2, circle.StrokeWidth);
        var line = (SvgShape)drawing.Root.Children[2];
        Assert.Equal(new SvgColor(0, 128, 0), line.Stroke);
    }

    [Test]
    public static void Path_data_is_read_in_all_its_short_forms()
    {
        // Relative commands, numbers packed together, and an arc whose flags stand without a space.
        var path = SvgPathData.Parse("M10-20l5.5.5h-3V4zm1 1a2 2 0 011 1 q1 0 1 1t1 1")!;
        Assert.NotNull(path);
        Assert.Equal("MLLLZM", string.Concat(path.Take(6).Select(s => s.Kind)));
        Assert.Near(15.5, path[1].X);
        Assert.Near(-19.5, path[1].Y);
        Assert.Near(12.5, path[2].X);
        Assert.Near(4, path[3].Y);
        Assert.Near(11, path[5].X, what: "a move after a close starts from the subpath's start");
        Assert.Near(-19, path[5].Y);
        Assert.True(path.Skip(6).All(s => s.Kind == 'C'), "arcs and quadratic curves become cubic curves");
        Assert.True(SvgPathData.Parse("L1 1") is null, "an outline begins with a move");
        Assert.True(SvgPathData.Parse("M1 1 X") is null, "an unknown command does not read");
    }

    [Test]
    public static void A_curve_is_measured_where_it_turns()
    {
        var box = SvgPathData.Bounds(SvgPathData.Parse("M0 0 C 0 100 100 100 100 0")!);
        Assert.NotNull(box);
        Assert.Near(0, box!.Value.MinY);
        Assert.Near(75, box.Value.MaxY, 1e-6, "the curve reaches 75, not the 100 of its control points");
        Assert.Near(100, box.Value.MaxX);
    }

    [Test]
    public static void What_cannot_be_drawn_is_refused_with_the_reason()
    {
        Assert.Contains("text that is not converted to outlines", Refused(Wrap("<text x=\"1\" y=\"9\">Hi</text>")));
        Assert.Contains("style sheet", Refused(Wrap("<style>.a{fill:red}</style><rect class=\"a\" width=\"5\" height=\"5\"/>")));
        Assert.Contains("re-used parts", Refused(Wrap("<rect id=\"a\" width=\"5\" height=\"5\"/><use xlink:href=\"#a\"/>")));
        Assert.Contains("masks", Refused(Wrap("<mask id=\"m\"><rect width=\"5\" height=\"5\"/></mask><rect width=\"9\" height=\"9\" mask=\"url(#m)\"/>")));
        Assert.Contains("embedded images", Refused(Wrap("<image href=\"https://example.org/a.png\" width=\"5\" height=\"5\"/>")));
        Assert.Contains("dashed lines", Refused(Wrap("<path d=\"M0 0h9\" stroke=\"#000\" stroke-dasharray=\"1 2\"/>")));
        Assert.Contains("filters other than a plain blur", Refused(Wrap("<filter id=\"f\"><feOffset dx=\"2\"/><feGaussianBlur stdDeviation=\"2\"/></filter><rect width=\"9\" height=\"9\" filter=\"url(#f)\"/>")));
        Assert.Contains("fades to transparent", Refused(Wrap("<linearGradient id=\"g\"><stop offset=\"0\" stop-color=\"red\"/><stop offset=\"1\" stop-color=\"red\" stop-opacity=\"0\"/></linearGradient><rect width=\"9\" height=\"9\" fill=\"url(#g)\"/>")));
        Assert.Contains("cannot find", Refused(Wrap("<rect width=\"9\" height=\"9\" fill=\"url(#nowhere)\"/>")));
        Assert.Contains("no shapes", Refused(Wrap("<g/>")));
        Assert.Contains("XML", Refused("<svg"));
        Assert.Contains("viewBox", Refused("<svg xmlns=\"http://www.w3.org/2000/svg\"><rect width=\"5\" height=\"5\"/></svg>"));
    }

    [Test]
    public static void Nothing_outside_the_file_is_read()
    {
        // An entity that names a file: the declaration is ignored, so the reference does not resolve and the file is refused.
        string svg = "<?xml version=\"1.0\"?><!DOCTYPE svg [<!ENTITY x SYSTEM \"file:///etc/hostname\">]>" + Wrap("<rect width=\"5\" height=\"5\"/><desc>&x;</desc>");
        var (drawing, problem) = SvgReader.Read(Bytes(svg));
        Assert.True(drawing is null && problem.Contains("XML", StringComparison.Ordinal), "an outside entity must not be read: " + problem);
        Assert.True(SvgReader.LooksLikeSvg(Bytes(Wrap("<g/>"))), "an SVG is known by its first element");
        Assert.False(SvgReader.LooksLikeSvg(Samples.Png(2, 2, 1, 2, 3)), "a PNG is not an SVG");
        Assert.False(SvgReader.LooksLikeSvg(Bytes("<html><body><svg/></body></html>".Replace("<svg/>", string.Empty, StringComparison.Ordinal))), "other XML is not an SVG");
    }

    [Test]
    public static void Gradients_take_what_they_lack_from_the_one_they_name()
    {
        // As Inkscape writes them: the colours in one gradient, the place in another.
        var drawing = Read(Wrap(
            "<defs><linearGradient id=\"colours\"><stop offset=\"0\" stop-color=\"#f00\"/><stop offset=\"1\" style=\"stop-color:#00f\"/></linearGradient>" +
            "<linearGradient id=\"placed\" xlink:href=\"#colours\" x1=\"0\" y1=\"0\" x2=\"0\" y2=\"50\" gradientUnits=\"userSpaceOnUse\"/></defs>" +
            "<rect width=\"100\" height=\"50\" fill=\"url(#placed)\"/><rect y=\"50\" width=\"40\" height=\"20\" fill=\"url(#colours)\"/>"));
        var placed = (SvgGradient)((SvgShape)drawing.Root.Children[0]).Fill!;
        Assert.Equal(2, placed.Stops.Count);
        Assert.Near(50, placed.Y1);
        Assert.Equal(Matrix2.Identity, placed.Matrix);

        // Without units of its own, a gradient is measured in fractions of the shape's box.
        var boxed = (SvgGradient)((SvgShape)drawing.Root.Children[1]).Fill!;
        Assert.Equal(new Matrix2(40, 0, 0, 20, 0, 50), boxed.Matrix);
        Assert.Near(1, boxed.X1);
    }

    [Test]
    public static void Fading_clipping_and_blurring_make_a_group()
    {
        var drawing = Read(Logo);
        Assert.True(drawing.HasBlur, "the glow is a blur");
        var glow = (SvgGroup)drawing.Root.Children[0];
        Assert.Near(3, glow.Blur);
        Assert.Near(0.6, ((SvgShape)glow.Children[0]).StrokeOpacity, what: "a stroke alone is faded as that stroke");
        Assert.True(drawing.Root.Children[1] is SvgShape, "a plain shape needs no group");
        var lines = (SvgGroup)drawing.Root.Children[2];
        Assert.Equal(1, lines.Clips.Count);
        Assert.Near(0.5, lines.Opacity);
        Assert.Equal(2, lines.Children.Count);

        // One paint only: fading the shape is fading that paint, and no group is needed.
        var single = Read(Wrap("<rect width=\"9\" height=\"9\" fill=\"#000\" opacity=\"0.5\"/>"));
        Assert.Near(0.5, ((SvgShape)single.Root.Children[0]).FillOpacity);
    }

    // ── Drawing into pixels ──────────────────────────────────────────────────

    [Test]
    public static void Fills_strokes_and_rules_land_on_the_right_pixels()
    {
        var drawing = Read(Wrap(
            "<rect x=\"0\" y=\"0\" width=\"50.5\" height=\"100\" fill=\"#ff0000\"/>" +
            "<path d=\"M60 10h30v30h-30z M70 20h10v10h-10z\" fill=\"#0000ff\" fill-rule=\"evenodd\"/>" +
            "<path d=\"M60 60h30v30h-30z M70 70h10v10h-10z\" fill=\"#0000ff\"/>" +
            "<path d=\"M10 50 H40\" stroke=\"#00ff00\" stroke-width=\"10\"/>"));
        var pixels = SvgRaster.Render(drawing, 100, 100);
        Colour(Pixel(pixels, 100, 25, 10), 255, 0, 0, 255, "inside the red rectangle");
        Colour(Pixel(pixels, 100, 55, 10), 0, 0, 0, 0, "beside it nothing is drawn");
        Colour(Pixel(pixels, 100, 65, 15), 0, 0, 255, 255, "the ring");
        Colour(Pixel(pixels, 100, 75, 25), 0, 0, 0, 0, "even-odd leaves the inner square open");
        Colour(Pixel(pixels, 100, 75, 75), 0, 0, 255, 255, "non-zero fills an inner square drawn the same way round");
        Colour(Pixel(pixels, 100, 25, 50), 0, 255, 0, 255, "the stroke lies over the fill");
        Colour(Pixel(pixels, 100, 25, 57), 255, 0, 0, 255, "and is ten wide, no more");
        Colour(Pixel(pixels, 100, 50, 30), 255, 0, 0, 128, "an edge through a pixel's middle covers half of it", 8);
    }

    [Test]
    public static void A_gradient_runs_from_its_first_colour_to_its_last()
    {
        var drawing = Read(Wrap("<linearGradient id=\"g\"><stop offset=\"0\" stop-color=\"#000\"/><stop offset=\"1\" stop-color=\"#fff\"/></linearGradient><rect width=\"100\" height=\"100\" fill=\"url(#g)\"/>"));
        var pixels = SvgRaster.Render(drawing, 100, 100);
        Colour(Pixel(pixels, 100, 0, 50), 1, 1, 1, 255, "the start", 2);
        Colour(Pixel(pixels, 100, 50, 50), 129, 129, 129, 255, "the middle", 2);
        Colour(Pixel(pixels, 100, 99, 50), 254, 254, 254, 255, "the end", 2);
    }

    [Test]
    public static void A_group_is_faded_as_one_picture_and_cut_to_its_clip()
    {
        var drawing = Read(Wrap(
            "<clipPath id=\"c\"><rect width=\"50\" height=\"100\"/></clipPath>" +
            "<g opacity=\"0.5\" clip-path=\"url(#c)\"><rect width=\"100\" height=\"60\" fill=\"#ff0000\"/><rect y=\"40\" width=\"100\" height=\"60\" fill=\"#0000ff\"/></g>"));
        var pixels = SvgRaster.Render(drawing, 100, 100);
        Colour(Pixel(pixels, 100, 20, 20), 255, 0, 0, 128, "red at half strength");
        Colour(Pixel(pixels, 100, 20, 50), 0, 0, 255, 128, "where the two overlap, only the upper one shows: they were drawn together first");
        Colour(Pixel(pixels, 100, 70, 50), 0, 0, 0, 0, "outside the clip nothing is drawn");
    }

    [Test]
    public static void A_blur_spreads_what_it_blurs()
    {
        var drawing = Read(Wrap("<filter id=\"f\"><feGaussianBlur stdDeviation=\"5\"/></filter><rect x=\"40\" y=\"40\" width=\"20\" height=\"20\" fill=\"#000\" filter=\"url(#f)\"/>"));
        var pixels = SvgRaster.Render(drawing, 100, 100);
        var centre = Pixel(pixels, 100, 50, 50);
        var edge = Pixel(pixels, 100, 40, 50);
        var outside = Pixel(pixels, 100, 32, 50);
        Assert.True(centre.A is > 200 and < 255, "the middle is thinned a little: " + centre.A);
        Assert.True(Math.Abs(edge.A - (centre.A / 2)) < 20, "at the old edge about half is left: " + edge.A);
        Assert.True(outside.A is > 5 and < 60, "and some has spread beyond it: " + outside.A);
        Colour(Pixel(pixels, 100, 5, 5), 0, 0, 0, 0, "far away nothing arrives");
    }

    [Test]
    public static void The_png_copy_reads_back_as_it_was_drawn()
    {
        var rgba = new byte[] { 255, 0, 0, 255, 0, 255, 0, 128, 0, 0, 255, 0, 10, 20, 30, 255 };
        var image = ImageReader.Read(PngWriter.Write(2, 2, rgba));
        Assert.Equal(2, image.Width);
        Assert.Equal(3, image.Channels);
        Assert.Equal("255,0,0,0,255,0,0,0,255,10,20,30", string.Join(',', image.Pixels!));
        Assert.Equal("255,128,0,255", string.Join(',', image.Alpha!));
    }

    [Test]
    public static void An_svg_becomes_a_picture_with_both_forms()
    {
        byte[] svg = Bytes(Wrap("<rect width=\"200\" height=\"100\" fill=\"#123456\"/>", "0 0 200 100"));
        var (image, problem) = SvgPicture.Create(svg);
        Assert.True(image is not null, problem);
        Assert.True(ReferenceEquals(svg, image!.Svg), "the SVG is kept as it was");
        Assert.True(ImageReader.TryGetSize(image.Data, out int w, out int h) && w == 1024 && h == 512, "the PNG copy keeps the shape");
        Assert.Near(52.9, image.WidthMm!.Value, 0.05, "200 pixels at 96 to the inch");
        Assert.True(ReferenceEquals(svg, image.Clone().Svg), "a copy of the picture keeps the SVG");
        Assert.True(SvgPicture.Create(Bytes(Wrap("<text>x</text>"))).Image is null, "an SVG that cannot be drawn gives no picture");
    }

    // ── In the files ─────────────────────────────────────────────────────────

    private static Document WithLogo(out DocImage picture)
    {
        picture = SvgPicture.Create(Bytes(Logo)).Image!;
        picture.Alt = "The logo";
        var doc = new Document { Title = "SVG", Language = "en-GB" };
        doc.Styles.Font = Samples.Family;
        doc.Blocks.Add(new Block(BlockKind.Heading, "SVG"));
        doc.Blocks.Add(new Block { Kind = BlockKind.Image, Image = picture });
        var header = picture.Clone();
        header.Decorative = true;
        doc.Header.Set(0, header);
        return doc;
    }

    [Test]
    public static void The_pdf_draws_an_svg_as_outlines()
    {
        var (bytes, _) = PdfExport.Build(WithLogo(out _), Samples.Fonts, Samples.Producer, Samples.Date);
        string pdf = Encoding.Latin1.GetString(bytes);
        Assert.Equal(2, System.Text.RegularExpressions.Regex.Matches(pdf, "/Subtype /Form").Count, "one form for the drawing (used in header and text alike) and one for the group faded as one");
        Assert.Contains("/Group << /S /Transparency /CS /DeviceRGB /I true >>", pdf);
        Assert.Contains("/ShadingType 2", pdf, "the linear gradient is a PDF shading");
        Assert.Contains("/ShadingType 3", pdf, "and so is the radial one");
        Assert.Contains("/Extend [true true]", pdf);
        Assert.Equal(1, System.Text.RegularExpressions.Regex.Matches(pdf, "/SMask").Count, "only the glow is a picture, with its transparency apart");
        Assert.Lacks("/Interpolate", pdf, "PDF/A forbids smoothing pictures");
        Assert.Contains("/Figure", pdf, "the picture in the text is a figure");
        Assert.Contains("/Alt", pdf);
        var again = PdfExport.Build(WithLogo(out _), Samples.Fonts, Samples.Producer, Samples.Date).Pdf;
        Assert.True(bytes.AsSpan().SequenceEqual(again), "the same document gives the same bytes");
    }

    [Test]
    public static void A_gradient_becomes_one_run_or_several_joined()
    {
        string two = AccessibleDocWriter.Core.Pdf.SvgPdf.Function([new SvgStop(0, 255, 0, 0), new SvgStop(1, 0, 0, 255)]);
        Assert.Equal("<< /FunctionType 2 /Domain [0 1] /C0 [1 0 0] /C1 [0 0 1] /N 1 >>", two);

        // A stop that starts late holds its colour before it; two stops at one place are a jump.
        string jump = AccessibleDocWriter.Core.Pdf.SvgPdf.Function([new SvgStop(0.2, 255, 0, 0), new SvgStop(0.5, 0, 255, 0), new SvgStop(0.5, 0, 0, 255), new SvgStop(1, 0, 0, 0)]);
        Assert.Contains("/FunctionType 3", jump);
        Assert.Contains("/Bounds [0.2 0.5]", jump);
        Assert.Contains("/Encode [0 1 0 1 0 1]", jump);
        Assert.Contains("/C0 [1 0 0] /C1 [1 0 0]", jump, "the first colour is held up to its stop");
        Assert.Contains("/C0 [0 0 1] /C1 [0 0 0]", jump, "after the jump the new colour starts");
    }

    [Test]
    public static void The_docx_carries_the_svg_beside_its_png_and_gives_it_back()
    {
        var doc = WithLogo(out var picture);
        byte[] file = DocxWriter.Write(doc, Samples.Date);
        var parts = DocxTests.Parts(file);
        Assert.Equal(1, parts.Keys.Count(k => k.EndsWith(".png", StringComparison.Ordinal)), "the PNG is stored once, though header and text use it");
        Assert.True(parts.ContainsKey("word/media/image1.png") && parts.ContainsKey("word/media/image1.svg"), "the SVG is stored under the PNG's name");
        Assert.Equal(Logo, parts["word/media/image1.svg"]);
        Assert.Contains("Extension=\"svg\" ContentType=\"image/svg+xml\"", parts["[Content_Types].xml"]);
        Assert.Contains("urn:accessibledocwriter:relationships:svg-source", parts["word/_rels/document.xml.rels"]);
        Assert.Lacks("svgBlip", parts["word/document.xml"], "what the document shows is the PNG, the same in every program");

        var back = DocxReader.Read(file, new StyleSheet()).Document;
        var read = back.Blocks.First(b => b.Kind == BlockKind.Image).Image!;
        Assert.True(read.Svg is not null && read.Svg.AsSpan().SequenceEqual(picture.Svg), "the SVG comes back");
        Assert.True(read.Data.AsSpan().SequenceEqual(picture.Data), "and so does its PNG");
        Assert.True(back.Header.Slots().Single().Image.Svg is not null, "in the header too");

        // A file from Word names the SVG in the picture itself; that is read as well.
        Assert.True(DocxReader.Read(WordStyle(file), new StyleSheet()).Document.Blocks.First(b => b.Kind == BlockKind.Image).Image!.Svg is not null, "Word's own way of storing an SVG is read");

        // A document without an SVG says nothing about SVG.
        Assert.Lacks("svg", DocxTests.Parts(DocxWriter.Write(Samples.Full(), Samples.Date))["[Content_Types].xml"]);
    }

    /// <summary>The file as Word would have it: the SVG under another name, found only through the picture's svgBlip.</summary>
    private static byte[] WordStyle(byte[] file)
    {
        using var output = new MemoryStream();
        using (var from = new System.IO.Compression.ZipArchive(new MemoryStream(file), System.IO.Compression.ZipArchiveMode.Read))
        using (var to = new System.IO.Compression.ZipArchive(output, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var entry in from.Entries)
            {
                using var reader = new StreamReader(entry.Open(), new UTF8Encoding(false));
                string text = reader.ReadToEnd();
                bool binary = entry.FullName.EndsWith(".png", StringComparison.Ordinal);
                string name = entry.FullName.Replace("image1.svg", "other7.svg", StringComparison.Ordinal);
                if (entry.FullName == "word/_rels/document.xml.rels")
                {
                    text = text.Replace("urn:accessibledocwriter:relationships:svg-source", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/image", StringComparison.Ordinal)
                               .Replace("media/image1.svg", "media/other7.svg", StringComparison.Ordinal);
                }

                string? svgId = null;
                if (entry.FullName == "word/document.xml")
                {
                    using var rels = new StreamReader(from.GetEntry("word/_rels/document.xml.rels")!.Open());
                    var match = System.Text.RegularExpressions.Regex.Match(rels.ReadToEnd(), "Id=\"([^\"]+)\" Type=\"urn:accessibledocwriter[^\"]*\"");
                    svgId = match.Groups[1].Value;
                    int at = text.IndexOf("<a:blip ", StringComparison.Ordinal), end = text.IndexOf("/>", at, StringComparison.Ordinal);
                    text = text[..end] + "><a:extLst><a:ext uri=\"{96DAC541-7B7A-43D3-8B79-37D633B846F1}\"><asvg:svgBlip xmlns:asvg=\"http://schemas.microsoft.com/office/drawing/2016/SVG/main\" r:embed=\"" + svgId + "\"/></a:ext></a:extLst></a:blip>" + text[(end + 2)..];
                }

                using var target = to.CreateEntry(name).Open();
                if (binary)
                {
                    using var raw = entry.Open();
                    raw.CopyTo(target);
                }
                else
                {
                    target.Write(new UTF8Encoding(false).GetBytes(text));
                }
            }
        }

        return output.ToArray();
    }

    [Test]
    public static void An_own_file_is_opened_as_it_is_until_another_program_changed_it()
    {
        // With everything the app can write (an SVG picture, a footnote, a link, a language mark) the file comes back with nothing lost.
        var doc = WithLogo(out _);
        var noted = new Block { Kind = BlockKind.Paragraph };
        noted.Inlines.AddRange([new Inline("Text"), Inline.Footnote(new Inline("Note") { Language = "en" }), new Inline(" und "), new Inline("Link") { Link = "https://example.org/" }]);
        doc.Blocks.Add(noted);
        byte[] file = DocxWriter.Write(doc, Samples.Date);
        var own = DocxReader.Read(file, new StyleSheet()).Report;
        Assert.True(own.OwnFile, "the file carries the app's mark");
        Assert.True(own.IsLossless, "nothing changed, dropped or suggested: " + string.Join(" | ", own.Changed.Concat(own.Dropped)));

        // The same file after another program put a table into it: still marked, and no longer passed over.
        using var output = new MemoryStream();
        using (var from = new System.IO.Compression.ZipArchive(new MemoryStream(file), System.IO.Compression.ZipArchiveMode.Read))
        using (var to = new System.IO.Compression.ZipArchive(output, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var entry in from.Entries)
            {
                using var source = entry.Open();
                using var target = to.CreateEntry(entry.FullName).Open();
                if (entry.FullName != "word/document.xml")
                {
                    source.CopyTo(target);
                    continue;
                }

                string xml = new StreamReader(source, new UTF8Encoding(false)).ReadToEnd();
                int at = xml.IndexOf("<w:sectPr", StringComparison.Ordinal);
                xml = xml[..at] + "<w:tbl><w:tr><w:tc><w:tcPr><w:gridSpan w:val=\"2\"/></w:tcPr><w:p><w:r><w:t>Zelle</w:t></w:r></w:p></w:tc></w:tr></w:tbl>" + xml[at..];
                target.Write(new UTF8Encoding(false).GetBytes(xml));
            }
        }

        var changed = DocxReader.Read(output.ToArray(), new StyleSheet()).Report;
        Assert.True(changed.OwnFile, "the mark survives");
        Assert.False(changed.IsLossless, "a table with merged cells, which the app cannot hold, is not opened in silence");
        Assert.True(changed.Changed.Any(c => c.Contains("table", StringComparison.Ordinal)), string.Join(" | ", changed.Changed));
    }

    [Test]
    public static void The_apps_own_logo_can_be_used()
    {
        // The icon set travels with the repository; a copy of the tests alone has no logo to try.
        string? folder = AppContext.BaseDirectory;
        while (folder is not null && !File.Exists(Path.Combine(folder, "icon", "app.svg")))
        {
            folder = Path.GetDirectoryName(folder);
        }

        if (folder is null)
        {
            return;
        }

        var (image, problem) = SvgPicture.Create(File.ReadAllBytes(Path.Combine(folder, "icon", "app.svg")));
        Assert.True(image is not null, "the logo should be drawable, but: " + problem);
        var drawing = SvgReader.Read(image!.Svg!).Drawing!;
        Assert.True(drawing.HasBlur, "its glow is a blur");
        var pixels = SvgRaster.Render(drawing, 256, 256);
        Colour(Pixel(pixels, 256, 2, 2), 0, 0, 0, 0, "the corner outside the rounded square is open", 6);
        Assert.True(Pixel(pixels, 256, 128, 60).A == 255, "the square itself is solid");
    }
}
