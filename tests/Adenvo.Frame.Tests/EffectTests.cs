using Adenvo.Frame.Core;
using Adenvo.Frame.Core.Commands;
using Adenvo.Frame.Core.Effects;
using Adenvo.Frame.Core.Model;
using Adenvo.Frame.Core.Persistence;
using Adenvo.Frame.Core.Time;
using Adenvo.Frame.Media;
using Adenvo.Frame.Media.Export;
using Adenvo.Frame.Media.Ffmpeg;
using Adenvo.Frame.Media.Render;

namespace Adenvo.Frame.Tests;

public class AnimationTests
{
    [Fact]
    public void Keyframes_interpolate_with_easing_and_hold_outside_the_range()
    {
        var v = new AnimatedValue(0).WithKey(10, 100, Easing.Linear).WithKey(20, 200, Easing.Hold).WithKey(30, 0, Easing.EaseInOut);
        Assert.Equal(100, v.At(0));            // before first key: first value
        Assert.Equal(150, v.At(15));           // linear midpoint
        Assert.Equal(200, v.At(29));           // hold segment keeps the left value
        Assert.Equal(0, v.At(30));
        Assert.Equal(0, v.At(500));            // after last key: last value
        Assert.Equal(0.5, AnimatedValue.Ease(Easing.EaseInOut, 0.5), 6);
        Assert.True(AnimatedValue.Ease(Easing.EaseIn, 0.25) < 0.25 && AnimatedValue.Ease(Easing.EaseOut, 0.25) > 0.25);
        var replaced = v.WithKey(10, 50, Easing.Linear);
        Assert.Equal(3, replaced.Keys.Count);
        Assert.Equal(50, replaced.At(10));
    }
}

[Collection("media")]
public class EffectTests(MediaFixture fx)
{
    private string Bars()
    {
        var path = fx.Dir.File("bars.png");
        if (!File.Exists(path))
        {
            var r = ProcessRunner.RunAsync(fx.Tools.FfmpegPath, ["-hide_banner", "-v", "error", "-y", "-f", "lavfi", "-i", "testsrc2=s=320x240", "-frames:v", "1", path]).GetAwaiter().GetResult();
            Assert.Equal(0, r.ExitCode);
        }
        return path;
    }

    private async Task<(EditEngine Engine, string Clip)> Placed(string file, bool withAudio = false)
    {
        var e = new EditEngine(Project.CreateNew("Fx", new SequenceSettings(320, 240, new Rational(30, 1), 48000)));
        var media = await new MediaProbe(fx.Tools).ProbeAsync(file);
        Assert.True(e.Execute("Import", new AddMedia(media)).Success);
        var seq = e.Project.ActiveSequence;
        var r = e.Execute("Place", new PlaceMedia(seq.Id, media.Id, 0, seq.Tracks[0].Id, withAudio ? seq.Tracks[1].Id : null, Length: media.IsStill ? 60 : null));
        Assert.True(r.Success, r.ErrorSummary);
        return (e, r.CreatedIds[0]);
    }

    private static string AddFx(EditEngine e, string clip, string type, params (string Name, double Value)[] values)
    {
        var r = e.Execute("Add", new AddEffect(clip, type));
        Assert.True(r.Success, r.ErrorSummary);
        var id = r.CreatedIds.Single();
        foreach (var (name, value) in values) Assert.True(e.Execute("Set", new SetParam(clip, $"effect.{id}.{name}", value)).Success);
        return id;
    }

    private async Task<RenderedFrame> Render(EditEngine e, long frame = 0, int w = 320, int h = 240) =>
        await new FrameRenderer(fx.Tools).RenderAsync(e.Project, e.Project.ActiveSequence, frame, w, h);

    private static (double R, double G, double B) Mean(RenderedFrame f, int x0 = 0, int y0 = 0, int x1 = -1, int y1 = -1)
    {
        if (x1 < 0) x1 = f.Width;
        if (y1 < 0) y1 = f.Height;
        double r = 0, g = 0, b = 0;
        var n = 0;
        for (var y = y0; y < y1; y++)
            for (var x = x0; x < x1; x++)
            {
                var i = (y * f.Width + x) * 4;
                r += f.Rgba[i]; g += f.Rgba[i + 1]; b += f.Rgba[i + 2];
                n++;
            }
        return (r / n, g / n, b / n);
    }

