using Adenvo.Frame.Core;
using Adenvo.Frame.Core.Commands;
using Adenvo.Frame.Core.Model;
using Adenvo.Frame.Core.Persistence;
using Adenvo.Frame.Core.Time;
using Adenvo.Frame.Media;
using Adenvo.Frame.Media.Export;
using Adenvo.Frame.Media.Render;

namespace Adenvo.Frame.Tests;

[Collection("media")]
public class TitleTests(MediaFixture fx)
{
    private static (EditEngine Engine, Sequence Seq) Empty()
    {
        var e = new EditEngine(Project.CreateNew("Titles", new SequenceSettings(640, 360, new Rational(30, 1), 48000)));
        return (e, e.Project.ActiveSequence);
    }

    private static string AddTitle(EditEngine e, TitleContent content, long start = 0, long length = 60)
    {
        var seq = e.Project.ActiveSequence;
        var r = e.Execute("Title", new AddTitle(seq.Id, seq.Tracks[0].Id, start, length, content));
        Assert.True(r.Success, r.ErrorSummary);
        return r.CreatedIds[0];
    }

    private async Task<RenderedFrame> Render(EditEngine e, long frame = 10, int w = 640, int h = 360) =>
        await new FrameRenderer(fx.Tools).RenderAsync(e.Project, e.Project.ActiveSequence, frame, w, h);

    /// <summary>Counts pixels close to an RGB colour inside a rectangle.</summary>
    private static int Count(RenderedFrame f, (int R, int G, int B) c, int x0 = 0, int y0 = 0, int x1 = -1, int y1 = -1, int tol = 40)
    {
        if (x1 < 0) x1 = f.Width;
        if (y1 < 0) y1 = f.Height;
        var n = 0;
        for (var y = y0; y < y1; y++)
            for (var x = x0; x < x1; x++)
            {
                var i = (y * f.Width + x) * 4;
                if (Math.Abs(f.Rgba[i] - c.R) <= tol && Math.Abs(f.Rgba[i + 1] - c.G) <= tol && Math.Abs(f.Rgba[i + 2] - c.B) <= tol) n++;
            }
        return n;
    }

    [Fact]
    public void Title_commands_validate_and_round_trip()
    {
        var (e, seq) = Empty();
        Assert.False(e.Execute("Bad", new AddTitle(seq.Id, seq.Tracks[0].Id, 0, 30, new TitleContent { Color = "red" })).Success);
        Assert.False(e.Execute("Bad", new AddTitle(seq.Id, seq.Tracks[0].Id, 0, 30, new TitleContent { FontSize = 0 })).Success);
        Assert.False(e.Execute("Bad", new AddTitle(seq.Id, seq.Tracks[1].Id, 0, 30)).Success); // audio track
        var id = AddTitle(e, new TitleContent { Text = "Hello\nOʻzbekiston" });
        Assert.True(e.Execute("Edit", new SetTitle(id, new TitleContent { Text = "Changed", OutlineWidth = 3 })).Success);
        Assert.True(e.Execute("Split", new SplitClip(id, 20)).Success);
        Assert.True(e.Execute("Trim", new TrimClip(id, TrimEdge.Start, 5)).Success);
        Assert.All(e.Project.ActiveSequence.Tracks[0].Clips, c => Assert.Equal("Changed", c.Title!.Text));

        using var dir = new TempDir();
        var path = dir.File("t.afproj");
        ProjectStore.Save(e.Project, path);
        var loaded = ProjectStore.Load(path).Project.ActiveSequence.Tracks[0].Clips;
        Assert.Equal(e.Project.ActiveSequence.Tracks[0].Clips.Select(c => (c.Id, c.Start, c.Length, c.Title)), loaded.Select(c => (c.Id, c.Start, c.Length, c.Title)));
        Assert.False(e.Execute("Bad", new SetClipProperties(loaded[0].Id, GainDb: 3)).Success);
    }

