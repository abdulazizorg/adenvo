using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace Adenvo.Frame.App;

/// <summary>
/// Design tokens of the Frame workspace: neutral charcoal surfaces so footage reads true, one restrained accent
/// (#1A9CFF), a rose playhead, muted clip colours with brighter edges, red only for errors.
/// </summary>
public static class Ui
{
    public static readonly Color Background = Color.Parse("#15171B");
    public static readonly Color Panel = Color.Parse("#1D2025");
    public static readonly Color PanelRaised = Color.Parse("#292D34");
    public static readonly Color Border = Color.Parse("#373C44");
    public static readonly Color Divider = Color.Parse("#0F1114");
    public static readonly Color Text = Color.Parse("#E6E9EE");
    public static readonly Color TextDim = Color.Parse("#9CA5B2");
    public static readonly Color Accent = Color.Parse("#1A9CFF");
    public static readonly Color Playhead = Color.Parse("#FF4D6D");
    public static readonly Color Error = Color.Parse("#FF5C6C");
    public static readonly Color VideoClip = Color.Parse("#2B3F6B");
    public static readonly Color VideoClipEdge = Color.Parse("#5B82D8");
    public static readonly Color AudioClip = Color.Parse("#173F37");
    public static readonly Color AudioClipEdge = Color.Parse("#3CC79D");
    public static readonly Color Offline = Color.Parse("#5A2A2E");
    public static readonly Color TitleClip = Color.Parse("#4A2F5C");
    public static readonly Color TitleClipEdge = Color.Parse("#B07BD6");

    public const double FontSize = 12.5;

    public static IBrush B(Color c) => new SolidColorBrush(c);

    /// <summary>Overrides the Fluent theme's control brushes so every standard control uses the same tokens.</summary>
    public static void Apply(Application app)
    {
        var r = app.Resources;
        r["SystemAccentColor"] = Accent;
        r["SystemAccentColorLight1"] = Color.Parse("#4DB2FF");
        r["SystemAccentColorLight2"] = Color.Parse("#7CC6FF");
        r["SystemAccentColorDark1"] = Color.Parse("#0A7FD6");
        r["ControlContentThemeFontSize"] = FontSize;
        r["ControlCornerRadius"] = new CornerRadius(4);
        r["OverlayCornerRadius"] = new CornerRadius(6);
        void Brush(string key, string hex) => r[key] = new SolidColorBrush(Color.Parse(hex));
        Brush("ButtonBackground", "#2B2F37");
        Brush("ButtonBackgroundPointerOver", "#353A44");
        Brush("ButtonBackgroundPressed", "#22252B");
        Brush("ButtonBorderBrush", "#3A3F48");
        Brush("ButtonBorderBrushPointerOver", "#4A505B");
        Brush("ButtonForeground", "#E6E9EE");
        Brush("ToggleButtonBackground", "#2B2F37");
        Brush("ToggleButtonBackgroundPointerOver", "#353A44");
        Brush("ToggleButtonBorderBrush", "#3A3F48");
        Brush("TextControlBackground", "#15171B");
        Brush("TextControlBackgroundPointerOver", "#181B20");
        Brush("TextControlBackgroundFocused", "#15171B");
        Brush("TextControlBorderBrush", "#373C44");
        Brush("TextControlBorderBrushPointerOver", "#4A505B");
        Brush("ComboBoxBackground", "#2B2F37");
        Brush("ComboBoxBackgroundPointerOver", "#353A44");
        Brush("ComboBoxBorderBrush", "#3A3F48");
        Brush("ComboBoxDropDownBackground", "#1D2025");
        Brush("MenuFlyoutPresenterBackground", "#1D2025");
        Brush("MenuFlyoutPresenterBorderBrush", "#373C44");
        Brush("FlyoutPresenterBackground", "#1D2025");
        Brush("ToolTipBackground", "#292D34");
        Brush("ToolTipBorderBrush", "#373C44");
        Brush("ToolTipForeground", "#E6E9EE");
        Brush("ExpanderHeaderBackground", "#1D2025");
        Brush("ExpanderContentBackground", "#1D2025");
        Brush("ExpanderHeaderBorderBrush", "#2E3239");
        Brush("ExpanderContentBorderBrush", "#2E3239");
        Brush("TabItemHeaderBackgroundSelected", "#1D2025");
    }

    /// <summary>A panel with an optional tab-style title strip (title, accent underline, optional tools on the right).</summary>
    public static Border PanelBox(Control child, string? title = null, Control? tools = null, bool toolsLeft = false)
    {
        var content = child;
        if (title is not null)
        {
            var dock = new DockPanel();
            var strip = new DockPanel { Background = B(Panel), Height = 30 };
            var label = new Border
            {
                BorderBrush = B(Accent), BorderThickness = new Thickness(0, 0, 0, 2), Margin = new Thickness(10, 0, 0, 0),
                Child = new TextBlock { Text = title, FontSize = 12, FontWeight = FontWeight.SemiBold, Foreground = B(Text), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0) },
            };
            DockPanel.SetDock(label, Dock.Left);
            strip.Children.Add(label);
            if (tools is not null)
            {
                DockPanel.SetDock(tools, toolsLeft ? Dock.Left : Dock.Right);
                tools.Margin = toolsLeft ? new Thickness(16, 0, 6, 0) : new Thickness(0, 0, 6, 0);
                strip.Children.Add(tools);
            }
            strip.Children.Add(new Border());
            var stripBox = new Border { Child = strip, BorderBrush = B(Divider), BorderThickness = new Thickness(0, 0, 0, 1) };
            DockPanel.SetDock(stripBox, Dock.Top);
            dock.Children.Add(stripBox);
            dock.Children.Add(child);
            content = dock;
        }
        return new Border { Background = B(Panel), Child = content, ClipToBounds = true };
    }

    public static Button ToolButton(string text, string tooltip, EventHandler<Avalonia.Interactivity.RoutedEventArgs> onClick)
    {
        var b = new Button
        {
            Content = text,
            Padding = new Thickness(8, 3),
            Margin = new Thickness(2, 0),
            FontSize = 12,
            HorizontalContentAlignment = HorizontalAlignment.Center,
        };
        ToolTip.SetTip(b, tooltip);
        b.Click += onClick;
        return b;
    }
}
