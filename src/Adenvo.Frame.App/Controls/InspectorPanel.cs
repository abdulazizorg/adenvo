using Adenvo.Frame.Core.Commands;
using Adenvo.Frame.Core.Effects;
using Adenvo.Frame.Core.Model;
using Adenvo.Frame.Core.Time;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Effect = Adenvo.Frame.Core.Model.Effect;

namespace Adenvo.Frame.App.Controls;

/// <summary>
/// Contextual properties. Video clip: info, Transform and the Effects stack, every value animatable with
/// keyframes at the playhead. Audio clip: gain. Nothing selected: sequence format.
/// Every control issues an engine command; continuous gestures merge into one undo step.
/// </summary>
public sealed class InspectorPanel : ScrollViewer
{
    private readonly EditorSession _session;
    private readonly StackPanel _stack = new() { Margin = new Thickness(12, 0, 12, 12), Spacing = 4 };
    private readonly List<ScrubNumber> _scrubs = [];
    private readonly List<CurvesEditor> _curves = [];
    private readonly List<KeyframeGraph> _graphs = [];
    internal IReadOnlyList<KeyframeGraph> Graphs => _graphs;
    internal IReadOnlyList<CurvesEditor> CurveEditors => _curves;
    private string? _clipId;
    private long _playhead;
    private bool _pendingRebuild;

    public event Action<string>? ErrorRaised;
    /// <summary>"+ Path (pen)" was pressed for a clip.</summary>
    public event Action<string>? MaskPenRequested;
    /// <summary>Asks the window to move the playhead (keyframe navigation).</summary>
    public event Action<long>? SeekRequested;
    /// <summary>An animation preset was chosen for the shown clip.</summary>
    public event Action<string>? AnimateRequested;

    public static readonly (string Label, int W, int H, Rational Fps)[] SequencePresets =
    [
        ("1080p 23.976", 1920, 1080, new Rational(24000, 1001)),
        ("1080p 24", 1920, 1080, new Rational(24, 1)),
        ("1080p 25", 1920, 1080, new Rational(25, 1)),
        ("1080p 29.97", 1920, 1080, new Rational(30000, 1001)),
        ("1080p 30", 1920, 1080, new Rational(30, 1)),
        ("1080p 50", 1920, 1080, new Rational(50, 1)),
        ("1080p 60", 1920, 1080, new Rational(60, 1)),
        ("720p 30", 1280, 720, new Rational(30, 1)),
        ("2160p 30", 3840, 2160, new Rational(30, 1)),
        ("Vertical 1080×1920 30", 1080, 1920, new Rational(30, 1)),
        ("Square 1080×1080 30", 1080, 1080, new Rational(30, 1)),
        ("Portrait 4:5 1080×1350 30", 1080, 1350, new Rational(30, 1)),
        ("Cinema 21:9 2560×1080 24", 2560, 1080, new Rational(24, 1)),
    ];

    // Without this the theme's ScrollViewer template is not applied to the subclass and the panel cannot scroll.
    protected override Type StyleKeyOverride => typeof(ScrollViewer);

    public InspectorPanel(EditorSession session)
    {
        _session = session;
        Content = _stack;
    }

    public void Show(string? clipId)
    {
        _clipId = clipId;
        Rebuild();
    }

    public void SetPlayhead(long frame)
    {
        if (frame == _playhead) return;
        _playhead = frame;
        if (_clipId is not null) Rebuild();
    }

    public void Rebuild()
    {
        // Never tear down a control the user is dragging or typing into; refresh when the gesture ends.
        if (_scrubs.Any(s => s.IsInteracting) || _curves.Any(c => c.IsInteracting) || _graphs.Any(g => g.IsInteracting)) { _pendingRebuild = true; return; }
        _pendingRebuild = false;
        var offset = Offset;
        _stack.Children.Clear();
        _scrubs.Clear();
        _curves.Clear();
        _graphs.Clear();
        _target = _stack;
        var seq = _session.Project.ActiveSequence;
        if (_clipId is not null && seq.FindClip(_clipId) is { } hit) ClipView(seq, hit.Track, hit.Clip);
        else SequenceView(seq);
        Offset = offset;
    }

