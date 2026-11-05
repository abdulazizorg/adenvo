using System.Collections.Immutable;
using Adenvo.Frame.Core.Commands;
using Adenvo.Frame.Core.Effects;
using Adenvo.Frame.Core.Model;
using Adenvo.Frame.Media.Compose;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Effect = Adenvo.Frame.Core.Model.Effect;

namespace Adenvo.Frame.App.Controls;

/// <summary>
/// The Color tab: the selected clip's colour grade, organised in collapsible sections (Scopes, Basic Correction,
/// Curves, Color Wheels, HSL Secondary, Creative Looks, Vignette). Every control edits an ordinary effect on the clip
/// (Color Correction, Shadows / Highlights, Curves, Color Wheels, HSL Secondary, Vignette), so it stays editable in
/// Effect Controls, undoable and identical in export. Processing semantics are unchanged from earlier versions, so old
/// grades render exactly as before.
///
/// Rules:
/// - Editing targets one effect instance per section. With several instances of a type, a selector names the one edited
///   (stack position); otherwise the first instance is used. A missing effect is appended to the end of the stack on the
///   first edit, in the same undo step as the edit. Existing effects are never removed or reordered here.
/// - One continuous gesture (drag, wheel drag) is one undo step.
/// - Reset sets every non-animated parameter of the section's effects to its default. Animated parameters keep their
///   keyframes untouched (the status line says how many were kept). The per-control ↺ on an animated value writes the
///   default as a keyframe at the playhead.
/// - Bypass turns the section's effects off (Effect Controls' enable switch); values and keyframes stay.
/// </summary>
public sealed class ColorPanel : ScrollViewer
{
    protected override Type StyleKeyOverride => typeof(ScrollViewer);

    private readonly EditorSession _session;
    private readonly StackPanel _stack = new() { Margin = new Thickness(12, 4, 12, 12), Spacing = 2 };
    private readonly List<ScrubNumber> _scrubs = [];
    private readonly TextBlock _autoInfo = new() { FontSize = 11, Foreground = Ui.B(Ui.TextDim), TextWrapping = TextWrapping.Wrap };
    private string? _clipId;
    private long _playhead;
    private bool _pending;

    public event Action<string>? ErrorRaised;
    public event Action<string>? StatusRaised;
    /// <summary>A keyframe navigation button asks to move the playhead (sequence frame).</summary>
    public event Action<long>? SeekRequested;
    /// <summary>Hovering a look: (preview transform or null, label).</summary>
    public event Action<Func<Project, Project>?, string?>? PreviewRequested;

    private readonly ScopesControl _scopes = new();
    private readonly TextBlock _clip = new() { FontSize = 11, Margin = new Thickness(0, 3, 0, 0) };
    private readonly List<ColorWheel> _wheels = [];
    private readonly List<CurvesEditor> _curves = [];
    private readonly Border _scopesBox;
    internal ScopesControl Scopes => _scopes;

    /// <summary>Section collapsed state (kept while the app runs).</summary>
    private static readonly Dictionary<string, bool> Collapsed = new() { ["vignette"] = false };
    /// <summary>Effect instance chosen per clip and effect type when a clip has several of that type.</summary>
    private readonly Dictionary<(string Clip, string Type), string> _instance = [];

    /// <summary>Concise, accurate tooltips for the colour parameters (the effect catalogue holds ranges and defaults).</summary>
    private static readonly Dictionary<string, string> Tips = new()
    {
        ["color.exposure"] = "Gain in stops (×2 per stop) applied to the gamma-encoded picture. Display-referred, not scene-linear exposure; brights clip at white.",
        ["color.contrast"] = "Steeper or flatter tones around mid grey (code value 128).",
        ["color.brightness"] = "Adds or subtracts a constant level from all channels.",
        ["color.temperature"] = "Warmer (red up, blue down) or cooler. A simple channel gain, not a chromatic-adaptation transform.",
        ["color.tint"] = "Green (negative) or magenta (positive) shift.",
        ["color.saturation"] = "Colour intensity around BT.709 luma: 0 % = greyscale, 100 % = unchanged.",
        ["shadows_highlights.shadows"] = "Lifts (positive) or deepens (negative) the darker tones with a global tone curve.",
        ["shadows_highlights.highlights"] = "Recovers (negative) or boosts (positive) the brighter tones with a global tone curve.",
        ["color_wheels.liftLuma"] = "Raises or lowers the black level (lift).",
        ["color_wheels.gammaLuma"] = "Brightens or darkens the midtones (gamma).",
        ["color_wheels.gainLuma"] = "Raises or lowers the white level (gain).",
        ["hsl_secondary.hue"] = "Centre of the colour range to change (sky ≈ 210°, skin ≈ 25°, grass ≈ 100°).",
        ["hsl_secondary.range"] = "Width of the selected hue range.",
        ["hsl_secondary.softness"] = "How gradually the selection fades at the range edges.",
        ["hsl_secondary.minSat"] = "Pixels less saturated than this are left alone (keeps greys and whites clean).",
        ["hsl_secondary.hueShift"] = "Rotates the hue of the selected colours.",
        ["hsl_secondary.saturation"] = "More or less saturation for the selected colours.",
        ["hsl_secondary.lightness"] = "Lighter or darker selected colours.",
        ["vignette.amount"] = "How dark the edges get.",
        ["vignette.size"] = "Size of the untouched centre area.",
        ["vignette.softness"] = "How gradually the darkening fades in.",
    };

