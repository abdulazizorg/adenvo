using Avalonia.Platform.Storage;
using System.Globalization;
using Adenvo.Frame.Core.Commands;
using Adenvo.Frame.Core.Model;
using Adenvo.Frame.Core.Time;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;

namespace Adenvo.Frame.App.Controls;

/// <summary>
/// Custom-drawn timeline: ruler, track headers (hide/mute and lock toggles), clips with waveforms,
/// playhead. Dragging previews locally and commits a single command on release (move or trim),
/// so every interaction is one undoable engine transaction.
/// </summary>
public sealed class TimelineControl : Control
{
    public const double HeaderWidth = 128;
    public const double RulerHeight = 28;
    public const double DefaultTrackHeight = 60;

    /// <summary>Height of every track row (adjustable: Alt + mouse wheel, or the timeline toolbar).</summary>
    public double TrackHeight { get; private set; } = DefaultTrackHeight;

    public void SetTrackHeight(double h)
    {
        TrackHeight = Math.Clamp(Math.Round(h), 36, 160);
        InvalidateMeasure();
        InvalidateVisual();
    }
    private const double EdgeGrab = 6;
    /// <summary>Trim zone at each clip end: 6 px, but never more than a quarter of the clip, so short clips stay movable from inside.</summary>
    private static double Grab(double clipWidth) => Math.Min(EdgeGrab, Math.Max(2, clipWidth / 4));
    private long? _razorHover;
    private (Track Track, long Frame, Clip Left, Clip Right)? _junction;

    private long RazorFrame(double x, Clip clip)
    {
        var at = XToFrame(x);
        return Math.Abs(FrameToX(Playhead) - x) <= SnapPixels && Playhead > clip.Start && Playhead < clip.End ? Playhead : at;
    }

    /// <summary>An edit point under the pointer: two clips touching on one video track (where a transition can go).</summary>
    internal (Track Track, long Frame, Clip Left, Clip Right)? JunctionAt(Point p)
    {
        if (TrackAt(p.Y) is not { Kind: TrackKind.Video } track || p.X < HeaderWidth) return null;
        foreach (var left in track.Clips)
        {
            var right = track.Clips.FirstOrDefault(c => c.Start == left.End);
            if (right is not null && Math.Abs(FrameToX(left.End) - p.X) <= 7) return (track, left.End, left, right);
        }
        return null;
    }

    /// <summary>A transition was dropped or chosen at an edit point: (left clip id, transition type).</summary>
    public event Action<string, string>? JunctionTransitionRequested;
    /// <summary>Files dropped from the system file manager: paths, sequence frame, target track.</summary>
    public event Action<IReadOnlyList<string>, long, Track?>? FilesDropped;
    private const double SnapPixels = 8;

    private readonly EditorSession _session;
    private readonly Dictionary<string, float[]?> _peaks = [];
    private readonly Dictionary<string, Avalonia.Media.Imaging.Bitmap[]?> _strips = [];
    private const int StripW = 80, StripH = 45;
    private static readonly Typeface UiFont = new(FontFamily.Default);
    private static readonly Typeface UiFontBold = new(FontFamily.Default, FontStyle.Normal, FontWeight.SemiBold);

    private enum DragMode { None, Scrub, Move, TrimStart, TrimEnd, Marquee, Keyframe, Volume }
    private string? _volTrack;
    private double _volFrom;
    private string _volGesture = "";
    private long _keyFrom, _keyTo;

    /// <summary>Every animated property of a clip with its path (transform, effect and mask parameters).</summary>
    internal static IEnumerable<(string Path, AnimatedValue Value)> Animated(Clip c)
    {
        foreach (var n in ClipTransform.Names)
            if (c.Transform.Get(n) is { IsAnimated: true } v) yield return ($"transform.{n}", v);
        foreach (var fx in c.Effects)
            foreach (var (n, v) in fx.Params)
                if (v.IsAnimated) yield return ($"effect.{fx.Id}.{n}", v);
        foreach (var m in c.Masks)
            foreach (var (n, v) in m.Params)
                if (v.IsAnimated) yield return ($"mask.{m.Id}.{n}", v);
    }

    /// <summary>Clip-relative frames that have a keyframe on any property.</summary>
    internal static SortedSet<long> KeyFrames(Clip c) => [.. Animated(c).SelectMany(a => a.Value.Keys.Select(k => k.Frame)).Where(f => f >= 0 && f < c.Length)];

    private const double KeyStrip = 12;
    private DragMode _drag;
    private Point _dragOrigin;
    private Clip? _dragClip;
    private Track? _dragTrack;
    private long _previewStart, _previewEnd;
    private Track? _previewTrack;

    public const string MediaFormat = "adenvo-media-id";
    public const string EffectFormat = "adenvo-effect-type";
    public const string TransitionFormat = "adenvo-transition-type";
    public const string TitleTemplateFormat = "adenvo-title-template";
    /// <summary>A title template dropped: template id, sequence frame.</summary>
    public event Action<string, long>? TitleTemplateDropped;
    public const string FrameFormat = "adenvo-shape-frame";
    /// <summary>A decorative frame dropped: frame id, sequence frame.</summary>
    public event Action<string, long>? FrameDropped;

    public enum EditTool { Select, Razor, RateStretch }

    /// <summary>Selection (V) moves and trims; Razor (C) cuts the clip under the pointer at the clicked frame.</summary>
    public EditTool Tool { get; set; } = EditTool.Select;

    /// <summary>Media dropped from the bin: media id, sequence frame, target track (null = below the last track).</summary>
    public event Action<string, long, Track?>? MediaDropped;
    /// <summary>A library sound dropped: sound id, sequence frame, target track.</summary>
    public event Action<string, long, Track?>? SoundDropped;

    private long? _dropFrame;
    private Track? _dropTrack;

