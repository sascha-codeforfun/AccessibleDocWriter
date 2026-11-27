using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;

namespace AccessibleDocWriter.Editor;

/// <summary>
/// The small tag that says which language a marked phrase is in ("en"), drawn over the text at the
/// phrase's start. On screen only, and no part of the text: it takes no room in a line and cannot
/// be typed into. Used by the page and by a footnote's text in its dialog.
/// </summary>
internal static class LanguageTags
{
    /// <summary>What marks a canvas child as one of these tags, so they can be taken away again without touching anything else.</summary>
    private static readonly object Mark = new();

    /// <summary>How far above the top of its phrase's line a tag begins: its whole height, so it covers none of the phrase.</summary>
    private const double Lift = 10;

    /// <summary>Every phrase marked with a language, in the order of the text.</summary>
    public static IEnumerable<Span> Marked(FlowDocument flow)
    {
        foreach (var (paragraph, _) in FlowBridge.Paragraphs(flow.Blocks))
        {
            foreach (var span in In(paragraph.Inlines))
            {
                yield return span;
            }
        }
    }

    private static IEnumerable<Span> In(InlineCollection inlines)
    {
        foreach (var inline in inlines.ToList())
        {
            if (inline is not Span span)
            {
                continue;
            }

            if (span is not Hyperlink && BlockMeta.GetLanguage(span) is not null)
            {
                yield return span;
            }

            foreach (var inner in In(span.Inlines))
            {
                yield return inner;
            }
        }
    }

    /// <summary>
    /// Draws the tags of a text box's marked phrases on a canvas that lies over it, in place of the
    /// tags drawn before. Call it once the screen has laid the text out.
    /// </summary>
    public static void Draw(RichTextBox box, Canvas canvas)
    {
        for (int i = canvas.Children.Count - 1; i >= 0; i--)
        {
            if (canvas.Children[i] is FrameworkElement { Tag: var tag } && ReferenceEquals(tag, Mark))
            {
                canvas.Children.RemoveAt(i);
            }
        }

        foreach (var span in Marked(box.Document))
        {
            Rect place;
            try
            {
                place = span.ContentStart.GetCharacterRect(LogicalDirection.Forward);
            }
            catch (InvalidOperationException)
            {
                continue; // the phrase left the text since the layout ran; the next run places its tag
            }

            if (place.IsEmpty || double.IsNaN(place.Top) || double.IsInfinity(place.Top) || double.IsNaN(place.Left) || double.IsInfinity(place.Left))
            {
                continue;
            }

            var label = new Border
            {
                Tag = Mark,
                Background = Paper.LanguageLabelBack,
                CornerRadius = new CornerRadius(2),
                Padding = new Thickness(2, 0, 2, 0),
                Opacity = 0.92,
                IsHitTestVisible = false,
                SnapsToDevicePixels = true,
                Child = new TextBlock
                {
                    Text = BlockMeta.GetLanguage(span) ?? string.Empty,
                    FontSize = 8,
                    LineHeight = 10,
                    LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = Paper.LanguageLabel,
                },
            };
            Canvas.SetLeft(label, Math.Max(0, place.Left));
            Canvas.SetTop(label, Math.Max(0, place.Top - Lift));
            canvas.Children.Add(label);
        }
    }
}
