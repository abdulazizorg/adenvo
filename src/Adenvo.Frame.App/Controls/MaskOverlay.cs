using System.Collections.Immutable;
using Adenvo.Frame.Core.Commands;
using Adenvo.Frame.Core.Effects;
using Adenvo.Frame.Core.Model;
using Adenvo.Frame.Media.Compose;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;

namespace Adenvo.Frame.App.Controls;

/// <summary>
/// Program-monitor overlay for the selected clip or title: the transformed bounding box with corner handles
/// (uniform scale about the anchor), side handles (stretch width or height), rotation by the top handle or by dragging
/// just outside a corner, the anchor point, and mask outlines with draggable centres. Drag anywhere inside the box to move. Every drag issues the same SetParam commands as Effect Controls, merged into one
/// undo step; animated properties get a keyframe at the playhead.
/// </summary>
public sealed class MaskOverlay : Control, Avalonia.Rendering.ICustomHitTest
{
    /// <summary>
    /// Explicit hit test: the whole picture area, the handles and the rotate zones take the pointer; everywhere else
    /// falls through. (Avalonia hit-tests drawn geometry, and a transparent fill did not count, which left only the
    /// centre cross grabbable.)
    /// </summary>
    public bool HitTest(Point point)
    {
        if (_pen || _maskPen is not null) return true;
        if (Target() is not { } target) return false;
        var (clip, rel, fit) = target;
        var m = ClipToView(clip, rel, fit);
        var c = Corners(fit, m);
        if (PathHit(clip, fit, m, point) is not null) return true;
        return Inside(m, fit, point) || c.Any(k => Dist(k, point) <= RotateZone) || Dist(RotateHandle(c), point) <= Grab + 2
            || Sides(c).Any(k => Dist(k, point) <= Grab)
            || PinHandles(clip, rel, fit, m).Any(k => Dist(k, point) <= Grab + 3)
            || clip.Masks.Any(k => k.Shape != MaskShape.Path && Dist(new Point(EffectCatalog.MaskValue(k, "centerX", rel) / 100 * fit.Width, EffectCatalog.MaskValue(k, "centerY", rel) / 100 * fit.Height).Transform(m), point) <= Grab + 3);
    }

    private const double Grab = 9;
    /// <summary>Anchor target radius (px); smaller than a handle so it does not steal moves from the picture.</summary>
    private const double AnchorGrab = 7;
    /// <summary>The overlay extends this far beyond the frame so handles and the rotate zone work at the frame edges.</summary>
    internal const double Pad = 30;
    private readonly EditorSession _session;
    private readonly Dictionary<string, Size> _titleSizes = [];
    private string? _clipId;
    private long _frame;
    private Drag? _drag;

    private enum Kind { Move, Scale, Rotate, Mask, StretchX, StretchY, Pin, Anchor, Crop, PathVertex, PathIn, PathOut, PathMove }

    // ---- Path masks: drawing with the mask pen and editing vertices / Bézier handles in the monitor. ----
    /// <summary>Clip being drawn on with the mask pen (null = not drawing).</summary>
    private string? _maskPen;
    private readonly List<MaskPoint> _maskPenPoints = [];
    private int _maskPenDragging = -1;
    private ImmutableList<MaskPoint>? _dragPoints;
    public event Action? MaskPenChanged;
    internal bool MaskPenActive => _maskPen is not null;
    internal int MaskPenPointCount => _maskPenPoints.Count;

    /// <summary>Starts the mask pen on a clip: click adds a corner, click-drag a smooth point, clicking the first point (or Enter) closes it.</summary>
    public bool StartMaskPen(string clipId)
    {
        if (_session.Project.ActiveSequence.FindClip(clipId) is not { Track.Kind: TrackKind.Video } hit || hit.Track.Locked) { ErrorRaised?.Invoke("Select an unlocked video clip, title or shape first."); return false; }
        if (hit.Clip.Masks.Count >= 16) { ErrorRaised?.Invoke("A clip can have at most 16 masks."); return false; }
        _clipId = clipId;
        _maskPen = clipId;
        _maskPenPoints.Clear();
        _maskPenDragging = -1;
        IsHitTestVisible = true;
        Cursor = new Cursor(StandardCursorType.Cross);
        InvalidateVisual();
        MaskPenChanged?.Invoke();
        return true;
    }

    public void CancelMaskPen()
    {
        if (_maskPen is null) return;
        _maskPen = null;
        _maskPenPoints.Clear();
        Cursor = Cursor.Default;
        IsHitTestVisible = Target() is not null;
        InvalidateVisual();
        MaskPenChanged?.Invoke();
    }

    /// <summary>Closes the drawn path into a mask (needs three points). One undo step.</summary>
    public void FinishMaskPen()
    {
        if (_maskPen is not { } clipId) return;
        var points = _maskPenPoints.Select(Round).ToList();
        CancelMaskPen();
        if (points.Count < Mask.MinPathPoints) { ErrorRaised?.Invoke("A path mask needs at least three points."); return; }
        var r = _session.Engine.Execute("Add path mask", new AddMask(clipId, MaskShape.Path, points));
        if (!r.Success) ErrorRaised?.Invoke(r.ErrorSummary);
    }

    private static MaskPoint Round(MaskPoint p) =>
        new(Math.Round(p.X, 3), Math.Round(p.Y, 3), Math.Round(p.InX, 3), Math.Round(p.InY, 3), Math.Round(p.OutX, 3), Math.Round(p.OutY, 3));

    private static Point Px(double xPct, double yPct, Size fit) => new(xPct / 100 * fit.Width, yPct / 100 * fit.Height);

    /// <summary>The path mask element under the pointer: (mask, kind, vertex index).</summary>
    private (Mask Mask, Kind Kind, int Index)? PathHit(Clip clip, Size fit, Matrix m, Point p)
    {
        foreach (var mask in clip.Masks.Where(k => k.Shape == MaskShape.Path && k.Points is { Count: > 0 }))
        {
            var pts = mask.Points!;
            for (var i = 0; i < pts.Count; i++)
            {
                var v = pts[i];
                if (!v.IsCorner)
                {
                    if (Dist(Px(v.X + v.OutX, v.Y + v.OutY, fit).Transform(m), p) <= Grab - 2) return (mask, Kind.PathOut, i);
                    if (Dist(Px(v.X + v.InX, v.Y + v.InY, fit).Transform(m), p) <= Grab - 2) return (mask, Kind.PathIn, i);
                }
                if (Dist(Px(v.X, v.Y, fit).Transform(m), p) <= Grab - 1) return (mask, Kind.PathVertex, i);
            }
            if (Dist(Px(pts.Average(k => k.X), pts.Average(k => k.Y), fit).Transform(m), p) <= Grab) return (mask, Kind.PathMove, -1);
        }
        return null;
    }

    private static StreamGeometry PathGeometry(IReadOnlyList<MaskPoint> pts, Size fit, Matrix m, bool closed)
    {
        var g = new StreamGeometry();
        using var c = g.Open();
        Point V(double x, double y) => Px(x, y, fit).Transform(m);
        c.BeginFigure(V(pts[0].X, pts[0].Y), false);
        var n = closed ? pts.Count : pts.Count - 1;
        for (var i = 0; i < n; i++)
        {
            var a = pts[i];
            var b = pts[(i + 1) % pts.Count];
            if (a.OutX == 0 && a.OutY == 0 && b.InX == 0 && b.InY == 0) c.LineTo(V(b.X, b.Y));
            else c.CubicBezierTo(V(a.X + a.OutX, a.Y + a.OutY), V(b.X + b.InX, b.Y + b.InY), V(b.X, b.Y));
        }
        c.EndFigure(closed);
        return g;
    }

