using Adenvo.Frame.Core.Commands;
using Adenvo.Frame.Core.Model;
using Adenvo.Frame.Core.Persistence;
using Adenvo.Frame.Core.Time;
using Adenvo.Frame.Media;
using Adenvo.Frame.Media.Export;
using Adenvo.Frame.Media.Render;

namespace Adenvo.Frame.Tests;

[Collection("media")]
public class TransitionTests(MediaFixture fx)
{
    /// <summary>
    /// V1: A = ramp source 0..44 at 0..45 (45 frames of tail handle; luma 2N+20),
    ///     B = sync.mp4 source 10..39 at 45..75 (10 frames of head handle; black).
    /// </summary>
    private async Task<(EditEngine E, string A, string B)> Cut()
    {
        var e = new EditEngine(Project.CreateNew("Tr", new SequenceSettings(320, 240, new Rational(30, 1), 48000)));
        var probe = new MediaProbe(fx.Tools);
        var ramp = await probe.ProbeAsync(fx.Ramp);
        var sync = await probe.ProbeAsync(fx.Sync);
        Assert.True(e.Execute("Import", new AddMedia(ramp), new AddMedia(sync)).Success);
        var v1 = e.Project.ActiveSequence.Tracks[0].Id;
        var seqId = e.Project.ActiveSequence.Id;
        var a = e.Execute("A", new PlaceMedia(seqId, ramp.Id, 0, v1, Length: 45));
        var b = e.Execute("B", new PlaceMedia(seqId, sync.Id, 45, v1, SourceIn: 10, Length: 30));
        Assert.True(a.Success && b.Success, a.ErrorSummary + b.ErrorSummary);
        return (e, a.CreatedIds[0], b.CreatedIds[0]);
    }

    private static Track V1(EditEngine e) => e.Project.ActiveSequence.Tracks[0];

    [Fact]
    public async Task Handles_are_checked_and_edits_keep_or_remove_transitions_honestly()
    {
        var (e, a, b) = await Cut();
        // Longer than B's 10 head frames: allowed, the first 5 frames hold B's first frame (and that is reported).
        var tooLong = e.Execute("Too long", new AddTransition(a, ClipEdge.End, "cross_dissolve", 30));
        Assert.True(tooLong.Success, tooLong.ErrorSummary);
        Assert.Equal(5, Core.Effects.TransitionRules.HeldFrames(e.Project, V1(e), V1(e).Transitions.Single()));
        var held = await new FrameRenderer(fx.Tools).RenderAsync(e.Project, e.Project.ActiveSequence, 31, 320, 240); // B would need source -4
        Assert.Equal(320 * 240 * 4, held.Rgba.Length);
        e.Undo();
        Assert.False(e.Execute("Bad", new AddTransition(a, ClipEdge.End, "nope", 10)).Success);

        var ok = e.Execute("Dissolve", new AddTransition(a, ClipEdge.End, "cross_dissolve", 10));
        Assert.True(ok.Success, ok.ErrorSummary);
        var t = Assert.Single(V1(e).Transitions);
        Assert.Equal((a, b), (t.FromClipId, t.ToClipId));
        Assert.False(e.Execute("Twice", new AddTransition(b, ClipEdge.Start, "cross_dissolve", 10)).Success);
        Assert.True(e.Execute("Fade in", new AddTransition(a, ClipEdge.Start, "dip_to_black", 15)).Success);

        // Persisted.
        using var dir = new TempDir();
        var path = dir.File("t.afproj");
        ProjectStore.Save(e.Project, path);
        Assert.Equal(V1(e).Transitions, ProjectStore.Load(path).Project.ActiveSequence.Tracks[0].Transitions);

        // Splitting A keeps the dissolve on A's right part.
        Assert.True(e.Execute("Split", new SplitClip(a, 20)).Success);
        var right = V1(e).Clips.Single(c => c.Start == 20);
        Assert.Contains(V1(e).Transitions, x => x.FromClipId == right.Id && x.ToClipId == b);

        // Moving B away removes the dissolve and says why.
        var moved = e.Execute("Move", new MoveClip(b, 60));
        Assert.True(moved.Success);
        Assert.Contains(moved.Notes, n => n.Contains("not adjacent"));
        Assert.DoesNotContain(V1(e).Transitions, x => x.ToClipId == b);
        e.Undo();
        Assert.Contains(V1(e).Transitions, x => x.ToClipId == b);
    }

    [Fact]
    public async Task Clips_without_spare_footage_still_take_a_dissolve_by_holding_frames()
    {
        var e = new EditEngine(Project.CreateNew("Held", new SequenceSettings(320, 240, new Rational(30, 1), 48000)));
        var ramp = await new MediaProbe(fx.Tools).ProbeAsync(fx.Ramp);
        Assert.True(e.Execute("Import", new AddMedia(ramp)).Success);
        var seq = e.Project.ActiveSequence;
        var full = Core.Commands.MediaRules.MaxSourceFrames(ramp, seq.FrameRate);
        var a = e.Execute("A", new PlaceMedia(seq.Id, ramp.Id, 0, seq.Tracks[0].Id)).CreatedIds[0];   // whole media
        e.Execute("B", new PlaceMedia(seq.Id, ramp.Id, full, seq.Tracks[0].Id));                    // whole media again
        Assert.True(e.Execute("Dissolve", new AddTransition(a, ClipEdge.End, "cross_dissolve", 10)).Success);
        Assert.Equal(10, Core.Effects.TransitionRules.HeldFrames(e.Project, V1(e), V1(e).Transitions.Single()));
        using var dir = new TempDir();
        var report = await new Exporter(fx.Tools).ExportAsync(e.Project, e.Project.ActiveSequence, new ExportSettings { OutputPath = dir.File("held.mp4"), PresetId = "h264-standard" });
        Assert.Equal(full * 2, report.DecodedFrames);
        // Mid-transition: A holds its last frame (bright), B holds its first (dark): the blend lies between them.
        var l = fx.FrameLumas(dir.File("held.mp4"));
        Assert.InRange(l[(int)full], Math.Min(l[(int)full - 6], l[(int)full + 6]) - 3, Math.Max(l[(int)full - 6], l[(int)full + 6]) + 3);
    }

