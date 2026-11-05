using System.Globalization;
using System.Text.Json;
using Adenvo.Frame.Core.Model;
using Adenvo.Frame.Core.Time;
using Adenvo.Frame.Media.Compose;
using Adenvo.Frame.Media.Ffmpeg;
using Adenvo.Frame.Media.Render;

namespace Adenvo.Frame.Media.Export;

public sealed record ExportPreset(string Id, string Label, string Container, string? VideoCodec, int? Crf, string? X264Preset, string AudioCodec, int? AudioBitrateK)
{
    public bool HasVideo => VideoCodec is not null;

    /// <summary>Only presets that the test suite exports and verifies are listed.</summary>
    public static readonly IReadOnlyList<ExportPreset> All =
    [
        new("h264-standard", "H.264 MP4 – Standard (CRF 20, AAC 192k)", "mp4", "libx264", 20, "medium", "aac", 192),
        new("h264-high", "H.264 MP4 – High quality (CRF 16, AAC 320k)", "mp4", "libx264", 16, "slow", "aac", 320),
        new("wav", "WAV audio only (PCM 16-bit)", "wav", null, null, null, "pcm_s16le", null),
    ];

    public static ExportPreset Get(string id) => All.FirstOrDefault(p => p.Id == id) ?? throw new ArgumentException($"Unknown export preset '{id}'.");
}

public sealed record ExportSettings
{
    public required string OutputPath { get; init; }
    public required string PresetId { get; init; }
    /// <summary>Inclusive start frame; null = sequence start.</summary>
    public long? RangeStart { get; init; }
    /// <summary>Exclusive end frame; null = sequence end.</summary>
    public long? RangeEnd { get; init; }
    /// <summary>Must be explicitly true (after user confirmation) to replace an existing file.</summary>
    public bool Overwrite { get; init; }
    /// <summary>Output picture size; null = the sequence size. Composited at this size (geometry scales with it).</summary>
    public int? Width { get; init; }
    public int? Height { get; init; }
}

public sealed record ExportProgress(double Fraction, long FramesDone, long FramesTotal, string Stage);

public sealed record ExportReport
{
    public required string OutputPath { get; init; }
    public long ExpectedFrames { get; init; }
    public long? DecodedFrames { get; init; }
    public Rational ExpectedDuration { get; init; }
    public double? VideoDuration { get; init; }
    public double? AudioDuration { get; init; }
    public string? VideoCodec { get; init; }
    public string? AudioCodec { get; init; }
    public int? Width { get; init; }
    public int? Height { get; init; }
    public string? FrameRate { get; init; }
    public int? SampleRate { get; init; }
    public string? ColorSpace { get; init; }
    public TimeSpan EncodeTime { get; init; }
    public TimeSpan VerifyTime { get; init; }
}

public sealed class ExportException(string code, string message, string? diagnostics = null) : Exception(message)
{
    public string Code { get; } = code;
    public string? Diagnostics { get; } = diagnostics;
}

