using AccessibleDocWriter.Core.Layout;
using AccessibleDocWriter.Core.Model;

namespace AccessibleDocWriter.Tests;

public static class LayoutTests
{
    private static Document Doc(params Block[] blocks)
    {
        var doc = new Document { Title = "Satz", Language = "de-DE" };
        doc.Styles.Font = Samples.Family;
        doc.Blocks.AddRange(blocks);
        return doc;
    }

    private static string TextOf(PageLayout page, Func<TextItem, bool>? which = null) =>
        string.Concat(page.Items.OfType<TextItem>().Where(t => which?.Invoke(t) ?? t.Node is not null).SelectMany(t => t.Texts));

    [Test]
    public static void Long_text_runs_onto_more_pages_inside_the_margins()
    {
        var doc = Doc(Enumerable.Range(1, 60).Select(i => new Block(BlockKind.Paragraph, $"Absatz {i} mit genug Text für eine ganze Zeile und noch ein wenig mehr dazu.")).ToArray());
        var layout = LayoutEngine.Run(doc, Samples.Fonts);
        Assert.True(layout.Pages.Count >= 2, "more than one page");
        double left = 25 * 72 / 25.4, right = layout.PageWidth - left, top = left, bottom = layout.PageHeight - left;
        foreach (var page in layout.Pages)
        {
            foreach (var text in page.Items.OfType<TextItem>().Where(t => t.Node is not null))
            {
                Assert.True(text.X >= left - 0.01 && text.X + text.Width <= right + 0.01, "inside the side margins");
                Assert.True(text.Top >= top - 0.01 && text.Bottom <= bottom + 0.01, "inside the top and bottom margins");
            }
        }

        string all = string.Concat(layout.Pages.Select(p => TextOf(p)));
        Assert.Contains("Absatz 1 mit", all);
        Assert.Contains("Absatz 60 mit", all);
    }

    [Test]
    public static void Words_stay_apart_where_a_line_breaks()
    {
        // The space a line was broken at is kept in the text, so the text as it is tagged reads as it was written.
        string sentence = string.Join(' ', Enumerable.Range(1, 60).Select(i => "Wort" + i));
        var layout = LayoutEngine.Run(Doc(new Block(BlockKind.Paragraph, sentence)), Samples.Fonts);
        var pieces = layout.Pages[0].Items.OfType<TextItem>().Where(t => t.Node is not null).ToList();
        Assert.True(pieces.Select(t => t.Baseline).Distinct().Count() >= 3, "the paragraph runs over several lines");
        Assert.Equal(sentence, TextOf(layout.Pages[0]));

        // The space takes no room: a line's text ends where its last word ends, inside the margin.
        double right = layout.PageWidth - (25 * 72 / 25.4);
        Assert.True(pieces.All(t => t.X + t.Width <= right + 0.01), "nothing reaches into the margin");
        var first = pieces.First();
        Assert.True(string.Concat(first.Texts).EndsWith(' '), "the first line ends with its space");
        Assert.False(string.Concat(pieces.Last().Texts).EndsWith(' '), "the last line has none");
    }

    [Test]
    public static void A_heading_never_ends_a_page()
    {
        // Paragraphs fill the page line by line; for every count the heading that follows must sit with its text.
        for (int filler = 30; filler <= 44; filler++)
        {
            var blocks = Enumerable.Range(1, filler).Select(i => new Block(BlockKind.Paragraph, "Zeile " + i)).ToList();
            blocks.Add(new Block(BlockKind.Heading, "Überschrift am Rand", 1));
            blocks.Add(new Block(BlockKind.Paragraph, "Der Text unter der Überschrift."));
            var layout = LayoutEngine.Run(Doc([.. blocks]), Samples.Fonts);
            int headingPage = layout.Pages.FindIndex(p => TextOf(p).Contains("Überschrift am Rand", StringComparison.Ordinal));
            int textPage = layout.Pages.FindIndex(p => TextOf(p).Contains("Der Text unter", StringComparison.Ordinal));
            Assert.Equal(textPage, headingPage, $"heading and its text on one page (after {filler} lines)");
            Assert.Equal(headingPage, layout.Outline.Single().Page, "the bookmark points to the heading's page");
        }
    }

