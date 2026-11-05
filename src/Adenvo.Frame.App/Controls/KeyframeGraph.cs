using Adenvo.Frame.Core.Commands;
using Adenvo.Frame.Core.Model;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;

namespace Adenvo.Frame.App.Controls;

/// <summary>
/// The animation of one property drawn over the clip's length: the value curve (or its speed), keyframes as
/// diamonds coloured by easing, and the playhead. Drag a keyframe left/right to retime it and up/down to change its
/// value (one undo step per drag); right-click it for easing (Linear, Ease In, Ease Out, Ease In-Out, Hold) or to
/// delete it; double-click the curve to add a keyframe; click to move the playhead there.
/// </summary>
public sealed class KeyframeGraph : Control
{
    private readonly string _clipId;
    private readonly string _path;
    private readonly long _length;
    private readonly double _min, _max;
    private List<Keyframe> _keys;
    private readonly long _playhead;
    private int? _drag;
    private Point _dragStart;
    private Keyframe? _dragOrigin;
    private string _gesture = "";
    private (double Lo, double Hi) _range;

    /// <summary>Commands for the engine: (commands, label, merge key).</summary>
    public event Action<EditCommand[], string, string?>? Commit;
    public event Action<long>? Seek;
    public event Action? GestureEnded;
    public bool IsInteracting => _drag is not null;

    /// <summary>Show how fast the value changes instead of the value itself.</summary>
    public static bool ShowSpeed { get; set; }

    public KeyframeGraph(string clipId, string path, AnimatedValue value, long clipLength, double min, double max, long playheadRel)
    {
        _clipId = clipId;
        _path = path;
        _length = Math.Max(1, clipLength);
        _min = min;
        _max = max;
        _keys = value.Keys.ToList();
        _playhead = playheadRel;
        Height = 64;
        Margin = new Thickness(22, 0, 0, 6);
        Cursor = new Cursor(StandardCursorType.Hand);
        ToolTip.SetTip(this, "Drag a ◆ sideways to retime it, up/down to change its value. Right-click a ◆ for easing (how the motion speeds up or slows down). Double-click to add a keyframe.");
        UpdateRange();
    }

    internal IReadOnlyList<Keyframe> Keys => _keys;

    private void UpdateRange()
    {
        var lo = _keys.Min(k => k.Value);
        var hi = _keys.Max(k => k.Value);
        var pad = Math.Max(1e-6, (hi - lo) * 0.15);
        if (hi - lo < 1e-9) pad = Math.Max(1, Math.Abs(hi) * 0.1);
        _range = (lo - pad, hi + pad);
    }

    private AnimatedValue Current => new AnimatedValue(_keys.Count > 0 ? _keys[0].Value : 0) { Keys = [.. _keys.OrderBy(k => k.Frame)] };

    private double X(double frame) => 6 + frame / Math.Max(1, _length - 1) * (Bounds.Width - 12);
    private double FrameAt(double x) => Math.Clamp((x - 6) / Math.Max(1, Bounds.Width - 12) * (_length - 1), 0, _length - 1);
    private double Y(double v) => 4 + (1 - (v - _range.Lo) / Math.Max(1e-9, _range.Hi - _range.Lo)) * (Bounds.Height - 8);
    private double ValueAt(double y) => _range.Lo + (1 - (y - 4) / Math.Max(1, Bounds.Height - 8)) * (_range.Hi - _range.Lo);

    internal static Color EasingColor(Easing e) => e switch
    {
        Easing.Linear => Color.FromRgb(0x4D, 0x9D, 0xFF),
        Easing.EaseIn => Color.FromRgb(0xF2, 0xA6, 0x3B),
        Easing.EaseOut => Color.FromRgb(0x3C, 0xCF, 0x6E),
        Easing.EaseInOut => Color.FromRgb(0xC0, 0x7B, 0xFF),
        _ => Color.FromRgb(0xE0, 0x56, 0x56),
    };

