using System.Globalization;
using AccessibleDocWriter.Core.Fonts;
using AccessibleDocWriter.Core.Images;
using AccessibleDocWriter.Core.Model;

namespace AccessibleDocWriter.Core.Checks;

/// <summary>Fix stands between the document and an accessible file; Hint is worth a look and stops nothing.</summary>
public enum IssueLevel
{
    Fix,
    Hint,
}

/// <summary>Something about the document that a reader with a screen reader, or a checker, would stumble over.</summary>
/// <param name="Level">Whether it has to be fixed before export.</param>
/// <param name="Message">What is wrong and what to do, in plain words.</param>
/// <param name="Block">The index of the block it is about, or -1 for the document as a whole.</param>
public sealed record Issue(IssueLevel Level, string Message, int Block = -1);

/// <summary>
/// The rules a document has to meet before the app writes it as PDF/UA: the things a file format
/// cannot repair on its own — a missing title, a picture nobody described, a heading level left
/// out. Everything else about accessibility is in how the files are written.
/// </summary>
public static class DocumentChecks
{
    /// <summary>Words that say nothing about where a link leads.</summary>
    private static readonly HashSet<string> EmptyLinkTexts = new(StringComparer.OrdinalIgnoreCase)
    {
        "here", "click here", "link", "more", "read more", "this", "hier", "klicken sie hier", "hier klicken", "mehr", "weiter", "weiterlesen",
    };

    public static List<Issue> Run(Document document, FontLibrary? fonts = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        var issues = new List<Issue>();

        if (string.IsNullOrWhiteSpace(document.Title))
        {
            issues.Add(new Issue(IssueLevel.Fix, "The document has no title. Enter one under Document."));
        }

        if (!LanguageTag.IsValid(document.Language))
        {
            issues.Add(new Issue(IssueLevel.Fix, "The document has no valid language. Choose one under Document, for example de-DE."));
        }

        Headings(document, issues);
        Blocks(document, issues);
        Definitions(document, issues);
        Header(document, issues);
        Styles(document, fonts, issues);
        return issues;
    }

    private static void Headings(Document document, List<Issue> issues)
    {
        int previous = 0;
        for (int i = 0; i < document.Blocks.Count; i++)
        {
            var block = document.Blocks[i];
            if (block.Kind != BlockKind.Heading || block.IsEmpty)
            {
                continue;
            }

            if (previous == 0 && block.Level != 1)
            {
                issues.Add(new Issue(IssueLevel.Fix, $"The first heading is level {block.Level}. A document starts with heading 1.", i));
            }
            else if (block.Level > previous + 1 && previous != 0)
            {
                issues.Add(new Issue(IssueLevel.Fix,
                    $"Heading {block.Level} follows heading {previous}: level {previous + 1} is left out. Make it heading {previous + 1}, or add the missing level.", i));
            }

            previous = block.Level;
        }

        if (previous == 0 && document.Blocks.Count(b => !b.IsEmpty) > 6)
        {
            issues.Add(new Issue(IssueLevel.Hint, "The document has no headings. Headings let a reader jump between its parts."));
        }
    }

    private static void Blocks(Document document, List<Issue> issues)
    {
        for (int i = 0; i < document.Blocks.Count; i++)
        {
            var block = document.Blocks[i];
            if (block.Kind == BlockKind.Image)
            {
                Picture(block.Image, "The picture", i, issues);
                continue;
            }

            if (block.Kind == BlockKind.Heading && block.IsEmpty)
            {
                issues.Add(new Issue(IssueLevel.Fix, "A heading is empty. Write its text or remove it.", i));
            }

            foreach (var note in block.Notes)
            {
                if (string.IsNullOrWhiteSpace(note.NoteText))
                {
                    issues.Add(new Issue(IssueLevel.Fix, "A footnote is empty. Write its text or remove it.", i));
                }
            }

            // A footnote's text is checked like the text it belongs to.
            if (block.Kind == BlockKind.Table && block.Table is { } table)
            {
                // A header cell names its column or its row; one without words names nothing.
                int unnamed = 0;
                for (int r = 0; r < table.Rows.Count; r++)
                {
                    for (int c = 0; c < table.Rows[r].Count; c++)
                    {
                        // The corner where header row and header column meet may stay empty.
                        bool corner = r == 0 && c == 0 && table.HeaderColumn;
                        if (table.IsHeader(r, c) && !corner && string.IsNullOrWhiteSpace(DocTable.TextOf(table.Rows[r][c])))
                        {
                            unnamed++;
                        }
                    }
                }

                if (unnamed > 0)
                {
                    issues.Add(new Issue(IssueLevel.Fix, (unnamed == 1 ? "A header cell of a table is" : unnamed + " header cells of a table are") +
                        " empty. Every column, and with a header column every row, needs its name.", i));
                }

                if (table.Rows.Count < 2 || table.ColumnCount < 2)
                {
                    issues.Add(new Issue(IssueLevel.Hint, "A table with one row or one column says no more than a list. A list is easier to read.", i));
                }

                if (table.Caption.Length == 0)
                {
                    issues.Add(new Issue(IssueLevel.Hint, "The table has no caption. A caption says what the table shows before it is read cell by cell.", i));
                }
            }

            // A footnote's text and a table's cells are checked like the text they belong to.
            var cells = block.Table is null ? [] : block.Table.Rows.SelectMany(row => row).SelectMany(cell => cell);
            foreach (var inline in block.Inlines.SelectMany(part => part.Note ?? [part]).Concat(cells))
            {
                if (inline.Language is not null && !LanguageTag.IsValid(inline.Language))
                {
                    issues.Add(new Issue(IssueLevel.Fix, $"\"{Short(inline.Text)}\" is marked with the language \"{inline.Language}\", which is not a valid language tag.", i));
                }

                if (inline.Link is null)
                {
                    continue;
                }

                if (!Links.TryNormalize(inline.Link, out _))
                {
                    issues.Add(new Issue(IssueLevel.Fix, $"The link on \"{Short(inline.Text)}\" has no valid address (https://…, http://… or mailto:…).", i));
                }
                else if (string.IsNullOrWhiteSpace(inline.LinkDescription) && EmptyLinkTexts.Contains(inline.Text.Trim().TrimEnd('.', ':', '…')))
                {
                    issues.Add(new Issue(IssueLevel.Hint,
                        $"The link text \"{Short(inline.Text)}\" does not say where it leads. Reword it, or give the link a description.", i));
                }
            }
        }
    }

