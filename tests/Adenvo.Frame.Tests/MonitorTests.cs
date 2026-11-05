using Adenvo.Frame.Core.Commands;
using Adenvo.Frame.Core.Effects;
using Adenvo.Frame.Core.Model;
using Adenvo.Frame.Core.Time;
using Adenvo.Frame.Media;
using Adenvo.Frame.Media.Compose;
using Adenvo.Frame.Media.Ffmpeg;
using Adenvo.Frame.Media.Render;

namespace Adenvo.Frame.Tests;

/// <summary>Program-monitor increment: Fit/Fill transform maths, viewer-only transparency, and the decode colour check.</summary>
[Collection("media")]
public class MonitorTests(MediaFixture fx)
{
    /// <summary>Where the compositor puts the picture centre (sequence pixels), with stretch 100 %.</summary>
    private static (double X, double Y) CentreAfter(double w, double h, int fw, int fh, double rotation, double ax, double ay, double scalePct, double px, double py)
    {
        var s = scalePct / 100;
        var r = rotation * Math.PI / 180;
        var dx = w / 2 - ax / 100 * w;
        var dy = h / 2 - ay / 100 * h;
        var x = s * (dx * Math.Cos(r) - dy * Math.Sin(r));
        var y = s * (dx * Math.Sin(r) + dy * Math.Cos(r));
        // p' = R·S·(p − a) + c + pos + a − size/2, evaluated at p = size/2.
        return (x + fw / 2.0 + px + ax / 100 * w - w / 2, y + fh / 2.0 + py + ay / 100 * h - h / 2);
    }

    [Theory]
    [InlineData(1440, 1080, 0, 50, 50, false, 100.0)]
    [InlineData(1440, 1080, 0, 50, 50, true, 133.333)]
    [InlineData(1920, 1080, 90, 50, 50, false, 56.25)]
    [InlineData(1920, 1080, 90, 50, 50, true, 177.778)]
    [InlineData(1440, 1080, 0, 0, 0, true, 133.333)]
    [InlineData(1000, 500, 30, 20, 80, false, double.NaN)]
    public void Fit_and_fill_scale_the_rotated_bounding_box_and_centre_the_picture_for_any_anchor(double w, double h, double rot, double ax, double ay, bool fill, double expectedScale)
    {
        var (scale, px, py) = TransformFit.Compute(w, h, 1920, 1080, rot, ax, ay, fill);
        if (!double.IsNaN(expectedScale)) Assert.Equal(expectedScale, scale, 2);
        var (cx, cy) = CentreAfter(w, h, 1920, 1080, rot, ax, ay, scale, px, py);
        Assert.Equal(960, cx, 6);
        Assert.Equal(540, cy, 6);
        // The rotated bounding box touches the frame on one axis and stays inside (fit) / covers (fill) on the other.
        var r = rot * Math.PI / 180;
        var bw = scale / 100 * (w * Math.Abs(Math.Cos(r)) + h * Math.Abs(Math.Sin(r)));
        var bh = scale / 100 * (w * Math.Abs(Math.Sin(r)) + h * Math.Abs(Math.Cos(r)));
        if (fill) Assert.True(bw >= 1920 - 1e-6 && bh >= 1080 - 1e-6 && (Math.Abs(bw - 1920) < 1e-6 || Math.Abs(bh - 1080) < 1e-6));
        else Assert.True(bw <= 1920 + 1e-6 && bh <= 1080 + 1e-6 && (Math.Abs(bw - 1920) < 1e-6 || Math.Abs(bh - 1080) < 1e-6));
    }

    private async Task<(EditEngine E, string Clip)> Still()
    {
        // still.png is 200×100 (2:1) in a 16:9 sequence, so the decoder letterboxes it to 640×320.
        var e = new EditEngine(Project.CreateNew("Monitor", new SequenceSettings(640, 360, new Rational(30, 1), 48000)));
        var media = await new MediaProbe(fx.Tools).ProbeAsync(fx.Still);
        Assert.True(e.Execute("Import", new AddMedia(media)).Success);
        var seq = e.Project.ActiveSequence;
        var clip = e.Execute("Place", new PlaceMedia(seq.Id, media.Id, 0, seq.Tracks[0].Id, null, Length: 30)).CreatedIds[0];
        return (e, clip);
    }