    private static double Detail(RenderedFrame f)
    {
        // Mean squared horizontal gradient of the green channel (gradient energy): blur lowers it, sharpening raises it.
        double sum = 0;
        for (var y = 0; y < f.Height; y++)
            for (var x = 1; x < f.Width; x++)
                sum += Math.Pow(f.Rgba[(y * f.Width + x) * 4 + 1] - f.Rgba[(y * f.Width + x - 1) * 4 + 1], 2);
        return sum / (f.Height * (f.Width - 1));
    }

    [Fact]
    public async Task Effect_commands_validate_undo_and_survive_save_reopen()
    {
        var (e, clip) = await Placed(Bars());
        Assert.False(e.Execute("Bad", new AddEffect(clip, "no_such_effect")).Success);
        var blur = AddFx(e, clip, "gaussian_blur", ("radius", 12));
        var color = AddFx(e, clip, "color", ("saturation", 0));
        Assert.Equal("param.set", new SetParam(clip, "x", 1).Name);

        var tooBig = e.Execute("Bad", new SetParam(clip, $"effect.{blur}.radius", 9999));
        Assert.False(tooBig.Success);
        Assert.Contains("Blurriness", tooBig.ErrorSummary);
        Assert.False(e.Execute("Bad", new SetParam(clip, "transform.nope", 1)).Success);

        // Animated property: SetParam needs a frame; keys outside the clip are refused.
        Assert.True(e.Execute("Key", new SetKeyframe(clip, "transform.positionX", 0, -50)).Success);
        Assert.True(e.Execute("Key", new SetKeyframe(clip, "transform.positionX", 30, 50, Easing.EaseOut)).Success);
        Assert.False(e.Execute("No frame", new SetParam(clip, "transform.positionX", 10)).Success);
        Assert.True(e.Execute("At frame", new SetParam(clip, "transform.positionX", 20, AtFrame: 15)).Success);
        Assert.False(e.Execute("Outside", new SetKeyframe(clip, "transform.positionX", 999, 0)).Success);

        Assert.True(e.Execute("Move", new MoveEffect(clip, color, 0)).Success);
        Assert.Equal(color, e.Project.ActiveSequence.FindClip(clip)!.Value.Clip.Effects[0].Id);
        Assert.True(e.Execute("Bypass", new SetEffectEnabled(clip, blur, false)).Success);

        using var dir = new TempDir();
        var path = dir.File("fx.afproj");
        ProjectStore.Save(e.Project, path);
        var loaded = ProjectStore.Load(path).Project.ActiveSequence.FindClip(clip)!.Value.Clip;
        var original = e.Project.ActiveSequence.FindClip(clip)!.Value.Clip;
        Assert.Equal(original.Effects.Select(f => (f.Id, f.Type, f.Enabled)), loaded.Effects.Select(f => (f.Id, f.Type, f.Enabled)));
        Assert.Equal(original.Transform.PositionX.Keys, loaded.Transform.PositionX.Keys);
        Assert.Equal(12, loaded.Effects.Single(f => f.Id == blur).Params["radius"].Value);

        while (e.CanUndo) e.Undo();
        Assert.Empty(e.Project.ActiveSequence.Tracks.SelectMany(t => t.Clips));
    }

    [Fact]
    public async Task Merge_key_collapses_a_drag_into_one_undo_step()
    {
        var (e, clip) = await Placed(Bars());
        foreach (var v in new[] { 10.0, 20, 30, 40 })
            Assert.True(e.Execute(new EditRequest { Label = "Drag", Commands = [new SetParam(clip, "transform.rotation", v)], MergeKey = "g1" }).Success);
        Assert.Equal(40, e.Project.ActiveSequence.FindClip(clip)!.Value.Clip.Transform.Rotation.Value);
        e.Undo();
        Assert.Equal(0, e.Project.ActiveSequence.FindClip(clip)!.Value.Clip.Transform.Rotation.Value);
        Assert.Equal(1, e.Project.ActiveSequence.FindClip(clip)!.Value.Clip.Transform.Rotation.Keys.Count + 1);
    }

