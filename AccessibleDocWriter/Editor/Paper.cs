using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using AccessibleDocWriter.Core.Model;

namespace AccessibleDocWriter.Editor;

/// <summary>
/// The colours of the page. Paper isn't the screen, so the dark theme's tokens don't apply here:
/// these are the only colours the app sets in code, and they appear only on the page being
/// written. The page is a mild off-white on screen; the files the app writes have a white page.
/// Text colours on the page come from the document's style sheet (<see cref="Of"/>).
/// </summary>
internal static class Paper
{
    private static readonly Brush OwnPage = Frozen(0xF6, 0xF5, 0xF1);
    private static readonly Brush OwnInk = Frozen(0x1A, 0x1A, 0x1A);

    /// <summary>
    /// Behind a phrase marked as another language; on screen only. A light orange: a marked phrase is
    /// something to look at twice, and a lighter, yellower orange than the frame of a picture that
    /// still has to be described, which is something to fix.
    /// </summary>
    private static readonly Brush OwnLanguageMark = Frozen(0xFF, 0xE0, 0xB2);

    /// <summary>The line under a marked phrase.</summary>
    private static readonly TextDecorationCollection OwnLanguageUnderline = Underline(Frozen(0xE0, 0x7B, 0x00));

    /// <summary>The small tag that names a marked phrase's language: dark orange letters (5.7:1 on the page) on a pale ground.</summary>
    private static readonly Brush OwnLanguageLabel = Frozen(0x9A, 0x4A, 0x00);

    private static readonly Brush OwnLanguageLabelBack = Frozen(0xFF, 0xF1, 0xDC);

    /// <summary>Over every place a looked-for word stands: a yellow that leaves the text readable through it.</summary>
    private static readonly Brush OwnFindMatch = Tinted(0xFF, 0xD4, 0x00, 0x59);

    /// <summary>Over the match the search is at: stronger, with an edge, so it is told from the others without relying on colour alone.</summary>
    private static readonly Brush OwnFindCurrent = Tinted(0xFF, 0x8A, 0x00, 0x73);

    private static readonly Brush OwnFindCurrentEdge = Frozen(0x9A, 0x4A, 0x00);

    // ── The page in Windows' own colours ─────────────────────────────────────

    /// <summary>
    /// True while the page is shown in Windows' colours instead of paper's and the style sheet's: by
    /// the setting "Page colours on screen", always or while a contrast theme is on. Only the screen
    /// changes; the files keep the style sheet's colours.
    /// </summary>
    public static bool WindowsColours { get; set; }

    public static Brush Page => WindowsColours ? SystemColors.WindowBrush : OwnPage;

    public static Brush Ink => WindowsColours ? SystemColors.WindowTextBrush : OwnInk;

    /// <summary>The colour text of a style is shown in.</summary>
    public static Brush Text(string? color) => WindowsColours ? SystemColors.WindowTextBrush : Of(color);

    /// <summary>The colour links are shown in.</summary>
    public static Brush Link(string? color) => WindowsColours ? SystemColors.HotTrackBrush : Of(color);

    /// <summary>Behind a marked phrase; none in Windows' colours, where the line under it and its tag say it.</summary>
    public static Brush? LanguageMark => WindowsColours ? null : OwnLanguageMark;

    public static TextDecorationCollection LanguageUnderline => WindowsColours ? Made("underline", SystemColors.WindowTextColor, c => Underline(Frozen(c.R, c.G, c.B))) : OwnLanguageUnderline;

    public static Brush LanguageLabel => WindowsColours ? SystemColors.WindowBrush : OwnLanguageLabel;

    public static Brush LanguageLabelBack => WindowsColours ? SystemColors.WindowTextBrush : OwnLanguageLabelBack;

    public static Brush FindMatch => WindowsColours ? Made("match", SystemColors.HighlightColor, c => Tinted(c.R, c.G, c.B, 0x59)) : OwnFindMatch;

    public static Brush FindCurrent => WindowsColours ? Made("current", SystemColors.HighlightColor, c => Tinted(c.R, c.G, c.B, 0x99)) : OwnFindCurrent;

    public static Brush FindCurrentEdge => WindowsColours ? SystemColors.WindowTextBrush : OwnFindCurrentEdge;

    public static Brush PageBreak => WindowsColours ? SystemColors.GrayTextBrush : OwnPageBreak;

    public static Brush PageBreakLabel => WindowsColours ? SystemColors.WindowTextBrush : OwnPageBreakLabel;

    /// <summary>
    /// What is made from a Windows colour is made once per colour and handed out again: a new object
    /// each time would look like a change to the text it is set on, every time the text is restyled.
    /// </summary>
    private static readonly Dictionary<string, (Color From, object Made)> FromWindows = new(StringComparer.Ordinal);

    private static T Made<T>(string what, Color from, Func<Color, T> make)
        where T : class
    {
        if (FromWindows.TryGetValue(what, out var known) && known.From == from && known.Made is T same)
        {
            return same;
        }

        var made = make(from);
        FromWindows[what] = (from, made);
        return made;
    }

    private static Brush Tinted(byte r, byte g, byte b, byte alpha)
    {
        var brush = new SolidColorBrush(Color.FromArgb(alpha, r, g, b));
        brush.Freeze();
        return brush;
    }

    private static TextDecorationCollection Underline(Brush brush)
    {
        var pen = new Pen(brush, 1.5);
        pen.Freeze();
        var decorations = new TextDecorationCollection
        {
            new TextDecoration(TextDecorationLocation.Underline, pen, 1, TextDecorationUnit.FontRecommended, TextDecorationUnit.FontRecommended),
        };
        decorations.Freeze();
        return decorations;
    }

    /// <summary>Around a picture that has neither an alternative text nor the decorative mark; on screen only.</summary>
    public static readonly Brush Undescribed = Frozen(0xB4, 0x3C, 0x0A);

    /// <summary>The line where a new page of the PDF begins, and its label; on screen only.</summary>
    private static readonly Brush OwnPageBreak = Frozen(0x8A, 0x8F, 0x98);
    private static readonly Brush OwnPageBreakLabel = Frozen(0x55, 0x5B, 0x66);

    private static readonly Dictionary<string, Brush> Cache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, FontFamily> Families = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The colour behind a table's cell; none for white, and none while Windows' colours are shown.</summary>
    public static Brush? Fill(string? color) =>
        WindowsColours || !Rgb.TryParse(color, out var rgb) || rgb.Equals(Rgb.White) ? null : Of(color);

    /// <summary>The line under a table's row; on screen as in the files.</summary>
    public static Brush TableLine => WindowsColours ? SystemColors.GrayTextBrush : OwnTableLine;

    private static readonly Brush OwnTableLine = Frozen(0x8A, 0x92, 0x9B);

    /// <summary>The brush for a style-sheet colour ("#RRGGBB"); the same object for the same colour.</summary>
    public static Brush Of(string? color)
    {
        string key = Rgb.TryParse(color, out var rgb) ? rgb.ToString() : StyleSheet.Ink;
        if (!Cache.TryGetValue(key, out var brush))
        {
            rgb = Rgb.Parse(key);
            brush = Frozen(rgb.R, rgb.G, rgb.B);
            Cache[key] = brush;
        }

        return brush;
    }

    /// <summary>The font family by name; the same object for the same name.</summary>
    public static FontFamily Font(string name)
    {
        if (!Families.TryGetValue(name, out var family))
        {
            family = new FontFamily(name);
            Families[name] = family;
        }

        return family;
    }

    private static Brush Frozen(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }
}
