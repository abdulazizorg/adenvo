using Adenvo.Frame.Core.Commands;
using Adenvo.Frame.Core.Model;
using Adenvo.Frame.Core.Persistence;
using Adenvo.Frame.Core.Time;
using Adenvo.Frame.Media;
using Adenvo.Frame.Media.Export;
using Adenvo.Frame.Media.Ffmpeg;
using Adenvo.Frame.Media.Render;

namespace Adenvo.Frame.Tests;

[Collection("media")]
public class MediaPipelineTests(MediaFixture fx)
{
    private readonly MediaProbe _probe = new(fx.Tools);
    private readonly Exporter _exporter = new(fx.Tools);

    private static double ExpectedRampLuma(long sourceFrame) => sourceFrame * 2 + 20;

    private async Task<(EditEngine Engine, Sequence Seq, MediaAsset Media)> ProjectWith(string file, SequenceSettings? settings = null)
    {
        var e = new EditEngine(Project.CreateNew("Pipeline", settings ?? new SequenceSettings(320, 240, new Rational(30, 1), 48000)));
        var media = await _probe.ProbeAsync(file);
        Assert.True(e.Execute("Import", new AddMedia(media)).Success);
        return (e, e.Project.ActiveSequence, media);
    }

    [Fact]
    public async Task Probe_identifies_kinds_and_exact_values()
    {
        var v = await _probe.ProbeAsync(fx.Ramp);
        Assert.Equal(MediaKind.Video, v.Kind);
        Assert.Equal(new Rational(30, 1), v.Video!.FrameRate);
        Assert.Equal((320, 240), (v.Video.Width, v.Video.Height));
        Assert.Equal(48000, v.Audio!.SampleRate);
        Assert.Equal(90, MediaRules.MaxSourceFrames(v, new Rational(30, 1)));

        var a = await _probe.ProbeAsync(fx.Tone);
        Assert.Equal(MediaKind.Audio, a.Kind);
        Assert.Equal(44100, a.Audio!.SampleRate);
        Assert.Equal(new Rational(2, 1), a.Duration);

        var s = await _probe.ProbeAsync(fx.Still);
        Assert.Equal(MediaKind.Image, s.Kind);
        Assert.Null(s.Audio);
    }

    [Fact]
    public async Task Probe_rejects_corrupt_and_non_media()
    {
        await Assert.ThrowsAsync<MediaRejectedException>(() => _probe.ProbeAsync(fx.Truncated));
        await Assert.ThrowsAsync<MediaRejectedException>(() => _probe.ProbeAsync(fx.NotMedia));
        await Assert.ThrowsAsync<MediaRejectedException>(() => _probe.ProbeAsync(fx.Dir.File("missing.mp4")));
    }

    /// <summary>The core increment-1 path: import, edit, save, reopen, export, verify content frame by frame.</summary>
    [Fact]
    public async Task Import_edit_save_reopen_export_keeps_exact_frames()
    {
        var (e, seq, media) = await ProjectWith(fx.Ramp);
        var placed = e.Execute("Place", new PlaceMedia(seq.Id, media.Id, 0, seq.Tracks[0].Id, seq.Tracks[1].Id));
        Assert.True(placed.Success, placed.ErrorSummary);
        var v = placed.CreatedIds[0];
        // Split at 30, drop the first second (ripple), trim the tail to end 45: result = source frames 30..74 at 0..44.
        Assert.True(e.Execute("Split", new SplitClip(v, 30)).Success);
        Assert.True(e.Execute("Ripple delete", new DeleteClip(v, Ripple: true)).Success);
        var remaining = e.Project.ActiveSequence.Tracks[0].Clips.Single();
        Assert.True(e.Execute("Trim", new TrimClip(remaining.Id, TrimEdge.End, 45)).Success);

        using var dir = new TempDir();
        var projectPath = dir.File("edit.afproj");
        ProjectStore.Save(e.Project, projectPath);
        var reopened = ProjectStore.Load(projectPath).Project;
        Assert.Equal(Json.Of(e.Project with { Media = reopened.Media }), Json.Of(reopened));

        var outPath = dir.File("out.mp4");
        var report = await _exporter.ExportAsync(reopened, reopened.ActiveSequence, new ExportSettings { OutputPath = outPath, PresetId = "h264-high" });
        Assert.Equal(45, report.DecodedFrames);
        Assert.Equal("h264", report.VideoCodec);
        Assert.Equal("bt709", report.ColorSpace);

        var lumas = fx.FrameLumas(outPath);
        Assert.Equal(45, lumas.Count);
        for (var i = 0; i < 45; i++)
            Assert.True(Math.Abs(lumas[i] - ExpectedRampLuma(30 + i)) < 1.5, $"frame {i}: luma {lumas[i]:0.0}, expected {ExpectedRampLuma(30 + i)}");
    }