    private void SequenceView(Sequence seq)
    {
        Header("Sequence");
        Row("Name", seq.Name);
        Row("Frame size", $"{seq.Width} × {seq.Height}");
        Row("Frame rate", $"{seq.FrameRate.ToDouble():0.###} fps ({seq.FrameRate})");
        Row("Audio", $"{seq.SampleRate} Hz stereo");
        Row("Duration", $"{Timebase.ToTimecode(seq.Duration, seq.FrameRate)} ({seq.Duration} frames)");
        Row("Color", "Rec.709 SDR (working and output)");

        var empty = seq.Tracks.All(t => t.Clips.Count == 0);
        var combo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, ItemsSource = SequencePresets.Select(p => p.Label).ToList() };
        combo.SelectedIndex = Array.FindIndex(SequencePresets, p => p.W == seq.Width && p.H == seq.Height && p.Fps == seq.FrameRate);
        combo.SelectionChanged += (_, _) =>
        {
            if (combo.SelectedIndex < 0) return;
            var p = SequencePresets[combo.SelectedIndex];
            if (p.W == seq.Width && p.H == seq.Height && p.Fps == seq.FrameRate) return;
            Commit(new SetSequenceFormat(seq.Id, p.W, p.H, empty ? p.Fps : null), "Change sequence format");
        };
        Label("Format preset");
        Add(combo);
        Hint(empty
            ? "Frame rate can change while the sequence is empty."
            : "The sequence has clips: only the frame size changes; the frame rate stays fixed so clip timing is preserved.");
        Hint("Select a clip on the timeline to inspect it.");
    }

    private void ClipView(Sequence seq, Track track, Clip clip)
    {
        if (clip.Title is { } title)
        {
            Header(title.IsShape ? "Shape" : "Title");
            Row("Track", track.Name + (track.Locked ? " (locked)" : ""));
            Row("In / Out", $"{Timebase.ToTimecode(clip.Start, seq.FrameRate)} – {Timebase.ToTimecode(clip.End, seq.FrameRate)}");
            TitleView(clip, track, title);
            VisualView(clip, track);
            return;
        }
        var media = _session.Project.FindMedia(clip.MediaId);
        Header(track.Kind == TrackKind.Video ? "Video clip" : "Audio clip");
        Row("Media", media?.Name ?? "missing");
        Row("Track", track.Name + (track.Locked ? " (locked)" : ""));
        Row("In / Out", $"{Timebase.ToTimecode(clip.Start, seq.FrameRate)} – {Timebase.ToTimecode(clip.End, seq.FrameRate)}");
        Row("Duration", $"{Timebase.ToTimecode(clip.Length, seq.FrameRate)} ({clip.Length} frames)");
        Row("Source in", $"{Timebase.FormatSeconds(Timebase.FrameToSeconds(clip.SourceIn, seq.FrameRate))} (frame {clip.SourceIn})");
        if (clip.LinkId is not null) Row("Linked", "moves, trims, splits and deletes with its audio");
        if (media?.Video is { } v) Row("Source", $"{v.Width}×{v.Height} {v.FrameRate.ToDouble():0.###} fps {v.Codec}");
        if (media?.Audio is { } a) Row("Audio", $"{a.SampleRate} Hz {a.Channels} ch {a.Codec}");
        if (media is { IsStill: false }) SpeedView(clip, track);

        if (track.Kind == TrackKind.Audio)
        {
            Section("Audio");
            var gain = new ScrubNumber("Gain", clip.GainDb, ClipLimits.MinGainDb, ClipLimits.MaxGainDb, 0.1, 0, "dB", false, false, !track.Locked);
            Hook(gain);
            gain.Changing += (value, gesture) => Commit(new SetClipProperties(clip.Id, GainDb: value), "Change clip gain", gesture);
            Add(gain);
            return;
        }
        VisualView(clip, track);
    }

    /// <summary>
    /// Speed: a multiplier (0.1×–10×) with presets — faster clips get shorter and later clips follow — and, for video
    /// clips, a speed ramp drawn as a curve with points: drag a point up to speed up, down to slow down, double-click
    /// to add points; the line between points is linear (or eased via right-click).
    /// </summary>
    private void SpeedView(Clip clip, Track track)
    {
        Section("Speed");
        var speed = new ScrubNumber("Speed", clip.Speed, Core.Model.Clip.MinSpeed, Core.Model.Clip.MaxSpeed, 0.05, 1, "×", false, false, !track.Locked);
        Hook(speed);
        speed.Changing += (value, gesture) => Commit(new SetClipSpeed(clip.Id, Math.Round(value, 2)), "Change speed", gesture);
        Add(speed);
        var presets = new WrapPanel { Margin = new Thickness(22, 2, 0, 0) };
        foreach (var x in new[] { 0.25, 0.5, 0.75, 1, 1.5, 2, 3, 4 })
        {
            var b = new Button
            {
                Content = $"{x:0.##}×", FontSize = 11, Padding = new Thickness(7, 2), Margin = new Thickness(0, 0, 4, 4), IsEnabled = !track.Locked,
                Background = Math.Abs(clip.Speed - x) < 0.005 ? Ui.B(Ui.Accent) : Ui.B(Ui.PanelRaised),
            };
            ToolTip.SetTip(b, x < 1 ? "Slow motion: the clip gets longer" : x > 1 ? "Faster: the clip gets shorter" : "Normal speed");
            b.Click += (_, _) => Commit(new SetClipSpeed(clip.Id, x), $"Speed {x:0.##}×");
            presets.Children.Add(b);
        }
        Add(presets);
        if (track.Kind == TrackKind.Video)
        {
            var rel = Math.Clamp(_playhead - clip.Start, 0, clip.Length - 1);
            if (!clip.SpeedRamp.IsAnimated)
            {
                var ramp = new Button { Content = "＋ Speed ramp (curve with points)", HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center, Margin = new Thickness(22, 4, 0, 0), IsEnabled = !track.Locked };
                ToolTip.SetTip(ramp, "Adds a speed curve: drag its points up for faster, down for slower; double-click the curve to add a point");
                ramp.Click += (_, _) =>
                {
                    var r = _session.Engine.Execute("Add speed ramp",
                        new SetKeyframe(clip.Id, "time.speed", 0, 1), new SetKeyframe(clip.Id, "time.speed", clip.Length / 2, 1), new SetKeyframe(clip.Id, "time.speed", clip.Length - 1, 1));
                    if (!r.Success) ErrorRaised?.Invoke(r.ErrorSummary);
                };
                Add(ramp);
            }
            else
            {
                AddParam(clip, track, "time.speed", EffectCatalog.SpeedRampDef, clip.SpeedRamp, rel);
                var clear = new Button { Content = "Remove speed ramp", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(22, 2, 0, 0), FontSize = 11, IsEnabled = !track.Locked };
                clear.Click += (_, _) => { var r = _session.Engine.Execute("Remove speed ramp", new ClearKeyframes(clip.Id, "time.speed", 0), new SetParam(clip.Id, "time.speed", 1)); if (!r.Success) ErrorRaised?.Invoke(r.ErrorSummary); };
                Add(clear);
            }
        }
        Hint("Audio keeps its pitch and follows the speed. Rate Stretch tool (R): drag a clip's end to set its speed visually.");
    }

    private void TitleView(Clip clip, Track track, TitleContent t)
    {
        var enabled = !track.Locked;
        void Set(TitleContent next, string label, string? gesture = null) => Commit(new SetTitle(clip.Id, next), label, gesture);

        if (t.IsShape)
        {
            // Vector shape (pen tool or decorative frame): fill, line and shadow.
            Section("Shape");
            var filled = new CheckBox { Content = "Fill the shape", IsChecked = t.ShapeFilled, IsEnabled = enabled, Margin = new Thickness(22, 2, 0, 2) };
            filled.IsCheckedChanged += (_, _) => { if ((filled.IsChecked == true) != t.ShapeFilled) Set(t with { ShapeFilled = filled.IsChecked == true }, "Shape fill on/off"); };
            Add(filled);
            Color("Fill", t.Color, c => t with { Color = c });
            Number("Line width", t.OutlineWidth, 0, 100, 0.5, 0, "px", v => t with { OutlineWidth = v });
            Color("Line color", t.OutlineColor, c => t with { OutlineColor = c });
            Section("Shadow");
            Number("Shadow", t.ShadowOpacity, 0, 100, 1, 60, "%", v => t with { ShadowOpacity = v });
            Number("Shadow distance", t.ShadowDistance, 0, 500, 0.5, 4, "px", v => t with { ShadowDistance = v });
            Number("Shadow softness", t.ShadowBlur, 0, 200, 0.5, 6, "px", v => t with { ShadowBlur = v });
            Color("Shadow color", t.ShadowColor, c => t with { ShadowColor = c });
            Hint("Move, scale and rotate the shape in the monitor or in Transform below; effects and keyframes work on shapes too. Draw a new one with the pen (P).");
            return;
        }

        Section("Text");
        var text = new TextBox { Text = t.Text, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 64, MaxHeight = 160, IsEnabled = enabled, FontSize = 13 };
        ToolTip.SetTip(text, "Title text (Unicode). Enter = new line. Applied when you leave the box or press Ctrl+Enter.");
        void ApplyText() { if (text.Text is { } s && s != t.Text) Set(t with { Text = s }, "Edit title text"); }
        text.LostFocus += (_, _) => ApplyText();
        text.KeyDown += (_, e) => { if (e.Key == Avalonia.Input.Key.Enter && e.KeyModifiers.HasFlag(Avalonia.Input.KeyModifiers.Control)) { ApplyText(); e.Handled = true; } };
        Add(text);

        var fonts = FontManager.Current.SystemFonts.Select(f => f.Name).Distinct().Order(StringComparer.OrdinalIgnoreCase).ToList();
        if (!fonts.Contains(t.FontFamily)) fonts.Insert(0, t.FontFamily);
        var font = new ComboBox { ItemsSource = fonts, SelectedItem = t.FontFamily, HorizontalAlignment = HorizontalAlignment.Stretch, IsEnabled = enabled, IsTextSearchEnabled = true, MaxDropDownHeight = 360 };
        ToolTip.SetTip(font, "Font family (installed system fonts). Missing glyphs fall back to a system font that has them.");
        font.SelectionChanged += (_, _) => { if (font.SelectedItem is string f && f != t.FontFamily) Set(t with { FontFamily = f }, "Change font"); };
        Label("Font");
        Add(font);

        var styleRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Margin = new Thickness(0, 6, 0, 0) };
        Avalonia.Controls.Primitives.ToggleButton Toggle(string content, string tip, bool on, Action<bool> apply)
        {
            var b = new Avalonia.Controls.Primitives.ToggleButton { Content = content, IsChecked = on, IsEnabled = enabled, MinWidth = 34, HorizontalContentAlignment = HorizontalAlignment.Center };
            ToolTip.SetTip(b, tip);
            b.IsCheckedChanged += (_, _) => { if ((b.IsChecked == true) != on) apply(b.IsChecked == true); };
            styleRow.Children.Add(b);
            return b;
        }
        Toggle("B", "Bold", t.Bold, v => Set(t with { Bold = v }, "Bold"));
        Toggle("I", "Italic", t.Italic, v => Set(t with { Italic = v }, "Italic"));
        styleRow.Children.Add(new Border { Width = 10 });
        foreach (var (align, glyph) in new[] { (TextAlign.Left, "⯇ Left"), (TextAlign.Center, "Center"), (TextAlign.Right, "Right ⯈") })
            Toggle(glyph, $"Align {align.ToString().ToLowerInvariant()}", t.Align == align, v => { if (v) Set(t with { Align = align }, "Align text"); });
        Add(styleRow);

        void Number(string label, double value, double min, double max, double step, double def, string unit, Func<double, TitleContent> apply)
        {
            var s = new ScrubNumber(label, value, min, max, step, def, unit, false, false, enabled);
            Hook(s);
            s.Changing += (v, gesture) => Set(apply(v), $"Change {label}", gesture);
            Add(s);
        }
        void Color(string label, string value, Func<string, TitleContent> apply)
        {
            var row = new DockPanel { Margin = new Thickness(22, 2, 0, 2) };
            row.Children.Add(new TextBlock { Text = label, Width = 104, FontSize = 12, Foreground = Ui.B(Ui.TextDim), VerticalAlignment = VerticalAlignment.Center });
            var picker = new ColorPicker { Color = Avalonia.Media.Color.Parse(value), IsEnabled = enabled, IsAlphaEnabled = true, HorizontalAlignment = HorizontalAlignment.Left };
            picker.ColorChanged += (_, e) =>
            {
                var hex = $"#{e.NewColor.A:X2}{e.NewColor.R:X2}{e.NewColor.G:X2}{e.NewColor.B:X2}";
                if (!string.Equals(hex, value, StringComparison.OrdinalIgnoreCase)) Set(apply(hex), $"Change {label}", $"color:{clip.Id}:{label}");
            };
            row.Children.Add(picker);
            Add(row);
        }

        Number("Size", t.FontSize, 4, 1000, 1, 96, "px", v => t with { FontSize = v });
        Color("Fill", t.Color, c => t with { Color = c });
        Number("Line spacing", t.LineSpacing, 0.5, 4, 0.01, 1.2, "×", v => t with { LineSpacing = v });
        Number("Tracking", t.LetterSpacing, -50, 500, 0.5, 0, "px", v => t with { LetterSpacing = v });
        Number("Wrap width", t.WrapWidth, 0, 100, 1, 90, "%", v => t with { WrapWidth = v });

        Section("Outline & shadow");
        Number("Outline", t.OutlineWidth, 0, 100, 0.5, 0, "px", v => t with { OutlineWidth = v });
        Color("Outline color", t.OutlineColor, c => t with { OutlineColor = c });
        Number("Shadow", t.ShadowOpacity, 0, 100, 1, 60, "%", v => t with { ShadowOpacity = v });
        Number("Shadow distance", t.ShadowDistance, 0, 500, 0.5, 4, "px", v => t with { ShadowDistance = v });
        Number("Shadow softness", t.ShadowBlur, 0, 200, 0.5, 6, "px", v => t with { ShadowBlur = v });
        Color("Shadow color", t.ShadowColor, c => t with { ShadowColor = c });

        Section("Background");
        Number("Opacity", t.BackgroundOpacity, 0, 100, 1, 0, "%", v => t with { BackgroundOpacity = v });
        Number("Padding", t.BackgroundPadding, 0, 500, 1, 24, "px", v => t with { BackgroundPadding = v });
        Color("Box color", t.BackgroundColor, c => t with { BackgroundColor = c });
        Hint("Position, scale, rotation, opacity and their keyframes are in Transform below; effects apply to titles too.");
    }

    private void VisualView(Clip clip, Track track)
    {
        var rel = Math.Clamp(_playhead - clip.Start, 0, clip.Length - 1);
        var inside = _playhead >= clip.Start && _playhead < clip.End;
        Section("Transform");
        var tr = clip.Transform;
        foreach (var def in EffectCatalog.TransformParams)
        {
            var value = tr.Get(def.Name);
            AddParam(clip, track, $"transform.{def.Name}", def, value, rel);
        }
        var animate = new Button { Content = "✦  Animate (one click)…", HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 8, 0, 0), IsEnabled = !track.Locked };
        ToolTip.SetTip(animate, "Fades, zooms, slides and pops made of normal keyframes you can still edit here");
        var presets = new MenuFlyout();
        foreach (var group in AnimationPresets.All.GroupBy(a => a.Group))
        {
            var g = new MenuItem { Header = group.Key };
            foreach (var preset in group)
            {
                var mi = new MenuItem { Header = preset.Label };
                ToolTip.SetTip(mi, preset.Description);
                mi.Click += (_, _) => AnimateRequested?.Invoke(preset.Id);
                g.Items.Add(mi);
            }
            presets.Items.Add(g);
        }
        animate.Flyout = presets;
        Add(animate);
        Hint("Easy: pick a preset. Exact: click ○ next to a value to add a keyframe at the playhead, move the playhead, change the value. Animated values show a graph: drag ◆ to retime or reshape, right-click ◆ for easing.");
        var speed = new CheckBox { Content = "Graphs show speed (how fast values change)", IsChecked = KeyframeGraph.ShowSpeed, FontSize = 11.5 };
        speed.IsCheckedChanged += (_, _) => { KeyframeGraph.ShowSpeed = speed.IsChecked == true; foreach (var g in _graphs) g.InvalidateVisual(); };
        Add(speed);

        MasksView(clip, track, rel);
        TransitionsView(clip, track);

        Section("Effects");
        if (!inside) Hint("The playhead is outside this clip; keyframes are set at its nearest frame.");
        for (var i = 0; i < clip.Effects.Count; i++) AddEffect(clip, track, clip.Effects[i], i, rel);
        Add(AddEffectButton(clip, track));
        Hint("Effects run top to bottom, then the transform. ◆ = keyframe at the playhead, ◇ = animated. Drag a value; Shift = coarse, Ctrl = fine.");
    }

    private void MasksView(Clip clip, Track track, long rel)
    {
        Section("Masks");
        var enabled = !track.Locked;
        foreach (var m in clip.Masks)
        {
            var head = new DockPanel { Margin = new Thickness(0, 8, 0, 2) };
            var remove = Ui.ToolButton("✕", "Remove mask", (_, _) => Commit(new RemoveMask(clip.Id, m.Id), "Remove mask"));
            remove.IsEnabled = enabled;
            DockPanel.SetDock(remove, Dock.Right);
            head.Children.Add(remove);
            var invert = new CheckBox { Content = "Invert", IsChecked = m.Inverted, IsEnabled = enabled, FontSize = 12, Margin = new Thickness(6, 0) };
            ToolTip.SetTip(invert, "Keep the outside of the shape instead of the inside");
            invert.IsCheckedChanged += (_, _) => { if ((invert.IsChecked == true) != m.Inverted) Commit(new SetMask(clip.Id, m.Id, Inverted: invert.IsChecked == true), "Invert mask"); };
            DockPanel.SetDock(invert, Dock.Right);
            head.Children.Add(invert);
            var mode = new ComboBox { ItemsSource = Enum.GetNames<MaskMode>(), SelectedItem = m.Mode.ToString(), IsEnabled = enabled, FontSize = 12, MinHeight = 24, Margin = new Thickness(6, 0, 0, 0) };
            ToolTip.SetTip(mode, "How this mask combines with the masks above it: Add (union), Subtract (cut out), Intersect (overlap only)");
            mode.SelectionChanged += (_, _) => { if (Enum.TryParse<MaskMode>(mode.SelectedItem as string, out var v) && v != m.Mode) Commit(new SetMask(clip.Id, m.Id, Mode: v), "Change mask mode"); };
            DockPanel.SetDock(mode, Dock.Right);
            head.Children.Add(mode);
            if (m.Shape == MaskShape.Path)
                head.Children.Add(new TextBlock { Text = $"Path · {m.Points?.Count ?? 0} points", FontSize = 12, Foreground = Ui.B(Ui.Text), VerticalAlignment = VerticalAlignment.Center });
            else
            {
                var shape = new ComboBox { ItemsSource = new[] { nameof(MaskShape.Ellipse), nameof(MaskShape.Rectangle) }, SelectedItem = m.Shape.ToString(), IsEnabled = enabled, FontSize = 12, MinHeight = 24 };
                shape.SelectionChanged += (_, _) => { if (Enum.TryParse<MaskShape>(shape.SelectedItem as string, out var v) && v != m.Shape) Commit(new SetMask(clip.Id, m.Id, Shape: v), "Change mask shape"); };
                head.Children.Add(shape);
            }
            Add(new Border { Height = 1, Background = Ui.B(Ui.Border), Margin = new Thickness(0, 6, 0, 0) });
            Add(head);
            // A path mask's outline is edited in the monitor (vertices, handles, centre dot); centre/size/rotation do not apply.
            foreach (var p in EffectCatalog.MaskParams.Where(p => m.Shape != MaskShape.Path || p.Name is "feather" or "expansion" or "opacity"))
                AddParam(clip, track, $"mask.{m.Id}.{p.Name}", p, m.Params.GetValueOrDefault(p.Name) ?? new AnimatedValue(p.Default), rel);
            if (m.Shape == MaskShape.Path) Hint("Edit the outline in the monitor: drag a vertex, a handle (Alt = one side only) or the centre dot to move the whole path. The outline itself is not animated yet.");
        }
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(0, 8, 0, 0) };
        foreach (var s in new[] { MaskShape.Ellipse, MaskShape.Rectangle })
        {
            var b = new Button { Content = $"+ {s}", IsEnabled = enabled, FontSize = 12 };
            ToolTip.SetTip(b, $"Add a {s.ToString().ToLowerInvariant()} mask: only the inside stays visible (feathered edge). Animate it with the ◇ buttons.");
            b.Click += (_, _) => Commit(new AddMask(clip.Id, s), $"Add {s.ToString().ToLowerInvariant()} mask");
            buttons.Children.Add(b);
        }
        var pen = new Button { Content = "+ Path (pen)", IsEnabled = enabled, FontSize = 12 };
        ToolTip.SetTip(pen, "Draw a polygon or curved mask in the monitor: click for a corner, click-drag for a smooth point, click the first point (or Enter) to close. Esc cancels.");
        pen.Click += (_, _) => MaskPenRequested?.Invoke(clip.Id);
        buttons.Children.Add(pen);
        Add(buttons);
        if (clip.Masks.Count == 0) Hint("Masks hide parts of the clip through its alpha (centre and size in % of the clip picture).");
    }

    private void TransitionsView(Clip clip, Track track)
    {
        Section("Transitions");
        var enabled = !track.Locked;
        var fps = _session.Project.ActiveSequence.FrameRate;
        foreach (var edge in new[] { ClipEdge.Start, ClipEdge.End })
        {
            var t = track.Transitions.Find(x => edge == ClipEdge.Start ? x.ToClipId == clip.Id : x.FromClipId == clip.Id);
            var label = edge == ClipEdge.Start ? "In" : "Out";
            if (t is null)
            {
                var row = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };
                row.Children.Add(new TextBlock { Text = label, Width = 40, FontSize = 12, Foreground = Ui.B(Ui.TextDim), VerticalAlignment = VerticalAlignment.Center });
                var add = new Button { Content = $"+ Add at {edge.ToString().ToLowerInvariant()}", IsEnabled = enabled, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center };
                var menu = new MenuFlyout();
                foreach (var def in TransitionCatalog.All)
                {
                    var item = new MenuItem { Header = def.Label };
                    ToolTip.SetTip(item, def.Description);
                    item.Click += (_, _) => Commit(new AddTransition(clip.Id, edge, def.Type, Math.Max(1, (long)Math.Round(fps.ToDouble()))), $"Add {def.Label}");
                    menu.Items.Add(item);
                }
                add.Flyout = menu;
                row.Children.Add(add);
                Add(row);
                continue;
            }
            if (TransitionRules.HeldFrames(_session.Project, track, t) is var held and > 0)
                Hint($"{label}: {held} frame(s) repeat a still frame because a clip has no spare footage there. Trim the clips a little to use real motion.");
            var head = new DockPanel { Margin = new Thickness(0, 6, 0, 2) };
            head.Children.Add(new TextBlock { Text = label, Width = 40, FontSize = 12, Foreground = Ui.B(Ui.TextDim), VerticalAlignment = VerticalAlignment.Center });
            var remove = Ui.ToolButton("✕", "Remove transition", (_, _) => Commit(new RemoveTransition(t.Id), "Remove transition"));
            remove.IsEnabled = enabled;
            DockPanel.SetDock(remove, Dock.Right);
            head.Children.Add(remove);
            var type = new ComboBox { ItemsSource = TransitionCatalog.All.Select(d => d.Label).ToList(), SelectedItem = TransitionCatalog.Find(t.Type)?.Label, IsEnabled = enabled, HorizontalAlignment = HorizontalAlignment.Stretch, FontSize = 12 };
            type.SelectionChanged += (_, _) =>
            {
                var def = TransitionCatalog.All.FirstOrDefault(d => d.Label == type.SelectedItem as string);
                if (def is not null && def.Type != t.Type) Commit(new SetTransition(t.Id, TransitionType: def.Type), "Change transition");
            };
            head.Children.Add(type);
            Add(head);

            var duration = new ScrubNumber("Duration", t.Duration, 1, 10_000, 1, Math.Round(fps.ToDouble()), "frames", false, false, enabled);
            Hook(duration);
            duration.Changing += (v, gesture) => Commit(new SetTransition(t.Id, Duration: (long)Math.Round(v)), "Change transition duration", gesture);
            Add(duration);

            var options = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(22, 2, 0, 2) };
            var twoSided = t.FromClipId is not null && t.ToClipId is not null;
            var align = new ComboBox { ItemsSource = Enum.GetNames<TransitionAlignment>(), SelectedItem = t.Alignment.ToString(), IsEnabled = enabled && twoSided, FontSize = 11, MinHeight = 22 };
            ToolTip.SetTip(align, twoSided ? "Where the transition sits relative to the cut. Center and Start at cut use media after the outgoing clip's out point; Center and End at cut use media before the incoming clip's in point." : "A fade at the clip edge stays inside the clip.");
            align.SelectionChanged += (_, _) => { if (Enum.TryParse<TransitionAlignment>(align.SelectedItem as string, out var a) && a != t.Alignment) Commit(new SetTransition(t.Id, Alignment: a), "Align transition"); };
            var easing = new ComboBox { ItemsSource = Enum.GetNames<Easing>().Where(n => n != nameof(Easing.Hold)).ToList(), SelectedItem = t.Easing.ToString(), IsEnabled = enabled, FontSize = 11, MinHeight = 22 };
            ToolTip.SetTip(easing, "Progress curve of the transition");
            easing.SelectionChanged += (_, _) => { if (Enum.TryParse<Easing>(easing.SelectedItem as string, out var e) && e != t.Easing) Commit(new SetTransition(t.Id, Easing: e), "Change transition easing"); };
            options.Children.Add(align);
            options.Children.Add(easing);
            Add(options);
            if (!twoSided) Hint(edge == ClipEdge.Start ? "No clip touches this edge: the transition fades in from what is below (black on V1)." : "No clip touches this edge: the transition fades out to what is below.");
        }
    }

    private void AddEffect(Clip clip, Track track, Effect fx, int index, long rel)
    {
        var def = EffectCatalog.Find(fx.Type);
        var head = new DockPanel { Margin = new Thickness(0, 10, 0, 2) };
        var enabled = new CheckBox { IsChecked = fx.Enabled, IsEnabled = !track.Locked, MinWidth = 0, Margin = new Thickness(0, 0, 4, 0) };
        ToolTip.SetTip(enabled, "Enable / bypass this effect");
        enabled.IsCheckedChanged += (_, _) => Commit(new SetEffectEnabled(clip.Id, fx.Id, enabled.IsChecked == true), enabled.IsChecked == true ? "Enable effect" : "Bypass effect");
        DockPanel.SetDock(enabled, Dock.Left);
        head.Children.Add(enabled);
        var tools = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
        DockPanel.SetDock(tools, Dock.Right);
        tools.Children.Add(Ui.ToolButton("▲", "Move up (applied earlier)", (_, _) => Commit(new MoveEffect(clip.Id, fx.Id, index - 1), "Reorder effect")));
        tools.Children.Add(Ui.ToolButton("▼", "Move down (applied later)", (_, _) => Commit(new MoveEffect(clip.Id, fx.Id, index + 1), "Reorder effect")));
        tools.Children.Add(Ui.ToolButton("✕", "Remove effect", (_, _) => Commit(new RemoveEffect(clip.Id, fx.Id), $"Remove {def?.Label ?? fx.Type}")));
        foreach (var b in tools.Children) b.IsEnabled = !track.Locked;
        ((Control)tools.Children[0]).IsEnabled &= index > 0;
        ((Control)tools.Children[1]).IsEnabled &= index < _session.Project.ActiveSequence.FindClip(clip.Id)!.Value.Clip.Effects.Count - 1;
        head.Children.Add(tools);
        head.Children.Add(new TextBlock { Text = def?.Label ?? fx.Type, FontWeight = FontWeight.SemiBold, FontSize = 13, VerticalAlignment = VerticalAlignment.Center, Foreground = Ui.B(fx.Enabled ? Ui.Text : Ui.TextDim) });
        Add(new Border { Height = 1, Background = Ui.B(Ui.Border), Margin = new Thickness(0, 6, 0, 0) });
        Add(head);
        if (def is null) return;
        if (fx.Type == "curves")
        {
            AddCurves(clip, track, fx, rel);
            if (def.Note is { } curveNote) Hint(curveNote);
            return;
        }
        foreach (var p in def.Params)
            AddParam(clip, track, $"effect.{fx.Id}.{p.Name}", p, fx.Params.GetValueOrDefault(p.Name) ?? new AnimatedValue(p.Default), rel);
        if (def.Note is { } note) Hint(note);
    }

    private void AddParam(Clip clip, Track track, string path, ParamDef def, AnimatedValue value, long rel)
    {
        var hasKeyHere = value.Keys.Any(k => k.Frame == rel);
        var scrub = new ScrubNumber(def.Label, value.At(rel), def.Min, def.Max, def.Step, def.Default, def.Unit, value.IsAnimated, hasKeyHere, !track.Locked);
        Hook(scrub);
        scrub.Changing += (v, gesture) =>
            Commit(new SetParam(clip.Id, path, v, value.IsAnimated ? rel : null), $"Change {def.Label}", gesture);
        scrub.KeyToggled += () =>
        {
            if (!value.IsAnimated) Commit(new SetKeyframe(clip.Id, path, rel, value.At(rel)), $"Animate {def.Label}");
            else if (hasKeyHere) Commit(new RemoveKeyframe(clip.Id, path, rel), $"Remove {def.Label} keyframe");
            else Commit(new SetKeyframe(clip.Id, path, rel, value.At(rel), value.Keys.LastOrDefault(k => k.Frame <= rel)?.Easing ?? Easing.Linear), $"Add {def.Label} keyframe");
        };
        scrub.KeyCleared += () => Commit(new ClearKeyframes(clip.Id, path, rel), $"Stop animating {def.Label}");
        scrub.KeyStep += dir =>
        {
            var target = dir < 0 ? value.Keys.LastOrDefault(k => k.Frame < rel) : value.Keys.FirstOrDefault(k => k.Frame > rel);
            if (target is not null) SeekRequested?.Invoke(clip.Start + Math.Clamp(target.Frame, 0, clip.Length - 1));
        };
        Add(scrub);
        if (value.IsAnimated)
        {
            // The animation drawn over the clip: retime and reshape keyframes visually, pick easing by right-click.
            var graph = new KeyframeGraph(clip.Id, path, value, clip.Length, def.Min, def.Max, rel) { IsEnabled = !track.Locked };
            _graphs.Add(graph);
            graph.Commit += (cmds, label, gesture) =>
            {
                var r = _session.Execute(new EditRequest { Label = label, Commands = cmds, MergeKey = gesture });
                if (!r.Success) ErrorRaised?.Invoke(r.ErrorSummary);
            };
            graph.Seek += f => SeekRequested?.Invoke(clip.Start + f);
            graph.GestureEnded += () => { if (_pendingRebuild) Avalonia.Threading.Dispatcher.UIThread.Post(Rebuild); };
            Add(graph);
        }
        if (hasKeyHere)
        {
            // Easing of the segment leaving this keyframe.
            var key = value.Keys.First(k => k.Frame == rel);
            // Easing of the segment leaving this keyframe, each choice drawn as its curve.
            var options = Enum.GetValues<Easing>().ToList();
            var easing = new ComboBox
            {
                ItemsSource = options.Select(o =>
                {
                    var row = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 6 };
                    row.Children.Add(KeyframeGraph.CurveIcon(o));
                    row.Children.Add(new TextBlock { Text = KeyframeGraph.Describe(o), FontSize = 11 });
                    return row;
                }).ToList(),
                SelectedIndex = options.IndexOf(key.Easing), FontSize = 11, Margin = new Thickness(22, 0, 0, 2), MinHeight = 22, IsEnabled = !track.Locked, HorizontalAlignment = HorizontalAlignment.Stretch,
            };
            ToolTip.SetTip(easing, "How the value moves from this keyframe to the next");
            easing.SelectionChanged += (_, _) =>
            {
                if (easing.SelectedIndex >= 0 && options[easing.SelectedIndex] is var e && e != key.Easing)
                    Commit(new SetKeyframe(clip.Id, path, rel, key.Value, e), "Change keyframe easing");
            };
            Add(easing);
        }
    }

    private void AddCurves(Clip clip, Track track, Effect fx, long rel)
    {
        var editor = new CurvesEditor((ch, input) => EffectCatalog.Value(fx, CurveMath.ParamName(ch, input), rel), !track.Locked);
        _curves.Add(editor);
        editor.GestureEnded += () => { if (_pendingRebuild) Avalonia.Threading.Dispatcher.UIThread.Post(Rebuild); };
        // Animated points take a keyframe at the playhead, like every other parameter.
        SetParam Point(string ch, int input, double v)
        {
            var name = CurveMath.ParamName(ch, input);
            return new SetParam(clip.Id, $"effect.{fx.Id}.{name}", v, fx.Params.GetValueOrDefault(name)?.IsAnimated == true ? rel : null);
        }
        editor.PointChanged += (ch, input, v, gesture) => Commit(Point(ch, input, v), $"Change {CurveMath.ChannelLabel(ch)} curve", gesture);
        editor.ChannelReset += ch =>
        {
            var r = _session.Engine.Execute($"Reset {CurveMath.ChannelLabel(ch)} curve", [.. CurveMath.Inputs.Select(i => (EditCommand)Point(ch, i, i))]);
            if (!r.Success) ErrorRaised?.Invoke(r.ErrorSummary);
        };
        Add(editor);
        Hint("Drag a point up or down; double-click it to reset. Each channel's curve runs before the RGB curve.");
    }

    private Control AddEffectButton(Clip clip, Track track)
    {
        var button = new Button { Content = "+  Add effect", HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 12, 0, 0), IsEnabled = !track.Locked };
        var menu = new MenuFlyout();
        foreach (var group in EffectCatalog.All.GroupBy(d => d.Category))
        {
            var cat = new MenuItem { Header = group.Key };
            foreach (var def in group)
            {
                var item = new MenuItem { Header = def.Label };
                ToolTip.SetTip(item, def.Description + (def.Note is null ? "" : "\n" + def.Note));
                item.Click += (_, _) => Commit(new AddEffect(clip.Id, def.Type), $"Add {def.Label}");
                cat.Items.Add(item);
            }
            menu.Items.Add(cat);
        }
        button.Flyout = menu;
        return button;
    }

    private void Hook(ScrubNumber s)
    {
        _scrubs.Add(s);
        s.GestureEnded += () => { if (_pendingRebuild) Avalonia.Threading.Dispatcher.UIThread.Post(Rebuild); };
    }

    private void Commit(EditCommand command, string label, string? gesture = null)
    {
        var r = _session.Execute(new EditRequest { Label = label, Commands = [command], MergeKey = gesture });
        if (!r.Success) ErrorRaised?.Invoke(r.ErrorSummary);
    }

    private void Header(string text) => Add(new TextBlock { Text = text, FontSize = 15, FontWeight = FontWeight.SemiBold, Foreground = Ui.B(Ui.Text), Margin = new Thickness(0, 2, 0, 4) });
    private StackPanel _target = null!;
    private static readonly Dictionary<string, bool> Expanded = new() { ["Text"] = true, ["Transform"] = true, ["Effects"] = true, ["Audio"] = true };

    private void Add(Control c) => (_target ?? _stack).Children.Add(c);

    /// <summary>Starts a collapsible section (like the groups in an effect-controls panel); later rows go inside it.</summary>
    private void Section(string text)
    {
        var body = new StackPanel { Spacing = 4, Margin = new Thickness(0, 4, 0, 6) };
        var header = new TextBlock { Text = text.ToUpperInvariant(), FontSize = 11, FontWeight = FontWeight.SemiBold, LetterSpacing = 1.1, Foreground = Ui.B(Ui.Accent) };
        var ex = new Expander
        {
            Header = header, Content = body, IsExpanded = Expanded.GetValueOrDefault(text, true),
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Margin = new Thickness(0, 8, 0, 0), Padding = new Thickness(8, 4),
        };
        ex.Expanded += (_, _) => Expanded[text] = true;
        ex.Collapsed += (_, _) => Expanded[text] = false;
        _stack.Children.Add(ex);
        _target = body;
    }
    private void Label(string text) => Add(new TextBlock { Text = text, FontSize = 11, Foreground = Ui.B(Ui.TextDim), Margin = new Thickness(0, 8, 0, 0) });
    private void Hint(string text) => Add(new TextBlock { Text = text, FontSize = 11, Foreground = Ui.B(Ui.TextDim), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) });

    private void Row(string label, string value)
    {
        var g = new Grid { ColumnDefinitions = new ColumnDefinitions("78,*") };
        g.Children.Add(new TextBlock { Text = label, FontSize = 12, Foreground = Ui.B(Ui.TextDim) });
        var v = new SelectableTextBlock { Text = value, FontSize = 12, Foreground = Ui.B(Ui.Text), TextWrapping = TextWrapping.Wrap };
        Grid.SetColumn(v, 1);
        g.Children.Add(v);
        Add(g);
    }
}
