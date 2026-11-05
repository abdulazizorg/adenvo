using System.Collections.Concurrent;
using System.Globalization;
using Adenvo.Frame.Core.Model;
using Adenvo.Frame.Core.Time;
using Adenvo.Frame.Media.Ffmpeg;
using Adenvo.Frame.Media.Render;

namespace Adenvo.Frame.Media.Compose;

/// <summary>
/// Size of a clip's picture after it is fitted inside a canvas (aspect and pixel aspect preserved,
/// even dimensions, centred). Effects and transforms operate on this fitted picture.
/// </summary>
public readonly record struct FitSize(int Width, int Height)
{
    public static FitSize For(MediaAsset media, int canvasW, int canvasH)
    {
        var v = media.Video ?? throw new InvalidOperationException($"'{media.Name}' has no picture.");
        double w = v.Width * v.PixelAspect.ToDouble(), h = v.Height;
        if (Math.Abs(v.Rotation) % 180 == 90) (w, h) = (h, w);
        var scale = Math.Min(canvasW / w, canvasH / h);
        var fw = Math.Max(2, (int)(w * scale) & ~1);
        var fh = Math.Max(2, (int)(h * scale) & ~1);
        return new FitSize(Math.Min(fw, canvasW & ~1), Math.Min(fh, canvasH & ~1));
    }
}

/// <summary>
/// Decodes a clip's source frames at the sequence frame rate as fitted RGBA (full range).
/// Frame selection is identical for single frames and streams: seek to the source time of the first
/// needed frame, then <c>fps=…:round=near</c> on a zero-based timeline — the same rule export uses.
/// </summary>
public static class ClipDecoder
{
    public static List<string> Args(MediaAsset media, Sequence seq, Clip clip, long fromFrame, long frames, FitSize size)
    {
        var fps = seq.FrameRate;
        var rate = $"{fps.Num}/{fps.Den}";
        var args = new List<string> { "-hide_banner", "-v", "error", "-nostdin" };
        if (media.IsStill)
        {
            args.AddRange(["-i", FfmpegTools.FileUrl(media.Path)]);
            frames = 1;
        }
        else
        {
            var srcIn = clip.SourceFrameAt(fromFrame - clip.Start);
            // Read one frame more than needed (times the speed); -frames:v cuts at the exact count.
            var readFrames = (long)Math.Ceiling((frames + 1) * clip.Speed) + 1;
            args.AddRange(["-ss", RenderGraph.Sec(Timebase.FrameToSeconds(srcIn, fps)), "-t", RenderGraph.Sec(Timebase.FrameToSeconds(readFrames, fps)), "-i", FfmpegTools.FileUrl(media.Path)]);
        }
        var par = media.Video?.PixelAspect ?? new Rational(1, 1);
        var parFix = par == new Rational(1, 1) ? "" : $"scale=trunc(iw*{par.Num}/{par.Den}/2)*2:ih,";
        var vf = media.IsStill
            ? $"scale={size.Width}:{size.Height}:flags=bicubic:out_range=pc,format=rgba"
            : $"{SetPts(clip.Speed)},fps={rate}:round=near,{parFix}scale={size.Width}:{size.Height}:flags=bicubic:out_range=pc,format=rgba";
        args.AddRange(["-map", "0:v:0", "-vf", vf, "-frames:v", frames.ToString(CultureInfo.InvariantCulture), "-f", "rawvideo", "pipe:1"]);
        return args;
    }

    /// <summary>Restarts timestamps at zero and, for a speed other than 1, compresses or stretches them.</summary>
    internal static string SetPts(double speed) =>
        Math.Abs(speed - 1) < 1e-9 ? "setpts=PTS-STARTPTS" : $"setpts=(PTS-STARTPTS)/{speed.ToString("0.######", CultureInfo.InvariantCulture)}";

    /// <summary>Clip-relative frames that still have source behind them (outside, the edge frame is held).</summary>
    internal static (long Min, long Max) ValidRel(MediaAsset media, Sequence seq, Clip clip)
    {
        var max = Core.Commands.MediaRules.MaxSourceFrames(media, seq.FrameRate);
        return ((long)Math.Ceiling(-clip.SourceIn / clip.Speed - 1e-9), (long)Math.Floor((max - 1 - clip.SourceIn) / clip.Speed + 1e-9));
    }

    public static async Task<byte[]> FrameAsync(FfmpegTools tools, MediaAsset media, Sequence seq, Clip clip, long frame, FitSize size, CancellationToken ct)
    {
        if (!File.Exists(media.Path)) throw new MediaOfflineException(media);
        if (!media.IsStill && clip.HasRamp)
        {
            // Speed ramp: decode exactly the source frame the ramp reaches.
            var max = Core.Commands.MediaRules.MaxSourceFrames(media, seq.FrameRate);
            var src = Math.Clamp(clip.SourceFrameAt(frame - clip.Start), 0, Math.Max(0, max - 1));
            clip = clip with { Start = frame, SourceIn = src, Speed = 1, SpeedRamp = new AnimatedValue(1) };
        }
        else if (!media.IsStill)
        {
            // Inside a transition without spare source the first / last available frame is held.
            var (lo, hi) = ValidRel(media, seq, clip);
            frame = clip.Start + Math.Clamp(frame - clip.Start, lo, Math.Max(lo, hi));
        }
        var expected = (long)size.Width * size.Height * 4;
        var r = await ProcessRunner.RunAsync(tools.FfmpegPath, Args(media, seq, clip, frame, 1, size), ct, TimeSpan.FromSeconds(60), expected + 16).ConfigureAwait(false);
        if (r.ExitCode != 0 || r.StdOut.LongLength != expected)
            throw new RenderException($"Frame {frame} of '{media.Name}' could not be decoded (exit {r.ExitCode}, {r.StdOut.Length}/{expected} bytes): {r.StdErrTail}");
        return r.StdOut;
    }
}