    public override void Render(DrawingContext ctx)
    {
        var r = new Rect(Bounds.Size);
        ctx.FillRectangle(Ui.B(Ui.Background), r);
        ctx.DrawRectangle(null, new Pen(Ui.B(Ui.Border), 1), r);
        var value = Current;
        var steps = Math.Max(2, (int)(Bounds.Width / 2));
        var pts = new List<Point>();
        var speeds = new double[steps + 1];
        for (var i = 0; i <= steps; i++)
        {
            var f = (double)i / steps * (_length - 1);
            speeds[i] = Math.Abs(value.At(f + 0.5) - value.At(f - 0.5));
        }
        var maxSpeed = Math.Max(1e-9, speeds.Max());
        for (var i = 0; i <= steps; i++)
        {
            var f = (double)i / steps * (_length - 1);
            var y = ShowSpeed ? 4 + (1 - speeds[i] / maxSpeed) * (Bounds.Height - 8) : Y(value.At(f));
            pts.Add(new Point(X(f), y));
        }
        var geo = new StreamGeometry();
        using (var g = geo.Open())
        {
            g.BeginFigure(pts[0], false);
            foreach (var p in pts.Skip(1)) g.LineTo(p);
        }
        ctx.DrawGeometry(null, new Pen(new SolidColorBrush(ShowSpeed ? Color.FromRgb(0xF2, 0xA6, 0x3B) : Ui.Text, 0.9), 1.5), geo);
        var ph = X(Math.Clamp(_playhead, 0, _length - 1));
        ctx.DrawLine(new Pen(Ui.B(Ui.Playhead), 1), new Point(ph, 0), new Point(ph, Bounds.Height));
        foreach (var k in _keys)
        {
            var c = new Point(X(k.Frame), ShowSpeed ? Bounds.Height / 2 : Y(k.Value));
            var d = new StreamGeometry();
            using (var g = d.Open()) { g.BeginFigure(c + new Point(0, -6), true); g.LineTo(c + new Point(6, 0)); g.LineTo(c + new Point(0, 6)); g.LineTo(c + new Point(-6, 0)); g.EndFigure(true); }
            ctx.DrawGeometry(new SolidColorBrush(EasingColor(k.Easing)), new Pen(Brushes.White, k.Frame == _playhead ? 2 : 1), d);
        }
        var label = new FormattedText(ShowSpeed ? "speed" : $"{_range.Hi:0.#}", System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface(FontFamily.Default), 9, Ui.B(Ui.TextDim));
        ctx.DrawText(label, new Point(4, 2));
    }