    [Fact]
    public async Task Split_and_trim_keep_animation_at_the_same_sequence_time()
    {
        var (e, clip) = await Placed(Bars());
        Assert.True(e.Execute("K", new SetKeyframe(clip, "transform.scale", 0, 50), new SetKeyframe(clip, "transform.scale", 40, 150)).Success);
        double ScaleAt(long seqFrame)
        {
            var c = e.Project.ActiveSequence.Tracks[0].Clips.Single(c => c.Start <= seqFrame && seqFrame < c.End);
            return c.Transform.Scale.At(seqFrame - c.Start);
        }
        var before = Enumerable.Range(0, 60).Select(f => ScaleAt(f)).ToList();
        Assert.True(e.Execute("Split", new SplitClip(clip, 25)).Success);
        Assert.Equal(before, Enumerable.Range(0, 60).Select(f => ScaleAt(f)));
        var right = e.Project.ActiveSequence.Tracks[0].Clips.Single(c => c.Start == 25);
        Assert.True(e.Execute("Trim", new TrimClip(right.Id, TrimEdge.Start, 30)).Success);
        Assert.Equal(before.Skip(30), Enumerable.Range(30, 30).Select(f => ScaleAt(f)));
    }

    [Fact]
    public async Task Audio_clips_reject_video_effects()
    {
        var (e, _) = await Placed(fx.Ramp, withAudio: true);
        var audio = e.Project.ActiveSequence.Tracks.Single(t => t.Kind == TrackKind.Audio).Clips[0];
        var r = e.Execute("Bad", new AddEffect(audio.Id, "gaussian_blur"));
        Assert.False(r.Success);
        Assert.Equal(ErrorCodes.KindMismatch, r.Errors[0].Code);
    }

    [Fact]
    public async Task Blur_sharpen_mosaic_and_color_change_pixels_as_intended()
    {
        var (e, clip) = await Placed(Bars());
        var plain = await Render(e);
        var plainDetail = Detail(plain);

        var blur = AddFx(e, clip, "gaussian_blur", ("radius", 8));
        var blurred = await Render(e);
        Assert.True(Detail(blurred) < plainDetail * 0.4, $"blur detail {Detail(blurred):0.00} vs {plainDetail:0.00}");
        // Edge pixels repeat outward: the left column must not fall towards black.
        var edge = Mean(blurred, 0, 40, 2, 200);
        var edgePlain = Mean(plain, 0, 40, 2, 200);
        Assert.True(Math.Abs(edge.G - edgePlain.G) < 40, $"edge darkened: {edge.G:0} vs {edgePlain.G:0}");
        Assert.True(e.Execute("Remove", new RemoveEffect(clip, blur)).Success);

        var sharpen = AddFx(e, clip, "sharpen", ("amount", 150));
        Assert.True(Detail(await Render(e)) > plainDetail);
        Assert.True(e.Execute("Remove", new RemoveEffect(clip, sharpen)).Success);

        var mosaic = AddFx(e, clip, "mosaic", ("cell", 20));
        var m = await Render(e);
        // Fitted 320x240 picture at offset 0: inside one 20 px cell all pixels are equal.
        for (var y = 41; y < 59; y++)
            for (var x = 41; x < 59; x++)
                Assert.Equal(m.Rgba[(50 * 320 + 50) * 4 + 1], m.Rgba[(y * 320 + x) * 4 + 1]);
        Assert.True(e.Execute("Remove", new RemoveEffect(clip, mosaic)).Success);

        AddFx(e, clip, "color", ("saturation", 0));
        var grey = await Render(e);
        for (var i = 0; i < grey.Rgba.Length; i += 4 * 97)
        {
            Assert.InRange(grey.Rgba[i] - grey.Rgba[i + 1], -2, 2);
            Assert.InRange(grey.Rgba[i + 2] - grey.Rgba[i + 1], -2, 2);
        }
    }