    private static int Dark(RenderedFrame f, int y0, int y1) =>
        Enumerable.Range(y0, y1 - y0).Sum(y => Enumerable.Range(0, f.Width).Count(x => { var i = (y * f.Width + x) * 4; return f.Rgba[i] + f.Rgba[i + 1] + f.Rgba[i + 2] < 30; }));

    [Fact]
    public async Task Fill_removes_the_letterbox_and_renders_the_same_in_preview_and_export_path()
    {
        var (e, clip) = await Still();
        var renderer = new FrameRenderer(fx.Tools);
        var before = await renderer.RenderAsync(e.Project, e.Project.ActiveSequence, 5, 640, 360);
        Assert.True(Dark(before, 0, 18) > 640 * 18 * 0.9, "letterbox bar at the top before Fill");

        var (scale, px, py) = TransformFit.Compute(640, 320, 640, 360, 0, 50, 50, fill: true);
        Assert.Equal(112.5, scale, 3);
        Assert.True(e.Execute("Fill", new SetParam(clip, "transform.scale", scale), new SetParam(clip, "transform.positionX", px), new SetParam(clip, "transform.positionY", py)).Success);
        var after = await renderer.RenderAsync(e.Project, e.Project.ActiveSequence, 5, 640, 360);
        Assert.Equal(0, Dark(after, 0, 360));
        Assert.True(e.Undo().Success);
        Assert.Equal(100, e.Project.ActiveSequence.FindClip(clip)!.Value.Clip.Transform.Scale.Value);
    }

    [Fact]
    public async Task Transparency_view_marks_empty_areas_and_flattens_to_the_exported_picture()
    {
        var (e, clip) = await Still();
        Assert.True(e.Execute("Half", new SetParam(clip, "transform.scale", 50)).Success);
        var renderer = new FrameRenderer(fx.Tools);
        var opaque = await renderer.RenderAsync(e.Project, e.Project.ActiveSequence, 5, 640, 360);
        var clear = await renderer.RenderAsync(e.Project, e.Project.ActiveSequence, 5, 640, 360, transparent: true);
        Assert.False(opaque.Transparent);
        Assert.True(clear.Transparent);
        int A(RenderedFrame f, int x, int y) => f.Rgba[(y * f.Width + x) * 4 + 3];
        Assert.Equal(0, A(clear, 5, 5));        // empty corner is transparent
        Assert.Equal(255, A(clear, 320, 180));  // picture is opaque
        Assert.Equal(255, A(opaque, 5, 5));     // the normal (export) render stays opaque black
        var flat = clear.OverBlack();
        var maxDiff = flat.Rgba.Zip(opaque.Rgba).Max(p => Math.Abs(p.First - p.Second));
        Assert.True(maxDiff <= 1, $"transparent render over black differs from the opaque render by {maxDiff}");
    }

