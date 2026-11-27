using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Text;
using AccessibleDocWriter.Core.Export;
using AccessibleDocWriter.Core.Fonts;
using AccessibleDocWriter.Core.Model;

namespace AccessibleDocWriter.Tests;

/// <summary>Documents and pictures the tests share, and the sample files for an outside validator.</summary>
public static class Samples
{
    public static readonly DateTimeOffset Date = new(2026, 11, 26, 0, 0, 0, TimeSpan.Zero);

    public const string Producer = "AccessibleDocWriter test";

    public static FontLibrary Fonts => FontLibrary.System;

    /// <summary>A font family this computer has, so the tests run on Windows and on Linux alike.</summary>
    public static string Family
    {
        get
        {
            string[] wanted = ["Segoe UI", "Arial", "DejaVu Sans", "Liberation Sans"];
            return wanted.FirstOrDefault(Fonts.Has) ?? Fonts.Families.FirstOrDefault()
                ?? throw new InvalidOperationException("No usable font is installed; the layout and PDF tests need one.");
        }
    }

    public static Inline Run(string text, bool strong = false, bool emphasis = false, string? language = null, string? link = null, string? description = null) =>
        new(text) { Strong = strong, Emphasis = emphasis, Language = language, Link = link, LinkDescription = description };

    public static Block Para(params Inline[] inlines) => new() { Kind = BlockKind.Paragraph, Inlines = [.. inlines] };

    /// <summary>A document with one of everything: every block kind, nesting, links, a foreign phrase, pictures, header and footer.</summary>
    public static Document Full()
    {
        var doc = new Document
        {
            Title = "Barrierefreie Dokumente – ein Beispiel",
            Language = "de-DE",
            Description = "Zeigt jede Art von Inhalt, die das Programm kennt.",
            Author = "Erika Mustermann",
            Keywords = "Barrierefreiheit, PDF/UA, Beispiel",
        };
        doc.Styles.Font = Family;
        doc.Header.Left = new DocImage { Data = Png(120, 48, 0x1A, 0x6B, 0x3A), Alt = "Logo der Beispiel GmbH" };
        doc.Header.Right = new DocImage { Data = Png(48, 48, 0x33, 0x66, 0x99, alpha: true), Decorative = true };

        doc.Blocks.Add(new Block(BlockKind.Heading, "Barrierefreie Dokumente", 1));
        doc.Blocks.Add(Para(Run("Ein kurzes Dokument braucht "), Run("Struktur", strong: true), Run(", keine "), Run("Formatierung", emphasis: true),
            Run(". Der Fachbegriff dafür lautet "), Run("tagged PDF", language: "en-GB"), Run(". Mehr dazu steht auf der "),
            Run("Seite der PDF Association", link: "https://pdfa.org/resource/iso-14289-pdfua/", description: "PDF Association: ISO 14289 (PDF/UA)"),
            Run(" oder per Nachricht an "), Run("info@example.org", link: "mailto:info@example.org"), Run(".")));
        doc.Blocks.Add(new Block(BlockKind.Paragraph, string.Empty));
        doc.Blocks.Add(new Block(BlockKind.Heading, "Listen", 2));
        doc.Blocks.Add(new Block(BlockKind.BulletItem, "Überschriften mit echten Ebenen", 1));
        doc.Blocks.Add(new Block(BlockKind.BulletItem, "Listen als Listen", 1));
        doc.Blocks.Add(new Block(BlockKind.BulletItem, "ungeordnet", 2));
        doc.Blocks.Add(new Block(BlockKind.BulletItem, "mit drei Ebenen", 3));
        doc.Blocks.Add(new Block(BlockKind.BulletItem, "Bilder mit Alternativtext", 1));
        doc.Blocks.Add(new Block(BlockKind.Heading, "Schritte", 3));
        doc.Blocks.Add(new Block(BlockKind.NumberItem, "Dokument schreiben", 1));
        doc.Blocks.Add(new Block(BlockKind.NumberItem, "Titel und Sprache angeben", 1));
        doc.Blocks.Add(new Block(BlockKind.NumberItem, "Titel", 2));
        doc.Blocks.Add(new Block(BlockKind.NumberItem, "Sprache", 2));
        doc.Blocks.Add(new Block(BlockKind.NumberItem, "Als PDF speichern", 1));
        doc.Blocks.Add(new Block(BlockKind.Heading, "Begriffe", 2));
        doc.Blocks.Add(new Block(BlockKind.Term, "PDF/UA"));
        doc.Blocks.Add(new Block(BlockKind.Definition, "Die Norm ISO 14289 für barrierefreie PDF-Dateien."));
        doc.Blocks.Add(new Block(BlockKind.Term, "PDF/A"));
        doc.Blocks.Add(new Block(BlockKind.Term, "ISO 19005"));
        doc.Blocks.Add(new Block(BlockKind.Definition, "Die Norm für PDF-Dateien zur Langzeitarchivierung."));
        doc.Blocks.Add(new Block(BlockKind.Definition, "Teil 2, Stufe A, verlangt eine Struktur wie PDF/UA."));
        doc.Blocks.Add(new Block(BlockKind.Heading, "Bilder", 2));
        doc.Blocks.Add(new Block { Kind = BlockKind.Image, Image = new DocImage { Data = Png(300, 120, 0xC8, 0x40, 0x30), Alt = "Diagramm: drei Balken, der mittlere am höchsten", WidthMm = 80 } });
        doc.Blocks.Add(new Block { Kind = BlockKind.Image, Image = new DocImage { Data = Png(200, 12, 0x99, 0x99, 0x99), Decorative = true } });
        doc.Blocks.Add(new Block(BlockKind.Heading, "Mehr Text", 2));
        for (int i = 1; i <= 14; i++)
        {
            doc.Blocks.Add(new Block(BlockKind.Paragraph,
                $"Absatz {i}. Dieser Text füllt die Seite, damit das Dokument auf eine zweite Seite umbricht und der Umbruch geprüft werden kann. " +
                "Ein Seitenumbruch ist eine Entscheidung des Satzes und kein Inhalt: Er hinterlässt in der Struktur nichts, auch kein leeres Element."));
        }

        doc.Blocks.Add(new Block(BlockKind.Heading, "Ergebnisse", 2));
        var table = DocTable.Of(
            ["Mannschaft", "Spiele", "Tore", "Punkte"],
            ["FC Hinterhof Nord", "3", "7:2", "9"],
            ["Sportfreunde Kleingarten", "3", "4:4", "4"],
            ["SV Feierabend", "3", "1:6", "0"]);
        table.Caption = "Ergebnisse der 1. Runde";
        table.HeaderColumn = true;
        table.Columns[1] = CellAlign.Center;
        table.Columns[2] = CellAlign.Right;
        table.Columns[3] = CellAlign.Right;
        table.Rows[2][0] = [new Inline("Sportfreunde "), new Inline("Kleingarten") { Emphasis = true }];
        doc.Blocks.Add(new Block { Kind = BlockKind.Table, Table = table });
        doc.Blocks.Add(new Block(BlockKind.Heading, "Schluss", 2));
        doc.Blocks.Add(new Block(BlockKind.Paragraph, "Sonderzeichen: „Anführung“, Gedankenstrich – und Auslassung … sowie ein geschütztes Leerzeichen: 10 km."));
        return doc;
    }