    public TimelineControl(EditorSession session)
    {
        _session = session;
        ClipToBounds = true;
        Focusable = true;
        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DragLeaveEvent, (_, _) => { _dropFrame = null; InvalidateVisual(); });
        AddHandler(DragDrop.DropEvent, OnDrop);
    }

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        var kind = e.Data.Contains(DataFormats.Files) ? FilesFormat
            : new[] { MediaFormat, SoundsPanel.SfxFormat, EffectFormat, TransitionFormat }.FirstOrDefault(e.Data.Contains);
        e.DragEffects = kind is not null && DragOver(kind, e.GetPosition(this)) ? DragDropEffects.Copy : DragDropEffects.None;
    }

    private void OnDrop(object? sender, DragEventArgs e)
    {
        var p = e.GetPosition(this);
        if (e.Data.Contains(DataFormats.Files))
        {
            _dropFrame = null;
            InvalidateVisual();
            var paths = e.Data.GetFiles()?.Select(f => f.TryGetLocalPath()).OfType<string>().Where(File.Exists).ToList() ?? [];
            e.Handled = true; // the window would otherwise only import them
            if (paths.Count > 0) FilesDropped?.Invoke(paths, p.X < HeaderWidth ? 0 : XToFrame(p.X), TrackAt(p.Y));
            return;
        }
        foreach (var kind in new[] { MediaFormat, SoundsPanel.SfxFormat, EffectFormat, TransitionFormat })
            if (e.Data.Get(kind) is string payload) { Drop(kind, payload, p); return; }
    }

    public const string FilesFormat = "files";

    /// <summary>
    /// Drop feedback for a dragged item of <paramref name="kind"/> at <paramref name="p"/> (timeline coordinates).
    /// Used by system drag-and-drop and by the editor's own drags from the panels. Returns false when it cannot drop there.
    /// </summary>
    public bool DragOver(string kind, Point p)
    {
        var ok = true;
        _dropFrame = null;
        if (kind is MediaFormat or FilesFormat or TitleTemplateFormat or FrameFormat || kind == SoundsPanel.SfxFormat)
        {
            _dropFrame = p.X < HeaderWidth ? 0 : XToFrame(p.X);
            _dropTrack = TrackAt(p.Y);
        }
        else if (kind == TransitionFormat && JunctionAt(p) is { } j)
        {
            _dropFrame = j.Frame;
            _dropTrack = j.Track;
        }
        else if (kind is EffectFormat or TransitionFormat && HitClip(p) is { Track.Kind: TrackKind.Video } hit)
        {
            _dropFrame = kind == TransitionFormat ? NearestEdge(hit.Clip, XToFrameExact(p.X)) == ClipEdge.Start ? hit.Clip.Start : hit.Clip.End : null;
            _dropTrack = hit.Track;
            if (SelectedClipId != hit.Clip.Id) Select(hit.Clip.Id);
        }
        else ok = false;
        InvalidateVisual();
        return ok;
    }

    /// <summary>Clears drop feedback (the drag left the timeline or was cancelled).</summary>
    public void DragLeave()
    {
        _dropFrame = null;
        InvalidateVisual();
    }

    /// <summary>Drops an item (media id, sound id, effect type or transition type) at <paramref name="p"/>.</summary>
    public void Drop(string kind, string payload, Point p)
    {
        _dropFrame = null;
        InvalidateVisual();
        var frame = p.X < HeaderWidth ? 0 : XToFrame(p.X);
        if (kind == MediaFormat) { MediaDropped?.Invoke(payload, frame, TrackAt(p.Y)); return; }
        if (kind == SoundsPanel.SfxFormat) { SoundDropped?.Invoke(payload, frame, TrackAt(p.Y)); return; }
        if (kind == TitleTemplateFormat) { TitleTemplateDropped?.Invoke(payload, frame); return; }
        if (kind == FrameFormat) { FrameDropped?.Invoke(payload, frame); return; }
        if (kind == TransitionFormat && JunctionAt(p) is { } cut) { JunctionTransitionRequested?.Invoke(cut.Left.Id, payload); return; }
        if (HitClip(p) is not { Track.Kind: TrackKind.Video } hit) { ErrorRaised?.Invoke("Drop effects and transitions onto a video clip or title (transitions also onto the cut between two clips)."); return; }
        if (kind == EffectFormat)
            Commit(new AddEffect(hit.Clip.Id, payload), $"Add {Core.Effects.EffectCatalog.Find(payload)?.Label ?? payload}");
        else if (kind == TransitionFormat)
            Commit(new AddTransition(hit.Clip.Id, NearestEdge(hit.Clip, XToFrameExact(p.X)), payload, Math.Max(1, Seq.FrameRate.Round())),
                $"Add {Core.Effects.TransitionCatalog.Find(payload)?.Label ?? payload}");
        Select(hit.Clip.Id);
    }
    private static ClipEdge NearestEdge(Clip clip, double frame) => frame - clip.Start <= clip.End - frame ? ClipEdge.Start : ClipEdge.End;

    public double PixelsPerFrame { get; private set; } = 4;
    public double ScrollFrames { get; private set; }
    public long Playhead { get; private set; }
    public string? SelectedClipId { get; private set; }

    public event Action<long>? PlayheadChanged;
    public event Action<string?>? SelectionChanged;
    public event Action<string>? ErrorRaised;
    /// <summary>Right-click in the track area: clip under the pointer (or null), frame there, pointer position.</summary>
    public event Action<string?, long, Point>? ClipMenuRequested;

    private Sequence Seq => _session.Project.ActiveSequence;

    public void SetPlayhead(long frame)
    {
        frame = Math.Max(0, frame);
        if (frame == Playhead) return;
        Playhead = frame;
        EnsureVisible(frame);
        InvalidateVisual();
        PlayheadChanged?.Invoke(frame);
    }

    private readonly HashSet<string> _selected = [];
    private Point? _marqueeStart;
    private Point _marqueeEnd;

    /// <summary>All selected clips (the primary one, shown in Effect Controls, is <see cref="SelectedClipId"/>).</summary>
    public IReadOnlyCollection<string> SelectedClipIds => _selected;

    public void Select(string? clipId)
    {
        if (clipId == SelectedClipId && _selected.Count == (clipId is null ? 0 : 1)) return;
        _selected.Clear();
        if (clipId is not null) _selected.Add(clipId);
        SetPrimary(clipId);
    }

    /// <summary>Replaces the selection with several clips; the first becomes the primary selection.</summary>
    public void SelectMany(IEnumerable<string> ids)
    {
        _selected.Clear();
        foreach (var id in ids) _selected.Add(id);
        SetPrimary(_selected.FirstOrDefault());
    }

    /// <summary>Ctrl+Click: adds or removes one clip.</summary>
    public void ToggleSelect(string id)
    {
        if (!_selected.Remove(id)) _selected.Add(id);
        SetPrimary(_selected.Contains(id) ? id : _selected.FirstOrDefault());
    }

    private void SetPrimary(string? id)
    {
        var changed = id != SelectedClipId;
        SelectedClipId = id;
        InvalidateVisual();
        if (changed) SelectionChanged?.Invoke(id);
    }

    public void ProjectChanged()
    {
        _selected.RemoveWhere(id => Seq.FindClip(id) is null);
        if (SelectedClipId is not null && Seq.FindClip(SelectedClipId) is null) SetPrimary(_selected.FirstOrDefault());
        InvalidateVisual();
        ViewChanged?.Invoke();
    }

    /// <summary>Raised when zoom or horizontal scroll changes (drives the timeline scrollbar).</summary>
    public event Action? ViewChanged;

    /// <summary>Frames visible across the clip area.</summary>
    public double VisibleFrames => Math.Max(1, (Bounds.Width - HeaderWidth) / PixelsPerFrame);

    /// <summary>Scrollable length: the sequence plus a margin so clips can be dragged past the end.</summary>
    public double ScrollExtent => Math.Max(Seq.Duration * 1.2 + 60, VisibleFrames);

    public void ScrollTo(double frames)
    {
        ScrollFrames = Math.Clamp(frames, 0, Math.Max(0, ScrollExtent - VisibleFrames));
        InvalidateVisual();
        ViewChanged?.Invoke();
    }

    public void ScrollBy(double frames) => ScrollTo(ScrollFrames + frames);

    public void Zoom(double factor, double anchorX)
    {
        var anchorFrame = XToFrameExact(anchorX);
        PixelsPerFrame = Math.Clamp(PixelsPerFrame * factor, 0.02, 40);
        ScrollFrames = Math.Max(0, anchorFrame - (anchorX - HeaderWidth) / PixelsPerFrame);
        InvalidateVisual();
        ViewChanged?.Invoke();
    }

    public void ZoomToFit()
    {
        var width = Math.Max(100, Bounds.Width - HeaderWidth - 20);
        PixelsPerFrame = Math.Clamp(width / Math.Max(30, Seq.Duration), 0.02, 40);
        ScrollFrames = 0;
        InvalidateVisual();
        ViewChanged?.Invoke();
    }

    private void EnsureVisible(long frame)
    {
        var width = Bounds.Width - HeaderWidth;
        if (width <= 0) return;
        var x = (frame - ScrollFrames) * PixelsPerFrame;
        if (x < 0) ScrollFrames = Math.Max(0, frame - 10 / PixelsPerFrame);
        else if (x > width - 20) ScrollFrames = frame - (width * 0.7) / PixelsPerFrame;
        else return;
        ViewChanged?.Invoke();
    }

    // ---- geometry ------------------------------------------------------------------------

    private List<Track> DisplayTracks() =>
        [.. Seq.Tracks.Where(t => t.Kind == TrackKind.Video).Reverse(), .. Seq.Tracks.Where(t => t.Kind == TrackKind.Audio)];

    private double FrameToX(double frame) => HeaderWidth + (frame - ScrollFrames) * PixelsPerFrame;
    private double XToFrameExact(double x) => ScrollFrames + (x - HeaderWidth) / PixelsPerFrame;
    private long XToFrame(double x) => Math.Max(0, (long)Math.Round(XToFrameExact(x)));

    private Rect TrackRect(int index) => new(0, RulerHeight + index * TrackHeight, Bounds.Width, TrackHeight);

    private Track? TrackAt(double y)
    {
        var i = (int)Math.Floor((y - RulerHeight) / TrackHeight);
        var tracks = DisplayTracks();
        return i >= 0 && i < tracks.Count ? tracks[i] : null;
    }

    protected override Size MeasureOverride(Size availableSize) =>
        new(0, RulerHeight + Math.Max(4, DisplayTracks().Count) * TrackHeight + 8);

    // ---- drawing -------------------------------------------------------------------------

    public override void Render(DrawingContext ctx)
    {
        var bounds = new Rect(Bounds.Size);
        ctx.FillRectangle(Ui.B(Ui.Background), bounds);
        var seq = Seq;
        var tracks = DisplayTracks();
        var dim = Ui.B(Ui.TextDim);
        var border = new Pen(Ui.B(Ui.Border), 1);

        for (var i = 0; i < tracks.Count; i++)
        {
            var t = tracks[i];
            var r = TrackRect(i);
            ctx.FillRectangle(Ui.B(t.Kind == TrackKind.Video ? Color.Parse("#1A1D22") : Color.Parse("#17191D")), r);
            ctx.DrawLine(new Pen(Ui.B(Ui.Divider), 1), r.BottomLeft, r.BottomRight);
        }

        using (ctx.PushClip(new Rect(HeaderWidth, 0, Math.Max(0, bounds.Width - HeaderWidth), bounds.Height)))
        {
            DrawRuler(ctx, seq, bounds);
            var moving = _drag == DragMode.Move && _dragClip is not null && (_previewStart != _dragClip.Start || _previewTrack?.Id != _dragTrack?.Id);
            for (var i = 0; i < tracks.Count; i++)
                foreach (var clip in tracks[i].Clips)
                {
                    // While a clip is being moved its old place is shown faint, so the clip itself appears to follow the pointer.
                    if (moving && (_selected.Contains(clip.Id) || clip.LinkId is not null && clip.LinkId == _dragClip!.LinkId))
                        using (ctx.PushOpacity(0.3)) DrawClip(ctx, tracks[i], clip, TrackRect(i), ghost: false);
                    else DrawClip(ctx, tracks[i], clip, TrackRect(i), ghost: false);
                }
            for (var i = 0; i < tracks.Count; i++)
                DrawTransitions(ctx, tracks[i], TrackRect(i));

            if (_drag is DragMode.Move && _dragClip is not null && _selected.Count > 1)
            {
                var delta = _previewStart - _dragClip.Start;
                for (var i = 0; i < tracks.Count; i++)
                    foreach (var c in tracks[i].Clips.Where(c => _selected.Contains(c.Id)))
                        DrawClip(ctx, tracks[i], c with { Start = c.Start + delta }, TrackRect(i), ghost: true);
            }
            else if (_drag is DragMode.Move or DragMode.TrimStart or DragMode.TrimEnd && _dragClip is not null && _previewTrack is not null)
            {
                var idx = tracks.FindIndex(t => t.Id == _previewTrack.Id);
                if (idx >= 0)
                {
                    DrawClip(ctx, _previewTrack, _dragClip with { Start = _previewStart, Length = _previewEnd - _previewStart }, TrackRect(idx), ghost: true);
                    if (Tool == EditTool.RateStretch && _drag == DragMode.TrimEnd)
                    {
                        var pct = _dragClip.SourceLength / (double)Math.Max(1, _previewEnd - _previewStart) * 100;
                        DrawText(ctx, $"Speed {pct / 100:0.##}×", new Point(FrameToX(_previewEnd) + 6, TrackRect(idx).Top + 6), 12, Brushes.White, bold: true);
                    }
                }
            }
            if (_razorHover is { } rf)
            {
                var rx = FrameToX(rf);
                ctx.DrawLine(new Pen(Brushes.White, 1, new DashStyle([4, 3], 0)), new Point(rx, RulerHeight), new Point(rx, bounds.Height));
                DrawText(ctx, rf == Playhead ? "cut at playhead" : Timebase.ToTimecode(rf, seq.FrameRate), new Point(rx + 4, RulerHeight + 2), 10, Brushes.White, bold: true);
            }
            if (_junction is { } j && tracks.FindIndex(t => t.Id == j.Track.Id) is var ji and >= 0)
            {
                // Edit point between two touching clips: a diamond; double-click adds a cross dissolve, right-click lists transitions.
                var jx = FrameToX(j.Frame);
                var jr = TrackRect(ji);
                var d = new StreamGeometry();
                using (var g = d.Open()) { g.BeginFigure(new Point(jx, jr.Center.Y - 9), true); g.LineTo(new Point(jx + 9, jr.Center.Y)); g.LineTo(new Point(jx, jr.Center.Y + 9)); g.LineTo(new Point(jx - 9, jr.Center.Y)); g.EndFigure(true); }
                ctx.DrawGeometry(Ui.B(Ui.Accent), new Pen(Brushes.White, 1.5), d);
                DrawText(ctx, "double-click: dissolve · right-click: transitions", new Point(jx + 12, jr.Top + 4), 10, Brushes.White, bold: true);
            }
            if (_marqueeStart is { } m0)
            {
                var box = new Rect(m0, _marqueeEnd).Normalize();
                ctx.DrawRectangle(new SolidColorBrush(Ui.Accent, 0.12), new Pen(Ui.B(Ui.Accent), 1), box);
            }

            var px = FrameToX(Playhead);
            var ph = Ui.B(Ui.Playhead);
            ctx.DrawLine(new Pen(ph, 1.5), new Point(px, RulerHeight - 6), new Point(px, bounds.Height));
            var head = new StreamGeometry();
            using (var g = head.Open())
            {
                g.BeginFigure(new Point(px - 6, RulerHeight - 12), true);
                g.LineTo(new Point(px + 6, RulerHeight - 12));
                g.LineTo(new Point(px, RulerHeight - 4));
                g.EndFigure(true);
            }
            ctx.DrawGeometry(ph, null, head);
        }

        if (_dropFrame is { } df)
        {
            using (ctx.PushClip(new Rect(HeaderWidth, 0, Math.Max(0, bounds.Width - HeaderWidth), bounds.Height)))
            {
                var dx = FrameToX(df);
                ctx.DrawLine(new Pen(Ui.B(Ui.Accent), 2), new Point(dx, RulerHeight), new Point(dx, bounds.Height));
                if (_dropTrack is { } dt && DisplayTracks().FindIndex(t => t.Id == dt.Id) is var di and >= 0)
                    ctx.DrawRectangle(new SolidColorBrush(Ui.Accent, 0.12), null, TrackRect(di));
            }
        }

        // Headers on top.
        ctx.FillRectangle(Ui.B(Ui.Panel), new Rect(0, 0, HeaderWidth, bounds.Height));
        ctx.DrawLine(new Pen(Ui.B(Ui.Divider), 1), new Point(HeaderWidth, 0), new Point(HeaderWidth, bounds.Height));
        DrawText(ctx, Timebase.ToTimecode(Playhead, seq.FrameRate), new Point(10, 7), 13, Ui.B(Ui.Accent), bold: true);
        for (var i = 0; i < tracks.Count; i++)
        {
            var t = tracks[i];
            var r = TrackRect(i);
            var kind = t.Kind == TrackKind.Video ? Ui.VideoClipEdge : Ui.AudioClipEdge;
            ctx.FillRectangle(new SolidColorBrush(kind, t.Muted ? 0.35 : 0.9), new Rect(0, r.Top + 1, 3, r.Height - 2));
            DrawText(ctx, t.Name, new Point(12, r.Top + Math.Min(8, r.Height / 2 - 9)), 12.5, Ui.B(t.Muted ? Ui.TextDim : Ui.Text), bold: true);
            DrawIcon(ctx, MuteRect(r), t.Kind == TrackKind.Video ? Icons.Eye : Icons.Speaker, !t.Muted, t.Muted);
            DrawIcon(ctx, LockRect(r), Icons.Lock, t.Locked, false);
            var sr = SoloRect(r);
            ctx.DrawRectangle(Ui.B(t.Solo ? Color.Parse("#E5B53A") : Color.Parse("#2B3038")), null, sr, 3, 3);
            DrawText(ctx, "S", new Point(sr.X + 8, sr.Y + 3), 12, t.Solo ? Brushes.Black : Ui.B(Ui.TextDim), bold: true);
            if (t.Kind == TrackKind.Audio && VolumeRect(r) is { } vr)
            {
                // Track volume (mixer fader): a small level bar with its dB value. Drag sideways; double-click resets to 0 dB.
                ctx.DrawRectangle(Ui.B(Color.Parse("#22262D")), null, vr, 3, 3);
                var frac = (t.VolumeDb - Track.MinVolumeDb) / (Track.MaxVolumeDb - Track.MinVolumeDb);
                var zero = -Track.MinVolumeDb / (Track.MaxVolumeDb - Track.MinVolumeDb);
                ctx.DrawRectangle(new SolidColorBrush(t.VolumeDb > 0 ? Color.Parse("#E5B53A") : Ui.AudioClipEdge, 0.85), null, new Rect(vr.X, vr.Y, vr.Width * frac, vr.Height), 3, 3);
                ctx.DrawLine(new Pen(Ui.B(Ui.TextDim), 1), new Point(vr.X + vr.Width * zero, vr.Y), new Point(vr.X + vr.Width * zero, vr.Bottom));
                DrawText(ctx, t.VolumeDb == 0 ? "0 dB" : $"{t.VolumeDb:+0.0;-0.0} dB", new Point(vr.X + 4, vr.Y), 9.5, Ui.B(Ui.Text));
            }
            ctx.DrawLine(new Pen(Ui.B(Ui.Divider), 1), new Point(0, r.Bottom), new Point(HeaderWidth, r.Bottom));
        }

        if (seq.Duration == 0)
            DrawText(ctx, "Drag clips here from the Project panel (or double-click them). Drop effects and transitions onto clips.",
                new Point(HeaderWidth + 16, RulerHeight + 18), 12, dim);
    }

    private static Rect SoloRect(Rect track) => new(HeaderWidth - 82, track.Center.Y - 11, 24, 22);
    /// <summary>The track-volume bar under the name, when the track is tall enough to show it.</summary>
    private static Rect? VolumeRect(Rect track) => track.Height >= 46 ? new Rect(10, track.Bottom - 16, HeaderWidth - 20, 12) : null;
    private static Rect MuteRect(Rect track) => new(HeaderWidth - 56, track.Center.Y - 11, 24, 22);

    /// <summary>Right-click on a track header: (track) — rename, add, delete, solo.</summary>
    public event Action<Track>? TrackMenuRequested;
    private static Rect LockRect(Rect track) => new(HeaderWidth - 30, track.Center.Y - 11, 24, 22);

    /// <summary>Track header toggle: an icon, bright when active, struck through when the track is hidden/muted.</summary>
    private static void DrawIcon(DrawingContext ctx, Rect r, Geometry icon, bool on, bool struck)
    {
        ctx.DrawRectangle(Ui.B(on && icon == Icons.Lock ? Color.Parse("#3A3F48") : Colors.Transparent), null, r, 3, 3);
        var size = 14.0;
        var b = icon.Bounds;
        var scale = size / Math.Max(b.Width, b.Height);
        using (ctx.PushTransform(Matrix.CreateTranslation(-b.Center.X, -b.Center.Y) * Matrix.CreateScale(scale, scale) * Matrix.CreateTranslation(r.Center.X, r.Center.Y)))
            ctx.DrawGeometry(Ui.B(on ? Ui.Text : Color.Parse("#5E6673")), null, icon);
        if (struck) ctx.DrawLine(new Pen(Ui.B(Ui.Playhead), 1.5), new Point(r.Left + 4, r.Bottom - 4), new Point(r.Right - 4, r.Top + 4));
    }

    private void DrawRuler(DrawingContext ctx, Sequence seq, Rect bounds)
    {
        ctx.FillRectangle(Ui.B(Ui.Panel), new Rect(0, 0, bounds.Width, RulerHeight));
        var fps = seq.FrameRate.ToDouble();
        long[] steps = [1, 2, 5, 10, (long)Math.Round(fps), (long)Math.Round(fps * 2), (long)Math.Round(fps * 5), (long)Math.Round(fps * 10), (long)Math.Round(fps * 30), (long)Math.Round(fps * 60), (long)Math.Round(fps * 300), (long)Math.Round(fps * 600)];
        var step = steps.FirstOrDefault(s => s * PixelsPerFrame >= 90, steps[^1]);
        var first = (long)Math.Floor(ScrollFrames / step) * step;
        var tick = new Pen(Ui.B(Ui.Border), 1);
        for (var f = first; FrameToX(f) < bounds.Width; f += step)
        {
            var x = FrameToX(f);
            ctx.DrawLine(tick, new Point(x, RulerHeight - 10), new Point(x, RulerHeight));
            DrawText(ctx, Timebase.ToTimecode(f, seq.FrameRate), new Point(x + 4, 4), 10, Ui.B(Ui.TextDim));
            var minor = step / 5.0;
            if (minor * PixelsPerFrame >= 8)
                for (var k = 1; k < 5; k++)
                {
                    var mx = FrameToX(f + minor * k);
                    ctx.DrawLine(tick, new Point(mx, RulerHeight - 4), new Point(mx, RulerHeight));
                }
        }
        ctx.DrawLine(new Pen(Ui.B(Ui.Border), 1), new Point(0, RulerHeight), new Point(bounds.Width, RulerHeight));
    }

    private void DrawClip(DrawingContext ctx, Track track, Clip clip, Rect row, bool ghost)
    {
        var x0 = FrameToX(clip.Start);
        var x1 = FrameToX(clip.End);
        if (x1 < HeaderWidth || x0 > Bounds.Width) return;
        var rect = new Rect(x0, row.Top + 3, Math.Max(2, x1 - x0), row.Height - 6);
        var media = _session.Project.FindMedia(clip.MediaId);
        var offline = !clip.IsTitle && (media is null || _session.OfflineMedia.Contains(clip.MediaId));
        var isVideo = track.Kind == TrackKind.Video;
        var fill = offline ? Ui.Offline : clip.IsTitle ? Ui.TitleClip : isVideo ? Ui.VideoClip : Ui.AudioClip;
        var edge = clip.IsTitle ? Ui.TitleClipEdge : isVideo ? Ui.VideoClipEdge : Ui.AudioClipEdge;
        var selected = _selected.Contains(clip.Id) && !ghost;

        var fillBrush = new SolidColorBrush(fill, ghost ? 0.45 : track.Muted ? 0.5 : 1);
        ctx.DrawRectangle(fillBrush, new Pen(Ui.B(selected ? Ui.Accent : edge), selected ? 2 : 1), rect, 3, 3);

        using (ctx.PushClip(rect.Deflate(2)))
        {
            if (!isVideo && media is not null && !offline && !ghost) DrawWaveform(ctx, clip, media, rect);
            if (isVideo && media is not null && !offline && !ghost) DrawFilmstrip(ctx, clip, media, rect, track.Muted);
            var label = clip.Title is { IsShape: true } ? "◆  Shape" : clip.Title is { } title ? "T  " + title.Text.Split('\n')[0] : media?.Name ?? "missing media";
            if (offline) label = "OFFLINE  " + label;
            DrawText(ctx, label, new Point(Math.Max(rect.X, HeaderWidth) + 6, rect.Y + 4), 11, Ui.B(Ui.Text), bold: true); // stays readable when the clip start is scrolled away
            if (clip.LinkId is not null && !isVideo) DrawText(ctx, "linked", new Point(rect.X + 6, rect.Bottom - 17), 10, Ui.B(Ui.TextDim));
            if (isVideo && !ghost)
            {
                // Keyframes: diamonds along the bottom edge; drag one to retime every property keyed there.
                foreach (var kf in KeyFrames(clip))
                {
                    var shown = _drag == DragMode.Keyframe && _dragClip?.Id == clip.Id && kf == _keyFrom ? _keyTo : kf;
                    var kx = FrameToX(clip.Start + shown);
                    var ky = rect.Bottom - KeyStrip / 2 - 1;
                    var g = new StreamGeometry();
                    using (var gc = g.Open()) { gc.BeginFigure(new Point(kx, ky - 5), true); gc.LineTo(new Point(kx + 5, ky)); gc.LineTo(new Point(kx, ky + 5)); gc.LineTo(new Point(kx - 5, ky)); gc.EndFigure(true); }
                    ctx.DrawGeometry(Brushes.White, new Pen(Ui.B(Ui.Accent), 1.2), g);
                }
            }
            if (isVideo && clip.Effects.Count > 0)
                DrawText(ctx, $"fx {clip.Effects.Count}", new Point(rect.Right - 34, rect.Y + 4), 10, Ui.B(Ui.Playhead), bold: true);
            if (!isVideo && clip.GainDb != 0)
                DrawText(ctx, $"{clip.GainDb:+0.0;-0.0} dB", new Point(rect.Right - 54, rect.Y + 4), 10, Ui.B(Ui.TextDim));
            if (Math.Abs(clip.Speed - 1) > 1e-9 || clip.HasRamp)
                DrawText(ctx, (clip.HasRamp ? "ramp " : "") + $"{clip.Speed:0.##}×", new Point(rect.Right - (isVideo && clip.Effects.Count > 0 ? 74 : 40), rect.Y + 4), 10, Ui.B(Ui.Accent), bold: true);
        }
    }

    /// <summary>Transitions draw as a hatched box over their span, labelled with the type.</summary>
    private void DrawTransitions(DrawingContext ctx, Track track, Rect row)
    {
        foreach (var (t, span) in Core.Effects.TransitionRules.Spans(_session.Project, track))
        {
            var x0 = FrameToX(span.Start);
            var x1 = FrameToX(span.End);
            if (x1 < HeaderWidth || x0 > Bounds.Width) continue;
            var rect = new Rect(x0, row.Top + 8, Math.Max(4, x1 - x0), row.Height - 16);
            ctx.DrawRectangle(new SolidColorBrush(Colors.White, 0.22), new Pen(new SolidColorBrush(Colors.White, 0.8), 1), rect, 3, 3);
            using (ctx.PushClip(rect))
            {
                var hatch = new Pen(new SolidColorBrush(Colors.White, 0.35), 1);
                for (var x = rect.Left - rect.Height; x < rect.Right; x += 7)
                    ctx.DrawLine(hatch, new Point(x, rect.Bottom), new Point(x + rect.Height, rect.Top));
                if (rect.Width > 40)
                    DrawText(ctx, Core.Effects.TransitionCatalog.Find(t.Type)?.Label ?? t.Type, new Point(rect.X + 4, rect.Y + 2), 10, Brushes.White, bold: true);
            }
        }
    }

    private void DrawFilmstrip(DrawingContext ctx, Clip clip, MediaAsset media, Rect rect, bool hidden)
    {
        if (!_strips.TryGetValue(media.Id, out var strip))
        {
            _strips[media.Id] = null;
            var count = media.IsStill ? 1 : (int)Math.Clamp(media.Duration.ToDouble() * 2, 8, 240);
            _ = Task.Run(async () =>
            {
                try
                {
                    var frames = await _session.Previews.FilmstripAsync(media, count, StripW, StripH);
                    Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                    {
                        _strips[media.Id] = [.. frames.Select(ToBitmap)];
                        InvalidateVisual();
                    });
                }
                catch (Exception) { /* filmstrip is optional; the clip still draws */ }
            });
            return;
        }
        if (strip is null || strip.Length == 0) return;
        var tileH = rect.Height - 22;
        var tileW = tileH * StripW / StripH;
        var top = rect.Top + 18;
        var fps = Seq.FrameRate.ToDouble();
        var duration = Math.Max(0.001, media.Duration.ToDouble());
        var left = Math.Max(rect.Left, HeaderWidth);
        var right = Math.Min(rect.Right, Bounds.Width);
        // Tiles are anchored to the clip start so they move with it while scrolling.
        var firstTile = Math.Max(0, Math.Floor((left - rect.Left) / tileW));
        using (ctx.PushOpacity(hidden ? 0.35 : 0.9))
            for (var x = rect.Left + firstTile * tileW; x < right; x += tileW)
            {
                var sourceFrame = clip.SourceIn + (XToFrameExact(x + tileW / 2) - clip.Start) * clip.Speed;
                var i = media.IsStill ? 0 : (int)Math.Clamp(sourceFrame / fps / duration * strip.Length, 0, strip.Length - 1);
                ctx.DrawImage(strip[i], new Rect(0, 0, StripW, StripH), new Rect(x, top, tileW, tileH));
            }
    }

    private static Avalonia.Media.Imaging.Bitmap ToBitmap(byte[] rgba)
    {
        var bmp = new Avalonia.Media.Imaging.WriteableBitmap(new PixelSize(StripW, StripH), new Vector(96, 96), Avalonia.Platform.PixelFormat.Rgba8888, Avalonia.Platform.AlphaFormat.Opaque);
        using (var fb = bmp.Lock())
            for (var y = 0; y < StripH; y++)
                System.Runtime.InteropServices.Marshal.Copy(rgba, y * StripW * 4, fb.Address + y * fb.RowBytes, StripW * 4);
        return bmp;
    }

    private void DrawWaveform(DrawingContext ctx, Clip clip, MediaAsset media, Rect rect)
    {
        if (!_peaks.TryGetValue(media.Id, out var peaks))
        {
            _peaks[media.Id] = null;
            var buckets = (int)Math.Clamp(media.Duration.ToDouble() * 100, 200, 200_000);
            _ = Task.Run(async () =>
            {
                try
                {
                    var p = await _session.Previews.WaveformPeaksAsync(media, buckets);
                    Avalonia.Threading.Dispatcher.UIThread.Post(() => { _peaks[media.Id] = p; InvalidateVisual(); });
                }
                catch (Exception) { /* waveform is optional; the clip still draws */ }
            });
            return;
        }
        if (peaks is null || peaks.Length == 0) return;
        var fps = Seq.FrameRate.ToDouble();
        var duration = media.Duration.ToDouble();
        var pen = new Pen(new SolidColorBrush(Ui.AudioClipEdge, 0.9), 1);
        var mid = rect.Center.Y + 6;
        var half = (rect.Height - 22) / 2;
        var left = Math.Max(rect.Left, HeaderWidth);
        var right = Math.Min(rect.Right, Bounds.Width);
        var gain = Math.Pow(10, clip.GainDb / 20);
        for (var x = left; x < right; x += 1)
        {
            var frame = clip.SourceIn + (XToFrameExact(x) - clip.Start) * clip.Speed;
            var frame2 = clip.SourceIn + (XToFrameExact(x + 1) - clip.Start) * clip.Speed;
            var b0 = (int)(frame / fps / duration * peaks.Length);
            var b1 = Math.Max(b0 + 1, (int)(frame2 / fps / duration * peaks.Length));
            float peak = 0;
            for (var b = Math.Max(0, b0); b < Math.Min(peaks.Length, b1); b++) peak = Math.Max(peak, peaks[b]);
            var h = Math.Min(1, peak * gain) * half;
            if (h >= 0.5) ctx.DrawLine(pen, new Point(x, mid - h), new Point(x, mid + h));
        }
    }

    private static void DrawText(DrawingContext ctx, string text, Point at, double size, IBrush brush, bool bold = false)
    {
        var ft = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, bold ? UiFontBold : UiFont, size, brush);
        ctx.DrawText(ft, at);
    }

    // ---- interaction ---------------------------------------------------------------------

    private (Track Track, Clip Clip)? HitClip(Point p)
    {
        var track = TrackAt(p.Y);
        if (track is null || p.X < HeaderWidth) return null;
        var frame = XToFrameExact(p.X);
        var clip = track.Clips.FirstOrDefault(c => frame >= c.Start && frame < c.End);
        return clip is null ? null : (track, clip);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Focus();
        var p = e.GetPosition(this);
        if (e.GetCurrentPoint(this).Properties.IsRightButtonPressed && p.X < HeaderWidth && p.Y >= RulerHeight && TrackAt(p.Y) is { } headerTrack)
        {
            TrackMenuRequested?.Invoke(headerTrack);
            e.Handled = true;
            return;
        }
        if (e.GetCurrentPoint(this).Properties.IsRightButtonPressed && p.X >= HeaderWidth && p.Y >= RulerHeight)
        {
            // Right-click: select the clip under the pointer (keeping a multi-selection that contains it) and ask for a menu.
            var target = HitClip(p);
            if (target is { } t && !_selected.Contains(t.Clip.Id)) Select(t.Clip.Id);
            ClipMenuRequested?.Invoke(target?.Clip.Id, XToFrame(p.X), p);
            e.Handled = true;
            return;
        }
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;

        if (p.X < HeaderWidth)
        {
            var track = TrackAt(p.Y);
            if (track is null) return;
            var r = TrackRect(DisplayTracks().FindIndex(t => t.Id == track.Id));
            if (track.Kind == TrackKind.Audio && VolumeRect(r) is { } vr && vr.Inflate(2).Contains(p))
            {
                if (e.ClickCount >= 2) { Commit(new SetTrackState(track.Id, VolumeDb: 0), "Reset track volume"); return; }
                _drag = DragMode.Volume;
                _volTrack = track.Id;
                _volFrom = track.VolumeDb;
                _volGesture = $"vol-{Guid.NewGuid():N}";
                _dragOrigin = p;
                e.Pointer.Capture(this);
                e.Handled = true;
                return;
            }
            if (SoloRect(r).Contains(p)) Commit(new SetTrackState(track.Id, Solo: !track.Solo), track.Solo ? "Unsolo track" : "Solo track");
            else if (MuteRect(r).Contains(p)) Commit(new SetTrackState(track.Id, Muted: !track.Muted), track.Kind == TrackKind.Video ? "Toggle track visibility" : "Toggle track mute");
            else if (LockRect(r).Contains(p)) Commit(new SetTrackState(track.Id, Locked: !track.Locked), "Toggle track lock");
            return;
        }

        var ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        if (p.Y < RulerHeight)
        {
            _drag = DragMode.Scrub;
            SetPlayhead(XToFrame(p.X));
            e.Pointer.Capture(this);
            return;
        }
        if (Tool == EditTool.Select && e.ClickCount >= 2 && JunctionAt(p) is { } jn)
        {
            JunctionTransitionRequested?.Invoke(jn.Left.Id, "cross_dissolve");
            e.Handled = true;
            return;
        }
        if (HitClip(p) is not { } hit)
        {
            // Empty track area: drag a box to select clips; a plain click deselects and moves the playhead.
            if (!ctrl && !shift) Select(null);
            _drag = DragMode.Marquee;
            _marqueeStart = p;
            _marqueeEnd = p;
            e.Pointer.Capture(this);
            return;
        }

        if (Tool == EditTool.Razor)
        {
            // Cuts where clicked; within a few pixels of the red playhead it cuts exactly at the playhead.
            var at = RazorFrame(p.X, hit.Clip);
            if (at > hit.Clip.Start && at < hit.Clip.End) Commit(new SplitClip(hit.Clip.Id, at), "Razor cut");
            SetPlayhead(at);
            return;
        }
        if (hit.Track.Kind == TrackKind.Video && !hit.Track.Locked && p.Y >= TrackRect(DisplayTracks().FindIndex(t => t.Id == hit.Track.Id)).Bottom - 3 - KeyStrip
            && KeyFrames(hit.Clip).Cast<long?>().FirstOrDefault(f => Math.Abs(FrameToX(hit.Clip.Start + f!.Value) - p.X) <= 6) is { } key)
        {
            // Keyframe on the clip: retime it by dragging.
            if (!_selected.Contains(hit.Clip.Id)) Select(hit.Clip.Id);
            _drag = DragMode.Keyframe;
            _dragClip = hit.Clip;
            _dragTrack = hit.Track;
            _dragOrigin = p;
            _keyFrom = _keyTo = key;
            e.Pointer.Capture(this);
            return;
        }
        if (ctrl) { ToggleSelect(hit.Clip.Id); return; }
        if (shift) { if (!_selected.Contains(hit.Clip.Id)) { _selected.Add(hit.Clip.Id); SetPrimary(hit.Clip.Id); } return; }
        if (!_selected.Contains(hit.Clip.Id)) Select(hit.Clip.Id);
        else SetPrimary(hit.Clip.Id);
        _dragClip = hit.Clip;
        _dragTrack = hit.Track;
        _previewTrack = hit.Track;
        _previewStart = hit.Clip.Start;
        _previewEnd = hit.Clip.End;
        _dragOrigin = p;
        var x0 = FrameToX(hit.Clip.Start);
        var x1 = FrameToX(hit.Clip.End);
        var grab = Grab(x1 - x0);
        _drag = p.X - x0 <= grab ? DragMode.TrimStart : x1 - p.X <= grab ? DragMode.TrimEnd : DragMode.Move;
        // Rate Stretch (R): dragging anywhere on a clip moves its end and changes the speed instead of trimming.
        if (Tool == EditTool.RateStretch)
            _drag = hit.Clip.IsTitle || _session.Project.FindMedia(hit.Clip.MediaId) is not { IsStill: false } ? DragMode.None : DragMode.TrimEnd;
        if (hit.Track.Locked) _drag = DragMode.None;
        e.Pointer.Capture(this);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var p = e.GetPosition(this);
        if (_drag == DragMode.None)
        {
            var hover = HitClip(p);
            var nearEdge = hover is { } h && (p.X - FrameToX(h.Clip.Start) <= Grab(FrameToX(h.Clip.End) - FrameToX(h.Clip.Start)) || FrameToX(h.Clip.End) - p.X <= Grab(FrameToX(h.Clip.End) - FrameToX(h.Clip.Start)));
            Cursor = Tool == EditTool.Razor && hover is not null ? new Cursor(StandardCursorType.Cross)
                : nearEdge ? new Cursor(StandardCursorType.SizeWestEast) : hover is not null ? new Cursor(StandardCursorType.SizeAll) : Cursor.Default;
            var razorAt = Tool == EditTool.Razor && hover is { } rh ? RazorFrame(p.X, rh.Clip) : (long?)null;
            var junction = Tool == EditTool.Select ? JunctionAt(p) : null;
            if (razorAt != _razorHover || junction?.Frame != _junction?.Frame || junction?.Track.Id != _junction?.Track.Id)
            {
                _razorHover = razorAt;
                _junction = junction;
                InvalidateVisual();
            }
            return;
        }
        if (_drag == DragMode.Scrub)
        {
            SetPlayhead(XToFrame(p.X));
            return;
        }
        if (_drag == DragMode.Volume && _volTrack is not null)
        {
            // 0.25 dB per pixel (Shift: fine, 0.05 dB); snaps to 0 dB near it.
            var step = e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? 0.05 : 0.25;
            var db = Math.Clamp(Math.Round((_volFrom + (p.X - _dragOrigin.X) * step) * 10) / 10, Track.MinVolumeDb, Track.MaxVolumeDb);
            if (Math.Abs(db) < 0.6) db = 0;
            var r = _session.Engine.Execute(new EditRequest { Label = "Track volume", Commands = [new SetTrackState(_volTrack, VolumeDb: db)], MergeKey = _volGesture });
            if (!r.Success) ErrorRaised?.Invoke(r.ErrorSummary);
            return;
        }
        if (_drag == DragMode.Marquee)
        {
            _marqueeEnd = p;
            InvalidateVisual();
            return;
        }
        if (_dragClip is null || _dragTrack is null) return;
        var delta = (long)Math.Round((p.X - _dragOrigin.X) / PixelsPerFrame);
        if (_drag == DragMode.Keyframe)
        {
            var target = Math.Clamp(_keyFrom + delta, 0, _dragClip.Length - 1);
            if (Snapping && Math.Abs(FrameToX(_dragClip.Start + target) - FrameToX(Playhead)) <= SnapPixels && Playhead >= _dragClip.Start && Playhead < _dragClip.End) target = Playhead - _dragClip.Start;
            _keyTo = target;
            InvalidateVisual();
            return;
        }
        switch (_drag)
        {
            case DragMode.Move:
                var start = Math.Max(0, Snap(_dragClip.Start + delta, _dragClip.Id, out var snappedStart)
                    ? snappedStart
                    : Snap(_dragClip.End + delta, _dragClip.Id, out var snappedEnd) ? snappedEnd - _dragClip.Length : _dragClip.Start + delta);
                _previewStart = start;
                _previewEnd = start + _dragClip.Length;
                var over = TrackAt(p.Y);
                _previewTrack = over is not null && over.Kind == _dragTrack.Kind ? over : _dragTrack;
                break;
            case DragMode.TrimStart:
                var s = _dragClip.Start + delta;
                if (Snap(s, _dragClip.Id, out var ss)) s = ss;
                _previewStart = Math.Clamp(s, 0, _dragClip.End - 1);
                break;
            case DragMode.TrimEnd:
                var en = _dragClip.End + delta;
                if (Snap(en, _dragClip.Id, out var se)) en = se;
                _previewEnd = Math.Max(_dragClip.Start + 1, en);
                break;
        }
        InvalidateVisual();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        e.Pointer.Capture(null);
        var mode = _drag;
        _drag = DragMode.None;
        if (mode == DragMode.Marquee && _marqueeStart is { } ms)
        {
            _marqueeStart = null;
            var box = new Rect(ms, _marqueeEnd).Normalize();
            if (box.Width < 4 && box.Height < 4) SetPlayhead(XToFrame(ms.X));
            else
            {
                var tracks = DisplayTracks();
                var hits = new List<string>(_selected);
                for (var i = 0; i < tracks.Count; i++)
                {
                    var row = TrackRect(i);
                    if (row.Bottom < box.Top || row.Top > box.Bottom) continue;
                    foreach (var c in tracks[i].Clips)
                        if (FrameToX(c.End) >= box.Left && FrameToX(c.Start) <= box.Right && !hits.Contains(c.Id)) hits.Add(c.Id);
                }
                SelectMany(hits);
            }
            InvalidateVisual();
            return;
        }
        if (_dragClip is null || _dragTrack is null || mode is DragMode.None or DragMode.Scrub) { _dragClip = null; return; }
        var clip = _dragClip;
        _dragClip = null;
        if (mode == DragMode.Keyframe)
        {
            if (_keyTo != _keyFrom)
            {
                var cmds = new List<EditCommand>();
                foreach (var (path, value) in Animated(clip))
                    if (value.Keys.Find(k => k.Frame == _keyFrom) is { } k)
                    {
                        cmds.Add(new RemoveKeyframe(clip.Id, path, _keyFrom));
                        cmds.Add(new SetKeyframe(clip.Id, path, _keyTo, k.Value, k.Easing));
                    }
                var r = _session.Engine.Execute("Move keyframes", [.. cmds]);
                if (!r.Success) ErrorRaised?.Invoke(r.ErrorSummary);
            }
            InvalidateVisual();
            return;
        }
        switch (mode)
        {
            case DragMode.Move when _selected.Count > 1 && _previewStart != clip.Start:
                Commit(new MoveClips([.. _selected], _previewStart - clip.Start), $"Move {_selected.Count} clips");
                break;
            case DragMode.Move when _selected.Count <= 1 && (_previewStart != clip.Start || _previewTrack?.Id != _dragTrack.Id):
                Commit(new MoveClip(clip.Id, _previewStart, _previewTrack?.Id != _dragTrack.Id ? _previewTrack?.Id : null), "Move clip");
                break;
            case DragMode.TrimStart when _previewStart != clip.Start:
                Commit(new TrimClip(clip.Id, TrimEdge.Start, _previewStart), "Trim clip start");
                break;
            case DragMode.TrimEnd when _previewEnd != clip.End && Tool == EditTool.RateStretch:
                // Rate stretch: the same source fills the new length, so the speed changes.
                var speed = Math.Clamp(clip.SourceLength / (double)Math.Max(1, _previewEnd - clip.Start), Core.Model.Clip.MinSpeed, Core.Model.Clip.MaxSpeed);
                Commit(new SetClipSpeed(clip.Id, Math.Round(speed, 4)), $"Speed {speed:0.##}×");
                break;
            case DragMode.TrimEnd when _previewEnd != clip.End:
                Commit(new TrimClip(clip.Id, TrimEdge.End, _previewEnd), "Trim clip end");
                break;
        }
        InvalidateVisual();
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        if (_razorHover is null && _junction is null) return;
        _razorHover = null;
        _junction = null;
        InvalidateVisual();
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        var p = e.GetPosition(this);
        // Ctrl = zoom at the pointer, Alt = track height, Shift or a horizontal wheel = scroll in time,
        // plain wheel = scroll tracks vertically (left to the surrounding scroll viewer).
        if (e.KeyModifiers.HasFlag(KeyModifiers.Control))
            Zoom(e.Delta.Y > 0 ? 1.25 : 0.8, Math.Max(HeaderWidth, p.X));
        else if (e.KeyModifiers.HasFlag(KeyModifiers.Alt))
            SetTrackHeight(TrackHeight + Math.Sign(e.Delta.Y) * 8);
        else if (e.KeyModifiers.HasFlag(KeyModifiers.Shift) || Math.Abs(e.Delta.X) > Math.Abs(e.Delta.Y))
            ScrollBy(-(Math.Abs(e.Delta.X) > Math.Abs(e.Delta.Y) ? e.Delta.X : e.Delta.Y) * 80 / PixelsPerFrame);
        else return;
        e.Handled = true;
    }

    /// <summary>Snaps a frame to the playhead, sequence start, or any other clip edge within a few pixels.</summary>
    /// <summary>Clips, trims and cuts stick to edges and the playhead (toolbar magnet).</summary>
    public bool Snapping { get; set; } = true;

    private bool Snap(long frame, string ignoreClipId, out long snapped)
    {
        snapped = frame;
        if (!Snapping) return false;
        var best = SnapPixels / PixelsPerFrame;
        var found = false;
        var link = _dragClip?.LinkId;
        var targets = Seq.Tracks.SelectMany(t => t.Clips)
            .Where(c => c.Id != ignoreClipId && (link is null || c.LinkId != link))
            .SelectMany(c => new[] { c.Start, c.End }).Append(Playhead).Append(0L);
        foreach (var t in targets)
        {
            var d = Math.Abs(t - frame);
            if (d <= best) { best = d; snapped = t; found = true; }
        }
        return found;
    }

    private void Commit(EditCommand command, string label)
    {
        var r = _session.Engine.Execute(label, command);
        if (!r.Success) ErrorRaised?.Invoke(r.ErrorSummary);
    }
}
