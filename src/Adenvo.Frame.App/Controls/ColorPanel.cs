using System.Collections.Immutable;
using Adenvo.Frame.Core.Commands;
using Adenvo.Frame.Core.Effects;
using Adenvo.Frame.Core.Model;
using Adenvo.Frame.Media.Compose;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Effect = Adenvo.Frame.Core.Model.Effect;

namespace Adenvo.Frame.App.Controls;

/// <summary>
/// The Color tab: one place for light and colour of the selected clip. "Auto" measures the clip's real frame at the
/// playhead and sets Color Correction values; sliders edit exposure, contrast, shadows, highlights, white balance and
/// saturation; looks apply a finished grade. Everything is stored as ordinary effects (Color Correction, Shadows /
/// Highlights, Curves), so it stays editable in Effect Controls, undoable and identical in export.
/// </summary>
public sealed class ColorPanel : ScrollViewer
{
    protected override Type StyleKeyOverride => typeof(ScrollViewer);

    private readonly EditorSession _session;
    private readonly StackPanel _stack = new() { Margin = new Thickness(12, 8, 12, 12), Spacing = 4 };
    private readonly List<ScrubNumber> _scrubs = [];
    private readonly TextBlock _autoInfo = new() { FontSize = 11, Foreground = Ui.B(Ui.TextDim), TextWrapping = TextWrapping.Wrap };
    private string? _clipId;
    private long _playhead;
    private bool _pending;

    public event Action<string>? ErrorRaised;
    public event Action<string>? StatusRaised;
    /// <summary>Hovering a look: (preview transform or null, label).</summary>
    public event Action<Func<Project, Project>?, string?>? PreviewRequested;

    private readonly ScopesControl _scopes = new();
    private readonly TextBlock _clip = new() { FontSize = 11, Margin = new Thickness(0, 3, 0, 0) };
    private readonly List<ColorWheel> _wheels = [];
    internal ScopesControl Scopes => _scopes;

