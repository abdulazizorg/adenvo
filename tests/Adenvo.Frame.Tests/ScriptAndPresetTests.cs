using Adenvo.Frame.Core;
using Adenvo.Frame.Core.Commands;
using Adenvo.Frame.Core.Effects;
using Adenvo.Frame.Core.Model;
using Adenvo.Frame.Core.Scripting;
using Adenvo.Frame.Core.Time;
using Adenvo.Frame.Media;
using Adenvo.Frame.Media.Render;

namespace Adenvo.Frame.Tests;

[Collection("media")]
public class ScriptAndPresetTests(MediaFixture fx)
{
    private async Task<EditEngine> WithMedia()
    {
        var e = new EditEngine(Project.CreateNew("Script", new SequenceSettings(320, 240, new Rational(30, 1), 48000)));
        var probe = new MediaProbe(fx.Tools);
        Assert.True(e.Execute("Import", new AddMedia(await probe.ProbeAsync(fx.Ramp)), new AddMedia(await probe.ProbeAsync(fx.Still))).Success);
        return e;
    }

    private static int Clips(EditEngine e) => e.Project.ActiveSequence.Tracks.Sum(t => t.Clips.Count);

    [Fact]
    public async Task Script_builds_an_edit_as_one_undo_step()
    {
        var e = await WithMedia();
        var ramp = e.Project.Media[0].Name;
        var still = e.Project.Media[1].Name;
        var script = $"""
            # intro
            place "{ramp}" at 0s length 1s
            effect gaussian_blur radius=6 on @last
            set scale=110 opacity=90 on @last
            key opacity 0s=0 0.5s=100 ease EaseOut on @1
            place "{still}" at 1s length 2s
            animate zoom_in on @last
            transition cross_dissolve 10f at end of @1
            title "Hello \"world\"" at 0s length 1s
            animate pop_in on @last
            gain -6 on @1
            """;
        var dry = AdenvoScript.Run(e, script, dryRun: true);
        Assert.True(dry.Success, dry.Error);
        Assert.Equal(0, Clips(e)); // dry run changes nothing
        var revision = e.Revision;

        var r = AdenvoScript.Run(e, script, dryRun: false);
        Assert.True(r.Success, $"line {r.ErrorLine}: {r.Error}");
        var seq = e.Project.ActiveSequence;
        Assert.Equal(4, Clips(e)); // ramp video + audio, still, title
        var first = seq.FindClip(r.CreatedClipIds![0])!.Value.Clip;
        Assert.Equal(30, first.Length);
        Assert.Equal(6, first.Effects.Single().Params["radius"].At(0));
        Assert.Equal(110, first.Transform.Scale.At(0));
        Assert.True(first.Transform.Opacity.IsAnimated);
        Assert.Equal(0, first.Transform.Opacity.At(0));
        Assert.Single(seq.Tracks.SelectMany(t => t.Transitions));
        var title = seq.Tracks.SelectMany(t => t.Clips).Single(c => c.IsTitle);
        Assert.Equal("Hello \"world\"", title.Title!.Text);
        Assert.True(title.Transform.Scale.IsAnimated);
        Assert.Equal(-6, seq.Tracks.Where(t => t.Kind == TrackKind.Audio).SelectMany(t => t.Clips).Single().GainDb);

        // One undo removes the whole script.
        Assert.Equal("Run script", e.UndoLabel);
        e.Undo();
        Assert.Equal(0, Clips(e));
        Assert.True(e.Revision > revision);
    }

    [Fact]
    public async Task A_failing_line_reports_its_number_and_changes_nothing()
    {
        var e = await WithMedia();
        var ramp = e.Project.Media[0].Name;
        var r = AdenvoScript.Run(e, $"place \"{ramp}\" at 0s length 1s\neffect no_such_effect on @last", dryRun: false);
        Assert.False(r.Success);
        Assert.Equal(2, r.ErrorLine);
        Assert.Contains("Unknown effect", r.Error);
        Assert.Equal(0, Clips(e)); // the place on line 1 was rolled back
        Assert.False(AdenvoScript.Run(e, "place \"missing.mp4\" at 0s", false).Success);
        Assert.False(AdenvoScript.Run(e, "rm -rf /", false).Success); // not a shell: unknown command
        Assert.Equal(new[] { "place", "a b", "at", "2s" }, AdenvoScript.Tokenize("place \"a b\" at 2s # comment"));
        Assert.Equal(75, AdenvoScript.ParseTime("2.5s", new Rational(30, 1)));
        Assert.Equal(70, AdenvoScript.ParseTime("00:00:02:10", new Rational(30, 1)));
        Assert.Equal(45, AdenvoScript.ParseTime("45f", new Rational(30, 1)));
    }

