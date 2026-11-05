using Adenvo.Frame.Core.Commands;
using Adenvo.Frame.Core.Model;
using Adenvo.Frame.Core.Time;
using Adenvo.Frame.Media;
using Adenvo.Frame.Media.Export;
using Adenvo.Frame.Media.Render;

namespace Adenvo.Frame.Tests;

[Collection("media")]
public class MultiEditTests(MediaFixture fx)
{
    private async Task<(EditEngine E, string A, string B)> TwoClips()
    {
        var e = new EditEngine(Project.CreateNew("Multi", new SequenceSettings(320, 240, new Rational(30, 1), 48000)));
        var media = await new MediaProbe(fx.Tools).ProbeAsync(fx.Ramp);
        Assert.True(e.Execute("Import", new AddMedia(media)).Success);
        var seq = e.Project.ActiveSequence;
        var a = e.Execute("A", new PlaceMedia(seq.Id, media.Id, 0, seq.Tracks[0].Id, seq.Tracks[1].Id, Length: 30)).CreatedIds[0];
        var b = e.Execute("B", new PlaceMedia(seq.Id, media.Id, 30, seq.Tracks[0].Id, seq.Tracks[1].Id, SourceIn: 30, Length: 30)).CreatedIds[0];
        return (e, a, b);
    }

    [Fact]
    public async Task Moving_several_clips_is_one_atomic_step_and_keeps_links()
    {
        var (e, a, b) = await TwoClips();
        // B directly follows A: moving both right by 10 needs A to pass B's old position, which MoveClip one by one could not do.
        Assert.True(e.Execute("Move", new MoveClips([a, b], 10)).Success);
        var clips = e.Project.ActiveSequence.Tracks.SelectMany(t => t.Clips).ToList();
        Assert.Equal([10L, 10L, 40L, 40L], clips.Select(c => c.Start).Order());
        Assert.False(e.Execute("Too far left", new MoveClips([a, b], -20)).Success);
        e.Undo();
        Assert.Equal([0L, 0L, 30L, 30L], e.Project.ActiveSequence.Tracks.SelectMany(t => t.Clips).Select(c => c.Start).Order());
    }

    [Fact]
    public async Task Duplicate_copies_clips_with_partners_effects_and_new_ids()
    {
        var (e, a, b) = await TwoClips();
        Assert.True(e.Execute("Fx", new AddEffect(a, "gaussian_blur")).Success);
        var r = e.Execute("Paste", new DuplicateClips([a, b], 100));
        Assert.True(r.Success, r.ErrorSummary);
        Assert.Equal(4, r.CreatedIds.Count); // both clips and their linked audio
        var seq = e.Project.ActiveSequence;
        var copies = r.CreatedIds.Select(id => seq.FindClip(id)!.Value.Clip).ToList();
        Assert.Equal([100L, 100L, 130L, 130L], copies.Select(c => c.Start).Order());
        var original = seq.FindClip(a)!.Value.Clip;
        var copyA = copies.First(c => c.Start == 100 && c.Effects.Count == 1);
        Assert.NotEqual(original.Effects[0].Id, copyA.Effects[0].Id);
        Assert.NotNull(copyA.LinkId);
        Assert.NotEqual(original.LinkId, copyA.LinkId); // copies form their own link groups
        Assert.Equal(2, copies.Count(c => c.LinkId == copyA.LinkId));
        // Pasting onto occupied frames fails atomically.
        Assert.False(e.Execute("Overlap", new DuplicateClips([a], 20)).Success);
        Assert.Equal(8, e.Project.ActiveSequence.Tracks.Sum(t => t.Clips.Count));
        e.Undo();
        Assert.Equal(4, e.Project.ActiveSequence.Tracks.Sum(t => t.Clips.Count));
    }

    [Fact]
    public async Task Grouping_links_clips_and_ungroup_frees_them()
    {
        var (e, a, b) = await TwoClips();
        Assert.True(e.Execute("Group", new LinkClips([a, b])).Success);
        var seq = e.Project.ActiveSequence;
        Assert.Single(seq.Tracks.SelectMany(t => t.Clips).Select(c => c.LinkId).Distinct()); // all four share one group
        Assert.True(e.Execute("Move one", new MoveClip(a, 5)).Success); // moves the whole group
        Assert.Equal([5L, 5L, 35L, 35L], e.Project.ActiveSequence.Tracks.SelectMany(t => t.Clips).Select(c => c.Start).Order());
        Assert.True(e.Execute("Ungroup", new UnlinkClips([a])).Success);
        Assert.Null(e.Project.ActiveSequence.FindClip(a)!.Value.Clip.LinkId);
        Assert.False(e.Execute("Bad", new LinkClips([a])).Success);
    }

    [Fact]
    public async Task Anchor_point_is_the_pivot_for_rotation_and_scale()
    {
        var e = new EditEngine(Project.CreateNew("Anchor", new SequenceSettings(320, 240, new Rational(30, 1), 48000)));
        var media = await new MediaProbe(fx.Tools).ProbeAsync(fx.Still); // fitted 320x160 at y 40..200
        Assert.True(e.Execute("Import", new AddMedia(media)).Success);
        var seq = e.Project.ActiveSequence;
        var clip = e.Execute("P", new PlaceMedia(seq.Id, media.Id, 0, seq.Tracks[0].Id, Length: 30)).CreatedIds[0];
        // Anchor alone never moves the picture.
        Assert.True(e.Execute("Anchor", new SetParam(clip, "transform.anchorX", 0), new SetParam(clip, "transform.anchorY", 0)).Success);
        var r = new FrameRenderer(fx.Tools);
        var f0 = await r.RenderAsync(e.Project, e.Project.ActiveSequence, 0, 320, 240);
        Assert.True(f0.Rgba[(120 * 320 + 160) * 4 + 2] > 150, "picture still centred");
        // Scale 50 % about the top-left anchor keeps the top-left corner fixed at (0, 40).
        Assert.True(e.Execute("Scale", new SetParam(clip, "transform.scale", 50)).Success);
        var f1 = await r.RenderAsync(e.Project, e.Project.ActiveSequence, 0, 320, 240);
        Assert.True(f1.Rgba[(60 * 320 + 40) * 4 + 2] > 150, "top-left quarter still covered");
        Assert.True(f1.Rgba[(160 * 320 + 240) * 4 + 2] < 5, "bottom-right now empty");
    }

    [Fact]
    public async Task Export_at_half_size_verifies_the_requested_dimensions()
    {
        var (e, _, _) = await TwoClips();
        using var dir = new TempDir();
        var report = await new Exporter(fx.Tools).ExportAsync(e.Project, e.Project.ActiveSequence,
            new ExportSettings { OutputPath = dir.File("half.mp4"), PresetId = "h264-standard", Width = 160, Height = 120 });
        Assert.Equal((160, 120), (report.Width!.Value, report.Height!.Value));
        Assert.Equal(60, report.DecodedFrames);
        await Assert.ThrowsAsync<ExportException>(() => new Exporter(fx.Tools).ExportAsync(e.Project, e.Project.ActiveSequence,
            new ExportSettings { OutputPath = dir.File("odd.mp4"), PresetId = "h264-standard", Width = 161, Height = 120 }));
    }
}