    public ColorPanel(EditorSession session)
    {
        _session = session;
        var kinds = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 2, Margin = new Thickness(0, 0, 0, 4) };
        foreach (var (kind, label, tip) in new[]
        {
            (ScopeKind.Waveform, "Waveform", "Brightness of every column: 0 % = black at the bottom, 100 % = white at the top"),
            (ScopeKind.Parade, "RGB Parade", "Red, green and blue waveforms side by side: equal heights in greys mean neutral white balance"),
            (ScopeKind.Histogram, "Histogram", "How many pixels have each brightness, per channel"),
            (ScopeKind.Vectorscope, "Vectorscope", "Hue (angle) and saturation (distance from centre); boxes are 75 % colour-bar targets"),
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
        var top = new StackPanel { Margin = new Thickness(12, 8, 12, 0) };
        top.Children.Add(kinds);
        top.Children.Add(new Border { Child = _scopes, CornerRadius = new CornerRadius(4), ClipToBounds = true, BorderBrush = Ui.B(Ui.Border), BorderThickness = new Thickness(1) });
        top.Children.Add(_clip);
        var root = new StackPanel();
        root.Children.Add(top);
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

    public void SetPlayhead(long frame) => _playhead = frame;

    public void Rebuild()
    {
        if (_scrubs.Any(s => s.IsInteracting) || _wheels.Any(w => w.IsInteracting)) { _pending = true; return; }
        _pending = false;
        var offset = Offset;
        _stack.Children.Clear();
        _scrubs.Clear();
        _wheels.Clear();
        var seq = _session.Project.ActiveSequence;
        if (_clipId is null || seq.FindClip(_clipId) is not { Track.Kind: TrackKind.Video } hit)
        {
            _stack.Children.Add(new TextBlock { Text = "Color", FontSize = 15, FontWeight = FontWeight.SemiBold, Foreground = Ui.B(Ui.Text) });
            _stack.Children.Add(new TextBlock { Text = "Select a video clip or title on the timeline to adjust its light and colour.\n\nAuto measures the real picture and corrects brightness, contrast and white balance in one click. Every change is a normal effect you can still edit or undo.", FontSize = 12, Foreground = Ui.B(Ui.TextDim), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6) });
            return;
        }
        var clip = hit.Clip;
        var locked = hit.Track.Locked;
        var title = clip.IsTitle ? "Title" : _session.Project.FindMedia(clip.MediaId)?.Name ?? "Clip";
        _stack.Children.Add(new TextBlock { Text = title, FontSize = 14, FontWeight = FontWeight.SemiBold, Foreground = Ui.B(Ui.Text), TextTrimming = TextTrimming.CharacterEllipsis });


        Section("Light");
        var color = clip.Effects.FirstOrDefault(e => e.Type == "color");
        var sh = clip.Effects.FirstOrDefault(e => e.Type == "shadows_highlights");
        Slider(clip, locked, "color", color, "exposure");
        Slider(clip, locked, "color", color, "contrast");
        Slider(clip, locked, "shadows_highlights", sh, "shadows");
        Slider(clip, locked, "shadows_highlights", sh, "highlights");
        Slider(clip, locked, "color", color, "brightness");
        Section("Color");
        Slider(clip, locked, "color", color, "temperature");
        Slider(clip, locked, "color", color, "tint");
        Slider(clip, locked, "color", color, "saturation");

        Section("Sky & light");
        var sky = clip.Effects.FirstOrDefault(e => e.Type == "sky");
        var skyRow = new WrapPanel();
        for (var i = 0; i < Media.Compose.EffectProcessor.SkyPresets.Length; i++)
        {
            var index = i;
            var (name, top, hor) = Media.Compose.EffectProcessor.SkyPresets[i];
            Color C((double R, double G, double B) c) => Color.FromRgb((byte)(c.R * 255), (byte)(c.G * 255), (byte)(c.B * 255));
            var swatch = new Border
            {
                Width = 56, Height = 30, CornerRadius = new CornerRadius(4),
                Background = new LinearGradientBrush { StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative), GradientStops = [new GradientStop(C(top), 0), new GradientStop(C(hor), 1)] },
            };
            var selected = sky is not null && (int)Math.Round(EffectCatalog.Value(sky, "preset", 0)) == i;
            var cell = new StackPanel { Spacing = 2 };
            cell.Children.Add(swatch);
            cell.Children.Add(new TextBlock { Text = name, FontSize = 10.5, Foreground = Ui.B(selected ? Ui.Accent : Ui.TextDim), HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center });
            var b = new Button { Content = cell, Padding = new Thickness(3), Margin = new Thickness(0, 0, 4, 4), Background = Brushes.Transparent, BorderBrush = Ui.B(selected ? Ui.Accent : Colors.Transparent), BorderThickness = new Thickness(1), IsEnabled = !locked };
            ToolTip.SetTip(b, $"{name} sky: hover to preview, click to apply. The sky is found by colour and position; fine-tune with the sliders below.");
            b.PointerEntered += (_, _) => PreviewRequested?.Invoke(p => ReplaceClip(p, clip.Id, c => c with { Effects = c.Effects.Where(e => e.Type != "sky").Append(WithValues(EffectCatalog.Create("sky"), [("preset", index)])).ToImmutableList() }), $"Sky: {name}");
            b.PointerExited += (_, _) => PreviewRequested?.Invoke(null, null);
            b.Click += (_, _) => { PreviewRequested?.Invoke(null, null); SetEffectParams(clip.Id, "sky", Guid.NewGuid().ToString("N"), $"{name} sky", ("preset", index)); };
            skyRow.Children.Add(b);
        }
        _stack.Children.Add(skyRow);
        if (sky is not null)
            foreach (var p in new[] { "strength", "horizon", "sensitivity", "softness", "clouds", "relight" }) Slider(clip, locked, "sky", sky, p);

        Section("Color wheels");
        var wheels = clip.Effects.FirstOrDefault(e => e.Type == "color_wheels");
        var wheelRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*,*"), Margin = new Thickness(0, 4, 0, 0) };
        var names = new[] { ("lift", "Shadows"), ("gamma", "Midtones"), ("gain", "Highlights") };
        for (var i = 0; i < 3; i++)
        {
            var (key, name) = names[i];
            var cell = new StackPanel { Spacing = 2, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center };
            var rel = Math.Clamp(_playhead - clip.Start, 0, clip.Length - 1);
            var wheel = new ColorWheel(wheels is null ? 0 : EffectCatalog.Value(wheels, key + "Hue", rel), wheels is null ? 0 : EffectCatalog.Value(wheels, key + "Amount", rel)) { IsEnabled = !locked, Width = 84, Height = 84 };
            ToolTip.SetTip(wheel, $"{name}: drag towards a colour to tint the {name.ToLowerInvariant()} (Shift = fine). Double-click resets.");
            _wheels.Add(wheel);
            wheel.GestureEnded += () => { if (_pending) Dispatcher.UIThread.Post(Rebuild); };
            wheel.Changing += (hue, amount, gesture) => SetEffectParams(clip.Id, "color_wheels", gesture, $"{name} colour", (key + "Hue", hue), (key + "Amount", amount));
            cell.Children.Add(wheel);
            cell.Children.Add(new TextBlock { Text = name, FontSize = 11, Foreground = Ui.B(Ui.TextDim), HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center });
            Grid.SetColumn(cell, i);
            wheelRow.Children.Add(cell);
        }
        _stack.Children.Add(wheelRow);
        Slider(clip, locked, "color_wheels", wheels, "liftLuma");
        Slider(clip, locked, "color_wheels", wheels, "gammaLuma");
        Slider(clip, locked, "color_wheels", wheels, "gainLuma");

        Section("HSL secondary (one colour)");
        var hsl = clip.Effects.FirstOrDefault(e => e.Type == "hsl_secondary");
        foreach (var p in new[] { "hue", "range", "softness", "hueShift", "saturation", "lightness" }) Slider(clip, locked, "hsl_secondary", hsl, p);
        _stack.Children.Add(new TextBlock { Text = "Pick the colour to change with Target hue (sky ≈ 210°, skin ≈ 25°, grass ≈ 100°), then shift it.", FontSize = 11, Foreground = Ui.B(Ui.TextDim), TextWrapping = TextWrapping.Wrap });

        Section("Looks");
        var looks = new WrapPanel();
        foreach (var look in AutoColor.Looks)
        {
            var b = new Button { Content = look.Label, Margin = new Thickness(0, 0, 6, 6), Padding = new Thickness(10, 5), FontSize = 12, IsEnabled = !locked };
            ToolTip.SetTip(b, "Hover to preview in the monitor; click to apply (replaces this clip's colour settings).");
            b.PointerEntered += (_, _) => PreviewRequested?.Invoke(p => WithLook(p, clip.Id, look.Id), $"Look: {look.Label}");
            b.PointerExited += (_, _) => PreviewRequested?.Invoke(null, null);
            b.Click += (_, _) => { PreviewRequested?.Invoke(null, null); ApplyLook(clip.Id, look.Id); };
            looks.Children.Add(b);
        }
        _stack.Children.Add(looks);

        var reset = new Button { Content = "Reset color", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 10, 0, 0), IsEnabled = !locked };
        ToolTip.SetTip(reset, "Removes Color Correction, Shadows / Highlights, Curves, Color Wheels and HSL Secondary from this clip");
        reset.Click += (_, _) =>
        {
            var current = _session.Project.ActiveSequence.FindClip(clip.Id)!.Value.Clip;
            var remove = current.Effects.Where(e => e.Type is "color" or "shadows_highlights" or "curves" or "color_wheels" or "hsl_secondary" or "sky").Select(e => (EditCommand)new RemoveEffect(clip.Id, e.Id)).ToArray();
            if (remove.Length > 0) Execute("Reset color", remove);
        };
        _stack.Children.Add(reset);
        _stack.Children.Add(new TextBlock
        {
            Text = "Colour is display-referred (Rec.709) and applied before the clip's transform, the same in preview and export. Fine-tune or keyframe the values in Effect Controls.",
            FontSize = 11, Foreground = Ui.B(Ui.TextDim), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0),
        });
        Offset = offset;
    }

    private void Section(string text) => _stack.Children.Add(new TextBlock
    {
        Text = text.ToUpperInvariant(), FontSize = 11, FontWeight = FontWeight.SemiBold, LetterSpacing = 1.1, Foreground = Ui.B(Ui.Accent), Margin = new Thickness(0, 12, 0, 2),
    });

    private void Slider(Clip clip, bool locked, string type, Effect? fx, string param)
    {
        var def = EffectCatalog.Find(type)!.Param(param)!;
        var rel = Math.Clamp(_playhead - clip.Start, 0, clip.Length - 1);
        var value = fx?.Params.GetValueOrDefault(param);
        var scrub = new ScrubNumber(def.Label, value?.At(rel) ?? def.Default, def.Min, def.Max, def.Step, def.Default, def.Unit, value?.IsAnimated == true, false, !locked);
        _scrubs.Add(scrub);
        scrub.GestureEnded += () => { if (_pending) Dispatcher.UIThread.Post(Rebuild); };
        scrub.Changing += (v, gesture) =>
        {
            var current = _session.Project.ActiveSequence.FindClip(clip.Id)?.Clip;
            if (current is null) return;
            var effect = current.Effects.FirstOrDefault(e => e.Type == type);
            if (effect is null)
            {
                // First touch adds the effect; the add and this drag are one undo step.
                var add = _session.Engine.Execute(new EditRequest { Label = $"Change {def.Label}", Commands = [new AddEffect(clip.Id, type)], MergeKey = gesture });
                if (!add.Success) { ErrorRaised?.Invoke(add.ErrorSummary); return; }
                effect = _session.Project.ActiveSequence.FindClip(clip.Id)!.Value.Clip.Effects.First(e => e.Type == type);
            }
            var animated = effect.Params.GetValueOrDefault(param)?.IsAnimated == true;
            var r = _session.Execute(new EditRequest
            {
                Label = $"Change {def.Label}",
                Commands = [new SetParam(clip.Id, $"effect.{effect.Id}.{param}", v, animated ? Math.Clamp(_playhead - current.Start, 0, current.Length - 1) : null)],
                MergeKey = gesture,
            });
            if (!r.Success) ErrorRaised?.Invoke(r.ErrorSummary);
        };
        _stack.Children.Add(scrub);
    }

    /// <summary>Sets several parameters of the clip's first effect of <paramref name="type"/>, adding it if needed; one gesture = one undo step.</summary>
    private void SetEffectParams(string clipId, string type, string gesture, string label, params (string Name, double Value)[] values)
    {
        var current = _session.Project.ActiveSequence.FindClip(clipId)?.Clip;
        if (current is null) return;
        var effect = current.Effects.FirstOrDefault(e => e.Type == type);
        if (effect is null)
        {
            var add = _session.Engine.Execute(new EditRequest { Label = $"Change {label}", Commands = [new AddEffect(clipId, type)], MergeKey = gesture });
            if (!add.Success) { ErrorRaised?.Invoke(add.ErrorSummary); return; }
            effect = _session.Project.ActiveSequence.FindClip(clipId)!.Value.Clip.Effects.First(e => e.Type == type);
        }
        var rel = Math.Clamp(_playhead - current.Start, 0, current.Length - 1);
        var cmds = values.Select(v => (EditCommand)new SetParam(clipId, $"effect.{effect.Id}.{v.Name}", v.Value, effect.Params.GetValueOrDefault(v.Name)?.IsAnimated == true ? rel : null)).ToArray();
        var r = _session.Execute(new EditRequest { Label = $"Change {label}", Commands = cmds, MergeKey = gesture });
        if (!r.Success) ErrorRaised?.Invoke(r.ErrorSummary);
    }

    private void Execute(string label, params EditCommand[] commands)
    {
        var r = _session.Engine.Execute(label, commands);
        if (!r.Success) ErrorRaised?.Invoke($"{label} failed: {r.ErrorSummary}");
        else StatusRaised?.Invoke(label);
    }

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

    private static Project WithLook(Project p, string clipId, string lookId)
    {
        var look = AutoColor.Looks.First(l => l.Id == lookId);
        return ReplaceClip(p, clipId, c => { SetColor(c, look.Color, look.Curves, out var result); return result; });
    }

    private void ApplyLook(string clipId, string lookId)
    {
        var look = AutoColor.Looks.First(l => l.Id == lookId);
        if (_session.Project.ActiveSequence.FindClip(clipId)?.Clip is not { } clip) return;
        Execute($"Look: {look.Label}", [.. SetColor(clip, look.Color, look.Curves, out _)]);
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