    [Fact]
    public async Task Text_fill_outline_and_background_render_where_expected()
    {
        var (e, _) = Empty();
        var id = AddTitle(e, new TitleContent { Text = "ADENVO", FontSize = 80, Color = "#FFFFFFFF", ShadowOpacity = 0 });
        var plain = await Render(e);
        var white = Count(plain, (255, 255, 255), 120, 120, 520, 240);
        Assert.True(white > 2000, $"only {white} white text pixels near the centre");
        Assert.Equal(0, Count(plain, (255, 255, 255), 0, 0, 640, 60));     // nothing at the top
        Assert.Equal(0, Count(plain, (255, 255, 255), 0, 300, 640, 360));  // nothing at the bottom

        Assert.True(e.Execute("Style", new SetTitle(id, new TitleContent { Text = "ADENVO", FontSize = 80, OutlineWidth = 4, OutlineColor = "#FFFF0000", ShadowOpacity = 0, BackgroundOpacity = 100, BackgroundColor = "#FF0000FF" })).Success);
        var styled = await Render(e);
        Assert.True(Count(styled, (255, 0, 0)) > 500, "red outline");
        Assert.True(Count(styled, (0, 0, 255), tol: 10) > 5000, "blue background box");
        Assert.Equal(0, Count(styled, (0, 0, 255), 0, 0, 640, 40, tol: 10)); // box hugs the text, not the frame

        // Transform moves the title like any clip: 120 px down at full size, 60 px at half size.
        Assert.True(e.Execute("Move", new SetParam(id, "transform.positionY", 120)).Success);
        var moved = await Render(e);
        var half = await Render(e, 10, 320, 180);
        Assert.True(Count(moved, (0, 0, 255), 0, 0, 640, 180, tol: 10) < Count(moved, (0, 0, 255), 0, 180, 640, 360, tol: 10));
        Assert.True(Count(half, (0, 0, 255), 0, 0, 320, 90, tol: 10) < Count(half, (0, 0, 255), 0, 90, 320, 180, tol: 10));
    }

    [Fact]
    public async Task Unicode_wraps_and_respects_alignment()
    {
        var (e, _) = Empty();
        var id = AddTitle(e, new TitleContent { Text = "Oʻzbekiston Ўзбекистон Adenvo Frame", FontSize = 60, WrapWidth = 40, Align = TextAlign.Left, ShadowOpacity = 0 });
        var f = await Render(e);
        // Wrapped to several lines: white pixels in at least three separate bands of 40 px.
        var bands = Enumerable.Range(0, 9).Count(b => Count(f, (255, 255, 255), 0, b * 40, 640, b * 40 + 40) > 100);
        Assert.True(bands >= 3, $"text occupies {bands} bands");
        var left = Count(f, (255, 255, 255), 0, 0, 320, 360);
        Assert.True(e.Execute("Right", new SetTitle(id, e.Project.ActiveSequence.Tracks[0].Clips[0].Title! with { Align = TextAlign.Right })).Success);
        var r = await Render(e);
        Assert.True(Count(r, (255, 255, 255), 0, 0, 320, 360) < left, "right alignment moves short lines right");
    }

    [Fact]
    public async Task Title_over_video_exports_like_preview()
    {
        var (e, seq) = Empty();
        var media = await new MediaProbe(fx.Tools).ProbeAsync(fx.Ramp);
        Assert.True(e.Execute("Import", new AddMedia(media)).Success);
        Assert.True(e.Execute("Place", new PlaceMedia(seq.Id, media.Id, 0, seq.Tracks[0].Id, seq.Tracks[1].Id)).Success);
        Assert.True(e.Execute("V2", new AddTrack(seq.Id, TrackKind.Video)).Success);
        var v2 = e.Project.ActiveSequence.Tracks.Last(t => t.Kind == TrackKind.Video);
        Assert.True(e.Execute("Title", new AddTitle(seq.Id, v2.Id, 0, 30, new TitleContent { Text = "■■■■", FontSize = 200, Color = "#FFFFFFFF", ShadowOpacity = 0 })).Success);

        var preview = await Render(e, 5);
        using var dir = new TempDir();
        var output = dir.File("title.mp4");
        var report = await new Exporter(fx.Tools).ExportAsync(e.Project, e.Project.ActiveSequence, new ExportSettings { OutputPath = output, PresetId = "h264-high" });
        Assert.Equal(90, report.DecodedFrames);
        var lumas = fx.FrameLumas(output);
        // The 4:3 ramp (luma 2N+20) is pillarboxed in 16:9: 75 % picture, 25 % black (luma 16).
        static double Ramp(int n) => 0.75 * (2 * n + 20) + 0.25 * 16;
        Assert.True(lumas[5] > Ramp(5) + 20, $"title frame {lumas[5]:0} vs ramp {Ramp(5):0}");
        Assert.InRange(lumas[40], Ramp(40) - 3, Ramp(40) + 3);
        var previewLuma = 16 + preview.Rgba.Where((_, i) => i % 4 == 1).Average(b => (double)b) * 219 / 255;
        Assert.True(Math.Abs(previewLuma - lumas[5]) < 8, $"preview {previewLuma:0} vs export {lumas[5]:0}");
    }