    private void DrawPathMask(DrawingContext ctx, IReadOnlyList<MaskPoint> pts, Size fit, Matrix m, bool closed, IBrush color)
    {
        if (pts.Count == 0) return;
        if (pts.Count > 1) ctx.DrawGeometry(null, new Pen(color, 1.6, new DashStyle([4, 3], 0)), PathGeometry(pts, fit, m, closed));
        var handlePen = new Pen(new SolidColorBrush(Colors.White, 0.7), 1);
        for (var i = 0; i < pts.Count; i++)
        {
            var v = pts[i];
            var at = Px(v.X, v.Y, fit).Transform(m);
            if (!v.IsCorner)
            {
                var o = Px(v.X + v.OutX, v.Y + v.OutY, fit).Transform(m);
                var ii = Px(v.X + v.InX, v.Y + v.InY, fit).Transform(m);
                ctx.DrawLine(handlePen, ii, o);
                ctx.DrawEllipse(Brushes.White, null, o, 3, 3);
                ctx.DrawEllipse(Brushes.White, null, ii, 3, 3);
            }
            ctx.DrawRectangle(i == 0 ? color : Brushes.White, new Pen(color, 1.2), new Rect(at.X - 4, at.Y - 4, 8, 8));
        }
        if (closed) ctx.DrawEllipse(Brushes.White, new Pen(color, 1.5), Px(pts.Average(k => k.X), pts.Average(k => k.Y), fit).Transform(m), 4.5, 4.5);
    }

    // ---- Crop mode: the side and corner handles edit the clip's Crop effect instead of stretching/scaling. ----
    private bool _crop;
    /// <summary>Crop edges as bit flags.</summary>
    private const int CropLeft = 1, CropRight = 2, CropTop = 4, CropBottom = 8;
    public event Action? CropModeChanged;

    /// <summary>While on, the handles crop the selected clip (its first Crop effect, added on the first drag).</summary>
    public bool CropMode
    {
        get => _crop;
        set { if (_crop == value) return; _crop = value; InvalidateVisual(); CropModeChanged?.Invoke(); }
    }

    /// <summary>
    /// Crop handles are exact only when no geometry-changing effect (Corner Pin, Drop Shadow) runs before the crop in the
    /// stack; otherwise the reason is returned and crop mode is not offered for that clip.
    /// </summary>
    internal string? CropUnavailableReason(Clip clip)
    {
        var cropIndex = clip.Effects.FindIndex(e => e.Type == "crop");
        var limit = cropIndex < 0 ? clip.Effects.Count : cropIndex;
        return clip.Effects.Take(limit).FirstOrDefault(e => e.Enabled && e.Type is "corner_pin" or "drop_shadow") is { } geo
            ? $"Crop handles are not available on this clip: {EffectCatalog.Find(geo.Type)!.Label} runs before Crop and changes the picture's shape. Edit Crop in Effect Controls."
            : null;
    }

    /// <summary>Crop rectangle in picture pixels (left, top, right, bottom) from the clip's first Crop effect.</summary>
    private static Rect CropRect(Clip clip, long rel, Size fit)
    {
        var fx = clip.Effects.FirstOrDefault(e => e.Type == "crop" && e.Enabled);
        double V(string n) => fx is null ? 0 : EffectCatalog.Value(fx, n, rel) / 100;
        return new Rect(new Point(V("left") * fit.Width, V("top") * fit.Height), new Point((1 - V("right")) * fit.Width, (1 - V("bottom")) * fit.Height));
    }

    /// <summary>Crop handles in view coordinates with their edge flags: 4 corners, then 4 side midpoints.</summary>
    private static (Point At, int Edges)[] CropHandles(Rect r, Matrix m) =>
    [
        (r.TopLeft.Transform(m), CropLeft | CropTop), (r.TopRight.Transform(m), CropRight | CropTop),
        (r.BottomRight.Transform(m), CropRight | CropBottom), (r.BottomLeft.Transform(m), CropLeft | CropBottom),
        (new Point(r.Center.X, r.Top).Transform(m), CropTop), (new Point(r.Right, r.Center.Y).Transform(m), CropRight),
        (new Point(r.Center.X, r.Bottom).Transform(m), CropBottom), (new Point(r.Left, r.Center.Y).Transform(m), CropLeft),
    ];

    /// <summary>
    /// New crop percentages when the given edges are dragged to picture point q. Each edge follows the pointer; it stops
    /// 1 % short of the opposite edge so the picture never disappears.
    /// </summary>
    internal static (double Left, double Right, double Top, double Bottom) CropFor(int edges, Point q, Size fit, (double Left, double Right, double Top, double Bottom) current)
    {
        var (l, r, t, b) = current;
        if ((edges & CropLeft) != 0) l = Math.Clamp(q.X / fit.Width * 100, 0, 99 - r);
        if ((edges & CropRight) != 0) r = Math.Clamp((fit.Width - q.X) / fit.Width * 100, 0, 99 - l);
        if ((edges & CropTop) != 0) t = Math.Clamp(q.Y / fit.Height * 100, 0, 99 - b);
        if ((edges & CropBottom) != 0) b = Math.Clamp((fit.Height - q.Y) / fit.Height * 100, 0, 99 - t);
        return (Math.Round(l, 2), Math.Round(r, 2), Math.Round(t, 2), Math.Round(b, 2));
    }
    private const double SnapPx = 8;
    private double? _guideX, _guideY; // sequence-pixel lines shown while a move snaps

    /// <summary>Where the corner-pin handles are: the pinned corners when the clip has Corner Pin, else the box corners.</summary>
    private static Point[] PinHandles(Clip clip, long rel, Size fit, Matrix m)
    {
        if (clip.Effects.FirstOrDefault(x => x.Type == "corner_pin" && x.Enabled) is not { } fx) return Corners(fit, m);
        return [.. Adenvo.Frame.Media.Compose.EffectProcessor.PinCorners(fx, rel, fit.Width, fit.Height).Select(k => new Point(k.X, k.Y).Transform(m))];
    }
    private const double RotateZone = 26; // px outside a corner where dragging rotates
    private sealed record Drag(Kind Kind, Point Start, string Gesture, double A, double B, string? MaskId = null, Matrix M0 = default, double C = 0, double D = 0, int Side = 0);
    /// <summary>Double-click on the clip toggles 3D mode: the corners then pin (perspective) instead of scaling.</summary>
    private bool _distort;
    /// <summary>Whether the last press dragged something; a quick second press after a drag is not a double-click.</summary>
    private bool _moved, _lastPressMoved;
    internal bool DistortMode => _distort;

    public event Action<string>? ErrorRaised;

    // ---- Pen tool: points in sequence pixels (frame top-left origin). ----
    private bool _pen;
    private readonly List<Point> _penPoints = [];
    private Point? _penHover;
    /// <summary>A pen shape was finished: its points (sequence pixels) and whether it is closed (filled).</summary>
    public event Action<IReadOnlyList<(double X, double Y)>, bool>? ShapeDrawn;