    [Fact]
    public async Task Cross_dissolve_blends_through_the_handles_and_exports_like_preview()
    {
        var (e, a, _) = await Cut();
        Assert.True(e.Execute("Dissolve", new AddTransition(a, ClipEdge.End, "cross_dissolve", 10)).Success); // frames 40..50
        using var dir = new TempDir();
        var output = dir.File("dissolve.mp4");
        var report = await new Exporter(fx.Tools).ExportAsync(e.Project, e.Project.ActiveSequence, new ExportSettings { OutputPath = output, PresetId = "h264-high" });
        Assert.Equal(75, report.DecodedFrames);
        var l = fx.FrameLumas(output);
        Assert.InRange(l[39], 2 * 39 + 20 - 3, 2 * 39 + 20 + 3);   // before: ramp
        Assert.InRange(l[50], 13, 20);                                // after: black clip
        for (var f = 41; f < 50; f++) Assert.True(l[f] < l[f - 1], $"frame {f}: {l[f]:0} not below {l[f - 1]:0}");
        // Mid-point uses the handles: A's source frame 45 (beyond its out point) mixed 45/55 with black.
        var expected = 0.45 * (2 * 45 + 20) + 0.55 * 16;
        Assert.InRange(l[45], expected - 6, expected + 6);

        var preview = await new FrameRenderer(fx.Tools).RenderAsync(e.Project, e.Project.ActiveSequence, 45, 320, 240);
        var previewLuma = 16 + preview.Rgba.Where((_, i) => i % 4 == 1).Average(b => (double)b) * 219 / 255;
        Assert.InRange(previewLuma, l[45] - 4, l[45] + 4);
    }

    [Theory]
    [InlineData("slide_left")]
    [InlineData("zoom_dissolve")]
    [InlineData("blur_dissolve")]
    [InlineData("spin")]
    public async Task Motion_transitions_render_between_the_two_shots_and_export_like_preview(string type)
    {
        var (e, a, _) = await Cut(); // A bright ramp, B black; cut at 45
        Assert.True(e.Execute("T", new AddTransition(a, ClipEdge.End, type, 10)).Success);
        var r = new FrameRenderer(fx.Tools);
        var before = await r.RenderAsync(e.Project, e.Project.ActiveSequence, 39, 320, 240);
        var mid = await r.RenderAsync(e.Project, e.Project.ActiveSequence, 45, 320, 240);
        double Mean(RenderedFrame f) => f.Rgba.Where((_, i) => i % 4 == 1).Average(b => (double)b);
        Assert.True(Mean(mid) < Mean(before) - 5 && Mean(mid) > 2, $"{type}: mid {Mean(mid):0} between A {Mean(before):0} and black");
        if (type == "slide_left")
        {
            // B (black) has slid in over the right part; A still shows on the left.
            double Green(int x0, int x1) => Enumerable.Range(0, 240).SelectMany(y => Enumerable.Range(x0, x1 - x0).Select(x => (double)mid.Rgba[(y * 320 + x) * 4 + 1])).Average();
            Assert.True(Green(0, 100) > 60 && Green(250, 320) < 5, $"left {Green(0, 100):0}, right {Green(250, 320):0}");
        }
        using var dir = new TempDir();
        var report = await new Exporter(fx.Tools).ExportAsync(e.Project, e.Project.ActiveSequence, new ExportSettings { OutputPath = dir.File($"{type}.mp4"), PresetId = "h264-standard" });
        Assert.Equal(75, report.DecodedFrames);
    }

    [Theory]
    [InlineData("wipe_right")]
    [InlineData("push_left")]
    [InlineData("dip_to_white")]
    public async Task Wipe_push_and_dip_place_pictures_where_expected(string type)
    {
        var (e, a, _) = await Cut();
        Assert.True(e.Execute("T", new AddTransition(a, ClipEdge.End, type, 10)).Success);
        var f = await new FrameRenderer(fx.Tools).RenderAsync(e.Project, e.Project.ActiveSequence, 45, 320, 240);
        double Green(int x0, int x1) => Enumerable.Range(0, 240).SelectMany(y => Enumerable.Range(x0, x1 - x0).Select(x => (double)f.Rgba[(y * 320 + x) * 4 + 1])).Average();
        var left = Green(0, 120);
        var right = Green(200, 320);
        switch (type)
        {
            case "wipe_right": // B (black) revealed from the left over 55 %
            case "push_left":  // A pushed left; B enters from the right
                if (type == "wipe_right") Assert.True(left < 5 && right > 80, $"left {left:0}, right {right:0}");
                else Assert.True(left > 80 && right < 5, $"left {left:0}, right {right:0}");
                break;
            default: // p = 0.55: second half, incoming black under a 90 % white overlay
                Assert.True(left > 200 && right > 200, $"left {left:0}, right {right:0}");
                break;
        }
    }
}