    [Fact]
    public async Task Vector_shape_renders_where_drawn_validates_and_survives_reopen()
    {
        var (e, seq) = Empty();
        // A red rectangle at x 100..300, y 100..200 (sequence pixels), placed the way the editor places shapes.
        var path = Adenvo.Frame.Core.Effects.ShapeFrames.PenPath([(100, 100), (300, 100), (300, 200), (100, 200)], closed: true);
        var id = AddTitle(e, TitleContent.Default with { Text = "", ShapePath = path, Color = "#FFFF0000", ShadowOpacity = 0 });
        var b = Adenvo.Frame.Media.Compose.TitleRenderer.ShapeBounds(path);
        Assert.True(e.Execute("Place", new SetParam(id, "transform.positionX", b.X + b.W / 2 - seq.Width / 2.0), new SetParam(id, "transform.positionY", b.Y + b.H / 2 - seq.Height / 2.0)).Success);
        var f = await Render(e);
        Assert.True(Count(f, (255, 0, 0), 110, 110, 290, 190) > 160 * 70 * 0.95, "inside the drawn rectangle is red");
        Assert.Equal(0, Count(f, (255, 0, 0), 0, 0, 90, 360));     // left of it is not
        Assert.Equal(0, Count(f, (255, 0, 0), 310, 0, 640, 360));  // right of it is not

        // Open line: stroke only.
        Assert.True(e.Execute("Outline", new SetTitle(id, TitleContent.Default with { Text = "", ShapePath = path, ShapeFilled = false, OutlineWidth = 6, OutlineColor = "#FF00FF00", ShadowOpacity = 0 })).Success);
        var g = await Render(e);
        Assert.True(Count(g, (0, 255, 0), 95, 95, 305, 105) > 100, "the top edge is a green line");
        Assert.True(Count(g, (0, 255, 0), 130, 130, 270, 170) == 0, "the middle is empty");

        // Untrusted path text is rejected; the shape survives save and reopen.
        Assert.False(e.Execute("Bad", new SetTitle(id, TitleContent.Default with { ShapePath = "M0 0 L<script>" })).Success);
        var reopened = ProjectSchema.Deserialize(ProjectSchema.Serialize(e.Project));
        Assert.Equal(path, reopened.ActiveSequence.FindClip(id)!.Value.Clip.Title!.ShapePath);
    }

