using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;

namespace Adenvo.Frame.App.Controls;

/// <summary>
/// Slim timeline zoom control: a thin track with a filled part and a round handle (the stock slider was too tall and
/// heavy for the toolbar). Click or drag anywhere on it; the wheel steps it. <see cref="Value"/> is in
/// [<see cref="Minimum"/>, <see cref="Maximum"/>].
/// </summary>
public sealed class ZoomBar : Control
{
    public double Minimum { get; init; }
    public double Maximum { get; init; } = 1;
    private double _value;
    private bool _dragging;
    private bool _hover;

    /// <summary>Raised when the user changes the value (not when it is set from code).</summary>
    public event Action<double>? ValueChanged;

    public double Value
    {
        get => _value;
        set { _value = Math.Clamp(value, Minimum, Maximum); InvalidateVisual(); }
    }

    public ZoomBar()
    {
        Height = 22;
        Cursor = new Cursor(StandardCursorType.Hand);
    }

    private const double Inset = 7;
    private double Fraction => Maximum > Minimum ? (_value - Minimum) / (Maximum - Minimum) : 0;

    public override void Render(DrawingContext ctx)
    {
        var w = Bounds.Width - 2 * Inset;
        var y = Bounds.Height / 2;
        var x = Inset + w * Fraction;
        ctx.DrawRectangle(Ui.B(Ui.Divider), null, new Rect(Inset, y - 1.5, w, 3), 1.5, 1.5);
        ctx.DrawRectangle(Ui.B(Ui.Accent), null, new Rect(Inset, y - 1.5, Math.Max(0, x - Inset), 3), 1.5, 1.5);
        var r = _dragging || _hover ? 6.5 : 5.5;
        ctx.DrawEllipse(Brushes.White, new Pen(Ui.B(Ui.Accent), 2), new Point(x, y), r, r);
    }

    private void SetFrom(Point p)
    {
        var w = Math.Max(1, Bounds.Width - 2 * Inset);
        Value = Minimum + Math.Clamp((p.X - Inset) / w, 0, 1) * (Maximum - Minimum);
        ValueChanged?.Invoke(_value);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        _dragging = true;
        e.Pointer.Capture(this);
        SetFrom(e.GetPosition(this));
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_dragging) SetFrom(e.GetPosition(this));
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        _dragging = false;
        e.Pointer.Capture(null);
        InvalidateVisual();
    }

    protected override void OnPointerEntered(PointerEventArgs e) { base.OnPointerEntered(e); _hover = true; InvalidateVisual(); }
    protected override void OnPointerExited(PointerEventArgs e) { base.OnPointerExited(e); _hover = false; InvalidateVisual(); }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        Value += Math.Sign(e.Delta.Y) * (Maximum - Minimum) / 20;
        ValueChanged?.Invoke(_value);
        e.Handled = true;
    }
}