    [Test]
    public static void Lists_are_numbered_per_list_and_per_level()
    {
        var doc = Doc(
            new Block(BlockKind.NumberItem, "eins", 1), new Block(BlockKind.NumberItem, "zwei", 1),
            new Block(BlockKind.NumberItem, "innen", 2), new Block(BlockKind.NumberItem, "innen", 2),
            new Block(BlockKind.NumberItem, "drei", 1),
            new Block(BlockKind.Paragraph, "Pause"),
            new Block(BlockKind.NumberItem, "neu", 1),
            new Block(BlockKind.BulletItem, "Punkt", 1),
            new Block(BlockKind.NumberItem, "zu tief", 3));
        var layout = LayoutEngine.Run(doc, Samples.Fonts);
        var labels = layout.Pages[0].Items.OfType<TextItem>().Where(t => t.Node?.Type == "Lbl").Select(t => string.Concat(t.Texts)).ToList();
        Assert.Equal("1.|2.|a.|b.|3.|1.|•|a.", string.Join('|', labels));

        // A level that skips one is taken one deeper than the item before, not two.
        var deep = layout.Pages[0].Items.OfType<TextItem>().Last(t => t.Node?.Type == "LBody");
        var bullet = layout.Pages[0].Items.OfType<TextItem>().Last(t => string.Concat(t.Texts) == "Punkt");
        Assert.Near(doc.Styles.ListIndent, deep.X - bullet.X, 0.01, "one level in");
        Assert.Equal("LBody", deep.Node!.Parent!.Parent!.Parent!.Type, "the nested list hangs in the bullet item's body");
    }

    [Test]
    public static void Empty_blocks_leave_no_trace()
    {
        var with = LayoutEngine.Run(Doc(new Block(BlockKind.Paragraph, "eins"), new Block(BlockKind.Paragraph, ""), new Block(BlockKind.Paragraph, "  "), new Block(BlockKind.Paragraph, "zwei")), Samples.Fonts);
        var without = LayoutEngine.Run(Doc(new Block(BlockKind.Paragraph, "eins"), new Block(BlockKind.Paragraph, "zwei")), Samples.Fonts);
        var a = with.Pages[0].Items.OfType<TextItem>().Where(t => t.Node is not null).Select(t => t.Baseline).ToList();
        var b = without.Pages[0].Items.OfType<TextItem>().Where(t => t.Node is not null).Select(t => t.Baseline).ToList();
        Assert.Equal(string.Join(';', b), string.Join(';', a), "the same lines at the same heights");
    }

    [Test]
    public static void Header_and_footer_are_on_every_page_and_are_artifacts()
    {
        var doc = Doc(Enumerable.Range(1, 80).Select(i => new Block(BlockKind.Paragraph, "Zeile " + i)).ToArray());
        doc.Title = "Ein Titel";
        doc.Header.Center = new DocImage { Data = Samples.Png(60, 30, 1, 2, 3), Alt = "Logo" };
        var layout = LayoutEngine.Run(doc, Samples.Fonts);
        Assert.True(layout.Pages.Count >= 2);
        for (int p = 0; p < layout.Pages.Count; p++)
        {
            var page = layout.Pages[p];
            var header = page.Items.OfType<ImageItem>().Single();
            Assert.Equal("Header", header.Artifact);
            Assert.True(header.Node is null, "a header picture is not read, whatever its alternative text");
            Assert.Near(layout.PageWidth / 2, header.X + header.Width / 2, 0.01, "centred");
            string footer = TextOf(page, t => t.Artifact == "Footer");
            Assert.Equal($"Ein TitelSeite {p + 1} von {layout.Pages.Count}", footer);
        }

        doc.Footer.ShowTitle = false;
        Assert.Equal("Seite 1 von " + layout.Pages.Count, TextOf(LayoutEngine.Run(doc, Samples.Fonts).Pages[0], t => t.Artifact == "Footer"));
    }