    [Fact]
    public async Task Exposure_glow_vignette_and_light_behave_physically_plausibly()
    {
        var (e, clip) = await Placed(fx.Still); // solid 0x3366cc, fitted 320x160 at y 40..200
        var plain = Mean(await Render(e), 0, 40, 320, 200);

        var color = AddFx(e, clip, "color", ("exposure", 1));
        var bright = Mean(await Render(e), 0, 40, 320, 200);
        Assert.InRange(bright.R / plain.R, 1.8, 2.2);   // +1 stop doubles encoded values
        Assert.True(e.Execute("Remove", new RemoveEffect(clip, color)).Success);

        var vignette = AddFx(e, clip, "vignette", ("amount", 100), ("size", 60));
        var v = await Render(e);
        Assert.True(Mean(v, 0, 40, 20, 60).B < Mean(v, 150, 110, 170, 130).B - 30, "corners darker than centre");
        Assert.True(e.Execute("Remove", new RemoveEffect(clip, vignette)).Success);

        AddFx(e, clip, "light", ("x", 25), ("y", 50), ("radius", 30), ("intensity", 100), ("ambient", 50));
        var l = await Render(e);
        var lit = Mean(l, 70, 110, 90, 130);
        var far = Mean(l, 290, 110, 310, 130);
        Assert.True(lit.G > plain.G + 40, $"light centre {lit.G:0} vs plain {plain.G:0}");
        Assert.True(far.G < plain.G - 10, $"ambient darkening {far.G:0} vs plain {plain.G:0}");
        // Letterbox stays black: a light on the clip must not paint outside the clip.
        Assert.True(Mean(l, 0, 0, 320, 30).G < 2);
    }

    [Fact]
    public void Curve_lut_is_identity_by_default_monotone_and_passes_through_points()
    {
        var id = CurveMath.Lut([0, 25, 50, 75, 100]);
        Assert.All(Enumerable.Range(0, 256), v => Assert.InRange(id[v] - v, -1, 1));
        var s = CurveMath.Lut([0, 15, 50, 85, 100]); // S-curve
        for (var v = 1; v < 256; v++) Assert.True(s[v] >= s[v - 1], $"not monotone at {v}");
        Assert.InRange(s[64], 36, 40);    // 25 % -> 15 %
        Assert.InRange(s[128], 126, 130); // midpoint fixed
        Assert.True(s[200] > 200);
        var flat = CurveMath.Lut([0, 100, 100, 100, 100]); // steep then flat: no overshoot above 100 %
        Assert.Equal(255, flat.Max());
        Assert.All(Enumerable.Range(64, 192), v => Assert.Equal(255, flat[v]));
    }

    [Fact]
    public async Task Curves_change_tones_per_channel_and_survive_save()
    {
        var (e, clip) = await Placed(fx.Still); // solid 0x3366cc
        var plain = Mean(await Render(e), 0, 40, 320, 200);
        var id = AddFx(e, clip, "curves");
        var same = Mean(await Render(e), 0, 40, 320, 200);
        Assert.InRange(same.B - plain.B, -1, 1); // identity curve changes nothing
        Assert.True(e.Execute("Lift", new SetParam(clip, $"effect.{id}.rgb50", 75), new SetParam(clip, $"effect.{id}.r0", 0), new SetParam(clip, $"effect.{id}.r25", 0),
            new SetParam(clip, $"effect.{id}.r50", 0), new SetParam(clip, $"effect.{id}.r75", 0), new SetParam(clip, $"effect.{id}.r100", 0)).Success);
        var graded = Mean(await Render(e), 0, 40, 320, 200);
        Assert.True(graded.R < 3, $"red removed by the red curve, got {graded.R:0}");
        Assert.True(graded.G > plain.G + 30, $"RGB curve lifts midtones: {plain.G:0} -> {graded.G:0}");
        Assert.True(e.Execute("Bad", new SetParam(clip, $"effect.{id}.rgb50", 150)).Success == false); // outside 0..100 %
        var json = ProjectSchema.Serialize(e.Project);
        var back = ProjectSchema.Deserialize(json);
        var fxBack = back.ActiveSequence.FindClip(clip)!.Value.Clip.Effects.Single();
        Assert.Equal(75, fxBack.Params["rgb50"].At(0));
    }

