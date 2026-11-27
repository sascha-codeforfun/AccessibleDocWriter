using System.Globalization;
using System.Xml.Linq;
using AccessibleDocWriter.Core.Model;

namespace AccessibleDocWriter.Core.Docx;

/// <summary>
/// Reads the style sheet back out of a file this app wrote. The look is stored nowhere but in
/// the file's own Word styles, numbering and page setup — the same parts Word and LibreOffice
/// read — so a change made to those styles in another editor comes back too. What a part does
/// not say keeps the value it had.
/// </summary>
internal static class OwnStyles
{
    private const double PointsPerMm = 72.0 / 25.4;
    private static readonly XNamespace W = Ooxml.W;

    public static void Read(StyleSheet sheet, XDocument? styles, XDocument? numbering, XElement? section)
    {
        sheet.Name = "From the document";
        if (styles?.Root is { } root)
        {
            if ((string?)root.Element(W + "docDefaults")?.Element(W + "rPrDefault")?.Element(W + "rPr")?.Element(W + "rFonts")?.Attribute(W + "ascii") is { Length: > 0 } font)
            {
                sheet.Font = font;
            }

            var byId = root.Elements(W + "style").Where(s => s.Attribute(W + "styleId") is not null)
                .GroupBy(s => (string)s.Attribute(W + "styleId")!).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
            void Style(string id, TextStyle target)
            {
                if (byId.TryGetValue(id, out var style))
                {
                    Text(style, target, sheet.Font);
                }
            }

            Style("Normal", sheet.Paragraph);
            for (int level = 1; level <= 6; level++)
            {
                Style("Heading" + level.ToString(CultureInfo.InvariantCulture), sheet.Heading(level));
            }

            Style(Ooxml.ListStyle, sheet.ListItem);
            Style(Ooxml.TermStyle, sheet.Term);
            Style(Ooxml.DefinitionStyle, sheet.Definition);
            Style(Ooxml.NoteStyle, sheet.Footnote);
            Style(Ooxml.TableHeaderStyle, sheet.TableHeader);
            Style(Ooxml.TableCellStyle, sheet.TableCell);
            Style(Ooxml.CaptionStyle, sheet.TableCaption);
            Style("Footer", sheet.Footer);
            if (byId.TryGetValue(Ooxml.DefinitionStyle, out var definition) && Twips(definition.Element(W + "pPr")?.Element(W + "ind"), "left") is { } indent)
            {
                sheet.DefinitionIndent = indent;
            }

            if (byId.TryGetValue("Hyperlink", out var link) && Color(link.Element(W + "rPr")) is { } linkColor)
            {
                sheet.LinkColor = linkColor;
            }
        }

        if (numbering?.Root is { } numbers)
        {
            foreach (var pattern in numbers.Elements(W + "abstractNum"))
            {
                bool ordered = (string?)pattern.Attribute(W + "abstractNumId") == "1";
                foreach (var level in pattern.Elements(W + "lvl"))
                {
                    if (!int.TryParse((string?)level.Attribute(W + "ilvl"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int index) || index is < 0 or > 2)
                    {
                        continue;
                    }

                    if (ordered)
                    {
                        sheet.Numbers[index] = (string?)level.Element(W + "numFmt")?.Attribute(W + "val") switch
                        {
                            "lowerLetter" => NumberMark.LowerLatin,
                            "upperLetter" => NumberMark.UpperLatin,
                            "lowerRoman" => NumberMark.LowerRoman,
                            "upperRoman" => NumberMark.UpperRoman,
                            _ => NumberMark.Decimal,
                        };
                    }
                    else
                    {
                        sheet.Bullets[index] = (string?)level.Element(W + "lvlText")?.Attribute(W + "val") switch
                        {
                            "◦" or "○" or "o" => BulletMark.Circle,
                            "▪" or "■" or "" => BulletMark.Square,
                            _ => BulletMark.Disc,
                        };
                    }

                    if (index == 0 && Twips(level.Element(W + "pPr")?.Element(W + "ind"), "hanging") is { } hanging)
                    {
                        sheet.ListIndent = hanging;
                    }
                }
            }
        }

        if (section is not null)
        {
            if (Twips(section.Element(W + "pgSz"), "w") is { } width)
            {
                sheet.Paper = Math.Abs(width - 612) < 3 ? "Letter" : "A4";
            }

            var margins = section.Element(W + "pgMar");
            sheet.MarginTop = Twips(margins, "top") / PointsPerMm ?? sheet.MarginTop;
            sheet.MarginBottom = Twips(margins, "bottom") / PointsPerMm ?? sheet.MarginBottom;
            sheet.MarginLeft = Twips(margins, "left") / PointsPerMm ?? sheet.MarginLeft;
            sheet.MarginRight = Twips(margins, "right") / PointsPerMm ?? sheet.MarginRight;
        }

        Round(sheet);
        sheet.Repair();
    }

    /// <summary>Millimetres and points come back from twentieths of a point with a tail of digits; a tenth is all a style sheet states.</summary>
    private static void Round(StyleSheet sheet)
    {
        static double R(double value) => Math.Round(value, 1, MidpointRounding.AwayFromZero);
        sheet.MarginTop = R(sheet.MarginTop);
        sheet.MarginBottom = R(sheet.MarginBottom);
        sheet.MarginLeft = R(sheet.MarginLeft);
        sheet.MarginRight = R(sheet.MarginRight);
        sheet.ListIndent = R(sheet.ListIndent);
        sheet.DefinitionIndent = R(sheet.DefinitionIndent);
        foreach (var (_, style) in sheet.Entries())
        {
            style.LineHeight = Math.Round(style.LineHeight, 2, MidpointRounding.AwayFromZero);
        }
    }

    private static void Text(XElement style, TextStyle target, string baseFont)
    {
        var rPr = style.Element(W + "rPr");
        var pPr = style.Element(W + "pPr");
        string? font = (string?)rPr?.Element(W + "rFonts")?.Attribute(W + "ascii");
        target.Font = string.IsNullOrEmpty(font) || string.Equals(font, baseFont, StringComparison.OrdinalIgnoreCase) ? null : font;
        if (Number(rPr?.Element(W + "sz"), "val") is { } half)
        {
            target.Size = half / 2.0;
        }

        if (rPr?.Element(W + "b") is { } bold)
        {
            target.Bold = (string?)bold.Attribute(W + "val") is not ("0" or "false" or "off");
        }

        if (rPr?.Element(W + "i") is { } italic)
        {
            target.Italic = (string?)italic.Attribute(W + "val") is not ("0" or "false" or "off");
        }

        if (Color(rPr) is { } color)
        {
            target.Color = color;
        }

        var spacing = pPr?.Element(W + "spacing");
        target.SpaceBefore = Twips(spacing, "before") ?? target.SpaceBefore;
        target.SpaceAfter = Twips(spacing, "after") ?? target.SpaceAfter;
        if (Twips(spacing, "line") is { } line && target.Size > 0)
        {
            // "atLeast" and "exact" state the line in points; "auto" states it in 240ths of a single line.
            target.LineHeight = (string?)spacing!.Attribute(W + "lineRule") is "atLeast" or "exact" ? line / target.Size : line * 20 / 240 * 1.2;
        }
    }

    private static string? Color(XElement? rPr) =>
        (string?)rPr?.Element(W + "color")?.Attribute(W + "val") is { Length: 6 } hex && Rgb.TryParse("#" + hex, out var rgb) ? rgb.ToString() : null;

    private static double? Number(XElement? element, string attribute) =>
        double.TryParse((string?)element?.Attribute(W + attribute), NumberStyles.Float, CultureInfo.InvariantCulture, out double value) ? value : null;

    /// <summary>A length attribute in points.</summary>
    private static double? Twips(XElement? element, string attribute) => Number(element, attribute) / 20;
}