    [Test]
    public static void A_footer_title_too_long_for_the_line_is_cut()
    {
        var doc = Doc(new Block(BlockKind.Paragraph, "Text"));
        doc.Title = string.Join(' ', Enumerable.Repeat("Ein sehr langer Titel", 12));
        var page = LayoutEngine.Run(doc, Samples.Fonts).Pages[0];
        var items = page.Items.OfType<TextItem>().Where(t => t.Artifact == "Footer").ToList();
        string footer = string.Concat(items.SelectMany(t => t.Texts));
        Assert.Contains("…Seite 1 von 1", footer);
        Assert.True(items.Max(t => t.X + t.Width) <= 595.3 - 25 * 72 / 25.4 + 0.01, "inside the right margin");
    }

    [Test]
    public static void Pictures_fit_the_text_width_and_keep_their_shape()
    {
        var doc = Doc(new Block { Kind = BlockKind.Image, Image = new DocImage { Data = Samples.Png(2000, 500, 1, 2, 3), Alt = "breit" } },
            new Block { Kind = BlockKind.Image, Image = new DocImage { Data = Samples.Png(100, 50, 1, 2, 3), Alt = "klein", WidthMm = 40 } });
        var images = LayoutEngine.Run(doc, Samples.Fonts).Pages[0].Items.OfType<ImageItem>().ToList();
        double width = 595.276 - 2 * 25 * 72 / 25.4;
        Assert.Near(width, images[0].Width, 0.01, "as wide as the text");
        Assert.Near(width / 4, images[0].Height, 0.01);
        Assert.Near(40 * 72 / 25.4, images[1].Width, 0.01, "the width asked for");
        Assert.Near(20 * 72 / 25.4, images[1].Height, 0.01);
        Assert.Equal("Figure", images[0].Node!.Type);
        Assert.NotNull(images[0].Node!.BBox);
    }

    [Test]
    public static void Page_starts_name_the_block_and_the_character_a_page_begins_with()
    {
        // Short paragraphs: every page begins with a block's first character.
        var blocks = Enumerable.Range(1, 120).Select(i => new Block(BlockKind.Paragraph, "Zeile " + i)).ToList();
        blocks.Insert(3, new Block(BlockKind.Paragraph, "   "));
        var layout = LayoutEngine.Run(Doc([.. blocks]), Samples.Fonts);
        Assert.True(layout.Pages.Count >= 2);
        Assert.Equal(layout.Pages.Count - 1, layout.PageStarts.Count, "one start for every page after the first");
        for (int i = 0; i < layout.PageStarts.Count; i++)
        {
            var start = layout.PageStarts[i];
            Assert.Equal(i + 1, start.Page);
            Assert.Equal(0, start.Offset, "between blocks");
            string first = TextOf(layout.Pages[start.Page]);
            Assert.True(first.StartsWith(blocks[start.Block].PlainText, StringComparison.Ordinal), "the block named is the page's first: " + blocks[start.Block].PlainText);
        }

        // One long paragraph in two runs: the second page begins inside it, at the character named.
        string words = string.Join(' ', Enumerable.Range(1, 2500).Select(i => "Wort" + i));
        var longBlock = new Block { Kind = BlockKind.Paragraph, Inlines = [new Inline(words[..700]) { Strong = true }, new Inline(words[700..])] };
        var inside = LayoutEngine.Run(Doc(new Block(BlockKind.Heading, "Lang", 1), longBlock), Samples.Fonts);
        Assert.True(inside.Pages.Count >= 2, "the paragraph runs onto a second page");
        var middle = inside.PageStarts[0];
        Assert.Equal(1, middle.Block);
        Assert.True(middle.Offset > 700, "past the first run");
        string rest = words[middle.Offset..];
        string page2 = TextOf(inside.Pages[1]);
        Assert.True(rest.StartsWith(page2[..40], StringComparison.Ordinal), "the text from that character on is what the page starts with");
        Assert.Equal(' ', words[middle.Offset - 1], "a page starts at a word's start");
    }