    [Fact]
    public async Task New_color_and_stylize_effects_change_pixels_as_described()
    {
        var (e, clip) = await Placed(fx.Still); // solid 0x3366cc in y 40..200
        var plain = Mean(await Render(e), 0, 40, 320, 200);
        async Task<(double R, double G, double B)> With(string type, params (string, double)[] values)
        {
            var id = AddFx(e, clip, type, values);
            var m = Mean(await Render(e), 0, 40, 320, 200);
            Assert.True(e.Execute("Remove", new RemoveEffect(clip, id)).Success);
            return m;
        }
        var bw = await With("black_white");
        Assert.InRange(bw.R - bw.B, -2, 2);
        Assert.InRange(bw.G - bw.B, -2, 2);
        var inv = await With("invert");
        Assert.InRange(inv.R, 255 - plain.R - 2, 255 - plain.R + 2);
        Assert.InRange(inv.B, 255 - plain.B - 2, 255 - plain.B + 2);
        var tint = await With("tint", ("hue", 0), ("saturation", 100)); // pure red tint
        Assert.True(tint.R > tint.G + 40 && tint.R > tint.B + 40, $"red tint {tint}");
        var lifted = await With("shadows_highlights", ("shadows", 100));
        Assert.True(lifted.R > plain.R + 10, "shadows lifted");
        var half = await With("black_white", ("amount", 50));
        Assert.True(half.B < plain.B && half.B > bw.B, "50 % is between original and full B&W");

        // Grain: changes pixels, differs between frames, identical when rendered twice.
        var grain = AddFx(e, clip, "film_grain", ("amount", 80));
        var g0 = await Render(e, 0);
        var g0Again = await Render(e, 0);
        var g1 = await Render(e, 1);
        var gm = Mean(g0, 0, 40, 320, 200);
        var spread = 0;
        for (var i = (60 * 320) * 4; i < (180 * 320) * 4; i += 4) if (Math.Abs(g0.Rgba[i + 2] - plain.B) > 20) spread++;
        Assert.True(spread > 1000, $"grain visible: {spread} px differ, mean {gm}");
        Assert.Equal(g0.Rgba, g0Again.Rgba);
        Assert.NotEqual(g0.Rgba, g1.Rgba);
        Assert.True(e.Execute("Remove", new RemoveEffect(clip, grain)).Success);

        // Radial blur on bars smears edges away from the centre but keeps the centre colour.
        var (bars, barsClip) = await Placed(Bars());
        var sharp = await Render(bars);
        AddFx(bars, barsClip, "radial_blur", ("amount", 60));
        var zoomed = await Render(bars);
        Assert.NotEqual(sharp.Rgba, zoomed.Rgba);
        var c = (120 * 320 + 160) * 4;
        Assert.InRange(zoomed.Rgba[c + 1] - sharp.Rgba[c + 1], -40, 40);
        var (sm, zm) = (Mean(sharp), Mean(zoomed));
        Assert.True(zm.R + zm.G + zm.B > 0.7 * (sm.R + sm.G + sm.B), $"zoom blur keeps brightness: {sm} -> {zm}");
        // Regression: accumulating blurs weighted premultiplied colour twice and came out almost black.
        var (dirE, dirClip) = await Placed(Bars());
        AddFx(dirE, dirClip, "directional_blur", ("length", 40));
        var dm = Mean(await Render(dirE));
        Assert.True(dm.R + dm.G + dm.B > 0.85 * (sm.R + sm.G + sm.B), $"directional blur keeps brightness: {sm} -> {dm}");
    }

    [Fact]
    public async Task Color_wheels_and_hsl_secondary_grade_the_intended_tones_and_colours()
    {
        var (e, clip) = await Placed(fx.Still); // solid 0x3366cc (blue, hue ≈ 220°)
        var plain = Mean(await Render(e), 0, 40, 320, 200);
        var wheels = AddFx(e, clip, "color_wheels", ("gainHue", 0), ("gainAmount", 100));
        var warm = Mean(await Render(e), 0, 40, 320, 200);
        Assert.True(warm.R > plain.R + 8 && warm.B < plain.B, $"highlight push to red: {plain} -> {warm}");
        Assert.True(e.Execute("Reset", new SetParam(clip, $"effect.{wheels}.gainAmount", 0), new SetParam(clip, $"effect.{wheels}.liftLuma", 60)).Success);
        var lifted = Mean(await Render(e), 0, 40, 320, 200);
        Assert.True(lifted.R > plain.R + 10, $"lift raises dark values: {plain.R:0} -> {lifted.R:0}");
        Assert.True(e.Execute("Remove", new RemoveEffect(clip, wheels)).Success);

        // HSL secondary on blue: desaturating the blue range turns it grey; targeting green leaves it alone.
        var hsl = AddFx(e, clip, "hsl_secondary", ("hue", 220), ("range", 40), ("saturation", -100));
        var grey = Mean(await Render(e), 0, 40, 320, 200);
        Assert.InRange(grey.B - grey.R, -3, 3);
        Assert.True(e.Execute("Green", new SetParam(clip, $"effect.{hsl}.hue", 110)).Success);
        var untouched = Mean(await Render(e), 0, 40, 320, 200);
        Assert.InRange(untouched.B - plain.B, -1, 1);
        // Neutral grey stays neutral under any wheel hue (balanced directions).
        var d = Adenvo.Frame.Media.Compose.EffectProcessor.HueDirection(73);
        Assert.InRange(d.R + d.G + d.B, -1e-9, 1e-9);
    }

