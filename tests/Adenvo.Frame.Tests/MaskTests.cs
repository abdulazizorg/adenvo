using Adenvo.Frame.Core.Commands;
using Adenvo.Frame.Core.Model;
using Adenvo.Frame.Core.Persistence;
using Adenvo.Frame.Core.Time;
using Adenvo.Frame.Media;
using Adenvo.Frame.Media.Export;
using Adenvo.Frame.Media.Render;

namespace Adenvo.Frame.Tests;

[Collection("media")]
public class MaskTests(MediaFixture fx)
{
    // Still: solid 0x3366cc 200x100 → fitted 320x160 at y 40..200 in a 320x240 sequence.
    private async Task<(EditEngine E, string Clip)> Blue()
    {
        var e = new EditEngine(Project.CreateNew("Mask", new SequenceSettings(320, 240, new Rational(30, 1), 48000)));
        var media = await new MediaProbe(fx.Tools).ProbeAsync(fx.Still);
        Assert.True(e.Execute("Import", new AddMedia(media)).Success);
        var seq = e.Project.ActiveSequence;
        var r = e.Execute("Place", new PlaceMedia(seq.Id, media.Id, 0, seq.Tracks[0].Id, Length: 60));
        return (e, r.CreatedIds[0]);
    }

    private static string AddMask(EditEngine e, string clip, MaskShape shape, params (string Name, double Value)[] values)
    {
        var r = e.Execute("Mask", new AddMask(clip, shape));
        Assert.True(r.Success, r.ErrorSummary);
        var id = r.CreatedIds.Single();
        foreach (var (n, v) in values) Assert.True(e.Execute("Set", new SetParam(clip, $"mask.{id}.{n}", v)).Success);
        return id;
    }

    private async Task<RenderedFrame> Render(EditEngine e, long frame = 0, int w = 320, int h = 240) =>
        await new FrameRenderer(fx.Tools).RenderAsync(e.Project, e.Project.ActiveSequence, frame, w, h);

    private static double Blue(RenderedFrame f, int x0, int y0, int x1, int y1)
    {
        double sum = 0;
        for (var y = y0; y < y1; y++) for (var x = x0; x < x1; x++) sum += f.Rgba[(y * f.Width + x) * 4 + 2];
        return sum / ((x1 - x0) * (y1 - y0));
    }

    [Fact]
    public async Task Ellipse_and_rectangle_masks_cut_alpha_with_feather_and_invert()
    {
        var (e, clip) = await Blue();
        var plain = Blue(await Render(e), 150, 110, 170, 130);
        Assert.True(plain > 180);

        var ellipse = AddMask(e, clip, MaskShape.Ellipse);
        var f = await Render(e);
        Assert.InRange(Blue(f, 150, 110, 170, 130), plain - 3, plain + 3); // centre kept
        Assert.True(Blue(f, 2, 42, 20, 60) < 3, "clip corner masked out to the black background");

        // Feather softens the edge: with 0 feather the ellipse edge has no intermediate values nearby.
        Assert.True(e.Execute("Hard", new SetParam(clip, $"mask.{ellipse}.feather", 0)).Success);
        var hard = await Render(e);
        Assert.True(e.Execute("Soft", new SetParam(clip, $"mask.{ellipse}.feather", 60)).Success);
        var soft = await Render(e);
        int Mid(RenderedFrame r) => Enumerable.Range(0, 320).Count(x => r.Rgba[(120 * 320 + x) * 4 + 2] is > 30 and < 170);
        Assert.True(Mid(soft) > Mid(hard) + 10, $"feathered edge pixels {Mid(soft)} vs hard {Mid(hard)}");

        Assert.True(e.Execute("Remove", new RemoveMask(clip, ellipse)).Success);
        var rect = AddMask(e, clip, MaskShape.Rectangle, ("centerX", 25), ("width", 50), ("height", 100), ("feather", 0));
        var r1 = await Render(e);
        Assert.True(Blue(r1, 20, 80, 140, 160) > 180 && Blue(r1, 180, 80, 300, 160) < 3, "left half kept, right half cut");
        Assert.True(e.Execute("Invert", new SetMask(clip, rect, Inverted: true)).Success);
        var r2 = await Render(e);
        Assert.True(Blue(r2, 20, 80, 140, 160) < 3 && Blue(r2, 180, 80, 300, 160) > 180, "inverted: right half kept");
    }

    [Fact]
    public async Task Subtract_and_intersect_combine_masks_in_order()
    {
        var (e, clip) = await Blue();
        AddMask(e, clip, MaskShape.Rectangle, ("width", 100), ("height", 100), ("feather", 0));
        var hole = AddMask(e, clip, MaskShape.Ellipse, ("width", 30), ("height", 40), ("feather", 0));
        Assert.True(e.Execute("Sub", new SetMask(clip, hole, Mode: MaskMode.Subtract)).Success);
        var sub = await Render(e);
        Assert.True(Blue(sub, 155, 115, 165, 125) < 3 && Blue(sub, 10, 60, 40, 80) > 180, "hole cut in the middle");

        Assert.True(e.Execute("Int", new SetMask(clip, hole, Mode: MaskMode.Intersect)).Success);
        var inter = await Render(e);
        Assert.True(Blue(inter, 155, 115, 165, 125) > 180 && Blue(inter, 10, 60, 40, 80) < 3, "only the overlap remains");
    }

    [Fact]
    public async Task Animated_mask_saves_undoes_and_exports_like_preview()
    {
        var (e, clip) = await Blue();
        var m = AddMask(e, clip, MaskShape.Rectangle, ("width", 30), ("height", 100), ("feather", 0));
        Assert.True(e.Execute("Keys", new SetKeyframe(clip, $"mask.{m}.centerX", 0, 15), new SetKeyframe(clip, $"mask.{m}.centerX", 59, 85)).Success);
        var start = await Render(e, 0);
        var end = await Render(e, 59);
        Assert.True(Blue(start, 20, 80, 60, 160) > 180 && Blue(start, 260, 80, 300, 160) < 3);
        Assert.True(Blue(end, 20, 80, 60, 160) < 3 && Blue(end, 260, 80, 300, 160) > 180);

        using var dir = new TempDir();
        var path = dir.File("m.afproj");
        ProjectStore.Save(e.Project, path);
        var reloaded = ProjectStore.Load(path).Project.ActiveSequence.FindClip(clip)!.Value.Clip;
        Assert.Equal(e.Project.ActiveSequence.FindClip(clip)!.Value.Clip.Masks.Single().Params["centerX"].Keys, reloaded.Masks.Single().Params["centerX"].Keys);

        var output = dir.File("mask.mp4");
        await new Exporter(fx.Tools).ExportAsync(e.Project, e.Project.ActiveSequence, new ExportSettings { OutputPath = output, PresetId = "h264-high", RangeEnd = 60 });
        var lumas = fx.FrameLumas(output);
        Assert.InRange(lumas[0], lumas[59] - 2, lumas[59] + 2); // same visible area, just moved

        e.Undo(); // keys
        Assert.False(e.Project.ActiveSequence.FindClip(clip)!.Value.Clip.Masks.Single().Params["centerX"].IsAnimated);
        Assert.False(e.Execute("Bad", new SetParam(clip, $"mask.{m}.feather", -5)).Success);
        Assert.False(e.Execute("Bad", new SetParam(clip, "mask.nope.feather", 5)).Success);
    }
}