    [Fact]
    public async Task Every_decorative_frame_is_valid_and_draws_inside_the_frame()
    {
        foreach (var frame in Adenvo.Frame.Core.Effects.ShapeFrames.All)
        {
            var content = Adenvo.Frame.Core.Effects.ShapeFrames.ContentFor(frame, 1920, 1080);
            Assert.Null(content.Problem());
            var b = Adenvo.Frame.Media.Compose.TitleRenderer.ShapeBounds(content.ShapePath!);
            Assert.True(b.W > 100 && b.H > 50 && b.X >= -1 && b.Y >= -1 && b.X + b.W <= 1921 && b.Y + b.H <= 1081, frame.Id);
        }
        // Cinema bars: black top and bottom, picture untouched in the middle.
        var (e, seq) = Empty();
        var bg = AddTitle(e, TitleContent.Default with { Text = "", ShapePath = Adenvo.Frame.Core.Effects.ShapeFrames.Rect(0, 0, 640, 360), Color = "#FFFFFFFF", ShadowOpacity = 0 });
        Assert.True(e.Execute("Track", new AddTrack(seq.Id, TrackKind.Video)).Success);
        var bars = Adenvo.Frame.Core.Effects.ShapeFrames.ContentFor(Adenvo.Frame.Core.Effects.ShapeFrames.Find("frame_cinema")!, 640, 360);
        var r = e.Execute("Bars", new AddTitle(seq.Id, e.Project.ActiveSequence.Tracks.Last(t => t.Kind == TrackKind.Video).Id, 0, 60, bars));
        Assert.True(r.Success, r.ErrorSummary);
        // Full-frame-wide bars: bounds centre is the frame centre, so no position offset is needed.
        var f = await Render(e);
        Assert.True(Count(f, (0, 0, 0), 0, 0, 640, 40) > 640 * 40 * 0.95, "top bar");
        Assert.True(Count(f, (255, 255, 255), 0, 100, 640, 260) > 640 * 160 * 0.95, "middle untouched");
        _ = bg;
    }

    [Fact]
    public async Task Video_solo_shows_only_solo_tracks_and_track_volume_reaches_the_mix()
    {
        var (e, seq) = Empty();
        AddTitle(e, TitleContent.Default with { Text = "", ShapePath = Adenvo.Frame.Core.Effects.ShapeFrames.Rect(0, 0, 640, 360), Color = "#FF0000FF", ShadowOpacity = 0 });
        Assert.True(e.Execute("Track", new AddTrack(seq.Id, TrackKind.Video)).Success);
        var top = e.Project.ActiveSequence.Tracks.Last(t => t.Kind == TrackKind.Video);
        Assert.True(e.Execute("Top", new AddTitle(seq.Id, top.Id, 0, 60, TitleContent.Default with { Text = "", ShapePath = Adenvo.Frame.Core.Effects.ShapeFrames.Rect(0, 0, 640, 360), Color = "#FFFF0000", ShadowOpacity = 0 })).Success);
        Assert.True(Count(await Render(e), (255, 0, 0)) > 640 * 360 * 0.95, "top track covers the bottom one");
        var bottom = e.Project.ActiveSequence.Tracks.First(t => t.Kind == TrackKind.Video);
        Assert.True(e.Execute("Solo", new SetTrackState(bottom.Id, Solo: true)).Success);
        Assert.True(Count(await Render(e), (0, 0, 255)) > 640 * 360 * 0.95, "only the solo (bottom) track is seen");
        Assert.True(e.Execute("Unsolo", new SetTrackState(bottom.Id, Solo: false)).Success);

        // Track volume: audio tracks only, -60..+12 dB, applied in the shared audio graph on top of clip gain.
        var media = await new MediaProbe(fx.Tools).ProbeAsync(fx.Tone);
        Assert.True(e.Execute("Import", new AddMedia(media)).Success);
        var audio = e.Project.ActiveSequence.Tracks.First(t => t.Kind == TrackKind.Audio);
        Assert.True(e.Execute("Place", new PlaceMedia(seq.Id, media.Id, 0, null, audio.Id, Length: 30)).Success);
        Assert.False(e.Execute("Video vol", new SetTrackState(bottom.Id, VolumeDb: -6)).Success);
        Assert.False(e.Execute("Too loud", new SetTrackState(audio.Id, VolumeDb: 20)).Success);
        Assert.True(e.Execute("Vol", new SetTrackState(audio.Id, VolumeDb: -6)).Success);
        var clipId = e.Project.ActiveSequence.FindTrack(audio.Id)!.Clips[0].Id;
        Assert.True(e.Execute("Gain", new SetClipProperties(clipId, GainDb: 2)).Success);
        var graph = RenderGraph.Build(e.Project, e.Project.ActiveSequence, 0, 30);
        Assert.Contains("volume=-4dB", graph.FilterGraph);
        var reopened = ProjectSchema.Deserialize(ProjectSchema.Serialize(e.Project));
        Assert.Equal(-6, reopened.ActiveSequence.FindTrack(audio.Id)!.VolumeDb);
    }
}