    [Fact]
    public async Task Timeline_to_script_and_back_rebuilds_the_same_edit()
    {
        var e = await WithMedia();
        var script = $"""
            place "{e.Project.Media[0].Name}" at 0s length 1s
            effect mosaic cell=12 on @last
            place "{e.Project.Media[1].Name}" at 1s length 1s
            transition wipe_left 10f at start of @2
            title "End" at 2s length 1s
            """;
        Assert.True(AdenvoScript.Run(e, script, false).Success);
        var generated = AdenvoScript.FromTimeline(e.Project);
        var fresh = await WithMedia();
        var r = AdenvoScript.Run(fresh, generated, false);
        Assert.True(r.Success, $"line {r.ErrorLine}: {r.Error}\n{generated}");
        string Shape(Project p) => string.Join("|", p.ActiveSequence.Tracks.Where(t => t.Kind == TrackKind.Video).SelectMany(t => t.Clips)
            .Select(c => $"{c.Start}:{c.Length}:{c.IsTitle}:{string.Join(",", c.Effects.Select(x => x.Type))}"));
        Assert.Equal(Shape(e.Project), Shape(fresh.Project));
        Assert.Equal(e.Project.ActiveSequence.Tracks.SelectMany(t => t.Transitions).Count(), fresh.Project.ActiveSequence.Tracks.SelectMany(t => t.Transitions).Count());
    }

    [Fact]
    public async Task Animation_presets_are_editable_keyframes_and_render()
    {
        var e = await WithMedia();
        var seq = e.Project.ActiveSequence;
        var clip = e.Execute("P", new PlaceMedia(seq.Id, e.Project.Media[1].Id, 0, seq.Tracks[0].Id, Length: 60)).CreatedIds[0];
        foreach (var preset in AnimationPresets.All)
        {
            var c = e.Project.ActiveSequence.FindClip(clip)!.Value.Clip;
            var r = e.Execute(preset.Label, [.. AnimationPresets.Build(c, preset.Id, 320, 240, new Rational(30, 1))]);
            Assert.True(r.Success, $"{preset.Id}: {r.ErrorSummary}");
            e.Undo();
        }
        var fade = AnimationPresets.Build(e.Project.ActiveSequence.FindClip(clip)!.Value.Clip, "fade_in", 320, 240, new Rational(30, 1));
        Assert.True(e.Execute("Fade", [.. fade]).Success);
        var renderer = new FrameRenderer(fx.Tools);
        var start = await renderer.RenderAsync(e.Project, e.Project.ActiveSequence, 0, 320, 240);
        var later = await renderer.RenderAsync(e.Project, e.Project.ActiveSequence, 30, 320, 240);
        Assert.True(start.Rgba[(120 * 320 + 160) * 4 + 2] < 5, "fully transparent at frame 0");
        Assert.True(later.Rgba[(120 * 320 + 160) * 4 + 2] > 150, "fully visible after the fade");
        // Applying again replaces instead of stacking keys.
        var again = AnimationPresets.Build(e.Project.ActiveSequence.FindClip(clip)!.Value.Clip, "fade_in", 320, 240, new Rational(30, 1));
        Assert.True(e.Execute("Fade again", [.. again]).Success);
        Assert.Equal(2, e.Project.ActiveSequence.FindClip(clip)!.Value.Clip.Transform.Opacity.Keys.Count);
    }

