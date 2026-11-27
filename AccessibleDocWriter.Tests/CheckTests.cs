using AccessibleDocWriter.Core.Checks;
using AccessibleDocWriter.Core.Model;

namespace AccessibleDocWriter.Tests;

public static class CheckTests
{
    private static List<string> Fixes(Document doc) =>
        DocumentChecks.Run(doc).Where(i => i.Level == IssueLevel.Fix).Select(i => i.Message).ToList();

    private static Document Minimal()
    {
        var doc = new Document { Title = "Titel", Language = "de-DE" };
        doc.Blocks.Add(new Block(BlockKind.Heading, "Eins", 1));
        doc.Blocks.Add(new Block(BlockKind.Paragraph, "Text."));
        return doc;
    }

    [Test]
    public static void A_complete_document_has_nothing_to_fix()
    {
        Assert.Empty(Fixes(Minimal()), "minimal document");
        Assert.Empty(DocumentChecks.Run(Samples.Full(), Samples.Fonts).Where(i => i.Level == IssueLevel.Fix).Select(i => i.Message), "full sample");
    }

    [Test]
    public static void Title_and_language_are_required()
    {
        var doc = Minimal();
        doc.Title = "  ";
        doc.Language = "deutsch";
        var fixes = Fixes(doc);
        Assert.Equal(2, fixes.Count);
        Assert.Contains("no title", fixes[0]);
        Assert.Contains("language", fixes[1]);
    }

    [Test]
    public static void Heading_levels_must_not_skip()
    {
        var doc = Minimal();
        doc.Blocks.Add(new Block(BlockKind.Heading, "Drei", 3));
        var issue = DocumentChecks.Run(doc).Single(i => i.Level == IssueLevel.Fix);
        Assert.Contains("level 2 is left out", issue.Message);
        Assert.Equal(2, issue.Block, "the issue names its block");

        doc.Blocks[2].Level = 2;
        doc.Blocks.Add(new Block(BlockKind.Heading, "Zurück", 1));
        Assert.Empty(Fixes(doc), "going back up any number of levels is fine");
    }

    [Test]
    public static void The_first_heading_is_level_one()
    {
        var doc = Minimal();
        doc.Blocks[0].Level = 2;
        Assert.Contains("starts with heading 1", Fixes(doc).Single());
    }

    [Test]
    public static void Empty_headings_are_flagged_and_empty_paragraphs_are_not()
    {
        var doc = Minimal();
        doc.Blocks.Add(new Block(BlockKind.Paragraph, ""));
        Assert.Empty(Fixes(doc), "an empty paragraph is simply left out");
        doc.Blocks.Add(new Block(BlockKind.Heading, " ", 2));
        Assert.Contains("heading is empty", Fixes(doc).Single());
    }

    [Test]
    public static void Pictures_need_a_description_or_the_decorative_mark()
    {
        var doc = Minimal();
        var image = new DocImage { Data = Samples.Png(10, 10, 1, 2, 3) };
        doc.Blocks.Add(new Block { Kind = BlockKind.Image, Image = image });
        doc.Header.Center = new DocImage { Data = Samples.Png(10, 10, 1, 2, 3) };
        var fixes = Fixes(doc);
        Assert.Equal(2, fixes.Count);
        Assert.Contains("alternative text", fixes[0]);
        Assert.Contains("header picture on the centre", fixes[1]);

        image.Alt = "Ein Quadrat";
        doc.Header.Center.Decorative = true;
        Assert.Empty(Fixes(doc), "described and decorative");

        image.Data = "not a picture at all"u8.ToArray();
        Assert.Contains("cannot be used", Fixes(doc).Single());
    }

    [Test]
    public static void Terms_and_definitions_come_in_pairs()
    {
        var doc = Minimal();
        doc.Blocks.Add(new Block(BlockKind.Definition, "ohne Begriff"));
        doc.Blocks.Add(new Block(BlockKind.Paragraph, "dazwischen"));
        doc.Blocks.Add(new Block(BlockKind.Term, "ohne Erklärung"));
        var fixes = Fixes(doc);
        Assert.Equal(2, fixes.Count);
        Assert.Contains("no term before", fixes[0]);
        Assert.Contains("no definition after", fixes[1]);

        doc.Blocks.RemoveRange(2, 3);
        doc.Blocks.Add(new Block(BlockKind.Term, "A"));
        doc.Blocks.Add(new Block(BlockKind.Term, "B"));
        doc.Blocks.Add(new Block(BlockKind.Paragraph, ""));
        doc.Blocks.Add(new Block(BlockKind.Definition, "für beide"));
        doc.Blocks.Add(new Block(BlockKind.Definition, "und noch eine"));
        Assert.Empty(Fixes(doc), "two terms, two definitions, an empty block between");
    }

    [Test]
    public static void Links_and_language_marks_are_checked()
    {
        var doc = Minimal();
        doc.Blocks.Add(Samples.Para(Samples.Run("hier", link: "https://example.org"), Samples.Run("kaputt", link: "nirgends"), Samples.Run("word", language: "englisch")));
        var issues = DocumentChecks.Run(doc);
        Assert.Equal(2, issues.Count(i => i.Level == IssueLevel.Fix));
        Assert.True(issues.Any(i => i.Level == IssueLevel.Hint && i.Message.Contains("does not say where it leads", StringComparison.Ordinal)), "a hint for 'hier'");
        Assert.True(issues.Any(i => i.Message.Contains("no valid address", StringComparison.Ordinal)));
        Assert.True(issues.Any(i => i.Message.Contains("not a valid language tag", StringComparison.Ordinal)));
    }

    [Test]
    public static void Style_colours_must_be_readable_on_white()
    {
        var doc = Minimal();
        doc.Styles.Paragraph.Color = "#999999";
        doc.Styles.Heading(1).Color = "#999999"; // 22 pt bold: large text only needs 3:1, and #999999 has 2.8:1
        doc.Styles.LinkColor = "#66AAFF";
        var fixes = Fixes(doc);
        Assert.Equal(3, fixes.Count);
        Assert.Contains("Heading 1", fixes[0]);
        Assert.Contains("needs 3.0:1", fixes[0]);
        Assert.Contains("Paragraph", fixes[1]);
        Assert.Contains("needs 4.5:1", fixes[1]);
        Assert.Contains("link colour", fixes[2]);

        doc.Styles.Heading(1).Color = "#8A8A8A"; // 3.5:1: enough for large text
        Assert.Equal(2, Fixes(doc).Count);
    }

    [Test]
    public static void A_font_that_is_not_installed_is_named()
    {
        var doc = Samples.Full();
        doc.Styles.Heading(3).Font = "No Such Font 123";
        var fix = DocumentChecks.Run(doc, Samples.Fonts).Single(i => i.Level == IssueLevel.Fix);
        Assert.Contains("No Such Font 123", fix.Message);
    }
}