    [Fact]
    public void Sky_replace_recolours_the_sky_and_keeps_the_ground()
    {
        const int w = 160, h = 90;
        using var surface = SkiaSharp.SKSurface.Create(new SkiaSharp.SKImageInfo(w, h, SkiaSharp.SKColorType.Rgba8888, SkiaSharp.SKAlphaType.Premul))!;
        using (var sky = new SkiaSharp.SKPaint { Color = new SkiaSharp.SKColor(90, 150, 230) }) surface.Canvas.DrawRect(0, 0, w, 50, sky);
        using (var cloud = new SkiaSharp.SKPaint { Color = new SkiaSharp.SKColor(235, 238, 242) }) surface.Canvas.DrawOval(60, 20, 18, 8, cloud);
        using (var ground = new SkiaSharp.SKPaint { Color = new SkiaSharp.SKColor(60, 110, 50) }) surface.Canvas.DrawRect(0, 50, w, 40, ground);
        using var image = surface.Snapshot();
        var fx = Adenvo.Frame.Core.Effects.EffectCatalog.Create("sky") with { };
        fx = fx with { Params = fx.Params.SetItem("preset", new AnimatedValue(1)).SetItem("relight", new AnimatedValue(0)) }; // sunset, no ground tint
        using var result = Adenvo.Frame.Media.Compose.EffectProcessor.Apply(image, [fx], 0, 1);
        using var bmp = SkiaSharp.SKBitmap.FromImage(result);
        var top = bmp.GetPixel(10, 5);
        var low = bmp.GetPixel(10, 40);
        var cloudPx = bmp.GetPixel(60, 20);
        var groundPx = bmp.GetPixel(80, 80);
        Assert.True(top.Blue > top.Red, $"sunset top stays deep blue-purple: {top}");
        Assert.True(low.Red > 150 && low.Red > low.Blue, $"near the horizon the sky turns orange: {low}");
        Assert.True(cloudPx.Red > low.Red - 10 || cloudPx.Green > low.Green, $"cloud keeps brighter detail: {cloudPx} vs {low}");
        Assert.InRange(groundPx.Green, 100, 120); // the ground is untouched
        Assert.InRange(groundPx.Red, 50, 70);
    }

    [Fact]
    public async Task Drop_shadow_darkens_the_picture_behind_a_title()
    {
        var (e, _) = await Placed(fx.Still);
        var seq = e.Project.ActiveSequence;
        Assert.True(e.Execute("Track", new AddTrack(seq.Id, TrackKind.Video)).Success);
        var v2 = e.Project.ActiveSequence.Tracks.Where(t => t.Kind == TrackKind.Video).Last().Id;
        var title = e.Execute("Title", new AddTitle(seq.Id, v2, 0, 60, TitleContent.Default with { Text = "████", FontSize = 80, ShadowOpacity = 0 })).CreatedIds[0];
        var before = await Render(e);
        using (var surf = SkiaSharp.SKSurface.Create(new SkiaSharp.SKImageInfo(100, 100, SkiaSharp.SKColorType.Rgba8888, SkiaSharp.SKAlphaType.Premul)))
        {
            surf.Canvas.Clear(SkiaSharp.SKColors.Transparent);
            using (var p = new SkiaSharp.SKPaint { Color = SkiaSharp.SKColors.White }) surf.Canvas.DrawRect(20, 20, 40, 40, p);
            using var img = surf.Snapshot();
            var shadowFx = Adenvo.Frame.Core.Effects.EffectCatalog.Create("drop_shadow");
            using var outImg = Adenvo.Frame.Media.Compose.EffectProcessor.Apply(img, [shadowFx], 0, 1);
            using var bmp = SkiaSharp.SKBitmap.FromImage(outImg);
            var px = bmp.GetPixel(15, 65);
            Assert.True(px.Alpha > 50, $"direct shadow alpha {px} same={ReferenceEquals(outImg, img)}");
        }
        var textPx = 0;
        for (var i = 0; i < before.Rgba.Length; i += 4) if (before.Rgba[i] > 240 && before.Rgba[i + 1] > 240) textPx++;
        Assert.True(textPx > 500, $"title drawn: {textPx} white px");
        AddFx(e, title, "drop_shadow", ("distance", 20), ("angle", 90), ("softness", 0), ("opacity", 100));
        var after = await Render(e);
        // Below the text (shadow offset downwards) the blue still gets darker; far left is unchanged.
        var diff = 0;
        for (var i = 0; i < before.Rgba.Length; i += 4) if (after.Rgba[i + 2] < before.Rgba[i + 2] - 60) diff++;
        var any = 0; for (var i = 0; i < before.Rgba.Length; i += 4) if (after.Rgba[i] != before.Rgba[i] || after.Rgba[i + 2] != before.Rgba[i + 2]) any++;
        Assert.True(diff > 200, $"shadow px {diff}, changed px {any}, title {textPx}");
        Assert.Equal(before.Rgba[(60 * 320 + 2) * 4 + 2], after.Rgba[(60 * 320 + 2) * 4 + 2]);
    }