    /// <summary>While on, clicks in the monitor add pen points instead of editing the selected clip.</summary>
    public bool PenMode
    {
        get => _pen;
        set
        {
            _pen = value;
            _penPoints.Clear();
            _penHover = null;
            IsHitTestVisible = _pen || Target() is not null;
            Cursor = _pen ? new Cursor(StandardCursorType.Cross) : Cursor.Default;
            InvalidateVisual();
        }
    }

    internal int PenPointCount => _penPoints.Count;

    private Point ToSequence(Point view) => new((view.X - Pad) / ViewScale, (view.Y - Pad) / ViewScale);
    private Point ToView(Point seqPoint) => new(Pad + seqPoint.X * ViewScale, Pad + seqPoint.Y * ViewScale);

    /// <summary>Finishes the pen shape (Enter: open line; clicking the first point: closed). Needs two points (three to close).</summary>
    public void FinishPen(bool closed)
    {
        if (!_pen) return;
        var points = _penPoints.Select(p => (Math.Round(p.X, 1), Math.Round(p.Y, 1))).ToList();
        PenMode = false;
        if (closed && points.Count < 3) { ErrorRaised?.Invoke("A closed shape needs at least three points."); return; }
        if (points.Count < 2) { ErrorRaised?.Invoke("Click at least two points to draw a shape."); return; }
        ShapeDrawn?.Invoke(points, closed);
    }

    private void RenderPen(DrawingContext ctx)
    {
        var seq = _session.Project.ActiveSequence;
        var accent = new SolidColorBrush(Color.FromRgb(0xE8, 0xC5, 0x47));
        // Frame outline so it is clear where the shape lands.
        ctx.DrawRectangle(null, new Pen(accent, 1, new DashStyle([4, 4], 0)), new Rect(Pad, Pad, seq.Width * ViewScale, seq.Height * ViewScale));
        if (_penPoints.Count > 0)
        {
            var g = new StreamGeometry();
            using (var c = g.Open())
            {
                c.BeginFigure(ToView(_penPoints[0]), false);
                foreach (var p in _penPoints.Skip(1)) c.LineTo(ToView(p));
                if (_penHover is { } h) c.LineTo(h);
                c.EndFigure(false);
            }
            ctx.DrawGeometry(null, new Pen(accent, 2), g);
            for (var i = 0; i < _penPoints.Count; i++)
                ctx.DrawRectangle(i == 0 ? accent : Brushes.White, new Pen(accent, 1.2), new Rect(ToView(_penPoints[i]) - new Point(4, 4), new Size(8, 8)));
        }
        var hint = new FormattedText(_penPoints.Count == 0 ? "Pen: click to add points" : "Click the first point to close · Enter = open line · Esc = cancel",
            System.Globalization.CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, new Typeface(FontFamily.Default, FontStyle.Normal, FontWeight.SemiBold), 11, Brushes.Black);
        ctx.DrawRectangle(accent, null, new Rect(Pad + 6, Pad + 6, hint.Width + 10, hint.Height + 6), 3, 3);
        ctx.DrawText(hint, new Point(Pad + 11, Pad + 9));
    }

    public MaskOverlay(EditorSession session) => _session = session;

    public void Show(string? clipId, long frame)
    {
        if (_maskPen is not null && clipId != _maskPen) CancelMaskPen(); // selection moved to another clip
        _clipId = clipId;
        _frame = frame;
        IsHitTestVisible = _pen || Target() is not null;
        InvalidateVisual();
    }

    private (Clip Clip, long Rel, Size Fit)? Target()
    {
        var seq = _session.Project.ActiveSequence;
        if (_clipId is null || seq.FindClip(_clipId) is not { } hit || hit.Track.Kind != TrackKind.Video) return null;
        var clip = hit.Clip;
        if (_frame < clip.Start || _frame >= clip.End) return null;
        return PictureSize(clip) is { } size ? (clip, _frame - clip.Start, size) : null;
    }

    /// <summary>The clip's untransformed picture in sequence pixels: the decoder's fitted size, or the title/shape layer.</summary>
    internal Size? PictureSize(Clip clip)
    {
        var seq = _session.Project.ActiveSequence;
        if (clip.IsTitle)
        {
            var key = System.Text.Json.JsonSerializer.Serialize(clip.Title) + seq.Width;
            if (!_titleSizes.TryGetValue(key, out var size))
            {
                var layer = TitleRenderer.Render(clip, seq, seq.Width);
                _titleSizes[key] = size = new Size(layer.Size.Width, layer.Size.Height);
            }
            return size;
        }
        if (_session.Project.FindMedia(clip.MediaId) is not { HasVideo: true } media) return null;
        var fit = FitSize.For(media, seq.Width, seq.Height);
        return new Size(fit.Width, fit.Height);
    }

    /// <summary>
    /// Fit (whole picture visible) or Fill (frame covered) for a clip, see <see cref="TransformFit"/>: rotation and anchor
    /// kept, stretch reset, centred. One undo step; animated properties get a keyframe at the playhead (as monitor drags do).
    /// </summary>
    internal EditResult? FitClip(string clipId, long playhead, bool fill)
    {
        var seq = _session.Project.ActiveSequence;
        if (seq.FindClip(clipId) is not { } hit || hit.Track.Kind != TrackKind.Video) { ErrorRaised?.Invoke("Select a video clip, title or shape first."); return null; }
        var clip = hit.Clip;
        if (PictureSize(clip) is not { } size) { ErrorRaised?.Invoke("This clip has no picture to fit."); return null; }
        var rel = Math.Clamp(playhead - clip.Start, 0, clip.Length - 1);
        var t = clip.Transform;
        var (scale, px, py) = TransformFit.Compute(size.Width, size.Height, seq.Width, seq.Height, t.Rotation.At(rel), t.AnchorX.At(rel), t.AnchorY.At(rel), fill);
        long? At(AnimatedValue v) => v.IsAnimated ? rel : null;
        var r = _session.Execute(new EditRequest
        {
            Label = fill ? "Fill frame" : "Fit to frame",
            Commands =
            [
                new SetParam(clip.Id, "transform.scale", Math.Round(scale, 2), At(t.Scale)),
                new SetParam(clip.Id, "transform.scaleWidth", 100, At(t.ScaleWidth)),
                new SetParam(clip.Id, "transform.scaleHeight", 100, At(t.ScaleHeight)),
                new SetParam(clip.Id, "transform.positionX", Math.Round(px, 2), At(t.PositionX)),
                new SetParam(clip.Id, "transform.positionY", Math.Round(py, 2), At(t.PositionY)),
            ],
        });
        if (!r.Success) ErrorRaised?.Invoke(r.ErrorSummary);
        InvalidateVisual();
        return r;
    }

    private double ViewScale => Math.Max(1e-6, Bounds.Width - 2 * Pad) / _session.Project.ActiveSequence.Width;

