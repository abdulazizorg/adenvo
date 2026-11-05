using Adenvo.Frame.Core.Model;
using Adenvo.Frame.Core.Time;
using Adenvo.Frame.Media;
using Adenvo.Frame.Media.Audio;

namespace Adenvo.Frame.Tests;

[Collection("media")]
public class SfxTests(MediaFixture fx)
{
    [Fact]
    public void Every_sound_renders_audible_bounded_deterministic_and_distinct_audio()
    {
        var signatures = new Dictionary<string, double>();
        foreach (var d in SfxLibrary.All)
        {
            var s = SfxLibrary.Render(d);
            Assert.Equal((int)(d.Seconds * SfxLibrary.Rate) * 2, s.Length);
            Assert.DoesNotContain(s, v => float.IsNaN(v) || float.IsInfinity(v));
            var peak = s.Max(v => Math.Abs(v));
            Assert.InRange(peak, 0.5, 0.892); // normalised to -1 dBFS; edge fades may trim a peak that sits at the very start
            var rms = Math.Sqrt(s.Average(v => (double)v * v));
            Assert.True(rms > 0.005, $"{d.Id} is nearly silent (rms {rms:0.0000})");
            Assert.Equal(s, SfxLibrary.Render(d)); // same id, same sound
            // Signature: energy distribution over 8 time slices; two effects must not be the same sound.
            var slices = Enumerable.Range(0, 8).Select(k => s.Skip(k * s.Length / 8).Take(s.Length / 8).Average(v => (double)v * v)).ToArray();
            signatures[d.Id] = slices.Select((e, k) => e * (k + 1)).Sum() / slices.Sum() + rms;
        }
        Assert.Equal(SfxLibrary.All.Count, signatures.Values.Select(v => Math.Round(v, 6)).Distinct().Count());
    }

    [Fact]
    public async Task Cached_wav_probes_as_48k_stereo_and_places_on_an_audio_track()
    {
        using var dir = new TempDir();
        SfxLibrary.CacheFolder = dir.Path;
        var whoosh = SfxLibrary.Find("whoosh")!;
        var path = SfxLibrary.EnsureFile(whoosh);
        var asset = await new MediaProbe(fx.Tools).ProbeAsync(path);
        Assert.Equal(MediaKind.Audio, asset.Kind);
        Assert.Equal(48000, asset.Audio!.SampleRate);
        Assert.Equal(2, asset.Audio.Channels);
        Assert.InRange(asset.Duration.ToDouble(), 0.99, 1.01);

        var e = new Core.Commands.EditEngine(Project.CreateNew("Sfx", new SequenceSettings(320, 240, new Rational(30, 1), 48000)));
        Assert.True(e.Execute("Import", new Core.Commands.AddMedia(asset)).Success);
        var seq = e.Project.ActiveSequence;
        var r = e.Execute("Place", new Core.Commands.PlaceMedia(seq.Id, asset.Id, 15, AudioTrackId: seq.Tracks.Single(t => t.Kind == TrackKind.Audio).Id));
        Assert.True(r.Success, r.ErrorSummary);
        Assert.Equal(30, e.Project.ActiveSequence.Tracks.Single(t => t.Kind == TrackKind.Audio).Clips.Single().Length);
    }
}