    private static void Definitions(Document document, List<Issue> issues)
    {
        for (int i = 0; i < document.Blocks.Count; i++)
        {
            var block = document.Blocks[i];
            if (block.IsEmpty)
            {
                continue;
            }

            var before = Neighbour(document, i, -1);
            var after = Neighbour(document, i, 1);
            if (block.Kind == BlockKind.Definition && before?.Kind is not (BlockKind.Term or BlockKind.Definition))
            {
                issues.Add(new Issue(IssueLevel.Fix, "A definition has no term before it. Put a term above it, or make it a paragraph.", i));
            }
            else if (block.Kind == BlockKind.Term && after?.Kind is not (BlockKind.Term or BlockKind.Definition))
            {
                issues.Add(new Issue(IssueLevel.Fix, "A term has no definition after it. Add one below, or make the term a paragraph.", i));
            }
        }
    }

    /// <summary>The nearest block before or after that has content.</summary>
    private static Block? Neighbour(Document document, int index, int step)
    {
        for (int i = index + step; i >= 0 && i < document.Blocks.Count; i += step)
        {
            if (!document.Blocks[i].IsEmpty)
            {
                return document.Blocks[i];
            }
        }

        return null;
    }

    private static void Header(Document document, List<Issue> issues)
    {
        string[] names = ["left", "centre", "right"];
        foreach (var (slot, image) in document.Header.Slots())
        {
            Picture(image, $"The header picture on the {names[slot]}", -1, issues);
        }
    }

    private static void Picture(DocImage? image, string what, int block, List<Issue> issues)
    {
        if (image is null || image.Data.Length == 0)
        {
            return;
        }

        if (!image.IsDescribed)
        {
            issues.Add(new Issue(IssueLevel.Fix, what + " has no alternative text. Describe what it shows, or mark it as decorative.", block));
        }

        if (ImageReader.Problem(image.Data) is { } problem)
        {
            issues.Add(new Issue(IssueLevel.Fix, what + " cannot be used: " + problem, block));
        }
    }

