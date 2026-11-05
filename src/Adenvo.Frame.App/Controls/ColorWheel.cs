using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;

namespace Adenvo.Frame.App.Controls;

/// <summary>
/// A colour wheel for lift / gamma / gain: drag the puck away from the centre towards a hue (distance = amount),
/// double-click to reset. A drag reports (hue °, amount %, gesture id) continuously so it merges into one undo step.
/// </summary>
public sealed class ColorWheel : Control
{
    private double _hue, _amount;
    private string? _gesture;

    public event Action<double, double, string>? Changing;
    public event Action? GestureEnded;
    public bool IsInteracting => _gesture is not null;

    public ColorWheel(double hue, double amount)
    {
        _hue = hue;
        _amount = amount;
        Width = 96;
        Height = 96;
        Cursor = new Cursor(StandardCursorType.Hand);
    }

    private Point Center => new(Bounds.Width / 2, Bounds.Height / 2);
    private double Radius => Math.Min(Bounds.Width, Bounds.Height) / 2 - 3;

    public override void Render(DrawingContext ctx)
    {
        var c = Center;
        var r = Radius;
        // Hue ring as 72 wedges, fading to grey at the centre.
        for (var i = 0; i < 72; i++)
        {
            var a0 = i * 5 * Math.PI / 180;
            var a1 = ((i + 1) * 5 + 0.6) * Math.PI / 180; // slight overlap hides seams
            var geo = new StreamGeometry();
            using (var g = geo.Open())
            {
                g.BeginFigure(c, true);
                g.LineTo(c + new Point(Math.Cos(a0) * r, -Math.Sin(a0) * r));
                g.LineTo(c + new Point(Math.Cos(a1) * r, -Math.Sin(a1) * r));
                g.EndFigure(true);
            }
            ctx.DrawGeometry(new SolidColorBrush(HueColor(i * 5)), null, geo);
        }
        var fade = new RadialGradientBrush
        {
            GradientStops = [new GradientStop(Color.FromArgb(255, 70, 70, 74), 0), new GradientStop(Color.FromArgb(120, 70, 70, 74), 0.65), new GradientStop(Color.FromArgb(0, 70, 70, 74), 1)],
        };
        ctx.DrawEllipse(fade, new Pen(Ui.B(Ui.Border), 1), c, r, r);
        ctx.DrawLine(new Pen(new SolidColorBrush(Colors.White, 0.25), 1), c - new Point(6, 0), c + new Point(6, 0));
        ctx.DrawLine(new Pen(new SolidColorBrush(Colors.White, 0.25), 1), c - new Point(0, 6), c + new Point(0, 6));
        var a = _hue * Math.PI / 180;
        var d = _amount / 100 * r;
        var puck = c + new Point(Math.Cos(a) * d, -Math.Sin(a) * d);
        ctx.DrawEllipse(_amount > 0 ? new SolidColorBrush(HueColor(_hue)) : Brushes.Gray, new Pen(Brushes.White, 2), puck, 6, 6);
    }

    internal static Color HueColor(double hue)
    {
        var h = (hue % 360 + 360) % 360 / 60;
        var x = 1 - Math.Abs(h % 2 - 1);
        var (r, g, b) = h switch { < 1 => (1.0, x, 0.0), < 2 => (x, 1.0, 0.0), < 3 => (0.0, 1.0, x), < 4 => (0.0, x, 1.0), < 5 => (x, 0.0, 1.0), _ => (1.0, 0.0, x) };
        return Color.FromRgb((byte)(r * 255), (byte)(g * 255), (byte)(b * 255));
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        if (e.ClickCount >= 2) { Set(0, 0, Guid.NewGuid().ToString("N")); GestureEnded?.Invoke(); return; }
        _gesture = Guid.NewGuid().ToString("N");
        e.Pointer.Capture(this);
        Move(e.GetPosition(this), e.KeyModifiers.HasFlag(KeyModifiers.Shift));
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_gesture is not null) Move(e.GetPosition(this), e.KeyModifiers.HasFlag(KeyModifiers.Shift));
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_gesture is null) return;
        _gesture = null;
        e.Pointer.Capture(null);
        GestureEnded?.Invoke();
    }

    private void Move(Point p, bool fine)
    {
        var v = p - Center;
        var dist = Math.Sqrt(v.X * v.X + v.Y * v.Y);
        var amount = Math.Clamp(dist / Radius * 100 * (fine ? 0.25 : 1), 0, 100);
        var hue = (Math.Atan2(-v.Y, v.X) * 180 / Math.PI + 360) % 360;
        Set(Math.Round(hue), Math.Round(amount, 1), _gesture!);
    }

    /// <summary>Sets the wheel (also used by tests) and reports the change.</summary>
    internal void Set(double hue, double amount, string gesture)
    {
        _hue = hue;
        _amount = amount;
        InvalidateVisual();
        Changing?.Invoke(hue, amount, gesture);
    }
}