/// <summary>
/// Encodes a sequence range with the shared render graph, writing to a hidden partial file that only
/// replaces the target after a full-decode verification passes. Cancellation and failures never leave
/// a half-written file at the target path.
/// </summary>
public sealed class Exporter(FfmpegTools tools)
{
    public async Task<ExportReport> ExportAsync(Project project, Sequence seq, ExportSettings settings, IProgress<ExportProgress>? progress = null, CancellationToken ct = default)
    {
        var preset = ExportPreset.Get(settings.PresetId);
        var output = Path.GetFullPath(settings.OutputPath);
        var ext = Path.GetExtension(output).TrimStart('.').ToLowerInvariant();
        if (ext != preset.Container) throw new ExportException("container_mismatch", $"Preset '{preset.Label}' writes .{preset.Container} files, not .{ext}.");
        if (File.Exists(output) && !settings.Overwrite) throw new ExportException("output_exists", $"'{Path.GetFileName(output)}' already exists. Confirm overwrite or choose another name.");
        if (project.Media.Any(m => string.Equals(Path.GetFullPath(m.Path), output, StringComparison.OrdinalIgnoreCase)))
            throw new ExportException("output_is_source", "The output path is one of the project's source media files.");
        var dir = Path.GetDirectoryName(output)!;
        if (!Directory.Exists(dir)) throw new ExportException("output_dir_missing", $"Folder '{dir}' does not exist.");

        var start = settings.RangeStart ?? 0;
        var end = settings.RangeEnd ?? seq.Duration;
        if (end <= start) throw new ExportException("empty_range", "The export range is empty. Add clips or choose a valid in/out range.");
        if (start < 0) throw new ExportException("invalid_range", "Range start must be >= 0.");
        var outW = settings.Width ?? seq.Width;
        var outH = settings.Height ?? seq.Height;
        if (preset.HasVideo && (outW % 2 != 0 || outH % 2 != 0 || outW < 16 || outH < 16 || outW > 8192 || outH > 8192))
            throw new ExportException("unsupported_size", "H.264 4:2:0 needs even width and height between 16 and 8192.");
        if (preset.VideoCodec is { } vc && !await tools.HasEncoderAsync(vc, ct).ConfigureAwait(false))
            throw new ExportException("encoder_missing", $"This FFmpeg build has no '{vc}' encoder.");

        RenderGraph graph;
        try
        {
            graph = RenderGraph.Build(project, seq, start, end);
            foreach (var m in project.Media.Where(m => !File.Exists(m.Path) && seq.Tracks.SelectMany(t => t.Clips).Any(c => c.MediaId == m.Id)))
                throw new MediaOfflineException(m);
        }
        catch (MediaOfflineException e) { throw new ExportException("media_offline", e.Message); }

        var partial = Path.Combine(dir, $".{Path.GetFileNameWithoutExtension(output)}.{Guid.NewGuid():N}.partial.{preset.Container}");
        var script = Path.Combine(Path.GetTempPath(), $"adenvo-export-{Guid.NewGuid():N}.fg");
        var fps = seq.FrameRate;
        var total = graph.FrameCount;
        try
        {
            var args = new List<string> { "-hide_banner", "-v", "error", "-y" };
            // Input 0: composited RGBA frames on stdin (video presets only); audio inputs follow.
            if (preset.HasVideo)
                args.AddRange(["-f", "rawvideo", "-pix_fmt", "rgba", "-s", $"{outW}x{outH}", "-framerate", $"{fps.Num}/{fps.Den}", "-i", "pipe:0"]);
            args.AddRange(graph.InputArgs);
            var audioOffset = preset.HasVideo ? 1 : 0;
            await File.WriteAllTextAsync(script, Reindex(graph.FilterGraph, audioOffset), ct).ConfigureAwait(false);
            args.AddRange(["-/filter_complex", script]);
            if (preset.HasVideo)
            {
                args.AddRange(["-map", "0:v", "-vf", "scale=out_color_matrix=bt709:out_range=tv:flags=bicubic+accurate_rnd+full_chroma_int,format=yuv420p",
                    "-c:v", preset.VideoCodec!, "-preset", preset.X264Preset!, "-crf", preset.Crf!.Value.ToString(CultureInfo.InvariantCulture),
                    "-pix_fmt", "yuv420p", "-r", $"{fps.Num}/{fps.Den}", "-fps_mode", "cfr",
                    "-colorspace", "bt709", "-color_primaries", "bt709", "-color_trc", "bt709", "-color_range", "tv"]);
            }
            args.AddRange(["-map", $"[{graph.AudioLabel}]", "-c:a", preset.AudioCodec, "-ar", seq.SampleRate.ToString(CultureInfo.InvariantCulture), "-ac", "2"]);
            if (preset.AudioBitrateK is { } kb) args.AddRange(["-b:a", $"{kb}k"]);
            if (preset.Container == "mp4") args.AddRange(["-movflags", "+faststart"]);
            args.AddRange(["-progress", "pipe:1", "-nostats", "-f", preset.Container, partial]);

            progress?.Report(new ExportProgress(0, 0, total, "Encoding"));
            Func<Stream, CancellationToken, Task>? feed = preset.HasVideo ? (stdin, token) => Task.Run(() =>
            {
                using var frames = new FrameStream(tools, project, seq, start, end, outW, outH);
                while (frames.Next(token) is { } f) stdin.Write(f.Rgba);
            }, token) : null;
            ProcessResult encode;
            try
            {
                encode = await ProcessRunner.RunAsync(tools.FfmpegPath, args, ct, TimeSpan.FromHours(12),
                    stdOutHandler: (s, token) => ReadProgressAsync(s, total, fps, preset.HasVideo, progress, token), stdInHandler: feed).ConfigureAwait(false);
            }
            catch (RenderException e) { throw new ExportException("render_failed", e.Message); }
            catch (IOException e) when (!ct.IsCancellationRequested) { throw new ExportException("encode_failed", "FFmpeg stopped reading frames.", e.Message); }
            if (encode.ExitCode != 0)
                throw new ExportException("encode_failed", "FFmpeg could not encode the sequence.", encode.StdErrTail);

            progress?.Report(new ExportProgress(1, total, total, "Verifying"));
            var report = await VerifyAsync(partial, graph, preset, ct, outW, outH).ConfigureAwait(false);

            if (File.Exists(output))
            {
                if (!settings.Overwrite) throw new ExportException("output_exists", $"'{Path.GetFileName(output)}' appeared during export; not replacing it.");
                File.Move(partial, output, overwrite: true);
            }
            else
            {
                File.Move(partial, output);
            }
            return report with { OutputPath = output, EncodeTime = encode.Elapsed };
        }
        finally
        {
            FrameRenderer.TryDelete(script);
            // After a cancel the killed encoder may still hold the partial file for a moment; retry so nothing is left behind.
            for (var attempt = 0; attempt < 40 && File.Exists(partial); attempt++)
            {
                FrameRenderer.TryDelete(partial);
                if (File.Exists(partial)) await Task.Delay(50, CancellationToken.None).ConfigureAwait(false);
            }
        }
    }