    /// <summary>Clip-picture pixels (at sequence size) to overlay coordinates — the compositor's transform.</summary>
    private Matrix ClipToView(Clip clip, long rel, Size fit)
    {
        var seq = _session.Project.ActiveSequence;
        var t = clip.Transform;
        var ax = t.AnchorX.At(rel) / 100 * fit.Width;
        var ay = t.AnchorY.At(rel) / 100 * fit.Height;
        var s = t.Scale.At(rel) / 100;
        return Matrix.CreateTranslation(-ax, -ay)
            * Matrix.CreateScale(s * t.ScaleWidth.At(rel) / 100, s * t.ScaleHeight.At(rel) / 100)
            * Matrix.CreateRotation(t.Rotation.At(rel) * Math.PI / 180)
            * Matrix.CreateTranslation(seq.Width / 2.0 + t.PositionX.At(rel) + ax - fit.Width / 2, seq.Height / 2.0 + t.PositionY.At(rel) + ay - fit.Height / 2)
            * Matrix.CreateScale(ViewScale, ViewScale)
            * Matrix.CreateTranslation(Pad, Pad);
    }

    private static Point[] Corners(Size fit, Matrix m) =>
        [new Point(0, 0).Transform(m), new Point(fit.Width, 0).Transform(m), new Point(fit.Width, fit.Height).Transform(m), new Point(0, fit.Height).Transform(m)];

    /// <summary>Side midpoints: top, right, bottom, left.</summary>
    private static Point[] Sides(Point[] c) =>
        [Mid(c[0], c[1]), Mid(c[1], c[2]), Mid(c[2], c[3]), Mid(c[3], c[0])];

    private static Point Mid(Point a, Point b) => new((a.X + b.X) / 2, (a.Y + b.Y) / 2);

    private static bool Inside(Matrix m, Size fit, Point p) =>
        m.TryInvert(out var inv) && p.Transform(inv) is var q && q.X >= 0 && q.Y >= 0 && q.X <= fit.Width && q.Y <= fit.Height;

    private static bool InRotateZone(Point[] c, Matrix m, Size fit, Point p) =>
        !Inside(m, fit, p) && c.Any(k => Dist(k, p) is > Grab and <= RotateZone);

    private static Point RotateHandle(Point[] c)
    {
        var topMid = new Point((c[0].X + c[1].X) / 2, (c[0].Y + c[1].Y) / 2);
        var center = new Point((c[0].X + c[2].X) / 2, (c[0].Y + c[2].Y) / 2);
        var dir = topMid - center;
        var len = Math.Max(1, Math.Sqrt(dir.X * dir.X + dir.Y * dir.Y));
        return topMid + new Point(dir.X / len * 26, dir.Y / len * 26);
    }

    public override void Render(DrawingContext ctx)
    {
        if (_pen) { RenderPen(ctx); return; }
        if (Target() is not { } target) return;
        var (clip, rel, fit) = target;
        var m = ClipToView(clip, rel, fit);
        if (_maskPen is not null)
        {
            var box0 = new StreamGeometry();
            var c0 = Corners(fit, m);
            using (var g = box0.Open()) { g.BeginFigure(c0[0], false); g.LineTo(c0[1]); g.LineTo(c0[2]); g.LineTo(c0[3]); g.EndFigure(true); }
            ctx.DrawGeometry(null, new Pen(Ui.B(Ui.Accent), 1), box0);
            DrawPathMask(ctx, _maskPenPoints, fit, m, closed: false, Ui.B(Ui.Playhead));
            var hint = new FormattedText(_maskPenPoints.Count == 0 ? "Mask pen: click to add points, drag for a curve" : "Click the first point (or Enter) to close · Esc = cancel",
                System.Globalization.CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, new Typeface(FontFamily.Default, FontStyle.Normal, FontWeight.SemiBold), 11, Brushes.White);
            var at0 = new Point(Math.Min(c0[0].X, c0[3].X) + 2, Math.Min(c0[0].Y, c0[1].Y) - 22);
            ctx.DrawRectangle(new SolidColorBrush(Color.FromArgb(0xD8, 0xC0, 0x30, 0x4C)), null, new Rect(at0.X - 4, at0.Y - 2, hint.Width + 8, hint.Height + 4), 3, 3);
            ctx.DrawText(hint, at0);
            return;
        }
        var c = Corners(fit, m);
        var accent = Ui.B(Ui.Accent);
        var box = new StreamGeometry();
        using (var g = box.Open()) { g.BeginFigure(c[0], false); g.LineTo(c[1]); g.LineTo(c[2]); g.LineTo(c[3]); g.EndFigure(true); }
        ctx.DrawGeometry(null, new Pen(accent, 1.2), box);
        var rot = RotateHandle(c);
        ctx.DrawLine(new Pen(accent, 1), new Point((c[0].X + c[1].X) / 2, (c[0].Y + c[1].Y) / 2), rot);
        ctx.DrawEllipse(Ui.B(Ui.Panel), new Pen(accent, 1.5), rot, 5, 5);

        if (_crop && CropUnavailableReason(clip) is null)
        {
            // Crop mode: the visible (cropped) area with its own handles.
            var cr = CropRect(clip, rel, fit);
            var cg = new StreamGeometry();
            var cc = new[] { cr.TopLeft.Transform(m), cr.TopRight.Transform(m), cr.BottomRight.Transform(m), cr.BottomLeft.Transform(m) };
            using (var g = cg.Open()) { g.BeginFigure(cc[0], false); g.LineTo(cc[1]); g.LineTo(cc[2]); g.LineTo(cc[3]); g.EndFigure(true); }
            var cropPen = new Pen(new SolidColorBrush(Color.FromRgb(0x43, 0xB9, 0x8B)), 1.6);
            ctx.DrawGeometry(null, cropPen, cg);
            foreach (var (h, _) in CropHandles(cr, m)) ctx.DrawRectangle(Brushes.White, cropPen, new Rect(h.X - 4.5, h.Y - 4.5, 9, 9));
            var label = new FormattedText("Crop · drag the green handles", System.Globalization.CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, new Typeface(FontFamily.Default, FontStyle.Normal, FontWeight.SemiBold), 11, Brushes.White);
            var at = new Point(Math.Min(cc[0].X, cc[3].X) + 2, Math.Min(cc[0].Y, cc[1].Y) - 22);
            ctx.DrawRectangle(new SolidColorBrush(Color.FromArgb(0xD8, 0x2E, 0x8F, 0x6B)), null, new Rect(at.X - 4, at.Y - 2, label.Width + 8, label.Height + 4), 3, 3);
            ctx.DrawText(label, at);
        }
        else
        {
            foreach (var p in c) ctx.DrawRectangle(Brushes.White, new Pen(accent, 1.2), new Rect(p.X - 4.5, p.Y - 4.5, 9, 9));
            foreach (var p in Sides(c)) ctx.DrawRectangle(Ui.B(Ui.Accent), new Pen(Brushes.White, 1), new Rect(p.X - 3.5, p.Y - 3.5, 7, 7));
        }
        // Anchor point: a circled cross; Ctrl + drag moves the pivot without moving the picture.
        var anchor = new Point(clip.Transform.AnchorX.At(rel) / 100 * fit.Width, clip.Transform.AnchorY.At(rel) / 100 * fit.Height).Transform(m);
        var anchorPen = new Pen(_drag is { Kind: Kind.Anchor } ? Brushes.White : accent, 1.4);
        ctx.DrawEllipse(null, anchorPen, anchor, 5, 5);
        ctx.DrawLine(anchorPen, anchor - new Point(9, 0), anchor + new Point(9, 0));
        ctx.DrawLine(anchorPen, anchor - new Point(0, 9), anchor + new Point(0, 9));

        if (_distort)
        {
            // 3D mode badge at the top-left corner.
            var text = new FormattedText("3D · corners pin  (double-click to exit)", System.Globalization.CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, new Typeface(FontFamily.Default, FontStyle.Normal, FontWeight.SemiBold), 11, Brushes.White);
            var at = new Point(Math.Min(c[0].X, c[3].X) + 2, Math.Min(c[0].Y, c[1].Y) - 22);
            ctx.DrawRectangle(new SolidColorBrush(Color.FromArgb(0xD8, 0xF2, 0xA6, 0x3B)), null, new Rect(at.X - 4, at.Y - 2, text.Width + 8, text.Height + 4), 3, 3);
            ctx.DrawText(text, at);
        }
        if (_distort || clip.Effects.Any(x => x.Type == "corner_pin" && x.Enabled))
        {
            // The pinned picture's outline with its own orange handles (Ctrl + drag moves them).
            var pins = PinHandles(clip, rel, fit, m);
            var quad = new StreamGeometry();
            using (var g = quad.Open()) { g.BeginFigure(pins[0], false); g.LineTo(pins[1]); g.LineTo(pins[2]); g.LineTo(pins[3]); g.EndFigure(true); }
            var orange = new SolidColorBrush(Color.FromRgb(0xF2, 0xA6, 0x3B));
            ctx.DrawGeometry(null, new Pen(orange, 1.4, new DashStyle([5, 3], 0)), quad);
            foreach (var p in pins) ctx.DrawEllipse(orange, new Pen(Brushes.White, 1.2), p, 5, 5);
        }
        if (_drag is { Kind: Kind.Move })
        {
            // Snap guides: magenta lines where the clip lined up with the frame centre or edges.
            var s = ViewScale;
            var guide = new Pen(new SolidColorBrush(Color.FromRgb(0xFF, 0x3D, 0xB8)), 1.2);
            var seq = _session.Project.ActiveSequence;
            if (_guideX is { } gx) ctx.DrawLine(guide, new Point(Pad + gx * s, Pad), new Point(Pad + gx * s, Pad + seq.Height * s));
            if (_guideY is { } gy) ctx.DrawLine(guide, new Point(Pad, Pad + gy * s), new Point(Pad + seq.Width * s, Pad + gy * s));
        }

        foreach (var mask in clip.Masks.Where(k => k.Shape == MaskShape.Path && k.Points is { Count: > 0 }))
            DrawPathMask(ctx, mask.Points!, fit, m, closed: true, Ui.B(Ui.Playhead));
        foreach (var mask in clip.Masks.Where(k => k.Shape != MaskShape.Path))
        {
            double P(string n) => EffectCatalog.MaskValue(mask, n, rel);
            var cx = P("centerX") / 100 * fit.Width;
            var cy = P("centerY") / 100 * fit.Height;
            var w = P("width") / 100 * fit.Width;
            var h = P("height") / 100 * fit.Height;
            var shape = mask.Shape == MaskShape.Ellipse ? (Geometry)new EllipseGeometry(new Rect(-w / 2, -h / 2, w, h)) : new RectangleGeometry(new Rect(-w / 2, -h / 2, w, h));
            var local = Matrix.CreateRotation(P("rotation") * Math.PI / 180) * Matrix.CreateTranslation(cx, cy) * m;
            using (ctx.PushTransform(local))
            {
                var scale = Math.Sqrt(Math.Abs(local.M11 * local.M22 - local.M12 * local.M21));
                ctx.DrawGeometry(null, new Pen(Ui.B(Ui.Playhead), 1.5 / Math.Max(1e-6, scale), new DashStyle([4, 3], 0)), shape);
            }
            ctx.DrawEllipse(Brushes.White, new Pen(Ui.B(Ui.Playhead), 1.5), new Point(cx, cy).Transform(m), 4.5, 4.5);
        }
    }

