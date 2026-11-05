using System.Collections.Concurrent;
using Adenvo.Frame.Core.Model;
using Adenvo.Frame.Core.Time;
using Adenvo.Frame.Media.Ffmpeg;
using Adenvo.Frame.Media.Compose;
using Adenvo.Frame.Media.Render;

namespace Adenvo.Frame.Media.Playback;

public sealed record PlaybackStats(long Presented, long Dropped, string AudioOutput);

/// <summary>
/// Real-time playback of a sequence range. Pictures come from the shared <see cref="Compositor"/> at preview
/// size (geometry and effects scale with the canvas, so they match export); the mix comes from the shared
/// audio <see cref="RenderGraph"/>. The audio sink is the master clock and late pictures are dropped, so
/// sound never drifts from the picture. At most <see cref="FrameQueue"/> composited frames are held.
/// </summary>
public sealed class PlaybackSession : IDisposable
{
    public const int FrameQueue = 8;

    private readonly FfmpegTools _tools;
    private readonly CancellationTokenSource _cts = new();
    private readonly BlockingCollection<RenderedFrame> _frames = new(FrameQueue);
    private readonly IAudioSink _audio;
    private readonly Sequence _seq;
    private readonly long _start;
    private readonly long _end;
    private long _presented;
    private long _dropped;
    private long _current;

    /// <summary>Raised on a worker thread for each frame that is due.</summary>
    public event Action<RenderedFrame>? FramePresented;
    /// <summary>Raised once when playback stops by itself: reached the end (null) or failed (message).</summary>
    public event Action<string?>? Finished;

    public long CurrentFrame => Interlocked.Read(ref _current);
    public PlaybackStats Stats => new(Interlocked.Read(ref _presented), Interlocked.Read(ref _dropped), _audio.Description);

    private PlaybackSession(FfmpegTools tools, Sequence seq, long start, long end, IAudioSink audio)
    {
        _tools = tools;
        _seq = seq;
        _start = start;
        _end = end;
        _audio = audio;
        _current = start;
    }

    /// <summary>Starts playing [start, end). The audio sink must use the sequence sample rate; it is owned by the session.</summary>
    public static PlaybackSession Start(FfmpegTools tools, Project project, Sequence seq, long start, long end, int width, int height, IAudioSink audio)
    {
        if (audio.SampleRate != seq.SampleRate) throw new ArgumentException("Audio sink rate must match the sequence sample rate.");
        if (start < 0 || end <= start) throw new ArgumentException($"Invalid playback range {start}-{end}.");
        width = Math.Max(2, width & ~1);
        height = Math.Max(2, height & ~1);
        var sound = RenderGraph.Build(project, seq, start, end);
        var s = new PlaybackSession(tools, seq, start, end, audio);
        s.Run(new FrameStream(tools, project, seq, start, end, width, height), sound);
        return s;
    }