    /// <summary>Shifts "[N:a]" input references when the video pipe occupies input 0.</summary>
    private static string Reindex(string graph, int offset) =>
        offset == 0 ? graph : System.Text.RegularExpressions.Regex.Replace(graph, @"\[(\d+):a\]", m => $"[{int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) + offset}:a]");

    private static async Task ReadProgressAsync(Stream s, long total, Rational fps, bool hasVideo, IProgress<ExportProgress>? progress, CancellationToken ct)
    {
        using var reader = new StreamReader(s, leaveOpen: true);
        string? line;
        while ((line = await reader.ReadLineAsync(ct).ConfigureAwait(false)) is not null)
        {
            if (progress is null) continue;
            long done = -1;
            if (hasVideo && line.StartsWith("frame=", StringComparison.Ordinal) && long.TryParse(line[6..], NumberStyles.Integer, CultureInfo.InvariantCulture, out var f)) done = f;
            else if (!hasVideo && line.StartsWith("out_time_us=", StringComparison.Ordinal) && long.TryParse(line[12..], NumberStyles.Integer, CultureInfo.InvariantCulture, out var us))
                done = (long)(us / 1_000_000.0 * fps.ToDouble());
            if (done >= 0) progress.Report(new ExportProgress(Math.Clamp((double)done / total, 0, 1), Math.Min(done, total), total, "Encoding"));
        }
    }

    /// <summary>
    /// Rejects output that does not fully decode, has the wrong frame count, or whose stream durations
    /// disagree with the requested range by more than one frame (video) / 1.5 frames (audio, AAC padding).
    /// </summary>
    public async Task<ExportReport> VerifyAsync(string file, RenderGraph graph, ExportPreset preset, CancellationToken ct = default, int? width = null, int? height = null)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var seq = graph.Sequence;
        var fps = seq.FrameRate;
        var expectedDuration = Timebase.FrameToSeconds(graph.FrameCount, fps);
        var frameSec = 1 / fps.ToDouble();