    private static void Styles(Document document, FontLibrary? fonts, List<Issue> issues)
    {
        var sheet = document.Styles;
        var families = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, style) in sheet.Entries())
        {
            families.Add(sheet.FontOf(style));
            if (!Rgb.TryParse(style.Color, out var color))
            {
                issues.Add(new Issue(IssueLevel.Fix, $"The colour of the style \"{name}\" is not a colour (#RRGGBB)."));
                continue;
            }

            if (ReferenceEquals(style, sheet.TableHeader) || ReferenceEquals(style, sheet.TableCell))
            {
                continue; // a cell's text stands on the cell's colour, not on white: looked at below
            }

            // WCAG 1.4.3: 4.5:1, or 3:1 for large text (18 pt, or 14 pt bold).
            bool large = style.Size >= 18 || (style.Size >= 14 && style.Bold);
            double need = large ? 3.0 : 4.5, has = Rgb.Contrast(color, Rgb.White);
            if (has < need)
            {
                issues.Add(new Issue(IssueLevel.Fix, string.Create(CultureInfo.InvariantCulture,
                    $"The colour of the style \"{name}\" has a contrast of {has:0.0}:1 on white; it needs {need:0.0}:1. Choose a darker colour.")));
            }
        }

        // A table's cells have a colour behind them: its text has to stand out from that, not from white.
        if (document.Blocks.Any(b => b.Kind == BlockKind.Table && !b.IsEmpty))
        {
            void Ground(string what, string? text, TextStyle? style, string? background, string where)
            {
                if (!Rgb.TryParse(background, out var back))
                {
                    issues.Add(new Issue(IssueLevel.Fix, $"The colour behind a table's {where} is not a colour (#RRGGBB)."));
                    return;
                }

                if (!Rgb.TryParse(text, out var front))
                {
                    return; // said above, with the style
                }

                bool large = style is not null && (style.Size >= 18 || (style.Size >= 14 && style.Bold));
                double need = large ? 3.0 : 4.5, has = Rgb.Contrast(front, back);
                if (has < need)
                {
                    issues.Add(new Issue(IssueLevel.Fix, string.Create(CultureInfo.InvariantCulture,
                        $"{what} has a contrast of {has:0.0}:1 on the colour behind a table's {where}; it needs {need:0.0}:1. Change one of the two colours.")));
                }
            }

            Ground("The text of the style \"Table header\"", sheet.TableHeader.Color, sheet.TableHeader, sheet.TableHeaderBackground, "header cells");
            Ground("The text of the style \"Table cell\"", sheet.TableCell.Color, sheet.TableCell, sheet.TableCellBackground, "cells");
            Ground("The link colour", sheet.LinkColor, null, sheet.TableCellBackground, "cells");
        }

        if (Rgb.TryParse(sheet.LinkColor, out var link) && Rgb.Contrast(link, Rgb.White) < 4.5)
        {
            issues.Add(new Issue(IssueLevel.Fix, string.Create(CultureInfo.InvariantCulture,
                $"The link colour has a contrast of {Rgb.Contrast(link, Rgb.White):0.0}:1 on white; it needs 4.5:1. Choose a darker colour.")));
        }

        if (fonts is null)
        {
            return;
        }

        foreach (var family in families)
        {
            if (!fonts.Has(family))
            {
                issues.Add(new Issue(IssueLevel.Fix,
                    $"The font \"{family}\" is not installed on this computer as a single .ttf or .otf file that may be embedded. Choose another font under Styles."));
            }
        }
    }

    private static string Short(string text)
    {
        text = text.Trim();
        return text.Length <= 40 ? text : text[..39] + "…";
    }
}

/// <summary>Link addresses as the app takes them: web addresses and e-mail addresses.</summary>
public static class Links
{
    /// <summary>
    /// The address as it is written into files: absolute, plain ASCII (other characters escaped), with
    /// the scheme https, http or mailto. A bare "www.example.org" gets https, a bare e-mail address mailto.
    /// </summary>
    public static bool TryNormalize(string? address, out string normalized)
    {
        normalized = string.Empty;
        address = address?.Trim();
        if (string.IsNullOrEmpty(address) || address.Any(char.IsWhiteSpace))
        {
            return false;
        }

        if (!address.Contains(':', StringComparison.Ordinal))
        {
            address = LooksLikeMail(address) ? "mailto:" + address : address.Contains('.', StringComparison.Ordinal) ? "https://" + address : address;
        }

        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri))
        {
            return false;
        }

        if (uri.Scheme == Uri.UriSchemeMailto)
        {
            string rest = address["mailto:".Length..];
            int query = rest.IndexOf('?', StringComparison.Ordinal);
            if (!LooksLikeMail(query < 0 ? rest : rest[..query]))
            {
                return false;
            }
        }
        else if ((uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp) || uri.Host.Length == 0)
        {
            return false;
        }

        // A PDF takes an address in plain ASCII: a host name with umlauts goes in its "xn--" form,
        // any other character outside ASCII percent-escaped.
        string text = uri.AbsoluteUri;
        if (uri.Host.Length > 0 && uri.Host != uri.IdnHost)
        {
            int at = text.IndexOf(uri.Host, StringComparison.OrdinalIgnoreCase);
            if (at >= 0)
            {
                text = text[..at] + uri.IdnHost + text[(at + uri.Host.Length)..];
            }
        }

        var sb = new System.Text.StringBuilder(text.Length);
        foreach (var rune in text.EnumerateRunes())
        {
            if (rune.Value < 0x7F)
            {
                sb.Append((char)rune.Value);
                continue;
            }

            foreach (byte b in System.Text.Encoding.UTF8.GetBytes(rune.ToString()))
            {
                sb.Append('%').Append(b.ToString("X2", CultureInfo.InvariantCulture));
            }
        }

        normalized = sb.ToString();
        return normalized.All(c => c is > ' ' and < (char)0x7F);
    }

    public static bool LooksLikeMail(string text)
    {
        int at = text.IndexOf('@', StringComparison.Ordinal);
        return at > 0 && at == text.LastIndexOf('@') && at < text.Length - 3 && text.IndexOf('.', at) > at + 1
            && !text.EndsWith('.') && text.All(c => c > ' ' && c != '<' && c != '>' && c != ',' && c != ';');
    }
}