    private void Run(FrameStream video, RenderGraph sound)
    {
        var ct = _cts.Token;
        var videoTask = Task.Run(() => ReadVideo(video, ct), ct);
        var audioTask = Task.Run(() => ReadAudioAsync(sound, ct), ct);
        _ = Task.Run(async () =>
        {
            string? error = null;
            try
            {
                await PresentAsync(ct).ConfigureAwait(false);
                await Task.WhenAll(videoTask, audioTask).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
            catch (Exception ex) when (ex is RenderException or IOException or TimeoutException or InvalidOperationException or ToolNotFoundException)
            {
                error = ex.Message;
            }
            if (!ct.IsCancellationRequested) Finished?.Invoke(error);
        });
        // Surface reader failures promptly instead of waiting for the presenter.
        _ = videoTask.ContinueWith(t => { if (t.IsFaulted) _frames.CompleteAdding(); }, TaskScheduler.Default);
    }

    private void ReadVideo(FrameStream frames, CancellationToken ct)
    {
        try
        {
            while (frames.Next(ct) is { } f) _frames.Add(f, ct);
        }
        finally
        {
            frames.Dispose();
            _frames.CompleteAdding();
        }
    }
    private async Task ReadAudioAsync(RenderGraph g, CancellationToken ct)
    {
        var script = await WriteScriptAsync(g, ct).ConfigureAwait(false);
        try
        {
            var args = new List<string> { "-hide_banner", "-v", "error", "-nostdin" };
            args.AddRange(g.InputArgs);
            args.AddRange(["-/filter_complex", script, "-map", $"[{g.AudioLabel}]", "-f", "f32le", "-ac", "2", "pipe:1"]);
            var r = await ProcessRunner.RunAsync(_tools.FfmpegPath, args, ct, TimeSpan.FromHours(12), stdOutHandler: async (stream, token) =>
            {
                var bytes = new byte[8192];
                var carry = 0;
                int n;
                while ((n = await stream.ReadAsync(bytes.AsMemory(carry), token).ConfigureAwait(false)) > 0)
                {
                    var total = carry + n;
                    var usable = total - total % 8; // whole stereo float frames
                    _audio.Write(System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float>(bytes.AsSpan(0, usable)), token);
                    carry = total - usable;
                    if (carry > 0) Buffer.BlockCopy(bytes, usable, bytes, 0, carry);
                }
                _audio.Flush(token);
            }).ConfigureAwait(false);
            if (!ct.IsCancellationRequested && r.ExitCode != 0)
                throw new RenderException($"Playback audio failed: {r.StdErrTail}");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
    }

    private async Task PresentAsync(CancellationToken ct)
    {
        var fps = _seq.FrameRate;
        var sr = _audio.SampleRate;
        // Pre-roll: wait for the first picture (and some queued audio) before the clock starts.
        RenderedFrame? first = null;
        while (first is null && !_frames.IsCompleted)
            _frames.TryTake(out first, 50, ct);
        if (first is null) return;
        var preroll = DateTime.UtcNow.AddSeconds(2);
        while (_audio.WrittenSamples < sr / 10 && DateTime.UtcNow < preroll) await Task.Delay(5, ct).ConfigureAwait(false);
        _audio.Start();
        var rangeStartSample = Timebase.FrameToSample(_start, fps, sr);

        var next = first;
        while (next is not null)
        {
            ct.ThrowIfCancellationRequested();
            // Sequence frame currently audible, from the audio clock.
            var due = Timebase.SampleToFrame(rangeStartSample + _audio.PlayedSamples, fps, sr);
            if (next.Frame < due && _frames.Count > 0)
            {
                Interlocked.Increment(ref _dropped); // late and a newer one is ready: skip it
            }
            else
            {
                while (Timebase.SampleToFrame(rangeStartSample + _audio.PlayedSamples, fps, sr) < next.Frame)
                {
                    ct.ThrowIfCancellationRequested();
                    await Task.Delay(2, ct).ConfigureAwait(false);
                }
                Interlocked.Exchange(ref _current, next.Frame);
                Interlocked.Increment(ref _presented);
                FramePresented?.Invoke(next);
            }
            next = null;
            while (next is null && !_frames.IsCompleted)
                _frames.TryTake(out next, 50, ct);
        }
        // Let the remaining audio play out.
        while (_audio.PlayedSamples < _audio.WrittenSamples && !ct.IsCancellationRequested)
            await Task.Delay(10, ct).ConfigureAwait(false);
        Interlocked.Exchange(ref _current, Math.Max(_start, _end - 1));
    }

    private static async Task<string> WriteScriptAsync(RenderGraph g, CancellationToken ct)
    {
        var script = Path.Combine(Path.GetTempPath(), $"adenvo-play-{Guid.NewGuid():N}.fg");
        await File.WriteAllTextAsync(script, g.FilterGraph, ct).ConfigureAwait(false);
        return script;
    }

    public void Dispose()
    {
        _cts.Cancel();
        _audio.Dispose();
    }
}
