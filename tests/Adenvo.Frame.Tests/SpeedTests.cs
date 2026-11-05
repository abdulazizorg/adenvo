using Adenvo.Frame.Core;
using Adenvo.Frame.Core.Commands;
using Adenvo.Frame.Core.Model;
using Adenvo.Frame.Core.Time;
using Adenvo.Frame.Media;
using Adenvo.Frame.Media.Export;
using Adenvo.Frame.Media.Render;

namespace Adenvo.Frame.Tests;

[Collection("media")]
public class SpeedTests(MediaFixture fx)
{
    private async Task<(EditEngine E, string Clip)> Ramp(long length = 60)
    {
        var e = new EditEngine(Project.CreateNew("Speed", new SequenceSettings(320, 240, new Rational(30, 1), 48000)));
        var media = await new MediaProbe(fx.Tools).ProbeAsync(fx.Ramp);
        Assert.True(e.Execute("Import", new AddMedia(media)).Success);
        var seq = e.Project.ActiveSequence;
        var clip = e.Execute("Place", new PlaceMedia(seq.Id, media.Id, 0, seq.Tracks[0].Id, media.HasAudio ? seq.Tracks[1].Id : null, Length: length)).CreatedIds[0];
        return (e, clip);
    }

    private static double Luma(RenderedFrame f) => 16 + f.Rgba.Where((_, i) => i % 4 == 1).Average(b => (double)b) * 219 / 255;

    [Fact]
    public async Task Double_speed_shows_every_other_frame_halves_the_length_and_keeps_keyframe_moments()
    {
        var (e, clip) = await Ramp();
        Assert.True(e.Execute("Key", new SetKeyframe(clip, "transform.opacity", 40, 50)).Success);
        var r = e.Execute("Speed", new SetClipSpeed(clip, 2));
        Assert.True(r.Success, r.ErrorSummary);
        var c = e.Project.ActiveSequence.FindClip(clip)!.Value.Clip;
        Assert.Equal(30, c.Length);
        Assert.Equal(2, c.Speed);
        Assert.Equal(20, c.Transform.Opacity.Keys.Single().Frame); // same source moment (source frame 40)
        Assert.Equal(20, c.SourceFrameAt(10));

        var renderer = new FrameRenderer(fx.Tools);
        var normal = (await Ramp()).E;
        var at20 = await renderer.RenderAsync(normal.Project, normal.Project.ActiveSequence, 20, 320, 240);
        var fast = e.Project with { };
        Assert.True(e.Execute("No fade", new ClearKeyframes(clip, "transform.opacity", 0), new SetParam(clip, "transform.opacity", 100)).Success);
        var at10 = await renderer.RenderAsync(e.Project, e.Project.ActiveSequence, 10, 320, 240);
        Assert.InRange(Luma(at10), Luma(at20) - 3, Luma(at20) + 3); // frame 10 at 2× = source frame 20

        // Export decodes completely with the new length (picture and time-stretched audio).
        using var dir = new TempDir();
        var report = await new Exporter(fx.Tools).ExportAsync(e.Project, e.Project.ActiveSequence, new ExportSettings { OutputPath = dir.File("fast.mp4"), PresetId = "h264-standard" });
        Assert.Equal(30, report.DecodedFrames);
        Assert.False(e.Execute("Too fast", new SetClipSpeed(clip, 50)).Success);
        _ = fast;
    }

    [Fact]
    public async Task Each_clip_range_exports_on_its_own_like_the_per_clip_export()
    {
        var (e, first) = await Ramp(30);
        var seq = e.Project.ActiveSequence;
        var second = e.Execute("Second", new PlaceMedia(seq.Id, e.Project.Media[0].Id, 60, seq.Tracks[0].Id, seq.Tracks[1].Id, SourceIn: 10, Length: 25)).CreatedIds[0];
        Assert.True(e.Execute("Fast", new SetClipSpeed(second, 1.5)).Success);
        using var dir = new TempDir();
        foreach (var id in new[] { first, second })
        {
            var c = e.Project.ActiveSequence.FindClip(id)!.Value.Clip;
            var report = await new Exporter(fx.Tools).ExportAsync(e.Project, e.Project.ActiveSequence,
                new ExportSettings { OutputPath = dir.File($"{id}.mp4"), PresetId = "h264-standard", RangeStart = c.Start, RangeEnd = c.End });
            Assert.Equal(c.Length, report.DecodedFrames);
        }
    }