        var probe = await ProcessRunner.RunAsync(tools.FfprobePath,
            ["-v", "error", "-print_format", "json", "-show_streams", "-show_format", FfmpegTools.FileUrl(file)], ct, TimeSpan.FromMinutes(2)).ConfigureAwait(false);
        if (probe.ExitCode != 0) throw new ExportException("verify_failed", "Exported file cannot be read back.", probe.StdErrTail);
        using var doc = JsonDocument.Parse(probe.StdOut);
        var streams = doc.RootElement.GetProperty("streams").EnumerateArray().ToList();
        var v = streams.FirstOrDefault(x => x.GetProperty("codec_type").GetString() == "video");
        var a = streams.FirstOrDefault(x => x.GetProperty("codec_type").GetString() == "audio");

        if (a.ValueKind != JsonValueKind.Object) throw new ExportException("verify_failed", "Exported file has no audio stream.");
        if (preset.HasVideo && v.ValueKind != JsonValueKind.Object) throw new ExportException("verify_failed", "Exported file has no video stream.");

        // Full decode of every stream; also counts video frames.
        long? decodedFrames = null;
        var decodeArgs = new List<string> { "-hide_banner", "-v", "error", "-nostdin", "-i", FfmpegTools.FileUrl(file), "-map", "0", "-f", "null", "-progress", "pipe:1", "-nostats", "-" };
        var decode = await ProcessRunner.RunAsync(tools.FfmpegPath, decodeArgs, ct, TimeSpan.FromHours(4)).ConfigureAwait(false);
        if (decode.ExitCode != 0 || decode.StdErrTail.Trim().Length > 0)
            throw new ExportException("verify_failed", "Exported file does not decode cleanly.", decode.StdErrTail);
        if (preset.HasVideo)
        {
            foreach (var line in decode.StdOutText.Split('\n'))
                if (line.StartsWith("frame=", StringComparison.Ordinal) && long.TryParse(line[6..].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var f))
                    decodedFrames = f;
            if (decodedFrames != graph.FrameCount)
                throw new ExportException("verify_failed", $"Expected {graph.FrameCount} frames, decoded {decodedFrames?.ToString(CultureInfo.InvariantCulture) ?? "none"}.");
        }

        double? D(JsonElement e) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty("duration", out var d) && double.TryParse(d.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var x) ? x : null;
        var vd = D(v);
        var ad = D(a);
        var exp = expectedDuration.ToDouble();
        if (preset.HasVideo && vd is { } vdur && Math.Abs(vdur - exp) > frameSec + 1e-3)
            throw new ExportException("verify_failed", $"Video lasts {vdur:0.###} s, expected {exp:0.###} s.");
        if (ad is not { } adur || Math.Abs(adur - exp) > 1.5 * frameSec + 0.03)
            throw new ExportException("verify_failed", $"Audio lasts {ad?.ToString("0.###", CultureInfo.InvariantCulture) ?? "unknown"} s, expected {exp:0.###} s.");

        string? S(JsonElement e, string n) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(n, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;
        int? I(JsonElement e, string n) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(n, out var p) ? p.ValueKind == JsonValueKind.Number ? p.GetInt32() : int.TryParse(p.GetString(), out var x) ? x : null : null;

        var ew = width ?? seq.Width;
        var eh = height ?? seq.Height;
        if (preset.HasVideo && (I(v, "width") != ew || I(v, "height") != eh))
            throw new ExportException("verify_failed", $"Exported size {I(v, "width")}x{I(v, "height")} differs from {ew}x{eh}.");
        if (I(a, "sample_rate") != seq.SampleRate)
            throw new ExportException("verify_failed", $"Exported sample rate {I(a, "sample_rate")} differs from {seq.SampleRate}.");

        return new ExportReport
        {
            OutputPath = file,
            ExpectedFrames = graph.FrameCount,
            DecodedFrames = decodedFrames,
            ExpectedDuration = expectedDuration,
            VideoDuration = vd,
            AudioDuration = ad,
            VideoCodec = S(v, "codec_name"),
            AudioCodec = S(a, "codec_name"),
            Width = I(v, "width"),
            Height = I(v, "height"),
            FrameRate = S(v, "avg_frame_rate"),
            SampleRate = I(a, "sample_rate"),
            ColorSpace = S(v, "color_space"),
            VerifyTime = sw.Elapsed,
        };
    }
}