    [Fact]
    public void Auto_color_brightens_dark_frames_and_neutralises_a_colour_cast()
    {
        const int w = 64, h = 36;
        byte[] Frame(Func<int, (byte R, byte G, byte B)> pixel)
        {
            var f = new byte[w * h * 4];
            for (var i = 0; i < w * h; i++) { var (r, g, b) = pixel(i); f[i * 4] = r; f[i * 4 + 1] = g; f[i * 4 + 2] = b; f[i * 4 + 3] = 255; }
            return f;
        }
        // Dark and blue: a gradient of dim bluish greys.
        var dark = AutoColor.Analyze(Frame(i => ((byte)(20 + i % w / 2), (byte)(25 + i % w / 2), (byte)(60 + i % w / 2))), w, h);
        Assert.True(dark.Exposure > 0.5, $"exposure {dark.Exposure}");
        Assert.True(dark.Temperature > 10, $"bluish → warmer, got {dark.Temperature}");
        // A well exposed neutral gradient needs almost nothing.
        var good = AutoColor.Analyze(Frame(i => { var v = (byte)(i % w * 255 / (w - 1)); return (v, v, v); }), w, h);
        Assert.InRange(good.Exposure, -0.3, 0.3);
        Assert.Equal(0, good.Temperature);
        Assert.Equal(0, good.Tint);
        // Warm cast → cooler.
        var warm = AutoColor.Analyze(Frame(i => { var v = (byte)(40 + i % w * 2); return ((byte)Math.Min(255, v + 50), v, (byte)Math.Max(0, v - 40)); }), w, h);
        Assert.True(warm.Temperature < -10);
        Assert.NotEmpty(warm.Summary);
    }

    [Fact]
    public async Task Clips_and_effects_paste_into_another_project()
    {
        var a = await WithMedia();
        var seq = a.Project.ActiveSequence;
        var clip = a.Execute("P", new PlaceMedia(seq.Id, a.Project.Media[0].Id, 0, seq.Tracks[0].Id, seq.Tracks[1].Id, Length: 30)).CreatedIds[0];
        Assert.True(a.Execute("Fx", new AddEffect(clip, "black_white")).Success);
        var source = a.Project.ActiveSequence;
        var placements = source.Tracks.SelectMany(t => t.Clips.Select(c => (t, c)))
            .Select(x => new ClipPlacement(x.t.Kind, source.Tracks.Where(t => t.Kind == x.t.Kind).ToList().IndexOf(x.t), x.c)).ToList();

        // Another project without that media: add it and insert in one request, at V1/A1 and 2 s.
        var b = new EditEngine(Project.CreateNew("Other", new SequenceSettings(320, 240, new Rational(30, 1), 48000)));
        var r = b.Execute("Paste", new AddMedia(a.Project.Media[0]), new InsertClips(b.Project.ActiveSequenceId, 60, placements));
        Assert.True(r.Success, r.ErrorSummary);
        var pasted = b.Project.ActiveSequence.Tracks.SelectMany(t => t.Clips).ToList();
        Assert.Equal(2, pasted.Count);
        Assert.All(pasted, c => Assert.Equal(60, c.Start));
        Assert.Single(pasted.Select(c => c.LinkId).Distinct());
        Assert.Equal("black_white", pasted.Single(c => c.Effects.Count > 0).Effects[0].Type);

        // Paste effects onto a different clip.
        var still = b.Execute("Still", new AddMedia(a.Project.Media[1])).Success;
        Assert.True(still);
        var bseq = b.Project.ActiveSequence;
        var target = b.Execute("P", new PlaceMedia(bseq.Id, a.Project.Media[1].Id, 0, bseq.Tracks[0].Id, Length: 30)).CreatedIds[0];
        var fxs = a.Project.ActiveSequence.FindClip(clip)!.Value.Clip.Effects;
        Assert.True(b.Execute("Paste fx", new PasteEffects(target, fxs)).Success);
        var got = b.Project.ActiveSequence.FindClip(target)!.Value.Clip.Effects.Single();
        Assert.Equal("black_white", got.Type);
        Assert.NotEqual(fxs[0].Id, got.Id);
        // Inserting clips whose media is not in the project is refused.
        var c2 = new EditEngine(Project.CreateNew("Third"));
        Assert.False(c2.Execute("Bad", new InsertClips(c2.Project.ActiveSequenceId, 0, placements)).Success);
    }
}
