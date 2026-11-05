using System.Globalization;
using System.Text.Json;
using Adenvo.Frame.Core.Model;
using Adenvo.Frame.Core.Time;
using Adenvo.Frame.Media.Ffmpeg;

namespace Adenvo.Frame.Media;

public sealed class MediaRejectedException(string message) : Exception(message);

/// <summary>
/// Reads media metadata with ffprobe and decodes a sample to reject corrupt files before they reach a project.
/// </summary>
public sealed class MediaProbe(FfmpegTools tools)
{
    public const long MaxFileBytes = 256L * 1024 * 1024 * 1024;

    private static readonly HashSet<string> StillFormats = ["image2", "png_pipe", "jpeg_pipe", "bmp_pipe", "tiff_pipe", "webp_pipe", "gif", "jpegls_pipe", "dpx_pipe", "exr_pipe", "qoi_pipe"];

    public async Task<MediaAsset> ProbeAsync(string path, CancellationToken ct = default)
    {
        path = Path.GetFullPath(path);
        var info = new FileInfo(path);
        if (!info.Exists) throw new MediaRejectedException($"File not found: {path}");
        if (info.Length == 0) throw new MediaRejectedException($"'{info.Name}' is empty.");
        if (info.Length > MaxFileBytes) throw new MediaRejectedException($"'{info.Name}' is larger than 256 GB.");

        var r = await ProcessRunner.RunAsync(tools.FfprobePath,
            ["-v", "error", "-print_format", "json", "-show_format", "-show_streams", FfmpegTools.FileUrl(path)],
            ct, TimeSpan.FromSeconds(60), maxStdOutBytes: 8 * 1024 * 1024).ConfigureAwait(false);
        if (r.ExitCode != 0)
            throw new MediaRejectedException($"'{info.Name}' could not be read as media: {FirstLine(r.StdErrTail)}");

        using var doc = JsonDocument.Parse(r.StdOut);
        var root = doc.RootElement;
        var format = root.TryGetProperty("format", out var f) ? f : default;
        var formatName = Str(format, "format_name") ?? "";
        var streams = root.TryGetProperty("streams", out var s) ? s.EnumerateArray().ToList() : [];

        var video = streams.FirstOrDefault(x => Str(x, "codec_type") == "video" && !IsAttachedPicture(x));
        var audio = streams.FirstOrDefault(x => Str(x, "codec_type") == "audio");
        var hasVideo = video.ValueKind == JsonValueKind.Object;
        var hasAudio = audio.ValueKind == JsonValueKind.Object;
        if (!hasVideo && !hasAudio) throw new MediaRejectedException($"'{info.Name}' has no video or audio stream.");

        var isStill = hasVideo && !hasAudio && (formatName.Split(',').Any(StillFormats.Contains) && Str(video, "codec_name") != "gif" || (Long(video, "nb_frames") == 1 && Dec(format, "duration") is null));

        VideoInfo? vi = null;
        if (hasVideo)
        {
            var fr = ParseRate(Str(video, "avg_frame_rate")) ?? ParseRate(Str(video, "r_frame_rate")) ?? new Rational(25, 1);
            var sar = ParseRatio(Str(video, "sample_aspect_ratio")) ?? new Rational(1, 1);
            vi = new VideoInfo
            {
                Width = (int)(Long(video, "width") ?? 0),
                Height = (int)(Long(video, "height") ?? 0),
                FrameRate = isStill ? Rational.Zero : fr,
                PixelAspect = sar,
                Codec = Str(video, "codec_name") ?? "unknown",
                PixelFormat = Str(video, "pix_fmt"),
                ColorSpace = Str(video, "color_space"),
                FrameCount = Long(video, "nb_frames"),
                Rotation = Rotation(video),
            };
            if (vi.Width < 1 || vi.Height < 1) throw new MediaRejectedException($"'{info.Name}' reports an invalid picture size.");
        }

        AudioInfo? ai = null;
        if (hasAudio)
        {
            ai = new AudioInfo
            {
                SampleRate = (int)(Long(audio, "sample_rate") ?? 0),
                Channels = (int)(Long(audio, "channels") ?? 0),
                ChannelLayout = Str(audio, "channel_layout"),
                Codec = Str(audio, "codec_name") ?? "unknown",
            };
            if (ai.SampleRate < 1000 || ai.Channels < 1) throw new MediaRejectedException($"'{info.Name}' has an unsupported audio stream.");
        }

        var duration = Rational.Zero;
        if (!isStill)
        {
            // Prefer the picture stream's own duration for video so clips never read past the last frame.
            var d = (hasVideo ? Dec(video, "duration") : Dec(audio, "duration")) ?? Dec(format, "duration");
            if (d is null or <= 0) throw new MediaRejectedException($"'{info.Name}' has no readable duration.");
            duration = Rational.FromDecimal(d.Value);
        }

        await VerifyDecodeAsync(path, info.Name, hasVideo, hasAudio, ct).ConfigureAwait(false);

        var kind = isStill ? MediaKind.Image : hasVideo ? MediaKind.Video : MediaKind.Audio;
        return new MediaAsset
        {
            Id = Ids.New("med"),
            Name = info.Name,
            Path = path,
            Kind = kind,
            Duration = duration,
            Video = vi,
            Audio = ai,
            FileSize = info.Length,
            Container = formatName,
        };
    }

    /// <summary>Decodes the first frame / first second so truncated or corrupt files fail at import, not at export.</summary>
    private async Task VerifyDecodeAsync(string path, string name, bool hasVideo, bool hasAudio, CancellationToken ct)
    {
        var args = new List<string> { "-hide_banner", "-v", "error", "-xerror", "-i", FfmpegTools.FileUrl(path) };
        if (hasVideo) args.AddRange(["-map", "0:v:0", "-frames:v", "1"]);
        if (hasAudio) args.AddRange(["-map", "0:a:0", "-t", "1"]);
        args.AddRange(["-f", "null", "-"]);
        var r = await ProcessRunner.RunAsync(tools.FfmpegPath, args, ct, TimeSpan.FromSeconds(60)).ConfigureAwait(false);
        if (r.ExitCode != 0) throw new MediaRejectedException($"'{name}' could not be decoded: {FirstLine(r.StdErrTail)}");
    }

    private static bool IsAttachedPicture(JsonElement s) =>
        s.TryGetProperty("disposition", out var d) && d.TryGetProperty("attached_pic", out var ap) && ap.ValueKind == JsonValueKind.Number && ap.GetInt32() == 1;

    private static int Rotation(JsonElement s)
    {
        if (s.TryGetProperty("side_data_list", out var sd) && sd.ValueKind == JsonValueKind.Array)
            foreach (var e in sd.EnumerateArray())
                if (e.TryGetProperty("rotation", out var rot) && rot.ValueKind == JsonValueKind.Number) return rot.GetInt32();
        return 0;
    }

    private static Rational? ParseRate(string? s) => Rational.TryParse(s, out var r) && r.IsPositive && r <= Rational.FromInt(1000) ? r : null;
    private static Rational? ParseRatio(string? s) => Rational.TryParse(s, out var r) && r.IsPositive ? r : null;

    private static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static long? Long(JsonElement e, string name)
    {
        if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(name, out var v)) return null;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n)) return n;
        if (v.ValueKind == JsonValueKind.String && long.TryParse(v.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out n)) return n;
        return null;
    }

    private static decimal? Dec(JsonElement e, string name)
    {
        var s = Str(e, name);
        return s is not null && decimal.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : null;
    }

    private static string FirstLine(string text) =>
        text.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0) ?? "unknown error";
}