    private static double Dist(Point a, Point b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (_pen)
        {
            e.Handled = true;
            if (e.GetCurrentPoint(this).Properties.IsRightButtonPressed) { FinishPen(false); return; }
            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
            var at = e.GetPosition(this);
            if (_penPoints.Count >= 3 && Dist(ToView(_penPoints[0]), at) <= Grab) { FinishPen(true); return; }
            if (e.ClickCount >= 2 && _penPoints.Count >= 2) { FinishPen(false); return; }
            _penPoints.Add(ToSequence(at));
            InvalidateVisual();
            return;
        }
        if (Target() is not { } target || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            if (_maskPen is not null) e.Handled = true;
            return;
        }
        var (clip, rel, fit) = target;
        var p = e.GetPosition(this);
        var m = ClipToView(clip, rel, fit);
        if (_maskPen is not null)
        {
            e.Handled = true;
            if (_maskPenPoints.Count >= Mask.MinPathPoints && Dist(Px(_maskPenPoints[0].X, _maskPenPoints[0].Y, fit).Transform(m), p) <= Grab) { FinishMaskPen(); return; }
            if (!m.TryInvert(out var invPen)) return;
            var q = p.Transform(invPen);
            _maskPenPoints.Add(new MaskPoint(q.X / fit.Width * 100, q.Y / fit.Height * 100));
            _maskPenDragging = _maskPenPoints.Count - 1;
            e.Pointer.Capture(this);
            InvalidateVisual();
            return;
        }
        if (!_distort && PathHit(clip, fit, m, e.GetPosition(this)) is { } ph)
        {
            _dragPoints = ph.Mask.Points;
            _drag = new Drag(ph.Kind, p, Guid.NewGuid().ToString("N"), ph.Index, 0, ph.Mask.Id, M0: m);
            e.Pointer.Capture(this);
            e.Handled = true;
            return;
        }
        var c = Corners(fit, m);
        var t = clip.Transform;
        var gesture = Guid.NewGuid().ToString("N");
        var mask = clip.Masks.FirstOrDefault(k => k.Shape != MaskShape.Path && Dist(new Point(EffectCatalog.MaskValue(k, "centerX", rel) / 100 * fit.Width, EffectCatalog.MaskValue(k, "centerY", rel) / 100 * fit.Height).Transform(m), p) <= Grab + 3);
        _moved = false;
        if (e.ClickCount == 2 && !_lastPressMoved && mask is null && Inside(m, fit, p))
        {
            // Double-click toggles 3D mode: corners pin the picture in perspective without holding Ctrl.
            _distort = !_distort;
            _drag = null;
            InvalidateVisual();
            e.Handled = true;
            return;
        }
        if (mask is not null)
            _drag = new Drag(Kind.Mask, p, gesture, EffectCatalog.MaskValue(mask, "centerX", rel), EffectCatalog.MaskValue(mask, "centerY", rel), mask.Id);
        // Ctrl + drag on the anchor moves the pivot (a plain drag at the centre still moves the clip, as before).
        else if (!_distort && e.KeyModifiers.HasFlag(KeyModifiers.Control) && Dist(new Point(t.AnchorX.At(rel) / 100 * fit.Width, t.AnchorY.At(rel) / 100 * fit.Height).Transform(m), p) <= AnchorGrab)
            _drag = new Drag(Kind.Anchor, p, gesture, t.AnchorX.At(rel), t.AnchorY.At(rel), M0: m, C: t.PositionX.At(rel), D: t.PositionY.At(rel));
        else if (_crop && !_distort && CropUnavailableReason(clip) is null && CropHandles(CropRect(clip, rel, fit), m) is var ch && Array.FindIndex(ch, k => Dist(k.At, p) <= Grab) is var ci and >= 0)
            _drag = new Drag(Kind.Crop, p, gesture, 0, 0, M0: m, Side: ch[ci].Edges);
        else if ((_distort || e.KeyModifiers.HasFlag(KeyModifiers.Control)) && PinHandles(clip, rel, fit, m) is var pins && Array.FindIndex(pins, k => Dist(k, p) <= Grab + 3) is var corner and >= 0)
            _drag = new Drag(Kind.Pin, p, gesture, corner, 0);
        else if (Dist(RotateHandle(c), p) <= Grab + 2 || InRotateZone(c, m, fit, p))
            _drag = new Drag(Kind.Rotate, p, gesture, t.Rotation.At(rel), 0);
        else if (!_crop && c.Any(k => Dist(k, p) <= Grab))
            _drag = new Drag(Kind.Scale, p, gesture, t.Scale.At(rel), 0);
        else if (!_crop && Sides(c) is var sides && Array.FindIndex(sides, k => Dist(k, p) <= Grab) is var side and >= 0)
            _drag = new Drag(side % 2 == 1 ? Kind.StretchX : Kind.StretchY, p, gesture, side % 2 == 1 ? t.ScaleWidth.At(rel) : t.ScaleHeight.At(rel), t.Scale.At(rel),
                M0: m, C: t.PositionX.At(rel), D: t.PositionY.At(rel), Side: side);
        else if (Inside(m, fit, p))
            _drag = new Drag(Kind.Move, p, gesture, t.PositionX.At(rel), t.PositionY.At(rel));
        else return;
        e.Pointer.Capture(this);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var p = e.GetPosition(this);
        if (_pen) { _penHover = p; InvalidateVisual(); return; }
        if (_maskPen is not null)
        {
            if (_maskPenDragging >= 0 && Target() is { } pt && ClipToView(pt.Clip, pt.Rel, pt.Fit).TryInvert(out var invPen))
            {
                // Dragging while placing a point pulls out symmetric Bézier handles (a smooth point).
                var q = p.Transform(invPen);
                var v = _maskPenPoints[_maskPenDragging];
                var ox = q.X / pt.Fit.Width * 100 - v.X;
                var oy = q.Y / pt.Fit.Height * 100 - v.Y;
                var far = Math.Abs(ox) * pt.Fit.Width / 100 + Math.Abs(oy) * pt.Fit.Height / 100 > 3;
                _maskPenPoints[_maskPenDragging] = far ? v with { OutX = ox, OutY = oy, InX = -ox, InY = -oy } : v with { OutX = 0, OutY = 0, InX = 0, InY = 0 };
                InvalidateVisual();
            }
            return;
        }
        if (_drag is not { } d)
        {
            Cursor = HoverCursor(p, e.KeyModifiers);
            return;
        }
        if (Target() is not { } target) return;
        var (clip, rel, fit) = target;
        var t = clip.Transform;
        var m = ClipToView(clip, rel, fit);
        var anchor = new Point(t.AnchorX.At(rel) / 100 * fit.Width, t.AnchorY.At(rel) / 100 * fit.Height).Transform(m);
        long? At(AnimatedValue v) => v.IsAnimated ? rel : null;
        List<EditCommand> cmds;
        string label;
        switch (d.Kind)
        {
            case Kind.Move:
            {
                var dx = (p.X - d.Start.X) / ViewScale;
                var dy = (p.Y - d.Start.Y) / ViewScale;
                if (e.KeyModifiers.HasFlag(KeyModifiers.Shift)) { if (Math.Abs(dx) > Math.Abs(dy)) dy = 0; else dx = 0; } // constrain axis
                var nx = d.A + dx;
                var ny = d.B + dy;
                // Snapping (Alt turns it off): the clip's centre to the frame centre, its edges to the frame edges.
                _guideX = _guideY = null;
                if (!e.KeyModifiers.HasFlag(KeyModifiers.Alt))
                {
                    var seq = _session.Project.ActiveSequence;
                    var tol = SnapPx / ViewScale;
                    var hw = fit.Width * t.Scale.At(rel) / 100 * t.ScaleWidth.At(rel) / 100 / 2;
                    var hh = fit.Height * t.Scale.At(rel) / 100 * t.ScaleHeight.At(rel) / 100 / 2;
                    var unrotated = Math.Abs(t.Rotation.At(rel) % 360) < 0.01;
                    double? SnapAxis(double v, double half, double size, out double? guide)
                    {
                        guide = null;
                        if (Math.Abs(v) <= tol) { guide = size / 2; return 0; }
                        if (!unrotated) return null;
                        if (Math.Abs(v - half + size / 2) <= tol) { guide = 0; return half - size / 2; }          // left/top edge to frame edge
                        if (Math.Abs(v + half - size / 2) <= tol) { guide = size; return size / 2 - half; }       // right/bottom edge to frame edge
                        return null;
                    }
                    if (SnapAxis(nx, hw, seq.Width, out var gx) is { } sx) { nx = sx; _guideX = gx; }
                    if (SnapAxis(ny, hh, seq.Height, out var gy) is { } sy) { ny = sy; _guideY = gy; }
                }
                cmds = [new SetParam(clip.Id, "transform.positionX", Math.Round(nx, 1), At(t.PositionX)), new SetParam(clip.Id, "transform.positionY", Math.Round(ny, 1), At(t.PositionY))];
                label = "Move clip in monitor";
                InvalidateVisual();
                break;
            }
            case Kind.Pin:
            {
                // Corner pin: the dragged corner follows the pointer in the clip's own picture space.
                if (!m.TryInvert(out var invPin)) return;
                var q = p.Transform(invPin);
                var corner = (int)d.A;
                var (ox, oy) = corner switch { 0 => (0.0, 0.0), 1 => (fit.Width, 0.0), 2 => (fit.Width, fit.Height), _ => (0.0, fit.Height) };
                var names = corner switch { 0 => ("tlX", "tlY"), 1 => ("trX", "trY"), 2 => ("brX", "brY"), _ => ("blX", "blY") };
                var fx = clip.Effects.FirstOrDefault(x => x.Type == "corner_pin");
                if (fx is null)
                {
                    var add = _session.Engine.Execute(new EditRequest { Label = "Corner pin in monitor", Commands = [new AddEffect(clip.Id, "corner_pin")], MergeKey = d.Gesture });
                    if (!add.Success) { ErrorRaised?.Invoke(add.ErrorSummary); return; }
                    fx = _session.Project.ActiveSequence.FindClip(clip.Id)!.Value.Clip.Effects.First(x => x.Type == "corner_pin");
                }
                var defs = EffectCatalog.Find("corner_pin")!;
                double Clamp(string n, double v) => Math.Clamp(Math.Round(v, 2), defs.Param(n)!.Min, defs.Param(n)!.Max);
                long? FxAt(string n) => fx.Params.GetValueOrDefault(n)?.IsAnimated == true ? rel : null;
                cmds =
                [
                    new SetParam(clip.Id, $"effect.{fx.Id}.{names.Item1}", Clamp(names.Item1, (q.X - ox) / fit.Width * 100), FxAt(names.Item1)),
                    new SetParam(clip.Id, $"effect.{fx.Id}.{names.Item2}", Clamp(names.Item2, (q.Y - oy) / fit.Height * 100), FxAt(names.Item2)),
                ];
                label = "Corner pin in monitor";
                break;
            }
            case Kind.Scale:
                var ratio = Dist(anchor, p) / Math.Max(1, Dist(anchor, d.Start));
                var scaled = Math.Round(Math.Clamp(d.A * ratio, 1, 2000), 1);
                if (!e.KeyModifiers.HasFlag(KeyModifiers.Alt)) scaled = SnapHundred(scaled);
                cmds = [new SetParam(clip.Id, "transform.scale", scaled, At(t.Scale))];
                label = "Scale clip in monitor";
                break;
            case Kind.StretchX:
            case Kind.StretchY:
            {
                // Measured in the clip's own picture space as it was when the drag began.
                if (!d.M0.TryInvert(out var inv2)) return;
                var horizontal = d.Kind == Kind.StretchX;
                var symmetric = e.KeyModifiers.HasFlag(KeyModifiers.Control);
                var stretched = StretchFor(d, inv2.Transform(p), inv2.Transform(d.Start), fit, AnchorOf(t, rel, fit), symmetric);
                if (stretched is not { } sv) return;
                if (!e.KeyModifiers.HasFlag(KeyModifiers.Alt)) sv = SnapHundred(sv);
                var name = horizontal ? "scaleWidth" : "scaleHeight";
                cmds = [new SetParam(clip.Id, $"transform.{name}", sv, At(horizontal ? t.ScaleWidth : t.ScaleHeight))];
                if (!symmetric)
                {
                    // One side moves; the opposite edge stays where it was (position compensates).
                    var (px, py) = OneSidedPosition(d, sv, fit, AnchorOf(t, rel, fit), t.Rotation.At(rel));
                    cmds.Add(new SetParam(clip.Id, "transform.positionX", Math.Round(px, 2), At(t.PositionX)));
                    cmds.Add(new SetParam(clip.Id, "transform.positionY", Math.Round(py, 2), At(t.PositionY)));
                }
                label = horizontal ? "Stretch width in monitor" : "Stretch height in monitor";
                break;
            }
            case Kind.PathVertex:
            case Kind.PathIn:
            case Kind.PathOut:
            case Kind.PathMove:
            {
                if (!d.M0.TryInvert(out var invP) || _dragPoints is not { } pts0 || clip.Masks.Find(x => x.Id == d.MaskId) is not { } pm) return;
                var q0 = d.Start.Transform(invP);
                var q1 = p.Transform(invP);
                var dx = (q1.X - q0.X) / fit.Width * 100;
                var dy = (q1.Y - q0.Y) / fit.Height * 100;
                var i = (int)d.A;
                var pts = pts0;
                switch (d.Kind)
                {
                    case Kind.PathVertex: pts = pts.SetItem(i, pts0[i] with { X = pts0[i].X + dx, Y = pts0[i].Y + dy }); break;
                    case Kind.PathMove: pts = [.. pts0.Select(k => k with { X = k.X + dx, Y = k.Y + dy })]; break;
                    default:
                    {
                        // Handles stay symmetric (smooth point) unless Alt breaks them apart.
                        var v = pts0[i];
                        var (hx, hy) = d.Kind == Kind.PathOut ? (v.OutX + dx, v.OutY + dy) : (v.InX + dx, v.InY + dy);
                        var broken = e.KeyModifiers.HasFlag(KeyModifiers.Alt);
                        pts = pts.SetItem(i, d.Kind == Kind.PathOut
                            ? v with { OutX = hx, OutY = hy, InX = broken ? v.InX : -hx, InY = broken ? v.InY : -hy }
                            : v with { InX = hx, InY = hy, OutX = broken ? v.OutX : -hx, OutY = broken ? v.OutY : -hy });
                        break;
                    }
                }
                cmds = [new SetMaskPoints(clip.Id, pm.Id, [.. pts.Select(Round)])];
                label = d.Kind == Kind.PathMove ? "Move path mask" : "Edit path mask";
                InvalidateVisual();
                break;
            }
            case Kind.Anchor:
            {
                // The pivot follows the pointer in picture space; position compensates so the picture stays put.
                if (!d.M0.TryInvert(out var invA)) return;
                var q = p.Transform(invA);
                if (!e.KeyModifiers.HasFlag(KeyModifiers.Alt))
                {
                    // Snap to the centre, corners and edge midpoints (screen-space threshold).
                    foreach (var fxp in new[] { 0.0, 0.5, 1.0 })
                        foreach (var fyp in new[] { 0.0, 0.5, 1.0 })
                        {
                            var spot = new Point(fxp * fit.Width, fyp * fit.Height);
                            if (Dist(spot.Transform(d.M0), p) <= SnapPx) { q = spot; goto snapped; }
                        }
                    snapped:;
                }
                var oldA = (d.A / 100 * fit.Width, d.B / 100 * fit.Height);
                var (dx, dy) = TransformFit.AnchorCompensation(oldA, (q.X, q.Y), t.Scale.At(rel), t.ScaleWidth.At(rel), t.ScaleHeight.At(rel), t.Rotation.At(rel));
                double Pct(double v) => Math.Clamp(Math.Round(v, 2), -200, 300);
                cmds =
                [
                    new SetParam(clip.Id, "transform.anchorX", Pct(q.X / fit.Width * 100), At(t.AnchorX)),
                    new SetParam(clip.Id, "transform.anchorY", Pct(q.Y / fit.Height * 100), At(t.AnchorY)),
                    new SetParam(clip.Id, "transform.positionX", Math.Round(d.C + dx, 3), At(t.PositionX)),
                    new SetParam(clip.Id, "transform.positionY", Math.Round(d.D + dy, 3), At(t.PositionY)),
                ];
                label = "Move anchor point";
                InvalidateVisual();
                break;
            }
            case Kind.Crop:
            {
                if (!d.M0.TryInvert(out var invC)) return;
                var q = p.Transform(invC);
                var fx = clip.Effects.FirstOrDefault(x => x.Type == "crop");
                if (fx is null)
                {
                    var add = _session.Engine.Execute(new EditRequest { Label = "Crop in monitor", Commands = [new AddEffect(clip.Id, "crop")], MergeKey = d.Gesture });
                    if (!add.Success) { ErrorRaised?.Invoke(add.ErrorSummary); return; }
                    fx = _session.Project.ActiveSequence.FindClip(clip.Id)!.Value.Clip.Effects.First(x => x.Type == "crop");
                }
                double V(string n) => EffectCatalog.Value(fx, n, rel);
                var (cl, cr, ct, cb) = CropFor(d.Side, q, fit, (V("left"), V("right"), V("top"), V("bottom")));
                long? CAt(string n) => fx.Params.GetValueOrDefault(n)?.IsAnimated == true ? rel : null;
                cmds = [];
                if ((d.Side & CropLeft) != 0) cmds.Add(new SetParam(clip.Id, $"effect.{fx.Id}.left", cl, CAt("left")));
                if ((d.Side & CropRight) != 0) cmds.Add(new SetParam(clip.Id, $"effect.{fx.Id}.right", cr, CAt("right")));
                if ((d.Side & CropTop) != 0) cmds.Add(new SetParam(clip.Id, $"effect.{fx.Id}.top", ct, CAt("top")));
                if ((d.Side & CropBottom) != 0) cmds.Add(new SetParam(clip.Id, $"effect.{fx.Id}.bottom", cb, CAt("bottom")));
                label = "Crop in monitor";
                break;
            }
            case Kind.Rotate:
                var a0 = Math.Atan2(d.Start.Y - anchor.Y, d.Start.X - anchor.X);
                var a1 = Math.Atan2(p.Y - anchor.Y, p.X - anchor.X);
                var deg = d.A + (a1 - a0) * 180 / Math.PI;
                if (e.KeyModifiers.HasFlag(KeyModifiers.Shift)) deg = Math.Round(deg / 15) * 15; // snap to 15°
                cmds = [new SetParam(clip.Id, "transform.rotation", Math.Round(Math.Clamp(deg, -3600, 3600), 1), At(t.Rotation))];
                label = "Rotate clip in monitor";
                break;
            default:
                if (!m.TryInvert(out var inv) || clip.Masks.Find(x => x.Id == d.MaskId) is not { } mask) return;
                var a = d.Start.Transform(inv);
                var b = p.Transform(inv);
                long? MAt(string n) => mask.Params.TryGetValue(n, out var v) && v.IsAnimated ? rel : null;
                cmds =
                [
                    new SetParam(clip.Id, $"mask.{mask.Id}.centerX", Math.Round(Math.Clamp(d.A + (b.X - a.X) / fit.Width * 100, -100, 200), 2), MAt("centerX")),
                    new SetParam(clip.Id, $"mask.{mask.Id}.centerY", Math.Round(Math.Clamp(d.B + (b.Y - a.Y) / fit.Height * 100, -100, 200), 2), MAt("centerY")),
                ];
                label = "Move mask";
                break;
        }
        _moved = true;
        var r = _session.Execute(new EditRequest { Label = label, Commands = cmds, MergeKey = d.Gesture });
        if (!r.Success) ErrorRaised?.Invoke(r.ErrorSummary);
    }

