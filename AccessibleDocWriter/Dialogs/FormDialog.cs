using System;
using System.Windows;
using System.Windows.Controls;
using HueThemeKit;

namespace AccessibleDocWriter.Dialogs;

/// <summary>
/// A small dialog window in the kit's dialog structure: a 2 px rim in the family colour, a head
/// band with the title, a lighter body, buttons bottom right with Cancel first. The body is a
/// column of labelled fields. <see cref="Show"/> returns the result of the button pressed, or
/// null when the dialog was cancelled or closed.
/// </summary>
internal sealed class FormDialog
{
    private readonly Window _window;
    private readonly StackPanel _body;
    private readonly StackPanel _buttons;
    private string? _result;

    public FormDialog(Window? owner, string title, double width = 520)
    {
        _window = new Window
        {
            Title = title,
            Owner = owner,
            Width = width,
            SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,
            WindowStartupLocation = owner is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner,
        };
        _window.SetResourceReference(FrameworkElement.StyleProperty, "Hue.Window");
        HueTitleBar.Attach(_window);

        var heading = new TextBlock { Text = title, TextWrapping = TextWrapping.Wrap };
        heading.SetResourceReference(FrameworkElement.StyleProperty, "Text.Heading");
        var band = new Border { Padding = new Thickness(26, 20, 26, 20), BorderThickness = new Thickness(0, 0, 0, 1), Child = heading };
        band.SetResourceReference(Border.BackgroundProperty, "Brush.Chrome");
        band.SetResourceReference(Border.BorderBrushProperty, "Brush.LineSoft");

        _buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(26, 0, 26, 22) };
        _body = new StackPanel { Margin = new Thickness(26, 12, 26, 24) };

        var layout = new DockPanel();
        DockPanel.SetDock(band, Dock.Top);
        DockPanel.SetDock(_buttons, Dock.Bottom);
        layout.Children.Add(band);
        layout.Children.Add(_buttons);
        layout.Children.Add(_body);

        var rim = new Border { BorderThickness = new Thickness(2), Child = layout };
        rim.SetResourceReference(Border.BackgroundProperty, "Brush.Raised");
        rim.SetResourceReference(Border.BorderBrushProperty, "Brush.AccentEdge");
        _window.Content = rim;
    }

    public Window Window => _window;

    /// <summary>A paragraph of explanation.</summary>
    public TextBlock AddText(string text, string style = "Text.Body")
    {
        var block = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
        block.SetResourceReference(FrameworkElement.StyleProperty, style);
        _body.Children.Add(block);
        return block;
    }

    /// <summary>A field with its label above it. The label is the field's name for a screen reader.</summary>
    public T Add<T>(string label, T control)
        where T : FrameworkElement
    {
        var caption = new TextBlock { Text = label, Margin = new Thickness(0, 12, 0, 4) };
        caption.SetResourceReference(FrameworkElement.StyleProperty, "Text.Caption");
        _body.Children.Add(caption);
        System.Windows.Automation.AutomationProperties.SetName(control, label);
        _body.Children.Add(control);
        return control;
    }

    /// <summary>Any element, as it is.</summary>
    public T AddElement<T>(T element)
        where T : UIElement
    {
        _body.Children.Add(element);
        return element;
    }

    /// <summary>
    /// A button. <paramref name="styleKey"/> null is the default button. <paramref name="validate"/>
    /// can keep the dialog open (it returns false and says why itself).
    /// </summary>
    public Button AddButton(string text, string? styleKey, string result, bool isDefault = false, Func<bool>? validate = null)
    {
        var button = new Button { Content = text, MinWidth = 96, Margin = new Thickness(_buttons.Children.Count == 0 ? 0 : 10, 0, 0, 0), IsDefault = isDefault };
        if (styleKey is not null)
        {
            button.SetResourceReference(FrameworkElement.StyleProperty, styleKey);
        }

        button.Click += (_, _) =>
        {
            if (validate is not null && !validate())
            {
                return;
            }

            _result = result;
            _window.DialogResult = true;
        };
        _buttons.Children.Add(button);
        return button;
    }

    /// <summary>The Cancel button: Escape presses it, and it closes the dialog with no result.</summary>
    public Button AddCancel(string text = "Cancel")
    {
        var button = new Button { Content = text, MinWidth = 96, Margin = new Thickness(_buttons.Children.Count == 0 ? 0 : 10, 0, 0, 0), IsCancel = true };
        _buttons.Children.Add(button);
        return button;
    }

    public string? Show(UIElement? focus = null)
    {
        if (focus is not null)
        {
            _window.Loaded += (_, _) => focus.Focus();
        }

        return _window.ShowDialog() == true ? _result : null;
    }
}
