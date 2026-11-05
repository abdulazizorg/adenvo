using Adenvo.Frame.Core.Commands;
using Adenvo.Frame.Core.Model;
using Adenvo.Frame.Core.Time;
using Adenvo.Frame.Media;
using Adenvo.Frame.Media.Playback;
using Adenvo.Frame.Media.Render;

namespace Adenvo.Frame.Tests;

[Collection("media")]
public class PlaybackTests(MediaFixture fx)
{
    [Theory]
    [InlineData(30, 1, 48000)]
    [InlineData(30000, 1001, 48000)]
    [InlineData(24000, 1001, 44100)]
    [InlineData(25, 1, 44100)]
    public void Sample_to_frame_inverts_frame_to_sample(long num, long den, int sr)
    {
        var fps = new Rational(num, den);
        for (long f = 0; f < 5000; f += 7)
        {
            var first = Timebase.FrameToSample(f, fps, sr);
            var next = Timebase.FrameToSample(f + 1, fps, sr);
            Assert.Equal(f, Timebase.SampleToFrame(first, fps, sr));
            Assert.Equal(f, Timebase.SampleToFrame(next - 1, fps, sr));
        }
    }

    [Fact]
    public async Task Plays_exact_frames_in_order_with_the_full_audio_range()
    {
        var e = new EditEngine(Project.CreateNew("Play", new SequenceSettings(320, 240, new Rational(30, 1), 48000)));
        var media = await new MediaProbe(fx.Tools).ProbeAsync(fx.Ramp);
        Assert.True(e.Execute("Import", new AddMedia(media)).Success);
        var seq = e.Project.ActiveSequence;
        Assert.True(e.Execute("Place", new PlaceMedia(seq.Id, media.Id, 0, seq.Tracks[0].Id, seq.Tracks[1].Id)).Success);
        seq = e.Project.ActiveSequence;

        var shown = new List<RenderedFrame>();
        var done = new TaskCompletionSource<string?>();
        var sink = new ClockAudioSink(48000);
        using var session = PlaybackSession.Start(fx.Tools, e.Project, seq, 30, 60, 160, 120, sink);
        session.FramePresented += f => { lock (shown) shown.Add(f); };
        session.Finished += err => done.TrySetResult(err);

        var finished = await Task.WhenAny(done.Task, Task.Delay(TimeSpan.FromSeconds(30)));
        Assert.Same(done.Task, finished);
        Assert.Null(await done.Task);

        var stats = session.Stats;
        Assert.Equal(30, stats.Presented + stats.Dropped);
        Assert.Equal(Timebase.SampleCount(30, 60, seq.FrameRate, 48000), sink.WrittenSamples);
        lock (shown)
        {
            Assert.True(shown.Count >= 20, $"only {shown.Count} of 30 frames were presented");
            Assert.Equal(shown.Select(f => f.Frame).Order(), shown.Select(f => f.Frame));
        }
        // Every played frame must show the same picture as the single-frame viewer at that frame
        // (the ramp changes brightness every frame, so an off-by-one shows up immediately).
        var renderer = new FrameRenderer(fx.Tools);
        var canvas = seq with { Width = 160, Height = 120 };
        foreach (var f in shown.Where((_, i) => i % 5 == 0))
        {
            var still = await renderer.RenderAsync(e.Project, canvas, f.Frame, 160, 120);
            Assert.True(Math.Abs(Green(f) - Green(still)) < 1.0, $"frame {f.Frame}: played {Green(f):0.0}, viewer {Green(still):0.0}");
            var following = await renderer.RenderAsync(e.Project, canvas, f.Frame + 1, 160, 120);
            Assert.True(Math.Abs(Green(f) - Green(following)) > 1.0, "adjacent frames must be distinguishable");
        }
    }

    private static double Green(RenderedFrame f)
    {
        var g = 0.0;
        for (var i = 1; i < f.Rgba.Length; i += 4) g += f.Rgba[i];
        return g / (f.Rgba.Length / 4);
    }

    [Fact]
    public async Task Dispose_stops_playback_without_raising_finished()
    {
        var e = new EditEngine(Project.CreateNew("Stop", new SequenceSettings(320, 240, new Rational(30, 1), 48000)));
        var media = await new MediaProbe(fx.Tools).ProbeAsync(fx.Sync);
        Assert.True(e.Execute("Import", new AddMedia(media)).Success);
        var seq = e.Project.ActiveSequence;
        Assert.True(e.Execute("Place", new PlaceMedia(seq.Id, media.Id, 0, seq.Tracks[0].Id, seq.Tracks[1].Id)).Success);
        var finished = false;
        var session = PlaybackSession.Start(fx.Tools, e.Project, e.Project.ActiveSequence, 0, 120, 160, 120, new ClockAudioSink(48000));
        session.Finished += _ => finished = true;
        await Task.Delay(400);
        session.Dispose();
        var at = session.CurrentFrame;
        await Task.Delay(400);
        Assert.False(finished);
        Assert.InRange(at, 0, 119);
    }

    [Fact]
    public async Task Filmstrip_tiles_follow_source_time()
    {
        var media = await new MediaProbe(fx.Tools).ProbeAsync(fx.Ramp);
        var strip = await new MediaPreviews(fx.Tools).FilmstripAsync(media, 6, 32, 24);
        Assert.Equal(6, strip.Length);
        var g = strip.Select(f => Enumerable.Range(0, f.Length / 4).Average(i => (double)f[i * 4 + 1])).ToList();
        for (var i = 1; i < g.Count; i++) Assert.True(g[i] >= g[i - 1] - 0.5, $"tile {i} is darker than tile {i - 1}");
        Assert.True(g[^1] - g[0] > 50, "the ramp brightens by ~170 levels over the clip");
    }
}