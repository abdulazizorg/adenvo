using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;

namespace Adenvo.Frame.App.Controls;

/// <summary>Monitor scrub bar under the picture: shows the playhead over the sequence length; click or drag to seek.</summary>
public sealed class ScrubBar : Control
{
    private bool _dragging;

    public long Duration { get; set; }
    public long Frame { get; set; }

    public event Action<long>? Seek;

    public ScrubBar()
    {
        Height = 18;
        Cursor = new Cursor(StandardCursorType.Hand);
        ToolTip.SetTip(this, "Click or drag to move the playhead");
    }

    public void Update(long frame, long duration)
    {
        Frame = frame;
        Duration = duration;
        InvalidateVisual();
    }

    private long FrameAt(double x) => Duration <= 1 ? 0 : (long)Math.Round(Math.Clamp((x - 6) / Math.Max(1, Bounds.Width - 12), 0, 1) * (Duration - 1));

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || Duration == 0) return;
        _dragging = true;
        e.Pointer.Capture(this);
        Seek?.Invoke(FrameAt(e.GetPosition(this).X));
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_dragging) Seek?.Invoke(FrameAt(e.GetPosition(this).X));
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        _dragging = false;
        e.Pointer.Capture(null);
    }

    public override void Render(DrawingContext ctx)
    {
        var w = Bounds.Width - 12;
        var y = Bounds.Height / 2;
        ctx.DrawRectangle(Ui.B(Ui.PanelRaised), null, new Rect(6, y - 2, Math.Max(0, w), 4), 2, 2);
        if (Duration <= 0) return;
        var x = 6 + w * Math.Clamp(Frame / (double)Math.Max(1, Duration - 1), 0, 1);
        ctx.DrawRectangle(new SolidColorBrush(Ui.Accent, 0.55), null, new Rect(6, y - 2, Math.Max(0, x - 6), 4), 2, 2);
        var head = new StreamGeometry();
        using (var g = head.Open())
        {
            g.BeginFigure(new Point(x - 5, 1), true);
            g.LineTo(new Point(x + 5, 1));
            g.LineTo(new Point(x + 5, y - 1));
            g.LineTo(new Point(x, y + 4));
            g.LineTo(new Point(x - 5, y - 1));
            g.EndFigure(true);
        }
        ctx.DrawGeometry(Ui.B(Ui.Playhead), null, head);
    }
}