    public static void WriteTo(string folder)
    {
        Directory.CreateDirectory(folder);
        var doc = Full();
        var (pdf, report) = PdfExport.Build(doc, Fonts, Producer, Date);
        File.WriteAllBytes(Path.Combine(folder, "sample.pdf"), pdf);
        Console.WriteLine($"sample.pdf: {report.Pages} pages, fonts {string.Join(", ", report.Fonts)}, {report.Links} links, {report.Figures} figures");
        foreach (var note in report.Notes)
        {
            Console.WriteLine("  note: " + note);
        }

        File.WriteAllBytes(Path.Combine(folder, "sample.docx"), AccessibleDocWriter.Core.Docx.DocxWriter.Write(doc, Date));
        Console.WriteLine("sample.docx written");
    }

    // ── A PNG written by hand, so the tests need no picture files ────────────

    /// <summary>A plain-coloured PNG with a darker frame; with <paramref name="alpha"/> the corners are transparent.</summary>
    public static byte[] Png(int width, int height, byte r, byte g, byte b, bool alpha = false)
    {
        int channels = alpha ? 4 : 3;
        var raw = new byte[height * (1 + width * channels)];
        for (int y = 0; y < height; y++)
        {
            int row = y * (1 + width * channels);
            for (int x = 0; x < width; x++)
            {
                bool frame = x < 3 || y < 3 || x >= width - 3 || y >= height - 3;
                int at = row + 1 + x * channels;
                raw[at] = (byte)(frame ? r / 2 : r);
                raw[at + 1] = (byte)(frame ? g / 2 : g);
                raw[at + 2] = (byte)(frame ? b / 2 : b);
                if (alpha)
                {
                    bool corner = (x < 8 || x >= width - 8) && (y < 8 || y >= height - 8);
                    raw[at + 3] = (byte)(corner ? 0 : 255);
                }
            }
        }

        using var packed = new MemoryStream();
        using (var z = new ZLibStream(packed, CompressionLevel.Optimal, leaveOpen: true))
        {
            z.Write(raw);
        }

        var header = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header, width);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), height);
        header[8] = 8;
        header[9] = (byte)(alpha ? 6 : 2);

        using var png = new MemoryStream();
        png.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        Chunk(png, "IHDR", header);
        Chunk(png, "IDAT", packed.ToArray());
        Chunk(png, "IEND", []);
        return png.ToArray();
    }

    private static void Chunk(Stream target, string type, byte[] data)
    {
        Span<byte> length = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(length, data.Length);
        target.Write(length);
        byte[] tag = Encoding.ASCII.GetBytes(type);
        target.Write(tag);
        target.Write(data);
        uint crc = Crc(tag, 0xFFFFFFFF);
        crc = Crc(data, crc) ^ 0xFFFFFFFF;
        Span<byte> sum = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(sum, crc);
        target.Write(sum);
    }

    private static uint Crc(byte[] data, uint crc)
    {
        foreach (byte value in data)
        {
            crc ^= value;
            for (int k = 0; k < 8; k++)
            {
                crc = (crc & 1) != 0 ? 0xEDB88320 ^ (crc >> 1) : crc >> 1;
            }
        }

        return crc;
    }
}