    [Fact]
    public async Task Transform_scales_with_preview_size()
    {
        var (e, clip) = await Placed(fx.Still);
        Assert.True(e.Execute("Move", new SetParam(clip, "transform.positionX", 160)).Success);
        var full = await Render(e);
        var half = await Render(e, 0, 160, 120);
        // Moved right by half the frame: the left half is black, the right half blue, at both sizes.
        Assert.True(Mean(full, 0, 60, 150, 180).B < 2);
        Assert.True(Mean(full, 170, 60, 320, 180).B > 150);
        Assert.True(Mean(half, 0, 30, 75, 90).B < 2);
        Assert.True(Mean(half, 85, 30, 160, 90).B > 150);

        Assert.True(e.Execute("Reset", new SetParam(clip, "transform.positionX", 0), new SetParam(clip, "transform.scale", 50), new SetParam(clip, "transform.rotation", 90)).Success);
        var rotated = await Render(e);
        // 320x160 at 50 % rotated 90°: an 80 px wide, 160 px tall column in the centre.
        Assert.True(Mean(rotated, 150, 50, 170, 190).B > 150);
        Assert.True(Mean(rotated, 40, 100, 100, 140).B < 2);
    }

    [Fact]
    public async Task Keyframed_opacity_and_effects_export_exactly_like_preview()
    {
        var (e, clip) = await Placed(Bars());
        Assert.True(e.Execute("Fade", new SetKeyframe(clip, "transform.opacity", 0, 0), new SetKeyframe(clip, "transform.opacity", 30, 100)).Success);
        var blur = AddFx(e, clip, "gaussian_blur");
        Assert.True(e.Execute("Blur keys", new SetKeyframe(clip, $"effect.{blur}.radius", 0, 0), new SetKeyframe(clip, $"effect.{blur}.radius", 59, 20)).Success);

        using var dir = new TempDir();
        var output = dir.File("fade.mp4");
        var report = await new Exporter(fx.Tools).ExportAsync(e.Project, e.Project.ActiveSequence, new ExportSettings { OutputPath = output, PresetId = "h264-high", RangeEnd = 60 });
        Assert.Equal(60, report.DecodedFrames);

        var exported = fx.FrameLumas(output);
        Assert.True(exported[0] < 20, $"frame 0 should be black (opacity 0), luma {exported[0]:0}");
        Assert.True(exported[15] > exported[0] + 20 && exported[30] > exported[15] + 10, "fade in rises");
        // Preview of the same frames: mean green tracks exported luma ordering and magnitude.
        foreach (var f in new long[] { 0, 15, 30, 45 })
        {
            var p = await Render(e, f);
            var luma = 16 + Mean(p).G * 219 / 255; // full-range RGB back to limited-range Y (grey-ish bars: G ≈ Y)
            Assert.True(Math.Abs(luma - exported[(int)f]) < 14, $"frame {f}: preview ≈{luma:0}, export {exported[(int)f]:0}");
        }
    }
}
