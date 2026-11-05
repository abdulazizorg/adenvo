using Adenvo.Frame.Media.Audio;
using Adenvo.Frame.Media.Playback;
using Avalonia.Threading;

namespace Adenvo.Frame.App.Controls;

/// <summary>
/// Preview player for one sound: play, pause (keeps the position), stop (back to start), seek and volume.
/// Audio goes to the default device through WinMM; the position comes from the device clock, so the time shown is
/// what is actually heard. Volume applies to audio fed after the change (≈0.25 s device buffer).
/// </summary>
public sealed class SoundPlayer : IDisposable
{
    private float[] _samples = [];
    private CancellationTokenSource? _cts;
    private IAudioSink? _sink;
    private long _startFrame;
    private long _pausedAt;

    public string? SoundId { get; private set; }
    public bool IsPlaying { get; private set; }
    public double Volume { get; set; } = 0.8;
    public double DurationSeconds => _samples.Length / 2.0 / SfxLibrary.Rate;

    /// <summary>Current position in seconds (device clock while playing).</summary>
    public double PositionSeconds => (IsPlaying && _sink is { } s ? _startFrame + Math.Min(s.PlayedSamples, s.WrittenSamples) : _pausedAt) / (double)SfxLibrary.Rate;

    /// <summary>Raised on the UI thread when playback stops by itself or fails (message or null).</summary>
    public event Action<string?>? Stopped;

    public void Load(SfxDef def)
    {
        if (SoundId == def.Id) return;
        Stop();
        _samples = SfxLibrary.Render(def);
        SoundId = def.Id;
    }

    public void Play()
    {
        if (IsPlaying || _samples.Length == 0) return;
        if (_pausedAt >= _samples.Length / 2) _pausedAt = 0;
        var sink = WinMmAudioSink.TryOpen(SfxLibrary.Rate);
        if (sink is null) { Stopped?.Invoke("No audio output device is available for preview."); return; }
        _sink = sink;
        _startFrame = _pausedAt;
        IsPlaying = true;
        var cts = _cts = new CancellationTokenSource();
        var samples = _samples;
        var from = (int)_startFrame * 2;
        _ = Task.Run(() =>
        {
            string? error = null;
            try
            {
                var chunk = SfxLibrary.Rate / 20 * 2;
                var buffer = new float[chunk];
                var pos = from;
                var started = false;
                while (pos < samples.Length && !cts.IsCancellationRequested)
                {
                    var n = Math.Min(chunk, samples.Length - pos);
                    var v = (float)Volume;
                    for (var i = 0; i < n; i++) buffer[i] = samples[pos + i] * v;
                    sink.Write(buffer.AsSpan(0, n), cts.Token);
                    pos += n;
                    if (!started && sink.WrittenSamples > SfxLibrary.Rate / 20) { sink.Start(); started = true; }
                }
                sink.Flush(cts.Token);
                sink.Start();
                while (!cts.IsCancellationRequested && sink.PlayedSamples < sink.WrittenSamples) Thread.Sleep(10);
            }
            catch (OperationCanceledException) { }
            catch (IOException ex) { error = ex.Message; }
            finally { sink.Dispose(); } // the device is released by the thread that feeds it
            if (cts.IsCancellationRequested) return;
            Dispatcher.UIThread.Post(() =>
            {
                if (_cts != cts) return;
                Halt(0);
                Stopped?.Invoke(error);
            });
        });
    }

    /// <summary>Pauses at the audible position.</summary>
    public void Pause()
    {
        if (!IsPlaying) return;
        Halt((long)(PositionSeconds * SfxLibrary.Rate));
    }

    public void Stop() => Halt(0);

    public void Seek(double seconds)
    {
        var playing = IsPlaying;
        Halt((long)(Math.Clamp(seconds, 0, DurationSeconds) * SfxLibrary.Rate));
        if (playing) Play();
    }

    private void Halt(long at)
    {
        _cts?.Cancel(); // the feeding thread disposes the device
        _cts = null;
        _sink = null;
        IsPlaying = false;
        _pausedAt = Math.Clamp(at, 0, _samples.Length / 2);
    }

    public void Dispose() => Stop();
}