    [Fact]
    public async Task Hd_video_decodes_with_bt709_coefficients_tagged_or_not()
    {
        // Encodes a saturated green with BT.709 coefficients, once with colour tags and once without, and decodes through
        // the editor's decoder. A BT.601 decode of the same file gives about 39/228/33 (measured 2026-11-05), so a wrong
        // matrix would be caught by the ±6 tolerance.
        using var dir = new TempDir();
        var renderer = new FrameRenderer(fx.Tools);
        foreach (var tagged in new[] { true, false })
        {
            var path = dir.File(tagged ? "tagged.mp4" : "untagged.mp4");
            var args = new List<string> { "-v", "error", "-y", "-f", "lavfi", "-i", "color=c=0x1EC81E:s=1280x720:d=0.3:r=30", "-vf", "scale=out_color_matrix=bt709:out_range=tv,format=yuv420p", "-c:v", "libx264", "-qp", "0" };
            if (tagged) args.AddRange(["-colorspace", "bt709", "-color_primaries", "bt709", "-color_trc", "bt709", "-color_range", "tv"]);
            args.Add(path);
            var gen = await ProcessRunner.RunAsync(fx.Tools.FfmpegPath, args, CancellationToken.None, TimeSpan.FromSeconds(60));
            Assert.Equal(0, gen.ExitCode);
            var e = new EditEngine(Project.CreateNew("Color", new SequenceSettings(1280, 720, new Rational(30, 1), 48000)));
            var media = await new MediaProbe(fx.Tools).ProbeAsync(path);
            Assert.True(e.Execute("Import", new AddMedia(media)).Success);
            var seq = e.Project.ActiveSequence;
            Assert.True(e.Execute("Place", new PlaceMedia(seq.Id, media.Id, 0, seq.Tracks[0].Id, null, Length: 5)).Success);
            var f = await renderer.RenderAsync(e.Project, e.Project.ActiveSequence, 2, 640, 360);
            var i = (180 * f.Width + 320) * 4;
            Assert.InRange(f.Rgba[i], 30 - 6, 30 + 6);
            Assert.InRange(f.Rgba[i + 1], 200 - 6, 200 + 6);
            Assert.InRange(f.Rgba[i + 2], 30 - 6, 30 + 6);
        }
    }

    [Theory]
    [InlineData(100, 100, 100, 0)]
    [InlineData(60, 130, 80, 25)]
    [InlineData(250, 100, 100, -90)]
    [InlineData(35, 70, 140, 200)]
    public void Moving_the_anchor_with_compensation_keeps_every_picture_corner_in_place(double scale, double sw, double sh, double rot)
    {
        const double w = 640, h = 360;
        (double X, double Y) Map((double X, double Y) p, (double X, double Y) a, (double X, double Y) pos)
        {
            var s1 = scale / 100 * sw / 100;
            var s2 = scale / 100 * sh / 100;
            var r = rot * Math.PI / 180;
            var x = s1 * (p.X - a.X);
            var y = s2 * (p.Y - a.Y);
            return (Math.Cos(r) * x - Math.Sin(r) * y + pos.X + a.X, Math.Sin(r) * x + Math.Cos(r) * y + pos.Y + a.Y);
        }
        var oldA = (w * 0.5, h * 0.5);
        var newA = (w * 0.1, h * 0.85);
        var pos = (12.0, -7.0);
        var (dx, dy) = TransformFit.AnchorCompensation(oldA, newA, scale, sw, sh, rot);
        foreach (var corner in new[] { (0.0, 0.0), (w, 0.0), (w, h), (0.0, h), (123.0, 77.0) })
        {
            var before = Map(corner, oldA, pos);
            var after = Map(corner, newA, (pos.Item1 + dx, pos.Item2 + dy));
            Assert.Equal(before.X, after.X, 6);
            Assert.Equal(before.Y, after.Y, 6);
        }
    }

    [Fact]
    public async Task Compensated_anchor_move_renders_the_same_picture()
    {
        var (e, clip) = await Still();
        Assert.True(e.Execute("Pose", new SetParam(clip, "transform.scale", 60), new SetParam(clip, "transform.rotation", 20), new SetParam(clip, "transform.positionX", 40)).Success);
        var renderer = new FrameRenderer(fx.Tools);
        var before = await renderer.RenderAsync(e.Project, e.Project.ActiveSequence, 5, 640, 360);
        // The picture is 640x320 (fitted); move the anchor to 10 % / 20 % with the compensating position.
        var (dx, dy) = TransformFit.AnchorCompensation((320, 160), (64, 64), 60, 100, 100, 20);
        Assert.True(e.Execute("Anchor", new SetParam(clip, "transform.anchorX", 10), new SetParam(clip, "transform.anchorY", 20),
            new SetParam(clip, "transform.positionX", 40 + dx), new SetParam(clip, "transform.positionY", dy)).Success);
        var after = await renderer.RenderAsync(e.Project, e.Project.ActiveSequence, 5, 640, 360);
        var diff = before.Rgba.Zip(after.Rgba).Max(p => Math.Abs(p.First - p.Second));
        Assert.True(diff <= 2, $"picture moved: max difference {diff}");
    }
}