    /// <summary>Scale / stretch values within 3 % of 100 snap to exactly 100 (Alt turns it off).</summary>
    internal static double SnapHundred(double v) => Math.Abs(v - 100) <= 3 ? 100 : v;

    private static Point AnchorOf(ClipTransform t, long rel, Size fit) => new(t.AnchorX.At(rel) / 100 * fit.Width, t.AnchorY.At(rel) / 100 * fit.Height);

    /// <summary>
    /// New stretch percentage for a side drag. <paramref name="q1"/>/<paramref name="q0"/> are the pointer now / at the start in
    /// the clip's picture pixels (start transform). One-sided: the opposite edge is the fixed point. Symmetric: the anchor is.
    /// </summary>
    private static double? StretchFor(Drag d, Point q1, Point q0, Size fit, Point anchor, bool symmetric)
    {
        double f;
        if (symmetric)
        {
            var from = d.Kind == Kind.StretchX ? q0.X - anchor.X : q0.Y - anchor.Y;
            var to = d.Kind == Kind.StretchX ? q1.X - anchor.X : q1.Y - anchor.Y;
            if (Math.Abs(from) < 1) return null;
            f = to / from;
        }
        else f = OneSidedFactor(d.Side, q1, fit);
        return Math.Round(Math.Clamp(d.A * f, 1, 1000), 1);
    }