    [Test]
    public static void A_block_that_does_not_fit_goes_to_the_next_page_whole()
    {
        string six = string.Join(' ', Enumerable.Repeat("Ein Absatz von mehreren Zeilen, der nicht geteilt werden soll.", 8));
        bool hopped = false;
        for (int filler = 30; filler <= 46; filler++)
        {
            var blocks = Enumerable.Range(1, filler).Select(i => new Block(BlockKind.Paragraph, "Zeile " + i)).ToList();
            blocks.Add(new Block(BlockKind.Paragraph, "ANFANG " + six + " ENDE"));
            blocks.Add(new Block(BlockKind.Paragraph, "Danach."));
            var layout = LayoutEngine.Run(Doc([.. blocks]), Samples.Fonts);
            var pagesWithIt = Enumerable.Range(0, layout.Pages.Count).Where(p => TextOf(layout.Pages[p]).Contains("Ein Absatz von", StringComparison.Ordinal)).ToList();
            Assert.Equal(1, pagesWithIt.Count, $"the paragraph is on one page only (after {filler} lines)");
            string page = TextOf(layout.Pages[pagesWithIt[0]]);
            Assert.True(page.Contains("ANFANG", StringComparison.Ordinal) && page.Contains("ENDE", StringComparison.Ordinal), "from its first word to its last");
            if (layout.PageStarts.Count > 0 && layout.PageStarts[0].Block == filler)
            {
                // The lines before it did not fill the page, yet the paragraph starts the next one: it moved whole.
                hopped = true;
                Assert.Equal(0, layout.PageStarts[0].Offset, "the second page starts with that block's first character");
                Assert.Equal(1, pagesWithIt[0]);
            }
        }

        Assert.True(hopped, "for some of the fillings the paragraph did not fit and moved");
    }

    [Test]
    public static void A_list_item_and_a_definition_hop_whole_too()
    {
        string longText = string.Join(' ', Enumerable.Repeat("Ein langer Listenpunkt über mehrere Zeilen.", 9));
        foreach (var kind in new[] { BlockKind.BulletItem, BlockKind.Definition })
        {
            for (int filler = 30; filler <= 46; filler++)
            {
                var blocks = Enumerable.Range(1, filler).Select(i => new Block(BlockKind.Paragraph, "Zeile " + i)).ToList();
                if (kind == BlockKind.Definition)
                {
                    blocks.Add(new Block(BlockKind.Term, "Begriff"));
                }

                blocks.Add(new Block(kind, longText));
                var layout = LayoutEngine.Run(Doc([.. blocks]), Samples.Fonts);
                int pages = layout.Pages.Count(p => TextOf(p).Contains("Ein langer Listenpunkt", StringComparison.Ordinal));
                Assert.Equal(1, pages, $"{kind} on one page (after {filler} lines)");
                if (kind == BlockKind.Definition)
                {
                    int term = layout.Pages.FindIndex(p => TextOf(p).Contains("Begriff", StringComparison.Ordinal));
                    int definition = layout.Pages.FindIndex(p => TextOf(p).Contains("Ein langer Listenpunkt", StringComparison.Ordinal));
                    Assert.Equal(definition, term, "a term goes with its definition");
                }
            }
        }
    }

    [Test]
    public static void A_heading_moved_to_the_next_page_is_where_that_page_starts()
    {
        for (int filler = 30; filler <= 44; filler++)
        {
            var blocks = Enumerable.Range(1, filler).Select(i => new Block(BlockKind.Paragraph, "Zeile " + i)).ToList();
            blocks.Add(new Block(BlockKind.Heading, "Überschrift am Rand", 1));
            blocks.Add(new Block(BlockKind.Paragraph, "Der Text unter der Überschrift."));
            var layout = LayoutEngine.Run(Doc([.. blocks]), Samples.Fonts);
            if (layout.Pages.Count == 2 && TextOf(layout.Pages[1]).StartsWith("Überschrift", StringComparison.Ordinal))
            {
                Assert.Equal(filler, layout.PageStarts.Single().Block, "the page starts with the heading, not with its text");
                return;
            }
        }
    }

    [Test]
    public static void Control_characters_and_line_ends_do_not_reach_the_page()
    {
        var layout = LayoutEngine.Run(Doc(new Block(BlockKind.Paragraph, "  a\tb\r\nc\u00ADd\u200Be\u0007  ")), Samples.Fonts);
        Assert.Equal("a b cde", TextOf(layout.Pages[0]));
        Assert.Equal(0, layout.Missing.Count);
    }
}
