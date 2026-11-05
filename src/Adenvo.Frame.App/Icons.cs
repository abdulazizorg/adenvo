using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace Adenvo.Frame.App;

/// <summary>
/// Original vector icons on a 24×24 grid (drawn for Adenvo Frame, no third-party icon set).
/// Filled shapes use the foreground colour; outlined ones are stroked.
/// </summary>
public static class Icons
{
    // Declared first: static fields initialise in order and the line icons below register here.
    private static readonly HashSet<Geometry> LineIcons = [];
    public static readonly Geometry Play = Geometry.Parse("M8,5 L19,12 L8,19 Z");
    public static readonly Geometry Pause = Geometry.Parse("M7,5 H10.5 V19 H7 Z M13.5,5 H17 V19 H13.5 Z");
    public static readonly Geometry StepBack = Geometry.Parse("M6,6 H8 V18 H6 Z M18,6 L9.5,12 L18,18 Z");
    public static readonly Geometry StepForward = Geometry.Parse("M16,6 H18 V18 H16 Z M6,6 L14.5,12 L6,18 Z");
    public static readonly Geometry ToStart = Geometry.Parse("M4,6 H6 V18 H4 Z M13,6 L7,12 L13,18 Z M20,6 L14,12 L20,18 Z");
    public static readonly Geometry ToEnd = Geometry.Parse("M18,6 H20 V18 H18 Z M11,6 L17,12 L11,18 Z M4,6 L10,12 L4,18 Z");
    public static readonly Geometry Pointer = Geometry.Parse("M6,3 L6,19.5 L10.2,15.6 L13,21.5 L15.6,20.3 L12.8,14.5 L18.5,14.5 Z");
    public static readonly Geometry Razor = Geometry.Parse("F0 M7,3 A3.5,3.5 0 1 0 7,10 A3.5,3.5 0 1 0 7,3 Z M7,5 A1.5,1.5 0 1 1 7,8 A1.5,1.5 0 1 1 7,5 Z M7,14 A3.5,3.5 0 1 0 7,21 A3.5,3.5 0 1 0 7,14 Z M7,16 A1.5,1.5 0 1 1 7,19 A1.5,1.5 0 1 1 7,16 Z M9.6,8.6 L21,17.4 L20,18.8 L8.6,10.2 Z M9.6,15.4 L21,6.6 L20,5.2 L8.6,13.8 Z");
    public static readonly Geometry Text = Geometry.Parse("M5,4 H19 V8 H17 V6.5 H13.2 V18 H15.5 V20 H8.5 V18 H10.8 V6.5 H7 V8 H5 Z");
    public static readonly Geometry Eye = Geometry.Parse("M2,12 C5,6.5 8.5,5 12,5 C15.5,5 19,6.5 22,12 C19,17.5 15.5,19 12,19 C8.5,19 5,17.5 2,12 Z M12,8.5 A3.5,3.5 0 1 0 12,15.5 A3.5,3.5 0 1 0 12,8.5 Z");
    public static readonly Geometry Speaker = Geometry.Parse("M3,9 H7 L12,5 V19 L7,15 H3 Z M15,8.5 C17,10 17,14 15,15.5 L16.2,16.8 C19,14.6 19,9.4 16.2,7.2 Z");
    public static readonly Geometry Lock = Geometry.Parse("M6,11 H18 V20 H6 Z M8.5,11 V8 A3.5,3.5 0 0 1 15.5,8 V11 H13.5 V8 A1.5,1.5 0 0 0 10.5,8 V11 Z");
    public static readonly Geometry Home = Geometry.Parse("M3,11.5 L12,4 L21,11.5 L19.6,13 L18,11.7 V20 H14 V15 H10 V20 H6 V11.7 L4.4,13 Z");
    public static readonly Geometry Plus = Geometry.Parse("M11,5 H13 V11 H19 V13 H13 V19 H11 V13 H5 V11 H11 Z");
    public static readonly Geometry Import = Geometry.Parse("M11,3 H13 V12.2 L16.3,8.9 L17.7,10.3 L12,16 L6.3,10.3 L7.7,8.9 L11,12.2 Z M4,18 H20 V21 H4 Z");
    public static readonly Geometry Export = Geometry.Parse("M11,16 H13 V6.8 L16.3,10.1 L17.7,8.7 L12,3 L6.3,8.7 L7.7,10.1 L11,6.8 Z M4,18 H20 V21 H4 Z");
    public static readonly Geometry Checker = Geometry.Parse("M3,3 H21 V21 H3 Z M5,5 V19 H19 V5 Z M5,5 H12 V12 H5 Z M12,12 H19 V19 H12 Z");
    public static readonly Geometry Guides = Geometry.Parse("M3,5 H21 V19 H3 Z M5,7 V17 H19 V7 Z M7,9 H17 V15 H7 Z");
    public static readonly Geometry Film = Geometry.Parse("M3,5 H21 V19 H3 Z M5,7 V9 H7 V7 Z M5,11 V13 H7 V11 Z M5,15 V17 H7 V15 Z M17,7 V9 H19 V7 Z M17,11 V13 H19 V11 Z M17,15 V17 H19 V15 Z M9,7 V17 H15 V7 Z");
    public static readonly Geometry Trash = Geometry.Parse("M9,3 H15 V5 H20 V7 H4 V5 H9 Z M6,8 H18 L17,21 H7 Z M9.5,10 V19 H11 V10 Z M13,10 V19 H14.5 V10 Z");
    // Line icons (drawn as 1.8-unit round-capped strokes on the 24×24 grid, see Lined): crisper and lighter at
    // toolbar sizes than solid shapes.
    public static readonly Geometry ZoomIn = Lined("M10.5,3.5 A7,7 0 1 0 10.5,17.5 A7,7 0 1 0 10.5,3.5 Z M15.5,15.5 L21,21 M10.5,7.5 V13.5 M7.5,10.5 H13.5");
    public static readonly Geometry ZoomOut = Lined("M10.5,3.5 A7,7 0 1 0 10.5,17.5 A7,7 0 1 0 10.5,3.5 Z M15.5,15.5 L21,21 M7.5,10.5 H13.5");
    public static readonly Geometry FitWidth = Lined("M3,5 V19 M21,5 V19 M7,12 H17 M10,9 L7,12 L10,15 M14,9 L17,12 L14,15");
    public static readonly Geometry Split = Lined("M12,2 V22 M3,8 H9 V16 H3 Z M15,8 H21 V16 H15 Z");
    public static readonly Geometry RateStretch = Lined("M3,8 H12 V16 H3 Z M15,12 H22 M19,9 L22,12 L19,15");
    public static readonly Geometry CornerPin = Lined("M5,5 L20,3 L21,20 L3,18 Z");
    public static readonly Geometry TrackTaller = Lined("M4,4 H20 M4,20 H20 M12,7 V17 M9,10 L12,7 L15,10 M9,14 L12,17 L15,14");
    public static readonly Geometry TrackShorter = Lined("M4,12 H20 M12,3 V9 M9,6 L12,9 L15,6 M12,21 V15 M9,18 L12,15 L15,18");
    public static readonly Geometry Magnet = Lined("M6,3 V11 A6,6 0 0 0 18,11 V3 M6,7 H10 M14,7 H18 M10,3 V11 A2,2 0 0 0 14,11 V3");
    public static readonly Geometry Scissors = Lined("M6,3.5 A2.5,2.5 0 1 0 6,8.5 A2.5,2.5 0 1 0 6,3.5 Z M6,15.5 A2.5,2.5 0 1 0 6,20.5 A2.5,2.5 0 1 0 6,15.5 Z M8,7.5 L20,18 M8,16.5 L20,6");


