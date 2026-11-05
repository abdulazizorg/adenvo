using Adenvo.Frame.Core.Effects;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace Adenvo.Frame.App.Controls;

/// <summary>
/// Tone-curve editor for the Curves effect: pick a channel, drag one of its five points up or down,
/// double-click a point to put it back on the diagonal. Each change is a normal parameter edit, and a drag merges
/// into one undo step.
/// </summary>
public sealed class CurvesEditor : StackPanel
{
    private readonly Plot _plot;
    private readonly Dictionary<string, Button> _tabs = [];

    /// <summary>(channel, input %, new output %, gesture key) for one point.</summary>
    public event Action<string, int, double, string>? PointChanged;
    /// <summary>A channel's points back to the diagonal.</summary>
    public event Action<string>? ChannelReset;
    public event Action? GestureEnded;

    public bool IsInteracting => _plot.Dragging is not null;
    public string Channel { get; private set; } = Remembered;
    private static string Remembered = "rgb";

    public CurvesEditor(Func<string, int, double> value, bool enabled)
    {
        Spacing = 4;
        var bar = new DockPanel();
        var tabs = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
        foreach (var ch in CurveMath.Channels)
        {
            var b = new Button { Content = CurveMath.ChannelLabel(ch) == "RGB" ? "RGB" : CurveMath.ChannelLabel(ch)[..1], MinWidth = 34, Height = 24, FontSize = 11.5, Padding = new Thickness(6, 0), HorizontalContentAlignment = HorizontalAlignment.Center, Foreground = new SolidColorBrush(ChannelColor(ch)) };
            ToolTip.SetTip(b, $"Edit the {CurveMath.ChannelLabel(ch)} curve");
            b.Click += (_, _) => SetChannel(ch);
            _tabs[ch] = b;
            tabs.Children.Add(b);
        }
        var reset = new Button { Content = "Reset", Height = 24, FontSize = 11.5, Padding = new Thickness(8, 0), IsEnabled = enabled };
        ToolTip.SetTip(reset, "Put this channel's curve back on the diagonal");
        reset.Click += (_, _) => ChannelReset?.Invoke(Channel);
        DockPanel.SetDock(reset, Dock.Right);
        bar.Children.Add(reset);
        bar.Children.Add(tabs);
        Children.Add(bar);
        _plot = new Plot(this, value) { Height = 200, IsHitTestVisible = enabled, HorizontalAlignment = HorizontalAlignment.Stretch };
        Children.Add(new Border { Child = _plot, BorderBrush = Ui.B(Ui.Border), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(3), ClipToBounds = true });
        SetChannel(Channel);
    }

    private void SetChannel(string ch)
    {
        Channel = Remembered = ch;
        foreach (var (k, b) in _tabs) b.Background = k == ch ? Ui.B(Ui.PanelRaised) : Brushes.Transparent;
        _plot.InvalidateVisual();
    }

    internal static Color ChannelColor(string ch) => ch switch
    {
        "r" => Color.FromRgb(0xFF, 0x5A, 0x5A),
        "g" => Color.FromRgb(0x3C, 0xCF, 0x6E),
        "b" => Color.FromRgb(0x4D, 0x9D, 0xFF),
        _ => Ui.Text,
    };

    /// <summary>Test hook: what a drag of one point to <paramref name="output"/> % would commit.</summary>
    internal void SimulateDrag(int input, double output)
    {
        PointChanged?.Invoke(Channel, input, output, $"curve-{Channel}{input}");
        GestureEnded?.Invoke();
    }

    private sealed class Plot(CurvesEditor owner, Func<string, int, double> value) : Control
    {
        private const double Pad = 8;
        public int? Dragging { get; private set; }
        private double? _live;

        private Rect Area => new(Pad, Pad, Math.Max(10, Bounds.Width - 2 * Pad), Math.Max(10, Bounds.Height - 2 * Pad));

        private double Out(int i) => Dragging == i && _live is { } v ? v : value(owner.Channel, CurveMath.Inputs[i]);

        private Point ToScreen(double input, double output)
        {
            var a = Area;
            return new Point(a.X + input / 100 * a.Width, a.Bottom - output / 100 * a.Height);
        }

        public override void Render(DrawingContext ctx)
        {
            var a = Area;
            ctx.FillRectangle(Ui.B(Ui.Background), new Rect(Bounds.Size));
            var grid = new Pen(Ui.B(Ui.Divider), 1);
            for (var k = 1; k < 4; k++)
            {
                ctx.DrawLine(grid, new Point(a.X + a.Width * k / 4, a.Y), new Point(a.X + a.Width * k / 4, a.Bottom));
                ctx.DrawLine(grid, new Point(a.X, a.Y + a.Height * k / 4), new Point(a.Right, a.Y + a.Height * k / 4));
            }
            ctx.DrawLine(new Pen(Ui.B(Ui.TextDim), 1, new DashStyle([3, 3], 0)), a.BottomLeft, a.TopRight);
            var points = Enumerable.Range(0, CurveMath.Inputs.Length).Select(Out).ToArray();
            var lut = CurveMath.Lut(points);
            var color = ChannelColor(owner.Channel);
            var geo = new StreamGeometry();
            using (var g = geo.Open())
            {
                g.BeginFigure(ToScreen(0, lut[0] / 2.55), false);
                for (var v = 4; v < 256; v += 4) g.LineTo(ToScreen(v / 2.55, lut[v] / 2.55));
                g.LineTo(ToScreen(100, lut[255] / 2.55));
            }
            ctx.DrawGeometry(null, new Pen(new SolidColorBrush(color), 2), geo);
            for (var i = 0; i < points.Length; i++)
            {
                var p = ToScreen(CurveMath.Inputs[i], points[i]);
                ctx.DrawEllipse(Ui.B(Ui.Panel), new Pen(new SolidColorBrush(color), 2), p, 5, 5);
            }
        }

        protected override void OnPointerPressed(PointerPressedEventArgs e)
        {
            base.OnPointerPressed(e);
            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
            var pos = e.GetPosition(this);
            var hit = Enumerable.Range(0, CurveMath.Inputs.Length)
                .Select(i => (i, d: Math.Abs(ToScreen(CurveMath.Inputs[i], Out(i)).X - pos.X)))
                .OrderBy(t => t.d).First();
            if (hit.d > Area.Width / 8) return;
            var input = CurveMath.Inputs[hit.i];
            if (e.ClickCount >= 2)
            {
                owner.PointChanged?.Invoke(owner.Channel, input, input, $"curve-{owner.Channel}{input}-reset");
                return;
            }
            Dragging = hit.i;
            _live = Out(hit.i);
            e.Pointer.Capture(this);
            Move(pos);
        }

        protected override void OnPointerMoved(PointerEventArgs e)
        {
            base.OnPointerMoved(e);
            if (Dragging is null) return;
            Move(e.GetPosition(this));
        }

        private void Move(Point pos)
        {
            var i = Dragging!.Value;
            var a = Area;
            var output = Math.Round(Math.Clamp((a.Bottom - pos.Y) / a.Height * 100, 0, 100) * 2) / 2;
            _live = output;
            InvalidateVisual();
            owner.PointChanged?.Invoke(owner.Channel, CurveMath.Inputs[i], output, $"curve-{owner.Channel}{CurveMath.Inputs[i]}");
        }

        protected override void OnPointerReleased(PointerReleasedEventArgs e)
        {
            base.OnPointerReleased(e);
            if (Dragging is null) return;
            Dragging = null;
            _live = null;
            e.Pointer.Capture(null);
            InvalidateVisual();
            owner.GestureEnded?.Invoke();
        }
    }
}