    /// <summary>Length factor when side <paramref name="side"/> (0 top, 1 right, 2 bottom, 3 left) is dragged to local point q.</summary>
    internal static double OneSidedFactor(int side, Point q, Size fit) => side switch
    {
        1 => q.X / fit.Width,
        3 => (fit.Width - q.X) / fit.Width,
        2 => q.Y / fit.Height,
        _ => (fit.Height - q.Y) / fit.Height,
    };

    /// <summary>Position that keeps the edge opposite the dragged side fixed while the stretch goes from d.A to <paramref name="stretch"/>.</summary>
    private static (double X, double Y) OneSidedPosition(Drag d, double stretch, Size fit, Point anchor, double rotationDeg) =>
        OneSidedPosition(d.Side, d.B, d.A, stretch, d.C, d.D, fit, anchor, rotationDeg);

    internal static (double X, double Y) OneSidedPosition(int side, double scale, double stretch0, double stretch1, double posX, double posY, Size fit, Point anchor, double rotationDeg)
    {
        var ds = scale / 100 * (stretch1 - stretch0) / 100;
        var r = rotationDeg * Math.PI / 180;
        if (side % 2 == 1)
        {
            var fixedEdge = side == 1 ? 0 : fit.Width;
            var dx = -ds * (fixedEdge - anchor.X);
            return (posX + dx * Math.Cos(r), posY + dx * Math.Sin(r));
        }
        var fixedY = side == 2 ? 0 : fit.Height;
        var dy = -ds * (fixedY - anchor.Y);
        return (posX - dy * Math.Sin(r), posY + dy * Math.Cos(r));
    }