    [Fact]
    public async Task Slow_motion_ripples_later_clips_and_split_continues_the_source()
    {
        var (e, clip) = await Ramp(30);
        var seq = e.Project.ActiveSequence;
        var media = e.Project.Media[0];
        var next = e.Execute("Next", new PlaceMedia(seq.Id, media.Id, 30, seq.Tracks[0].Id, Length: 10, SourceIn: 40)).CreatedIds[0];
        Assert.True(e.Execute("Slow", new SetClipSpeed(clip, 0.5)).Success);
        var s = e.Project.ActiveSequence;
        Assert.Equal(60, s.FindClip(clip)!.Value.Clip.Length);
        Assert.Equal(60, s.FindClip(next)!.Value.Clip.Start); // rippled
        // Without ripple a longer clip must fit.
        Assert.False(e.Execute("No room", new SetClipSpeed(clip, 0.25, Ripple: false)).Success);

        Assert.True(e.Execute("Split", new SplitClip(clip, 21)).Success);
        var right = e.Project.ActiveSequence.Tracks[0].Clips.Single(c => c.Start == 21);
        Assert.Equal(0.5, right.Speed);
        Assert.Equal(10, right.SourceIn); // 21 frames at half speed = 10.5 source frames, floored
        Assert.Equal(e.Project.ActiveSequence.FindClip(clip)!.Value.Clip.SourceFrameAt(21), right.SourceIn);

        var reopened = ProjectSchema.Deserialize(ProjectSchema.Serialize(e.Project));
        Assert.Equal(0.5, reopened.ActiveSequence.FindClip(right.Id)!.Value.Clip.Speed);
        Assert.Equal("atempo=0.5,", Adenvo.Frame.Media.Render.RenderGraph.Tempo(0.5));
        Assert.Equal("atempo=2,atempo=2,atempo=1.5,", Adenvo.Frame.Media.Render.RenderGraph.Tempo(6));
    }

    [Fact]
    public async Task Speed_ramp_slows_gradually_matches_preview_export_and_survives_reopen()
    {
        var (e, clip) = await Ramp(60);
        Assert.True(e.Execute("Ramp", new SetKeyframe(clip, "time.speed", 0, 1), new SetKeyframe(clip, "time.speed", 59, 0.5)).Success);
        var c = e.Project.ActiveSequence.FindClip(clip)!.Value.Clip;
        Assert.True(c.HasRamp);
        // Source advances 1 frame per frame at the start, about half a frame at the end, and never goes backwards.
        Assert.Equal(c.SourceIn + 1, c.SourceFrameAt(1));
        var prev = -1L;
        for (long r = 0; r < 60; r++) { var f = c.SourceFrameAt(r); Assert.True(f >= prev); prev = f; }
        Assert.InRange(c.SourceFrameAt(59) - c.SourceIn, 40, 48); // ~ integral of 1→0.5 over 59 frames = 44.25

        // Preview of ramped frame 50 equals the normal clip's picture at the ramp's source frame.
        var renderer = new FrameRenderer(fx.Tools);
        var normal = (await Ramp()).E;
        var ramped = await renderer.RenderAsync(e.Project, e.Project.ActiveSequence, 50, 320, 240);
        var plain = await renderer.RenderAsync(normal.Project, normal.Project.ActiveSequence, c.SourceFrameAt(50) - c.SourceIn, 320, 240);
        Assert.InRange(Luma(ramped), Luma(plain) - 3, Luma(plain) + 3);

        using var dir = new TempDir();
        var report = await new Exporter(fx.Tools).ExportAsync(e.Project, e.Project.ActiveSequence, new ExportSettings { OutputPath = dir.File("ramp.mp4"), PresetId = "h264-standard" });
        Assert.Equal(60, report.DecodedFrames);

        var reopened = ProjectSchema.Deserialize(ProjectSchema.Serialize(e.Project)).ActiveSequence.FindClip(clip)!.Value.Clip;
        Assert.Equal(c.SourceFrameAt(59), reopened.SourceFrameAt(59));
        Assert.True(e.Undo().Success);
        Assert.False(e.Project.ActiveSequence.FindClip(clip)!.Value.Clip.HasRamp);
    }
}