    [Fact]
    public async Task Preview_frame_matches_exported_frame()
    {
        var (e, seq, media) = await ProjectWith(fx.Ramp);
        Assert.True(e.Execute("Place", new PlaceMedia(seq.Id, media.Id, 10, seq.Tracks[0].Id, SourceIn: 20, Length: 40)).Success);
        var clipId = e.Project.ActiveSequence.Tracks[0].Clips[0].Id;
        Assert.True(e.Execute("Opacity", new SetParam(clipId, "transform.opacity", 50)).Success);
        var p = e.Project;

        using var dir = new TempDir();
        var outPath = dir.File("cmp.mp4");
        await _exporter.ExportAsync(p, p.ActiveSequence, new ExportSettings { OutputPath = outPath, PresetId = "h264-high" });
        var renderer = new FrameRenderer(fx.Tools);
        var lumas = fx.FrameLumas(outPath);

        foreach (var frame in new long[] { 5, 10, 31, 49 })
        {
            var preview = await renderer.RenderAsync(p, p.ActiveSequence, frame, 320, 240);
            // Rec.709 luma of the RGBA preview mapped back to limited range, comparable to the exported Y plane.
            double sum = 0;
            for (var i = 0; i < preview.Rgba.Length; i += 4)
                sum += 16 + (0.2126 * preview.Rgba[i] + 0.7152 * preview.Rgba[i + 1] + 0.0722 * preview.Rgba[i + 2]) * 219 / 255;
            var previewLuma = sum / (preview.Rgba.Length / 4);
            Assert.True(Math.Abs(previewLuma - lumas[(int)frame]) < 2.5, $"frame {frame}: preview {previewLuma:0.0}, export {lumas[(int)frame]:0.0}");
        }
        // Outside the clip the frame is black; inside it is half-opacity ramp over black.
        Assert.True(lumas[5] < 18);
        Assert.True(lumas[9] < 18, $"frame 9 must still be black (regression: clip offset rounded one frame early), luma {lumas[9]:0.0}");
        Assert.True(Math.Abs(lumas[10] - (16 + (ExpectedRampLuma(20) - 16) * 0.5)) < 2.5, $"frame 10 luma {lumas[10]:0.0}");
    }

    [Fact]
    public async Task Audio_and_video_stay_in_sync_after_offset_edits()
    {
        var (e, seq, media) = await ProjectWith(fx.Sync);
        // Source flash/beep at 2.000 s (frame 60). In point 30, placed at 15: flash lands on frame 45 = 1.500 s.
        Assert.True(e.Execute("Place", new PlaceMedia(seq.Id, media.Id, 15, seq.Tracks[0].Id, seq.Tracks[1].Id, SourceIn: 30, Length: 60)).Success);
        using var dir = new TempDir();
        var outPath = dir.File("sync.mp4");
        await _exporter.ExportAsync(e.Project, e.Project.ActiveSequence, new ExportSettings { OutputPath = outPath, PresetId = "h264-standard" });

        var lumas = fx.FrameLumas(outPath);
        var flash = lumas.FindIndex(l => l > 128);
        Assert.Equal(45, flash);

        var samples = fx.Samples(outPath, 48000);
        var onset = Array.FindIndex(samples, s => Math.Abs(s) > 0.1f);
        var onsetSec = onset / 48000.0;
        Assert.True(Math.Abs(onsetSec - 1.5) < 0.002, $"audio onset {onsetSec:0.0000} s, expected 1.5000 s");
    }

    [Fact]
    public async Task Mixed_sample_rate_audio_export_is_sample_exact()
    {
        var (e, seq, media) = await ProjectWith(fx.Tone, new SequenceSettings(320, 240, new Rational(30000, 1001), 48000));
        Assert.True(e.Execute("Place", new PlaceMedia(seq.Id, media.Id, 7, null, seq.Tracks[1].Id, Length: 50)).Success);
        using var dir = new TempDir();
        var outPath = dir.File("tone.wav");
        var report = await _exporter.ExportAsync(e.Project, e.Project.ActiveSequence, new ExportSettings { OutputPath = outPath, PresetId = "wav" });
        Assert.Equal(48000, report.SampleRate);

        var samples = fx.Samples(outPath, 48000);
        var fps = new Rational(30000, 1001);
        Assert.Equal(Timebase.SampleCount(0, 57, fps, 48000), samples.Length);
        var expectedStart = Timebase.FrameToSample(7, fps, 48000);
        var onset = Array.FindIndex(samples, s => Math.Abs(s) > 0.01f);
        Assert.InRange(onset, expectedStart, expectedStart + 6); // sine starts at phase 0; first audible sample within a few samples
    }