    private Cursor HoverCursor(Point p, KeyModifiers modifiers = KeyModifiers.None)
    {
        if (Target() is not { } target) return Cursor.Default;
        var (clip, rel, fit) = target;
        var m = ClipToView(clip, rel, fit);
        var c = Corners(fit, m);
        var anchorAt = new Point(clip.Transform.AnchorX.At(rel) / 100 * fit.Width, clip.Transform.AnchorY.At(rel) / 100 * fit.Height).Transform(m);
        if (!_distort && modifiers.HasFlag(KeyModifiers.Control) && Dist(anchorAt, p) <= AnchorGrab) return new Cursor(StandardCursorType.Cross);
        if (_crop && CropUnavailableReason(clip) is null && CropHandles(CropRect(clip, rel, fit), m).Any(k => Dist(k.At, p) <= Grab)) return new Cursor(StandardCursorType.SizeAll);
        if (Dist(RotateHandle(c), p) <= Grab + 2 || InRotateZone(c, m, fit, p)) return new Cursor(StandardCursorType.Hand);
        if (c.Any(k => Dist(k, p) <= Grab)) return new Cursor(StandardCursorType.TopLeftCorner);
        var sideIndex = Array.FindIndex(Sides(c), k => Dist(k, p) <= Grab);
        if (sideIndex >= 0) return new Cursor(sideIndex % 2 == 1 ? StandardCursorType.SizeWestEast : StandardCursorType.SizeNorthSouth);
        return m.TryInvert(out var inv) && p.Transform(inv) is var q && q.X >= 0 && q.Y >= 0 && q.X <= fit.Width && q.Y <= fit.Height
            ? new Cursor(StandardCursorType.SizeAll) : Cursor.Default;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_maskPen is not null) { _maskPenDragging = -1; e.Pointer.Capture(null); InvalidateVisual(); return; }
        _dragPoints = null;
        _lastPressMoved = _moved;
        _moved = false;
        _drag = null;
        _guideX = _guideY = null;
        e.Pointer.Capture(null);
        InvalidateVisual();
    }
}
