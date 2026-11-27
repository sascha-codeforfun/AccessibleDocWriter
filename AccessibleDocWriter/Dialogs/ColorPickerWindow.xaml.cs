using System;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using AccessibleDocWriter.Core.Model;
using AccessibleDocWriter.Editor;
using HueThemeKit;

namespace AccessibleDocWriter.Dialogs;

/// <summary>
/// Picks a colour for text: by hex value, by red, green and blue, or from a palette. Taken over
/// from QrCodeGenerator's colour picker. Here the colour is always one for text on a white page,
/// so the contrast shown is against white, by the rule the app checks before export, and the
/// palette holds only colours that meet it.
/// </summary>
public partial class ColorPickerWindow : Window
{
    private static readonly string[] Presets =
    [
        "#000000", "#1E2024", "#333333", "#555555", "#808080", "#AAAAAA", "#CCCCCC", "#FFFFFF",
        "#1D4ED8", "#2563EB", "#0E7490", "#166534", "#15803D", "#B45309", "#B91C1C", "#7C3AED",
        "#BE185D", "#DB2777", "#EA580C", "#CA8A04", "#4D7C0F", "#0F766E", "#1E3A8A", "#111827",
    ];

    /// <summary>What the text needs: 3:1 for large text (18 pt, or 14 pt bold), 4.5:1 otherwise.</summary>
    private readonly double _needed;

    private bool _sync;   // guard against recursive hex<->rgb updates

    /// <summary>The chosen colour as #RRGGBB, or null if cancelled.</summary>
    public string? SelectedHex { get; private set; }

    public ColorPickerWindow(string initialHex, bool largeText)
    {
        InitializeComponent();
        HueTitleBar.Attach(this);

        _needed = largeText ? 3.0 : 4.5;
        ContrastSample.Background = Paper.Of("#FFFFFF");
        BuildPalette();
        SetColor(TryParse(initialHex, out var initial) ? initial : Rgb.Parse(StyleSheet.Ink), updateHex: true, updateRgb: true);
    }

    /// <summary>A colour from "#RRGGBB" or "RRGGBB".</summary>
    private static bool TryParse(string? text, out Rgb color)
    {
        text = (text ?? string.Empty).Trim();
        return Rgb.TryParse(text.StartsWith('#') ? text : "#" + text, out color);
    }

    private void BuildPalette()
    {
        // Only the presets that can be text on white at all: the rest would never pass the check.
        foreach (string hex in Presets.Where(h => Rgb.Contrast(Rgb.Parse(h), Rgb.White) >= 4.5))
        {
            var color = Rgb.Parse(hex);
            var button = new Button
            {
                Style = (Style)FindResource("App.Swatch"),
                Width = 34,
                Height = 30,
                Margin = new Thickness(3),
                Background = Paper.Of(hex),
                ToolTip = hex,
            };

            // The face is the colour, with no word on it: the hex is its name for assistive tech.
            System.Windows.Automation.AutomationProperties.SetName(button, hex);
            button.Click += (_, _) => SetColor(color, updateHex: true, updateRgb: true);
            PalettePanel.Children.Add(button);
        }
    }

    private void SetColor(Rgb color, bool updateHex, bool updateRgb)
    {
        _sync = true;
        try
        {
            var brush = Paper.Of(color.ToString());
            PreviewSwatch.Background = brush;
            ContrastSampleText.Foreground = brush;

            if (updateHex)
            {
                HexBox.Text = color.ToString();
            }

            if (updateRgb)
            {
                RBox.Text = color.R.ToString(CultureInfo.InvariantCulture);
                GBox.Text = color.G.ToString(CultureInfo.InvariantCulture);
                BBox.Text = color.B.ToString(CultureInfo.InvariantCulture);
            }

            double ratio = Rgb.Contrast(color, Rgb.White);
            bool passes = ratio >= _needed;
            ContrastText.Text = string.Create(CultureInfo.CurrentCulture, $"Contrast on white: {ratio:0.0}:1 — {(passes ? "passes" : "too light")}");
            ContrastAdvice.Text = string.Create(CultureInfo.CurrentCulture,
                $"{(_needed < 4 ? "Large text" : "Text")} needs {_needed:0.0}:1. {(passes ? "This colour can be used." : "The export would stop on this colour; choose a darker one.")}");
        }
        finally
        {
            _sync = false;
        }
    }

    private void HexBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_sync && TryParse(HexBox.Text, out var color))
        {
            SetColor(color, updateHex: false, updateRgb: true);
        }
    }

    private void Rgb_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_sync)
        {
            return;
        }

        if (byte.TryParse(RBox.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out byte r) &&
            byte.TryParse(GBox.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out byte g) &&
            byte.TryParse(BBox.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out byte b))
        {
            SetColor(new Rgb(r, g, b), updateHex: true, updateRgb: false);
        }
    }

    private void UseButton_Click(object sender, RoutedEventArgs e)
    {
        if (TryParse(HexBox.Text, out var color))
        {
            SelectedHex = color.ToString();
            DialogResult = true;
        }
        else
        {
            HueMessage.Show(this, "Pick a colour", "That isn't a valid colour. Use a 6-digit hex value like #1D4ED8.");
        }
    }
}