/// <summary>
/// Sequential decode of one clip from a start frame, bounded to <see cref="Queue"/> frames in memory.
/// A short or failed source yields its last good frame (and records the error) instead of stalling the render.
/// </summary>
public sealed class ClipStream : IDisposable
{
    public const int Queue = 4;
    private readonly BlockingCollection<byte[]> _frames = new(Queue);
    private readonly CancellationTokenSource _cts = new();
    private readonly bool _still;
    private byte[]? _last;
    private long _next;
    private readonly long _decodeStart;
    private readonly bool _ramp;
    private readonly long _rampFrom;

    public Clip Clip { get; }
    public FitSize Size { get; }
    public string? Error { get; private set; }

    /// <param name="until">Exclusive sequence frame to decode to; beyond <c>clip.End</c> when a transition uses the handle.</param>
    public ClipStream(FfmpegTools tools, MediaAsset media, Sequence seq, Clip clip, long fromFrame, long until, FitSize size)
    {
        if (!File.Exists(media.Path)) throw new MediaOfflineException(media);
        Clip = clip;
        Size = size;
        _still = media.IsStill;
        var decodeClip = clip;
        long frames;
        if (!media.IsStill && clip.HasRamp)
        {
            // Speed ramp: decode the source range at its own rate and pick, for every sequence frame, the source frame
            // the ramp reaches (frames repeat when slow, are skipped when fast).
            var max = Core.Commands.MediaRules.MaxSourceFrames(media, seq.FrameRate);
            _rampFrom = Math.Clamp(clip.SourceFrameAt(fromFrame - clip.Start), 0, Math.Max(0, max - 1));
            var srcTo = Math.Clamp(clip.SourceFrameAt(until - clip.Start) + 1, _rampFrom + 1, Math.Max(_rampFrom + 1, max));
            decodeClip = clip with { Start = 0, SourceIn = _rampFrom, Speed = 1, SpeedRamp = new AnimatedValue(1) };
            _ramp = true;
            fromFrame = 0;
            frames = srcTo - _rampFrom;
        }
        else
        {
            // Frames before the source's first frame (a transition without head handle) hold the first frame.
            var before = media.IsStill ? 0 : Math.Max(0, ClipDecoder.ValidRel(media, seq, clip).Min - (fromFrame - clip.Start));
            fromFrame += before;
            frames = Math.Max(1, until - fromFrame);
        }
        _decodeStart = fromFrame;
        _next = fromFrame;
        var bytes = size.Width * size.Height * 4;
        var ct = _cts.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                var r = await ProcessRunner.RunAsync(tools.FfmpegPath, ClipDecoder.Args(media, seq, decodeClip, fromFrame, frames, size), ct, TimeSpan.FromHours(12), stdOutHandler: async (s, token) =>
                {
                    while (true)
                    {
                        var buf = new byte[bytes];
                        var read = 0;
                        while (read < bytes)
                        {
                            var n = await s.ReadAsync(buf.AsMemory(read), token).ConfigureAwait(false);
                            if (n == 0) return;
                            read += n;
                        }
                        _frames.Add(buf, token);
                    }
                }).ConfigureAwait(false);
                if (r.ExitCode != 0 && !ct.IsCancellationRequested) Error = $"'{media.Name}': {r.StdErrTail}";
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or TimeoutException or ToolNotFoundException) { Error = ex.Message; }
            finally { _frames.CompleteAdding(); }
        }, ct);
    }

    /// <summary>Returns the picture for a sequence frame; frames must be requested in increasing order.</summary>
    public byte[] Get(long frame, CancellationToken ct)
    {
        if (_still) return _last ??= _frames.Take(ct);
        if (_ramp) frame = Math.Max(0, Clip.SourceFrameAt(frame - Clip.Start) - _rampFrom); // index into the decoded source run
        if (frame < _decodeStart || _last is null && frame == _decodeStart)
        {
            if (_last is null)
            {
                if (!_frames.TryTake(out var first, Timeout.Infinite, ct)) throw new RenderException($"Clip '{Clip.Id}' produced no frames. {Error}");
                _last = first;
                _next = _decodeStart + 1;
            }
            return _last;
        }
        while (_next <= frame)
        {
            if (_frames.TryTake(out var f, Timeout.Infinite, ct)) _last = f;
            else if (_last is null) throw new RenderException($"Clip '{Clip.Id}' produced no frames. {Error}");
            _next++;
        }
        return _last!;
    }

    public void Dispose()
    {
        _cts.Cancel();
        // Unblock a producer waiting on a full queue.
        while (_frames.TryTake(out _)) { }
    }
}
