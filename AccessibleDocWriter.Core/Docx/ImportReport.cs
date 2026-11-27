using System.Text.RegularExpressions;
using AccessibleDocWriter.Core.Model;

namespace AccessibleDocWriter.Core.Docx;

public enum SuggestionKind
{
    Headings,
    Bullets,
    Numbers,
}

/// <summary>
/// Something in a document from elsewhere that looks like structure but is only formatting: bold
/// lines used as headings, dashes typed as bullets. Never applied silently — the app shows it and
/// the person decides.
/// </summary>
public sealed class ImportSuggestion
{
    public required SuggestionKind Kind { get; init; }

    /// <summary>The blocks it is about, as indexes into the document's blocks.</summary>
    public required List<int> Blocks { get; init; }

    /// <summary>What was found and what applying it does.</summary>
    public required string Text { get; init; }

    /// <summary>The first few lines it is about, so the person can judge.</summary>
    public List<string> Examples { get; init; } = [];

    /// <summary>A typed bullet at the start of a line: a dash, a dot, a star or a lone "o".</summary>
    internal static readonly Regex BulletStart = new(@"^\s*(?:[-–—•·*▪◦●]|o(?=\s))\s+", RegexOptions.CultureInvariant);

    /// <summary>A typed number or letter at the start of a line: "1.", "12)", "a.".</summary>
    internal static readonly Regex NumberStart = new(@"^\s*(?:\d{1,2}|[a-zA-Z])[.)]\s+", RegexOptions.CultureInvariant);

    /// <summary>Makes the blocks what they look like: headings, or list items with the typed marker removed.</summary>
    public void Apply(Document document)
    {
        ArgumentNullException.ThrowIfNull(document);
        bool hasFirstHeading = document.Blocks.Any(b => b.Kind == BlockKind.Heading && !b.IsEmpty);
        foreach (int index in Blocks)
        {
            if (index < 0 || index >= document.Blocks.Count)
            {
                continue;
            }

            var block = document.Blocks[index];
            switch (Kind)
            {
                case SuggestionKind.Headings:
                    block.Kind = BlockKind.Heading;
                    block.Level = hasFirstHeading ? 2 : 1; // the first heading of a document is level 1
                    hasFirstHeading = true;
                    foreach (var inline in block.Inlines)
                    {
                        inline.Strong = false; // the heading style is the emphasis now
                    }

                    break;
                case SuggestionKind.Bullets:
                    block.Kind = BlockKind.BulletItem;
                    block.Level = 1;
                    Strip(block, BulletStart);
                    break;
                default:
                    block.Kind = BlockKind.NumberItem;
                    block.Level = 1;
                    Strip(block, NumberStart);
                    break;
            }

            block.Tidy();
        }
    }

    /// <summary>Removes the typed marker from the start of the block's text, across runs if it has to.</summary>
    private static void Strip(Block block, Regex marker)
    {
        int remove = marker.Match(block.PlainText).Length;
        foreach (var inline in block.Inlines)
        {
            if (remove <= 0)
            {
                break;
            }

            int take = Math.Min(remove, inline.Text.Length);
            inline.Text = inline.Text[take..];
            remove -= take;
        }
    }
}

/// <summary>
/// What became of a document from elsewhere: what was taken over, what was changed on the way,
/// what was left behind, and what only looks like structure. The app shows this before the
/// document is opened, so nobody has to find the losses by reading.
/// </summary>
public sealed class ImportReport
{
    /// <summary>The file was written by this app: it is read back as it was saved.</summary>
    public bool OwnFile { get; set; }

    /// <summary>
    /// The file was read strictly, because Windows marks it as downloaded: only PNG, JPEG and GIF
    /// pictures were taken from it, and a picture that has its SVG beside it was drawn anew from that.
    /// </summary>
    public bool Strict { get; set; }

    public List<string> Kept { get; } = [];

    public List<string> Changed { get; } = [];

    public List<string> Dropped { get; } = [];

    public List<ImportSuggestion> Suggestions { get; } = [];

    /// <summary>What this app takes from a Word document, said once, for every import.</summary>
    public const string Limits =
        "Taken over: headings, paragraphs, bulleted and numbered lists up to three levels, definition lists written by this app, bold and italic, links, " +
        "language marks, pictures with their alternative text, and the document's title, author, description, keywords and language. " +
        "Everything else Word can do is not: tables are flattened to paragraphs, and text boxes, headers and footers, footnotes, comments, fields, " +
        "columns, page breaks and direct formatting such as fonts, colours and alignment are left behind. The original file is never changed.";

    public bool IsLossless => Changed.Count == 0 && Dropped.Count == 0 && Suggestions.Count == 0;
}

/// <summary>A document read from a .docx, with the account of how it went.</summary>
public sealed record ImportResult(Document Document, ImportReport Report);
