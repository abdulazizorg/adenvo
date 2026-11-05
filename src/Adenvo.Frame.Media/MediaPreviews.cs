using System.Globalization;
using Adenvo.Frame.Core.Model;
using Adenvo.Frame.Media.Ffmpeg;

namespace Adenvo.Frame.Media;

/// <summary>Thumbnails and waveform peaks for the media bin and timeline. Streams decoded data; memory stays bounded.</summary>
public sealed class MediaPreviews(FfmpegTools tools)
{
    /// <summary>RGBA thumbnail fitted into width x height (letterboxed with black), from 10% into the clip.</summary>
    public async Task<byte[]> ThumbnailAsync(MediaAsset media, int width, int height, CancellationToken ct = default)
    {
        if (!media.HasVideo) throw new InvalidOperationException("Audio media has no thumbnail.");
        var at = media.IsStill ? 0 : media.Duration.ToDouble() * 0.1;
        var args = new List<string> { "-hide_banner", "-v", "error", "-nostdin" };
        if (at > 0) args.AddRange(["-ss", at.ToString("0.###", CultureInfo.InvariantCulture)]);
        args.AddRange(["-i", FfmpegTools.FileUrl(media.Path), "-frames:v", "1",
            "-vf", $"scale={width}:{height}:force_original_aspect_ratio=decrease,pad={width}:{height}:(ow-iw)/2:(oh-ih)/2:color=black,format=rgba",
            "-f", "rawvideo", "pipe:1"]);
        var expected = width * height * 4;
        var r = await ProcessRunner.RunAsync(tools.FfmpegPath, args, ct, TimeSpan.FromSeconds(30), expected + 16).ConfigureAwait(false);
        if (r.ExitCode != 0 || r.StdOut.Length != expected) throw new MediaRejectedException($"Thumbnail failed for '{media.Name}'.");
        return r.StdOut;
    }

    /// <summary>
    /// Evenly spaced RGBA thumbnails across the whole source for the timeline filmstrip, decoded in one
    /// streaming pass. Files longer than 5 minutes first try a keyframe-only pass (fast; tiles show the nearest
    /// keyframe) and fall back to a full low-resolution pass when the file has too few keyframes. A navigation
    /// aid, not frame-exact — the viewer is. Memory: count * width * height * 4 bytes.
    /// </summary>
    public async Task<byte[][]> FilmstripAsync(MediaAsset media, int count, int width, int height, CancellationToken ct = default)
    {
        if (!media.HasVideo) throw new InvalidOperationException("Audio media has no filmstrip.");
        if (media.IsStill) return [await ThumbnailAsync(media, width, height, ct).ConfigureAwait(false)];
        var duration = Math.Max(0.001, media.Duration.ToDouble());
        var frames = duration > 300 ? await StripPassAsync(media, count, width, height, keyframesOnly: true, ct).ConfigureAwait(false) : [];
        if (frames.Count < Math.Min(count, 2)) frames = await StripPassAsync(media, count, width, height, keyframesOnly: false, ct).ConfigureAwait(false);
        if (frames.Count == 0) throw new MediaRejectedException($"Filmstrip failed for '{media.Name}'.");
        // A pass can end before the last sample point; repeat the last tile.
        while (frames.Count < count) frames.Add(frames[^1]);
        return [.. frames];
    }

    private async Task<List<byte[]>> StripPassAsync(MediaAsset media, int count, int width, int height, bool keyframesOnly, CancellationToken ct)
    {
        var duration = Math.Max(0.001, media.Duration.ToDouble());
        var rate = (count / duration).ToString("0.######", CultureInfo.InvariantCulture);
        var frameBytes = width * height * 4;
        var frames = new List<byte[]>(count);
        var args = new List<string> { "-hide_banner", "-v", "error", "-nostdin", "-threads", "2" };
        if (keyframesOnly) args.AddRange(["-skip_frame", "nokey"]);
        args.AddRange(["-i", FfmpegTools.FileUrl(media.Path), "-map", "0:v:0",
             "-vf", $"fps={rate}:round=near,scale={width}:{height}:force_original_aspect_ratio=decrease,pad={width}:{height}:(ow-iw)/2:(oh-ih)/2:color=black,format=rgba",
             "-frames:v", count.ToString(CultureInfo.InvariantCulture), "-f", "rawvideo", "pipe:1"]);
        await ProcessRunner.RunAsync(tools.FfmpegPath, args,
            ct, TimeSpan.FromMinutes(10),
            stdOutHandler: async (s, token) =>
            {
                while (frames.Count < count)
                {
                    var buf = new byte[frameBytes];
                    var read = 0;
                    while (read < frameBytes)
                    {
                        var n = await s.ReadAsync(buf.AsMemory(read), token).ConfigureAwait(false);
                        if (n == 0) return;
                        read += n;
                    }
                    frames.Add(buf);
                }
            }).ConfigureAwait(false);
        return frames;
    }

    /// <summary>
    /// Peak absolute amplitude (0..1) per bucket over the whole file, mixed to mono at 8 kHz.
    /// Bucket count is fixed so the UI can scale it to any zoom level.
    /// </summary>
    public async Task<float[]> WaveformPeaksAsync(MediaAsset media, int buckets, CancellationToken ct = default)
    {
        if (!media.HasAudio) throw new InvalidOperationException("Media has no audio.");
        const int rate = 8000;
        var totalSamples = Math.Max(1, (long)(media.Duration.ToDouble() * rate));
        var perBucket = Math.Max(1, totalSamples / buckets);
        var peaks = new float[buckets];
        await ProcessRunner.RunAsync(tools.FfmpegPath,
            ["-hide_banner", "-v", "error", "-nostdin", "-i", FfmpegTools.FileUrl(media.Path), "-map", "0:a:0", "-ac", "1", "-ar", rate.ToString(CultureInfo.InvariantCulture), "-f", "s16le", "pipe:1"],
            ct, TimeSpan.FromMinutes(10),
            stdOutHandler: async (s, token) =>
            {
                var buf = new byte[65536];
                long index = 0;
                var carry = -1;
                int n;
                while ((n = await s.ReadAsync(buf, token).ConfigureAwait(false)) > 0)
                {
                    var i = 0;
                    if (carry >= 0) { Add((short)(carry | (buf[0] << 8))); i = 1; carry = -1; }
                    for (; i + 1 < n; i += 2) Add((short)(buf[i] | (buf[i + 1] << 8)));
                    if (i < n) carry = buf[i];
                }

                void Add(short sample)
                {
                    var b = (int)Math.Min(buckets - 1, index++ / perBucket);
                    var v = Math.Abs(sample / 32768f);
                    if (v > peaks[b]) peaks[b] = v;
                }
            }).ConfigureAwait(false);
        return peaks;
    }
}
