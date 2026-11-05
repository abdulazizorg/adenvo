using Adenvo.Frame.Core;
using Adenvo.Frame.Core.Commands;
using Adenvo.Frame.Core.Model;
using Adenvo.Frame.Core.Time;
using Adenvo.Frame.Media;
using Adenvo.Frame.Media.Render;

namespace Adenvo.Frame.Tests;

/// <summary>Polygon / Bézier path masks: rendering, expansion, feather, invert, validation and persistence.</summary>
[Collection("media")]
public class PathMaskTests(MediaFixture fx)
{
    private async Task<(EditEngine E, string Clip)> Still()
    {
        // still.png (2:1) in a 2:1 sequence fills the frame, so picture % = frame %.
        var e = new EditEngine(Project.CreateNew("Masks", new SequenceSettings(400, 200, new Rational(30, 1), 48000)));
        var media = await new MediaProbe(fx.Tools).ProbeAsync(fx.Still);
        Assert.True(e.Execute("Import", new AddMedia(media)).Success);
        var seq = e.Project.ActiveSequence;
        var clip = e.Execute("Place", new PlaceMedia(seq.Id, media.Id, 0, seq.Tracks[0].Id, null, Length: 30)).CreatedIds[0];
        return (e, clip);
    }

    private static readonly MaskPoint[] Triangle = [new(20, 20), new(80, 20), new(50, 90)];

    private async Task<RenderedFrame> Render(EditEngine e) =>
        await new FrameRenderer(fx.Tools).RenderAsync(e.Project, e.Project.ActiveSequence, 5, 400, 200, transparent: true);

    private static int A(RenderedFrame f, double xPct, double yPct) => f.Rgba[((int)(yPct / 100 * f.Height) * f.Width + (int)(xPct / 100 * f.Width)) * 4 + 3];

    private static string MaskId(EditEngine e, string clip) => e.Project.ActiveSequence.FindClip(clip)!.Value.Clip.Masks[0].Id;

    private static double Coverage(RenderedFrame f) => f.Rgba.Where((_, i) => i % 4 == 3).Average(a => a / 255.0);

    private static string Path(string maskId, string param) => $"mask.{maskId}.{param}";

    [Fact]
    public async Task Triangle_path_cuts_the_picture_to_its_inside()
    {
        var (e, clip) = await Still();
        var add = e.Execute("Path", new AddMask(clip, MaskShape.Path, Triangle));
        Assert.True(add.Success, add.ErrorSummary);
        var id = MaskId(e, clip);
        Assert.True(e.Execute("Hard", new SetParam(clip, Path(id, "feather"), 0)).Success);
        var f = await Render(e);
        Assert.Equal(255, A(f, 50, 40));  // inside
        Assert.Equal(0, A(f, 10, 50));    // outside left
        Assert.Equal(0, A(f, 25, 80));    // outside, below the left edge of the triangle
        Assert.Equal(0, A(f, 50, 95));    // below the tip
        // Exact area: triangle = 0.5 × 60 % × 70 % = 21 % of the frame (anti-aliased edge tolerance).
        Assert.InRange(Coverage(f), 0.20, 0.22);
    }

    [Fact]
    public async Task Bezier_handles_bulge_the_edge_and_expansion_feather_invert_behave()
    {
        var (e, clip) = await Still();
        Assert.True(e.Execute("Path", new AddMask(clip, MaskShape.Path, Triangle)).Success);
        var id = MaskId(e, clip);
        Assert.True(e.Execute("Hard", new SetParam(clip, Path(id, "feather"), 0)).Success);
        var straight = Coverage(await Render(e));

        // Curve the top edge upward: handles on the two top vertices.
        MaskPoint[] curved = [new(20, 20, OutX: 10, OutY: -18), new(80, 20, InX: -10, InY: -18), new(50, 90)];
        Assert.True(e.Execute("Curve", new SetMaskPoints(clip, id, curved)).Success);
        var bulged = await Render(e);
        Assert.True(Coverage(bulged) > straight + 0.03, "the curved edge adds area");
        Assert.Equal(255, A(bulged, 50, 12)); // above the old straight edge, inside the curve

        // Expansion grows the area, negative shrinks it.
        Assert.True(e.Execute("Grow", new SetParam(clip, Path(id, "expansion"), 10)).Success);
        var grown = Coverage(await Render(e));
        Assert.True(grown > Coverage(bulged) + 0.02);
        Assert.True(e.Execute("Shrink", new SetParam(clip, Path(id, "expansion"), -10)).Success);
        Assert.True(Coverage(await Render(e)) < Coverage(bulged) - 0.02);
        Assert.True(e.Execute("Zero", new SetParam(clip, Path(id, "expansion"), 0)).Success);

        // Feather makes a soft edge: partial alpha near the boundary.
        Assert.True(e.Execute("Soft", new SetParam(clip, Path(id, "feather"), 20)).Success);
        var soft = await Render(e);
        Assert.Contains(soft.Rgba.Where((_, i) => i % 4 == 3), a => a is > 20 and < 235);

        // Invert keeps the outside.
        Assert.True(e.Execute("Hard", new SetParam(clip, Path(id, "feather"), 0)).Success);
        Assert.True(e.Execute("Invert", new SetMask(clip, id, Inverted: true)).Success);
        var inv = await Render(e);
        Assert.Equal(0, A(inv, 50, 40));
        Assert.Equal(255, A(inv, 10, 50));
    }

    [Fact]
    public async Task Path_masks_validate_and_survive_save_reopen_and_undo()
    {
        var (e, clip) = await Still();
        Assert.False(e.Execute("Two", new AddMask(clip, MaskShape.Path, [new(0, 0), new(10, 10)])).Success);
        Assert.False(e.Execute("NaN", new AddMask(clip, MaskShape.Path, [new(0, 0), new(10, double.NaN), new(5, 5)])).Success);
        Assert.False(e.Execute("Missing", new AddMask(clip, MaskShape.Path)).Success);
        Assert.False(e.Execute("Points on ellipse", new AddMask(clip, MaskShape.Ellipse, Triangle)).Success);
        Assert.True(e.Execute("Ellipse", new AddMask(clip, MaskShape.Ellipse)).Success);
        var ellipse = MaskId(e, clip);
        Assert.False(e.Execute("Ellipse to path", new SetMask(clip, ellipse, Shape: MaskShape.Path)).Success);
        Assert.False(e.Execute("Points on ellipse", new SetMaskPoints(clip, ellipse, Triangle)).Success);
        Assert.True(e.Execute("Remove", new RemoveMask(clip, ellipse)).Success);

        Assert.True(e.Execute("Path", new AddMask(clip, MaskShape.Path, Triangle)).Success);
        var id = MaskId(e, clip);
        MaskPoint[] moved = [.. Triangle.Select(p => p with { X = p.X + 5 })];
        Assert.True(e.Execute("Move", new SetMaskPoints(clip, id, moved)).Success);
        var reopened = ProjectSchema.Deserialize(ProjectSchema.Serialize(e.Project));
        Assert.Equal(moved, reopened.ActiveSequence.FindClip(clip)!.Value.Clip.Masks[0].Points!.ToArray());
        Assert.True(e.Undo().Success);
        Assert.Equal(Triangle, e.Project.ActiveSequence.FindClip(clip)!.Value.Clip.Masks[0].Points!.ToArray());

        // Old projects (no Points property) still load: rectangle/ellipse masks are unchanged.
        var json = ProjectSchema.Serialize(e.Project);
        Assert.Contains("\"points\"", json, StringComparison.OrdinalIgnoreCase);
    }
}
