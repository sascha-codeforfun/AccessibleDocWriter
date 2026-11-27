using System.Windows;
using Model = AccessibleDocWriter.Core.Model;

namespace AccessibleDocWriter.Editor;

/// <summary>
/// What the page's elements are, kept on the elements themselves: a paragraph's kind and level,
/// a phrase's language, a link's address and description, a picture's data. The look comes from
/// the style sheet; these say what the look is of.
/// </summary>
internal static class BlockMeta
{
    public static readonly DependencyProperty KindProperty = DependencyProperty.RegisterAttached(
        "Kind", typeof(Model.BlockKind), typeof(BlockMeta), new PropertyMetadata(Model.BlockKind.Paragraph));

    public static Model.BlockKind GetKind(DependencyObject o) => (Model.BlockKind)o.GetValue(KindProperty);

    public static void SetKind(DependencyObject o, Model.BlockKind value) => o.SetValue(KindProperty, value);

    public static readonly DependencyProperty LevelProperty = DependencyProperty.RegisterAttached(
        "Level", typeof(int), typeof(BlockMeta), new PropertyMetadata(1));

    public static int GetLevel(DependencyObject o) => (int)o.GetValue(LevelProperty);

    public static void SetLevel(DependencyObject o, int value) => o.SetValue(LevelProperty, value);

    public static readonly DependencyProperty LanguageProperty = DependencyProperty.RegisterAttached(
        "Language", typeof(string), typeof(BlockMeta), new PropertyMetadata(null));

    public static string? GetLanguage(DependencyObject o) => (string?)o.GetValue(LanguageProperty);

    public static void SetLanguage(DependencyObject o, string? value) => o.SetValue(LanguageProperty, value);

    public static readonly DependencyProperty LinkAddressProperty = DependencyProperty.RegisterAttached(
        "LinkAddress", typeof(string), typeof(BlockMeta), new PropertyMetadata(null));

    public static string? GetLinkAddress(DependencyObject o) => (string?)o.GetValue(LinkAddressProperty);

    public static void SetLinkAddress(DependencyObject o, string? value) => o.SetValue(LinkAddressProperty, value);

    public static readonly DependencyProperty LinkDescriptionProperty = DependencyProperty.RegisterAttached(
        "LinkDescription", typeof(string), typeof(BlockMeta), new PropertyMetadata(null));

    public static string? GetLinkDescription(DependencyObject o) => (string?)o.GetValue(LinkDescriptionProperty);

    public static void SetLinkDescription(DependencyObject o, string? value) => o.SetValue(LinkDescriptionProperty, value);

    public static readonly DependencyProperty ImageProperty = DependencyProperty.RegisterAttached(
        "Image", typeof(Model.DocImage), typeof(BlockMeta), new PropertyMetadata(null));

    public static Model.DocImage? GetImage(DependencyObject o) => (Model.DocImage?)o.GetValue(ImageProperty);

    public static void SetImage(DependencyObject o, Model.DocImage? value) => o.SetValue(ImageProperty, value);

    /// <summary>
    /// On a table: what is not in its cells. Whether the first column is a header column, how the
    /// columns get their widths and how each column's text is set. (The rows of this object are not used.)
    /// </summary>
    public static readonly DependencyProperty TableProperty = DependencyProperty.RegisterAttached(
        "Table", typeof(Model.DocTable), typeof(BlockMeta), new PropertyMetadata(null));

    public static Model.DocTable? GetTable(DependencyObject o) => (Model.DocTable?)o.GetValue(TableProperty);

    public static void SetTable(DependencyObject o, Model.DocTable? value) => o.SetValue(TableProperty, value);

    /// <summary>On the group of rows that holds a table's caption: one row, one cell across the table.</summary>
    public static readonly DependencyProperty CaptionProperty = DependencyProperty.RegisterAttached(
        "Caption", typeof(bool), typeof(BlockMeta), new PropertyMetadata(false));

    public static bool GetCaption(DependencyObject o) => (bool)o.GetValue(CaptionProperty);

    public static void SetCaption(DependencyObject o, bool value) => o.SetValue(CaptionProperty, value);

    /// <summary>On a footnote's number in the text: the note's own text. The number shown is worked out, never stored.</summary>
    public static readonly DependencyProperty NoteProperty = DependencyProperty.RegisterAttached(
        "Note", typeof(System.Collections.Generic.List<Model.Inline>), typeof(BlockMeta), new PropertyMetadata(null));

    public static System.Collections.Generic.List<Model.Inline>? GetNote(DependencyObject o) => (System.Collections.Generic.List<Model.Inline>?)o.GetValue(NoteProperty);

    public static void SetNote(DependencyObject o, System.Collections.Generic.List<Model.Inline>? value) => o.SetValue(NoteProperty, value);
}