    private int? HitKey(Point p)
    {
        for (var i = 0; i < _keys.Count; i++)
        {
            var c = new Point(X(_keys[i].Frame), ShowSpeed ? Bounds.Height / 2 : Y(_keys[i].Value));
            if (Math.Abs(c.X - p.X) <= 7 && Math.Abs(c.Y - p.Y) <= 8) return i;
        }
        return null;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        var p = e.GetPosition(this);
        var props = e.GetCurrentPoint(this).Properties;
        var hit = HitKey(p);
        if (props.IsRightButtonPressed && hit is { } ri) { ShowEasingMenu(ri); e.Handled = true; return; }
        if (!props.IsLeftButtonPressed) return;
        if (hit is { } i)
        {
            _drag = i;
            _dragStart = p;
            _dragOrigin = _keys[i];
            _gesture = Guid.NewGuid().ToString("N");
            e.Pointer.Capture(this);
        }
        else if (e.ClickCount >= 2)
        {
            var f = (long)Math.Round(FrameAt(p.X));
            Commit?.Invoke([new SetKeyframe(_clipId, _path, f, Math.Round(Current.At(f), 3), _keys.LastOrDefault(k => k.Frame <= f)?.Easing ?? Easing.Linear)], "Add keyframe", null);
        }
        else Seek?.Invoke((long)Math.Round(FrameAt(p.X)));
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_drag is not { } i || _dragOrigin is not { } origin) return;
        var p = e.GetPosition(this);
        var ordered = _keys.OrderBy(k => k.Frame).ToList();
        var index = ordered.IndexOf(_keys[i]);
        var lo = index > 0 ? ordered[index - 1].Frame + 1 : 0;
        var hi = index < ordered.Count - 1 ? ordered[index + 1].Frame - 1 : _length - 1;
        var frame = Math.Clamp((long)Math.Round(origin.Frame + (p.X - _dragStart.X) / Math.Max(1, Bounds.Width - 12) * (_length - 1)), lo, hi);
        var newValue = ShowSpeed ? origin.Value : Math.Clamp(Math.Round(origin.Value + ValueAt(p.Y) - ValueAt(_dragStart.Y), 3), _min, _max);
        if (e.KeyModifiers.HasFlag(KeyModifiers.Shift)) newValue = origin.Value; // Shift: retime only
        MoveKey(i, frame, newValue);
    }

    /// <summary>Moves keyframe <paramref name="index"/> to a frame and value (also used by tests).</summary>
    internal void MoveKey(int index, long frame, double newValue)
    {
        var current = _keys[index];
        if (current.Frame == frame && Math.Abs(current.Value - newValue) < 1e-9) return;
        if (_gesture.Length == 0) _gesture = Guid.NewGuid().ToString("N");
        var cmds = new List<EditCommand>();
        if (current.Frame != frame) cmds.Add(new RemoveKeyframe(_clipId, _path, current.Frame));
        cmds.Add(new SetKeyframe(_clipId, _path, frame, newValue, current.Easing));
        _keys[index] = current with { Frame = frame, Value = newValue };
        InvalidateVisual();
        Commit?.Invoke([.. cmds], "Move keyframe", _gesture);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_drag is null) return;
        _drag = null;
        _dragOrigin = null;
        _gesture = "";
        e.Pointer.Capture(null);
        GestureEnded?.Invoke();
    }

    private void ShowEasingMenu(int index)
    {
        var key = _keys[index];
        var menu = new ContextMenu();
        foreach (var easing in Enum.GetValues<Easing>())
        {
            var item = new MenuItem { Header = Describe(easing), Icon = CurveIcon(easing), FontWeight = easing == key.Easing ? FontWeight.SemiBold : FontWeight.Normal };
            item.Click += (_, _) => Commit?.Invoke([new SetKeyframe(_clipId, _path, key.Frame, key.Value, easing)], $"Easing: {easing}", null);
            menu.Items.Add(item);
        }
        menu.Items.Add(new Separator());
        var delete = new MenuItem { Header = "Delete keyframe" };
        delete.Click += (_, _) => Commit?.Invoke([new RemoveKeyframe(_clipId, _path, key.Frame)], "Delete keyframe", null);
        menu.Items.Add(delete);
        menu.Open(this);
    }

    internal static string Describe(Easing e) => e switch
    {
        Easing.Linear => "Linear — constant speed",
        Easing.EaseIn => "Ease In — starts slow, speeds up",
        Easing.EaseOut => "Ease Out — starts fast, slows down",
        Easing.EaseInOut => "Ease In-Out — smooth start and stop",
        _ => "None (hold) — no in-between motion, jumps at the next keyframe",
    };

    /// <summary>A small picture of the easing curve for menus.</summary>
    internal static Control CurveIcon(Easing e)
    {
        var geo = new StreamGeometry();
        using (var g = geo.Open())
        {
            g.BeginFigure(new Point(1, 15), false);
            for (var i = 1; i <= 16; i++)
            {
                var t = i / 16.0;
                var v = e == Easing.Hold ? (i < 16 ? 0 : 1) : AnimatedValue.Ease(e, t);
                g.LineTo(new Point(1 + t * 14, 15 - v * 14));
            }
        }
        return new Avalonia.Controls.Shapes.Path { Data = geo, Stroke = new SolidColorBrush(EasingColor(e)), StrokeThickness = 1.6, Width = 16, Height = 16 };
    }
}