    public ColorPanel(EditorSession session)
    {
        _session = session;
        var kinds = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, Margin = new Thickness(0, 0, 0, 4) };
        foreach (var (kind, label, tip) in new[]
        {
            (ScopeKind.Waveform, "Waveform", "BT.709 luma (Y′) of every column: 0 % = code value 0 (black) at the bottom, 100 % = 255 at the top"),
            (ScopeKind.Parade, "RGB Parade", "Red, green and blue levels side by side: equal heights on greys mean a neutral balance"),
            (ScopeKind.Histogram, "Histogram", "How many pixels have each code value, per channel"),
            (ScopeKind.Vectorscope, "Vectorscope", "BT.709 Cb/Cr: hue is the angle, saturation the distance from the centre; boxes are 75 % colour-bar targets"),
        })
        {
            var b = new Button { Content = label, FontSize = 11, Padding = new Thickness(7, 2), Background = kind == ScopeKind.Waveform ? Ui.B(Ui.PanelRaised) : Brushes.Transparent };
            ToolTip.SetTip(b, tip);
            b.Click += (_, _) =>
            {
                _scopes.SetKind(kind);
                foreach (var other in kinds.Children.OfType<Button>()) other.Background = other == b ? Ui.B(Ui.PanelRaised) : Brushes.Transparent;
                UpdateClipping();
            };
            kinds.Children.Add(b);
        }
        var scopes = new StackPanel();
        scopes.Children.Add(kinds);
        scopes.Children.Add(new Border { Child = _scopes, CornerRadius = new CornerRadius(4), ClipToBounds = true, BorderBrush = Ui.B(Ui.Border), BorderThickness = new Thickness(1) });
        scopes.Children.Add(_clip);
        var signal = new TextBlock
        {
            Text = "Signal: monitor frame · 8-bit full-range R′G′B′ · BT.709",
            FontSize = 10.5, Foreground = Ui.B(Ui.TextDim), TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 2, 0, 0),
        };
        ToolTip.SetTip(signal, "The scopes measure the Program monitor frame (all layers and effects, over black) at preview resolution: 8-bit full-range, gamma-encoded R′G′B′ with BT.709 coefficients. Export converts the same pixels to limited-range Y′CbCr (16–235), so code value 0/255 here is 16/235 in the file. Not scene-linear, not HDR.");
        scopes.Children.Add(signal);
        _scopesBox = new Border { Child = scopes, Margin = new Thickness(0, 4, 0, 0) };
        var root = new StackPanel();
        root.Children.Add(_stack);
        Content = root;
    }

    /// <summary>The monitor showed a new frame: update the scopes.</summary>
    public void ShowFrame(Media.Render.RenderedFrame? frame)
    {
        if (!IsEffectivelyVisible) return;
        _scopes.Show(frame);
        UpdateClipping();
    }

    /// <summary>The scopes are one long-lived control; take it out of the previous rebuild's section first.</summary>
    private Border DetachedScopes()
    {
        if (_scopesBox.Parent is Panel old) old.Children.Remove(_scopesBox);
        return _scopesBox;
    }

    private void UpdateClipping()
    {
        var parts = new List<string>();
        if (_scopes.ClippedHigh > 0.01) parts.Add($"{_scopes.ClippedHigh:P0} of the frame is pure white (clipped)");
        if (_scopes.ClippedLow > 0.01) parts.Add($"{_scopes.ClippedLow:P0} pure black (crushed, or letterbox)");
        _clip.Text = parts.Count == 0 ? "No clipping." : "⚠ " + string.Join("; ", parts) + ".";
        _clip.TextWrapping = TextWrapping.Wrap;
        _clip.Foreground = Ui.B(parts.Count == 0 ? Ui.TextDim : Ui.Playhead);
    }

    public void Show(string? clipId) { _clipId = clipId; Rebuild(); }

    public void SetPlayhead(long frame)
    {
        var old = _playhead;
        _playhead = frame;
        // Keyframe markers (◆ / ◇) depend on the playhead; only rebuild when the clip has animated colour values.
        if (old != frame && IsEffectivelyVisible && _clipId is not null && _session.Project.ActiveSequence.FindClip(_clipId)?.Clip is { } c
            && c.Effects.Any(e => GradeTypes.Contains(e.Type) && e.Params.Values.Any(v => v.IsAnimated)))
            Rebuild();
    }

    /// <summary>Effect types the Color tab edits.</summary>
    internal static readonly string[] GradeTypes = ["color", "shadows_highlights", "curves", "color_wheels", "hsl_secondary", "vignette"];

    private bool Busy => _scrubs.Any(s => s.IsInteracting) || _wheels.Any(w => w.IsInteracting);

    public void Rebuild()
    {
        if (Busy) { _pending = true; return; }
        _pending = false;
        var offset = Offset;
        _stack.Children.Clear();
        _scrubs.Clear();
        _wheels.Clear();
        _curves.Clear();
        var seq = _session.Project.ActiveSequence;
        if (_clipId is null || seq.FindClip(_clipId) is not { Track.Kind: TrackKind.Video } hit)
        {
            _stack.Children.Add(new TextBlock { Text = "Color", FontSize = 15, FontWeight = FontWeight.SemiBold, Foreground = Ui.B(Ui.Text), Margin = new Thickness(0, 6, 0, 0) });
            _stack.Children.Add(new TextBlock { Text = "Select a video clip, title or shape on the timeline to grade it. The scopes below still show the monitor frame.", FontSize = 12, Foreground = Ui.B(Ui.TextDim), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6) });
            AddSection("scopes", "Scopes", "Waveform, parade, histogram and vectorscope of the monitor frame.", null, b => b.Children.Add(DetachedScopes()));
            Offset = offset;
            return;
        }
        var clip = hit.Clip;
        var locked = hit.Track.Locked;
        var name = clip.IsTitle ? (clip.Title!.IsShape ? "Shape" : "Title") : _session.Project.FindMedia(clip.MediaId)?.Name ?? "Clip";
        _stack.Children.Add(new TextBlock { Text = name, FontSize = 14, FontWeight = FontWeight.SemiBold, Foreground = Ui.B(Ui.Text), TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 6, 0, 0) });
        _stack.Children.Add(new TextBlock
        {
            Text = locked ? $"Track {hit.Track.Name} is locked: unlock it to grade this clip." : $"Track {hit.Track.Name} · {clip.Effects.Count(e => GradeTypes.Contains(e.Type))} colour effect(s) on this clip",
            FontSize = 11, Foreground = Ui.B(locked ? Ui.Error : Ui.TextDim), Margin = new Thickness(0, 0, 0, 4),
        });

        AddSection("scopes", "Scopes", "Waveform, parade, histogram and vectorscope of the monitor frame.", null, b => b.Children.Add(DetachedScopes()));

        AddSection("basic", "Basic Correction", "Exposure, contrast, white balance, saturation (Color Correction) and shadows / highlights (Shadows / Highlights).",
            (clip, locked, ["color", "shadows_highlights"]), b =>
            {
                var color = Pick(clip, "color");
                var sh = Pick(clip, "shadows_highlights");
                InstanceChooser(b, clip, "color", "Color Correction");
                InstanceChooser(b, clip, "shadows_highlights", "Shadows / Highlights");
                Group(b, "Tone");
                Slider(b, clip, locked, "color", color, "exposure");
                Slider(b, clip, locked, "color", color, "contrast");
                Slider(b, clip, locked, "shadows_highlights", sh, "highlights");
                Slider(b, clip, locked, "shadows_highlights", sh, "shadows");
                Slider(b, clip, locked, "color", color, "brightness");
                Group(b, "White balance");
                Slider(b, clip, locked, "color", color, "temperature");
                Slider(b, clip, locked, "color", color, "tint");
                Group(b, "Colour");
                Slider(b, clip, locked, "color", color, "saturation");
            });

        AddSection("curves", "Curves", "Tone curves: red, green and blue first, then the RGB curve (five fixed input points each).", (clip, locked, ["curves"]), b =>
        {
            InstanceChooser(b, clip, "curves", "Curves");
            var fx = Pick(clip, "curves");
            var rel = Rel(clip);
            var editor = new CurvesEditor((ch, input) => fx is null ? input : EffectCatalog.Value(fx, CurveMath.ParamName(ch, input), rel), !locked);
            _curves.Add(editor);
            editor.GestureEnded += () => { if (_pending) Dispatcher.UIThread.Post(Rebuild); };
            editor.PointChanged += (ch, input, v, gesture) => SetEffectParams(clip.Id, "curves", gesture, $"{CurveMath.ChannelLabel(ch)} curve", (CurveMath.ParamName(ch, input), v));
            editor.ChannelReset += ch => SetEffectParams(clip.Id, "curves", Guid.NewGuid().ToString("N"), $"Reset {CurveMath.ChannelLabel(ch)} curve", [.. CurveMath.Inputs.Select(i => (CurveMath.ParamName(ch, i), (double)i))]);
            b.Children.Add(editor);
            Hint(b, "Drag a point up or down; double-click it to reset. Inputs are fixed at 0, 25, 50, 75 and 100 %.");
        });

        AddSection("wheels", "Color Wheels", "Lift / gamma / gain: a colour push and a level for shadows, midtones and highlights.", (clip, locked, ["color_wheels"]), b =>
        {
            InstanceChooser(b, clip, "color_wheels", "Color Wheels");
            var wheels = Pick(clip, "color_wheels");
            var wheelRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*,*"), Margin = new Thickness(0, 4, 0, 0) };
            var names = new[] { ("lift", "Shadows"), ("gamma", "Midtones"), ("gain", "Highlights") };
            for (var i = 0; i < 3; i++)
            {
                var (key, label) = names[i];
                var cell = new StackPanel { Spacing = 2, HorizontalAlignment = HorizontalAlignment.Center };
                var rel = Rel(clip);
                var wheel = new ColorWheel(wheels is null ? 0 : EffectCatalog.Value(wheels, key + "Hue", rel), wheels is null ? 0 : EffectCatalog.Value(wheels, key + "Amount", rel)) { IsEnabled = !locked, Width = 84, Height = 84 };
                ToolTip.SetTip(wheel, $"{label}: drag towards a colour to tint the {label.ToLowerInvariant()} (Shift = fine). Double-click resets.");
                _wheels.Add(wheel);
                wheel.GestureEnded += () => { if (_pending) Dispatcher.UIThread.Post(Rebuild); };
                wheel.Changing += (hue, amount, gesture) => SetEffectParams(clip.Id, "color_wheels", gesture, $"{label} colour", (key + "Hue", hue), (key + "Amount", amount));
                cell.Children.Add(wheel);
                cell.Children.Add(new TextBlock { Text = label, FontSize = 11, Foreground = Ui.B(Ui.TextDim), HorizontalAlignment = HorizontalAlignment.Center });
                Grid.SetColumn(cell, i);
                wheelRow.Children.Add(cell);
            }
            b.Children.Add(wheelRow);
            Slider(b, clip, locked, "color_wheels", wheels, "liftLuma");
            Slider(b, clip, locked, "color_wheels", wheels, "gammaLuma");
            Slider(b, clip, locked, "color_wheels", wheels, "gainLuma");
        });

        AddSection("hsl", "HSL Secondary", "Changes one range of hues only. Selection is by hue with a soft edge; there is no luminance key or spatial mask in this section.", (clip, locked, ["hsl_secondary"]), b =>
        {
            InstanceChooser(b, clip, "hsl_secondary", "HSL Secondary");
            var hsl = Pick(clip, "hsl_secondary");
            Group(b, "Select");
            foreach (var p in new[] { "hue", "range", "softness", "minSat" }) Slider(b, clip, locked, "hsl_secondary", hsl, p);
            Group(b, "Correct");
            foreach (var p in new[] { "hueShift", "saturation", "lightness" }) Slider(b, clip, locked, "hsl_secondary", hsl, p);
        });

        AddSection("looks", "Creative Looks", "Finished starting points. A look sets Basic Correction and Curves values; everything stays editable.", null, b =>
        {
            var looks = new WrapPanel();
            foreach (var look in AutoColor.Looks)
            {
                var button = new Button { Content = look.Label, Margin = new Thickness(0, 0, 6, 6), Padding = new Thickness(10, 5), FontSize = 12, IsEnabled = !locked };
                ToolTip.SetTip(button, "Hover to preview in the monitor (nothing changes); click to apply. Sets the Basic Correction and Curves values of this clip in place: other effects, the stack order and animated values are kept.");
                button.PointerEntered += (_, _) => PreviewRequested?.Invoke(p => WithLook(p, clip.Id, look.Id), $"Look: {look.Label}");
                button.PointerExited += (_, _) => PreviewRequested?.Invoke(null, null);
                button.Click += (_, _) => { PreviewRequested?.Invoke(null, null); ApplyLook(clip.Id, look.Id); };
                looks.Children.Add(button);
            }
            b.Children.Add(looks);
        });

        AddSection("vignette", "Vignette", "Darkens the clip towards its edges (applied to the clip picture, before its transform).", (clip, locked, ["vignette"]), b =>
        {
            InstanceChooser(b, clip, "vignette", "Vignette");
            var fx = Pick(clip, "vignette");
            if (fx is null)
            {
                // Vignette's defaults are visible (50 % amount), so it is added explicitly rather than on a first slider touch.
                var add = new Button { Content = "+ Add vignette", IsEnabled = !locked, Margin = new Thickness(0, 4, 0, 0) };
                ToolTip.SetTip(add, "Adds a Vignette effect (amount 50 %) at the end of this clip's effect stack.");
                add.Click += (_, _) => Execute("Add vignette", new AddEffect(clip.Id, "vignette"));
                b.Children.Add(add);
                return;
            }
            foreach (var p in new[] { "amount", "size", "softness" }) Slider(b, clip, locked, "vignette", fx, p);
        });

        var resetAll = new Button { Content = "Reset all sections", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 10, 0, 0), IsEnabled = !locked };
        ToolTip.SetTip(resetAll, "Sets every non-animated value of this clip's colour effects (shown above) to its default. Effects stay in the stack; animated values keep their keyframes; Sky Replace and other effects are not touched.");
        resetAll.Click += (_, _) => Reset(clip.Id, GradeTypes, "Reset colour");
        _stack.Children.Add(resetAll);
        _stack.Children.Add(new TextBlock
        {
            Text = "Working space: 8-bit, display-referred (gamma-encoded BT.709 R′G′B′), applied to the clip picture before its transform — identical in preview and export. Not scene-linear or HDR. Sky Replace lives in Effects › Light.",
            FontSize = 11, Foreground = Ui.B(Ui.TextDim), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0),
        });
        Offset = offset;
    }

    // ---- sections ------------------------------------------------------------------------------------------

    /// <summary>A collapsible section; <paramref name="effects"/> enables Bypass and Reset for those effect types.</summary>
    private void AddSection(string key, string title, string tip, (Clip Clip, bool Locked, string[] Types)? effects, Action<StackPanel> build)
    {
        var collapsed = Collapsed.GetValueOrDefault(key);
        var header = new DockPanel { Margin = new Thickness(0, 10, 0, 2), Background = Brushes.Transparent, Cursor = new Cursor(StandardCursorType.Hand) };
        var chevron = new TextBlock { Text = collapsed ? "▸" : "▾", FontSize = 12, Width = 14, Foreground = Ui.B(Ui.TextDim), VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(chevron, Dock.Left);
        header.Children.Add(chevron);
        var tools = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        DockPanel.SetDock(tools, Dock.Right);
        var present = effects is { } fx ? fx.Types.Select(t => Pick(fx.Clip, t)).OfType<Effect>().ToList() : [];
        if (effects is { } e && present.Count > 0)
        {
            var bypassed = present.All(x => !x.Enabled);
            var bypass = new Avalonia.Controls.Primitives.ToggleButton { Content = "Bypass", IsChecked = bypassed, FontSize = 11, Height = 22, Padding = new Thickness(6, 0), IsEnabled = !e.Locked, VerticalContentAlignment = VerticalAlignment.Center };
            ToolTip.SetTip(bypass, "Turn this section's effects off without losing their values or keyframes (same as the switch in Effect Controls).");
            bypass.IsCheckedChanged += (_, _) =>
            {
                var off = bypass.IsChecked == true;
                Execute(off ? $"Bypass {title}" : $"Enable {title}", [.. present.Select(x => (EditCommand)new SetEffectEnabled(e.Clip.Id, x.Id, !off))]);
            };
            tools.Children.Add(bypass);
            var reset = new Button { Content = "Reset", FontSize = 11, Height = 22, Padding = new Thickness(6, 0), IsEnabled = !e.Locked, VerticalContentAlignment = VerticalAlignment.Center };
            ToolTip.SetTip(reset, "Non-animated values back to their defaults; animated values keep their keyframes; the effects stay in the stack.");
            reset.Click += (_, _) => Reset(e.Clip.Id, e.Types, $"Reset {title}");
            tools.Children.Add(reset);
            if (bypassed) title += "  (bypassed)";
        }
        header.Children.Add(tools);
        var label = new TextBlock { Text = title.ToUpperInvariant(), FontSize = 11, FontWeight = FontWeight.SemiBold, LetterSpacing = 1.1, Foreground = Ui.B(Ui.Accent), VerticalAlignment = VerticalAlignment.Center };
        header.Children.Add(label);
        ToolTip.SetTip(label, tip);
        var body = new StackPanel { Spacing = 2, IsVisible = !collapsed, Margin = new Thickness(0, 0, 0, 4) };
        header.PointerPressed += (_, ev) =>
        {
            if (ev.Source is Visual v && v.FindAncestorOfType<Button>(true) is not null) return; // Reset / Bypass clicks
            if (ev.Source is Visual v2 && v2.FindAncestorOfType<Avalonia.Controls.Primitives.ToggleButton>(true) is not null) return;
            var now = !body.IsVisible;
            body.IsVisible = now;
            Collapsed[key] = !now;
            chevron.Text = now ? "▾" : "▸";
        };
        _stack.Children.Add(header);
        _stack.Children.Add(new Border { Height = 1, Background = Ui.B(Ui.Border), Margin = new Thickness(0, 0, 0, 4) });
        build(body);
        _stack.Children.Add(body);
    }

    private static void Group(StackPanel body, string text) => body.Children.Add(new TextBlock
    {
        Text = text, FontSize = 11, Foreground = Ui.B(Ui.TextDim), Margin = new Thickness(0, 6, 0, 1), FontWeight = FontWeight.SemiBold,
    });

    private static void Hint(StackPanel body, string text) => body.Children.Add(new TextBlock { Text = text, FontSize = 11, Foreground = Ui.B(Ui.TextDim), TextWrapping = TextWrapping.Wrap });

    /// <summary>When the clip has several effects of a type, a selector chooses which one this section edits.</summary>
    private void InstanceChooser(StackPanel body, Clip clip, string type, string label)
    {
        var all = clip.Effects.Select((e, i) => (e, i)).Where(x => x.e.Type == type).ToList();
        if (all.Count < 2) return;
        var current = Pick(clip, type);
        var box = new ComboBox { FontSize = 11.5, HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(0, 2, 0, 2) };
        box.ItemsSource = all.Select((x, n) => $"Editing {label} {n + 1} of {all.Count} (stack position {x.i + 1}){(x.e.Enabled ? "" : ", off")}").ToList();
        box.SelectedIndex = all.FindIndex(x => x.e.Id == current?.Id);
        ToolTip.SetTip(box, $"This clip has {all.Count} {label} effects; the controls below edit the selected one.");
        box.SelectionChanged += (_, _) =>
        {
            if (box.SelectedIndex < 0) return;
            _instance[(clip.Id, type)] = all[box.SelectedIndex].e.Id;
            Dispatcher.UIThread.Post(Rebuild);
        };
        body.Children.Add(box);
    }

    /// <summary>The effect instance a section edits: the chosen one, else the first of that type.</summary>
    internal Effect? Pick(Clip clip, string type)
    {
        if (_instance.TryGetValue((clip.Id, type), out var id) && clip.Effects.FirstOrDefault(e => e.Id == id && e.Type == type) is { } chosen) return chosen;
        return clip.Effects.FirstOrDefault(e => e.Type == type);
    }

    private long Rel(Clip clip) => Math.Clamp(_playhead - clip.Start, 0, clip.Length - 1);

    private void Slider(StackPanel body, Clip clip, bool locked, string type, Effect? fx, string param)
    {
        var def = EffectCatalog.Find(type)!.Param(param)!;
        var rel = Rel(clip);
        var value = fx?.Params.GetValueOrDefault(param);
        var hasKeyHere = value?.Keys.Any(k => k.Frame == rel) == true;
        var scrub = new ScrubNumber(def.Label, value?.At(rel) ?? def.Default, def.Min, def.Max, def.Step, def.Default, def.Unit, value?.IsAnimated == true, hasKeyHere, !locked && fx?.Enabled != false);
        if (Tips.TryGetValue($"{type}.{param}", out var tip)) ToolTip.SetTip(scrub, tip);
        _scrubs.Add(scrub);
        scrub.GestureEnded += () => { if (_pending) Dispatcher.UIThread.Post(Rebuild); };
        scrub.Changing += (v, gesture) => SetEffectParams(clip.Id, type, gesture, def.Label, (param, v));
        // Keyframe button: start animating (key at the playhead), add/remove a key here; right-click stops animating.
        scrub.KeyToggled += () =>
        {
            var gesture = Guid.NewGuid().ToString("N");
            if (Ensure(clip.Id, type, gesture, def.Label) is not { } effect) return;
            var path = $"effect.{effect.Id}.{param}";
            var current = _session.Project.ActiveSequence.FindClip(clip.Id)!.Value.Clip;
            var r = Rel(current);
            var v = effect.Params.GetValueOrDefault(param) ?? new AnimatedValue(def.Default);
            EditCommand cmd = !v.IsAnimated ? new SetKeyframe(clip.Id, path, r, v.At(r))
                : v.Keys.Any(k => k.Frame == r) ? new RemoveKeyframe(clip.Id, path, r)
                : new SetKeyframe(clip.Id, path, r, v.At(r), v.Keys.LastOrDefault(k => k.Frame <= r)?.Easing ?? Easing.Linear);
            Run(new EditRequest { Label = $"Keyframe {def.Label}", Commands = [cmd], MergeKey = gesture });
        };
        scrub.KeyCleared += () =>
        {
            if (fx is null) return;
            Execute($"Stop animating {def.Label}", new ClearKeyframes(clip.Id, $"effect.{fx.Id}.{param}", rel));
        };
        scrub.KeyStep += dir =>
        {
            if (value is null) return;
            var target = dir < 0 ? value.Keys.LastOrDefault(k => k.Frame < rel) : value.Keys.FirstOrDefault(k => k.Frame > rel);
            if (target is not null) SeekRequested?.Invoke(clip.Start + Math.Clamp(target.Frame, 0, clip.Length - 1));
        };
        body.Children.Add(scrub);
    }

    /// <summary>The section's effect instance, appended to the stack (as part of <paramref name="gesture"/>) when missing.</summary>
    private Effect? Ensure(string clipId, string type, string gesture, string label)
    {
        if (_session.Project.ActiveSequence.FindClip(clipId)?.Clip is not { } current) return null;
        if (Pick(current, type) is { } existing) return existing;
        var add = _session.Engine.Execute(new EditRequest { Label = $"Change {label}", Commands = [new AddEffect(clipId, type)], MergeKey = gesture });
        if (!add.Success) { ErrorRaised?.Invoke(add.ErrorSummary); return null; }
        var created = _session.Project.ActiveSequence.FindClip(clipId)!.Value.Clip.Effects.Last(e => e.Type == type);
        _instance[(clipId, type)] = created.Id;
        return created;
    }

    /// <summary>Sets parameters of the section's effect instance (adding it if needed); one gesture = one undo step.</summary>
    private void SetEffectParams(string clipId, string type, string gesture, string label, params (string Name, double Value)[] values)
    {
        if (Ensure(clipId, type, gesture, label) is not { } effect) return;
        var current = _session.Project.ActiveSequence.FindClip(clipId)!.Value.Clip;
        var rel = Rel(current);
        var cmds = values.Select(v => (EditCommand)new SetParam(clipId, $"effect.{effect.Id}.{v.Name}", v.Value, effect.Params.GetValueOrDefault(v.Name)?.IsAnimated == true ? rel : null)).ToArray();
        Run(new EditRequest { Label = $"Change {label}", Commands = cmds, MergeKey = gesture });
    }

    /// <summary>Commands that reset the non-animated parameters of the given effects; counts animated ones that are kept.</summary>
    internal static List<EditCommand> ResetCommands(Clip clip, IEnumerable<Effect> effects, out int keptAnimated)
    {
        var cmds = new List<EditCommand>();
        keptAnimated = 0;
        foreach (var fx in effects)
            foreach (var p in EffectCatalog.Find(fx.Type)!.Params)
            {
                var v = fx.Params.GetValueOrDefault(p.Name);
                if (v is null) continue;
                if (v.IsAnimated) { keptAnimated++; continue; }
                if (Math.Abs(v.Value - p.Default) > 1e-12) cmds.Add(new SetParam(clip.Id, $"effect.{fx.Id}.{p.Name}", p.Default));
            }
        return cmds;
    }

    private void Reset(string clipId, IEnumerable<string> types, string label)
    {
        if (_session.Project.ActiveSequence.FindClip(clipId)?.Clip is not { } clip) return;
        var effects = types.Select(t => Pick(clip, t)).OfType<Effect>();
        var cmds = ResetCommands(clip, effects, out var kept);
        var note = kept > 0 ? $" ({kept} animated value{(kept == 1 ? "" : "s")} kept — clear their keyframes in Effect Controls to reset them)" : "";
        if (cmds.Count == 0) { StatusRaised?.Invoke($"Nothing to reset{note}."); return; }
        var r = _session.Engine.Execute(label, [.. cmds]);
        if (!r.Success) ErrorRaised?.Invoke($"{label} failed: {r.ErrorSummary}");
        else StatusRaised?.Invoke(label + note + ".");
    }

    private void Run(EditRequest request)
    {
        var r = _session.Execute(request);
        if (!r.Success) ErrorRaised?.Invoke(r.ErrorSummary);
    }

    private void Execute(string label, params EditCommand[] commands)
    {
        var r = _session.Engine.Execute(label, commands);
        if (!r.Success) ErrorRaised?.Invoke($"{label} failed: {r.ErrorSummary}");
        else StatusRaised?.Invoke(label);
    }

    // ---- looks ---------------------------------------------------------------------------------------------

    /// <summary>
    /// A look applied in place: every non-animated Color Correction / Curves parameter becomes the look's value (or the
    /// default when the look does not set it). A missing effect is added at the end of the stack only when the look
    /// needs it. Animated parameters, other effects and the stack order are untouched.
    /// </summary>
    internal List<EditCommand> LookCommands(Clip clip, string lookId, out Clip result)
    {
        var look = AutoColor.Looks.First(l => l.Id == lookId);
        var cmds = new List<EditCommand>();
        result = clip;
        foreach (var (type, values) in new[] { ("color", look.Color), ("curves", look.Curves) })
        {
            var def = EffectCatalog.Find(type)!;
            var wanted = def.Params.ToDictionary(p => p.Name, p => values.FirstOrDefault(v => v.Param == p.Name) is { Param: not null } hit ? hit.Value : p.Default);
            var fx = Pick(result, type);
            if (fx is null)
            {
                if (values.Length == 0) continue; // nothing to set and nothing to reset
                var created = WithValues(EffectCatalog.Create(type), values);
                cmds.Add(new PasteEffects(clip.Id, [created]));
                result = result with { Effects = result.Effects.Add(created) };
                continue;
            }
            var updated = fx;
            foreach (var (param, target) in wanted)
            {
                var v = fx.Params.GetValueOrDefault(param);
                if (v?.IsAnimated == true) continue;
                if (Math.Abs((v?.Value ?? def.Param(param)!.Default) - target) < 1e-12) continue;
                cmds.Add(new SetParam(clip.Id, $"effect.{fx.Id}.{param}", target));
                updated = updated with { Params = updated.Params.SetItem(param, new AnimatedValue(target)) };
            }
            result = result with { Effects = result.Effects.Replace(fx, updated) };
        }
        return cmds;
    }

    private Project WithLook(Project p, string clipId, string lookId) =>
        ReplaceClip(p, clipId, c => { LookCommands(c, lookId, out var result); return result; });

    private void ApplyLook(string clipId, string lookId)
    {
        var look = AutoColor.Looks.First(l => l.Id == lookId);
        if (_session.Project.ActiveSequence.FindClip(clipId)?.Clip is not { } clip) return;
        var cmds = LookCommands(clip, lookId, out _);
        if (cmds.Count == 0) { StatusRaised?.Invoke($"Look: {look.Label} is already applied."); return; }
        Execute($"Look: {look.Label}", [.. cmds]);
    }

    internal void ApplyLookForTest(string clipId, string lookId) => ApplyLook(clipId, lookId);
    internal void ResetForTest(string clipId, string[] types) => Reset(clipId, types, "Reset");

    // ---- helpers kept for the Auto colour measurement (its button was removed on the owner's request) -------

    /// <summary>Commands that make the clip's Color Correction (and Curves) equal to the given values; other parameters reset.</summary>
    /// <param name="curves">Curves values to set; null leaves the clip's Curves alone.</param>
    private static List<EditCommand> SetColor(Clip clip, (string Param, double Value)[] color, (string Param, double Value)[]? curves, out Clip result)
    {
        bool Replaced(Effect e) => e.Type == "color" || curves is not null && e.Type == "curves";
        var effects = clip.Effects.Where(e => !Replaced(e)).ToList();
        var cmds = clip.Effects.Where(Replaced).Select(e => (EditCommand)new RemoveEffect(clip.Id, e.Id)).ToList();
        result = clip with { Effects = [.. effects] };
        if (color.Length > 0)
        {
            var fx = WithValues(EffectCatalog.Create("color"), color);
            cmds.Add(new PasteEffects(clip.Id, [fx]));
            result = result with { Effects = result.Effects.Add(fx) };
        }
        if (curves is { Length: > 0 })
        {
            var fx = WithValues(EffectCatalog.Create("curves"), curves);
            cmds.Add(new PasteEffects(clip.Id, [fx]));
            result = result with { Effects = result.Effects.Add(fx) };
        }
        return cmds;
    }

    private static Effect WithValues(Effect fx, (string Param, double Value)[] values) =>
        fx with { Params = values.Aggregate(fx.Params, (p, v) => p.SetItem(v.Param, new AnimatedValue(v.Value))) };

    private static Project ReplaceClip(Project p, string clipId, Func<Clip, Clip> change)
    {
        var s = p.ActiveSequence;
        if (s.FindClip(clipId) is not { } h) return p;
        var t = s.Tracks.First(x => x.Id == h.Track.Id);
        return p with { Sequences = p.Sequences.Replace(s, s with { Tracks = s.Tracks.Replace(t, t with { Clips = t.Clips.Replace(h.Clip, change(h.Clip)) }) }) };
    }

    internal async Task<AutoColorResult?> AutoAsync(string clipId)
    {
        var seq = _session.Project.ActiveSequence;
        if (seq.FindClip(clipId) is not { } hit) return null;
        var clip = hit.Clip;
        var frame = Math.Clamp(_playhead, clip.Start, clip.End - 1);
        // Measure the clip alone: no other layers, no transform, and without its existing colour effects.
        var solo = hit.Clip with
        {
            Transform = ClipTransform.Identity,
            Effects = [.. clip.Effects.Where(e => e.Type is not ("color" or "curves" or "shadows_highlights"))],
        };
        var track = hit.Track with { Clips = [solo], Transitions = [], Muted = false };
        var probeProject = _session.Project with { Sequences = _session.Project.Sequences.Replace(seq, seq with { Tracks = [track] }) };
        const int w = 320, h = 180;
        _autoInfo.Text = "Measuring the frame…";
        try
        {
            var rendered = await Task.Run(() => _session.Renderer.RenderAsync(probeProject, probeProject.ActiveSequence, frame, w, h));
            // Only the clip's own picture area counts (not the letterbox).
            var (fw, fh) = clip.IsTitle ? (w, h) : _session.Project.FindMedia(clip.MediaId) is { } m ? (FitSize.For(m, w, h).Width, FitSize.For(m, w, h).Height) : (w, h);
            var x0 = (w - fw) / 2;
            var y0 = (h - fh) / 2;
            var crop = new byte[fw * fh * 4];
            for (var y = 0; y < fh; y++) Array.Copy(rendered.Rgba, ((y0 + y) * w + x0) * 4, crop, y * fw * 4, fw * 4);
            var result = AutoColor.Analyze(crop, fw, fh);
            if (_session.Project.ActiveSequence.FindClip(clipId)?.Clip is not { } current) return null;
            var color = result.Values.Where(v => Math.Abs(v.Value - EffectCatalog.Find("color")!.Param(v.Param)!.Default) > 1e-9).ToArray();
            var cmds = SetColor(current, color.Length > 0 ? color : [("exposure", 0)], null, out _);
            Execute("Auto light & color", [.. cmds]);
            _autoInfo.Text = "Auto: " + result.Summary;
            return result;
        }
        catch (Exception ex) when (ex is Media.Render.RenderException or Media.Render.MediaOfflineException or InvalidOperationException or IOException)
        {
            _autoInfo.Text = "";
            ErrorRaised?.Invoke($"Auto color could not read the frame: {ex.Message}");
            return null;
        }
    }
}