    /// <summary>Marks a path as a line icon (stroked, not filled).</summary>
    private static Geometry Lined(string data)
    {
        var g = Geometry.Parse(data);
        LineIcons.Add(g);
        return g;
    }
    public static readonly Geometry Keyframe = Geometry.Parse("M12,3 L21,12 L12,21 L3,12 Z");
    public static readonly Geometry Sparkle = Geometry.Parse("M12,2 L14.2,9.8 L22,12 L14.2,14.2 L12,22 L9.8,14.2 L2,12 L9.8,9.8 Z");
    public static readonly Geometry Sun = Geometry.Parse("M12,7 A5,5 0 1 0 12,17 A5,5 0 1 0 12,7 Z M11,1 H13 V5 H11 Z M11,19 H13 V23 H11 Z M1,11 H5 V13 H1 Z M19,11 H23 V13 H19 Z M4.2,5.6 L5.6,4.2 L8.4,7 L7,8.4 Z M16,17 L17,16 L19.8,18.4 L18.4,19.8 Z M16,7 L18.4,4.2 L19.8,5.6 L17,8.4 Z M4.2,18.4 L7,15.6 L8.4,17 L5.6,19.8 Z");
    public static readonly Geometry Waveform =Geometry.Parse("M3,11 H5 V13 H3 Z M6.5,8 H8.5 V16 H6.5 Z M10,4 H12 V20 H10 Z M13.5,7 H15.5 V17 H13.5 Z M17,10 H19 V14 H17 Z");

    /// <summary>
    /// An icon of the given size. Every icon is drawn on the same 24×24 grid (not stretched to its own bounds), so
    /// all icons line up and have the same visual weight; line icons are stroked with round caps.
    /// </summary>
    public static Control Of(Geometry g, double size = 16, IBrush? brush = null)
    {
        var color = brush ?? Ui.B(Ui.Text);
        var path = LineIcons.Contains(g)
            ? new Avalonia.Controls.Shapes.Path { Data = g, Stroke = color, StrokeThickness = 1.8, StrokeLineCap = PenLineCap.Round, StrokeJoin = PenLineJoin.Round }
            : new Avalonia.Controls.Shapes.Path { Data = g, Fill = color };
        return new Viewbox
        {
            Width = size, Height = size, Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            Child = new Canvas { Width = 24, Height = 24, Children = { path } },
        };
    }

    /// <summary>Flat icon button with tooltip, used for transport and toolbars.</summary>
    public static Button Button(Geometry g, string tip, EventHandler<Avalonia.Interactivity.RoutedEventArgs> click, double size = 16, bool accent = false)
    {
        var b = new Button
        {
            Content = Of(g, size, accent ? Brushes.White : null),
            Width = size + 16, Height = size + 12, Padding = new Thickness(0),
            HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
            Background = accent ? Ui.B(Ui.Accent) : Brushes.Transparent, CornerRadius = new CornerRadius(accent ? 7 : 5),
        };
        ToolTip.SetTip(b, tip);
        b.Click += click;
        return b;
    }
}