    [Fact]
    public async Task Range_export_still_image_and_muted_track()
    {
        var (e, seq, ramp) = await ProjectWith(fx.Ramp);
        var still = await _probe.ProbeAsync(fx.Still);
        Assert.True(e.Execute("Import", new AddMedia(still)).Success);
        var v2 = e.Execute("Add V2", new AddTrack(seq.Id, TrackKind.Video));
        Assert.True(e.Execute(EditRequest.Of("Build",
            new PlaceMedia(seq.Id, ramp.Id, 0, seq.Tracks[0].Id, seq.Tracks[1].Id),
            new PlaceMedia(seq.Id, still.Id, 20, v2.CreatedIds[0], Length: 10))).Success);

        using var dir = new TempDir();
        var outPath = dir.File("range.mp4");
        var report = await _exporter.ExportAsync(e.Project, e.Project.ActiveSequence,
            new ExportSettings { OutputPath = outPath, PresetId = "h264-standard", RangeStart = 15, RangeEnd = 40 });
        Assert.Equal(25, report.DecodedFrames);
        var lumas = fx.FrameLumas(outPath);
        // Frames 15-19: ramp; 20-29: the still (letterboxed 2:1 picture over the ramp); 30+: ramp.
        Assert.True(Math.Abs(lumas[0] - ExpectedRampLuma(15)) < 1.5);
        Assert.True(Math.Abs(lumas[5] - ExpectedRampLuma(20)) > 5, "still image should change frame 20");
        Assert.True(Math.Abs(lumas[15] - ExpectedRampLuma(30)) < 1.5);

        // Muting V2 hides the still.
        Assert.True(e.Execute("Mute V2", new SetTrackState(v2.CreatedIds[0], Muted: true)).Success);
        var outMuted = dir.File("muted.mp4");
        await _exporter.ExportAsync(e.Project, e.Project.ActiveSequence, new ExportSettings { OutputPath = outMuted, PresetId = "h264-standard", RangeStart = 15, RangeEnd = 40 });
        Assert.True(Math.Abs(fx.FrameLumas(outMuted)[5] - ExpectedRampLuma(20)) < 1.5);
    }

    [Fact]
    public async Task Export_refuses_overwrite_and_cleans_up_on_cancel()
    {
        var (e, seq, media) = await ProjectWith(fx.Ramp);
        Assert.True(e.Execute("Place", new PlaceMedia(seq.Id, media.Id, 0, seq.Tracks[0].Id, seq.Tracks[1].Id)).Success);
        using var dir = new TempDir();
        var outPath = dir.File("exists.mp4");
        File.WriteAllText(outPath, "keep me");

        var ex = await Assert.ThrowsAsync<ExportException>(() => _exporter.ExportAsync(e.Project, e.Project.ActiveSequence, new ExportSettings { OutputPath = outPath, PresetId = "h264-standard" }));
        Assert.Equal("output_exists", ex.Code);
        Assert.Equal("keep me", File.ReadAllText(outPath));

        var target = dir.File("cancelled.mp4");
        using var cts = new CancellationTokenSource();
        var progress = new Progress<ExportProgress>(p => { if (p.FramesDone > 0) cts.Cancel(); });
        cts.CancelAfter(TimeSpan.FromSeconds(20));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _exporter.ExportAsync(e.Project, e.Project.ActiveSequence,
            new ExportSettings { OutputPath = target, PresetId = "h264-high" }, progress, cts.Token));
        Assert.False(File.Exists(target));
        Assert.Empty(Directory.GetFiles(dir.Path, "*.partial.*"));

        var overwritten = await _exporter.ExportAsync(e.Project, e.Project.ActiveSequence, new ExportSettings { OutputPath = outPath, PresetId = "h264-standard", Overwrite = true });
        Assert.Equal(90, overwritten.DecodedFrames);
    }

    [Fact]
    public async Task Offline_media_is_reported_not_rendered()
    {
        using var dir = new TempDir();
        var copy = dir.File("temp.mp4");
        File.Copy(fx.Ramp, copy);
        var (e, seq, media) = await ProjectWith(copy);
        Assert.True(e.Execute("Place", new PlaceMedia(seq.Id, media.Id, 0, seq.Tracks[0].Id)).Success);
        File.Delete(copy);
        var ex = await Assert.ThrowsAsync<ExportException>(() => _exporter.ExportAsync(e.Project, e.Project.ActiveSequence, new ExportSettings { OutputPath = dir.File("o.mp4"), PresetId = "h264-standard" }));
        Assert.Equal("media_offline", ex.Code);

        // Relink to an equivalent file restores rendering.
        var replacement = await _probe.ProbeAsync(fx.Ramp);
        Assert.True(e.Execute("Relink", new RelinkMedia(media.Id, replacement)).Success);
        var report = await _exporter.ExportAsync(e.Project, e.Project.ActiveSequence, new ExportSettings { OutputPath = dir.File("o.mp4"), PresetId = "h264-standard" });
        Assert.Equal(90, report.DecodedFrames);
    }

    [Fact]
    public async Task Waveform_and_thumbnail_are_real()
    {
        var previews = new MediaPreviews(fx.Tools);
        var sync = await _probe.ProbeAsync(fx.Sync);
        var peaks = await previews.WaveformPeaksAsync(sync, 40);
        // 4 s over 40 buckets = 0.1 s each; the beep is 2.0-2.1 s → bucket 20.
        Assert.True(peaks[20] > 0.5f, $"beep bucket peak {peaks[20]}");
        Assert.True(peaks[5] < 0.01f);
        var thumb = await previews.ThumbnailAsync(sync, 64, 48);
        Assert.Equal(64 * 48 * 4, thumb.Length);
    }
}
