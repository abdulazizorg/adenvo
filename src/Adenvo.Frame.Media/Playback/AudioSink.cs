using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Adenvo.Frame.Media.Playback;

/// <summary>
/// Destination for interleaved stereo float samples during playback. It is also the playback clock:
/// <see cref="PlayedSamples"/> is the number of sample frames the listener has actually heard.
/// </summary>
public interface IAudioSink : IDisposable
{
    int SampleRate { get; }
    string Description { get; }
    /// <summary>Queues samples; blocks while the device buffer is full.</summary>
    void Write(ReadOnlySpan<float> stereo, CancellationToken ct);
    /// <summary>Queues any partially filled buffer (end of stream).</summary>
    void Flush(CancellationToken ct);
    /// <summary>Starts the clock. Samples written before this are pre-roll.</summary>
    void Start();
    long PlayedSamples { get; }
    long WrittenSamples { get; }
}

/// <summary>Silent sink paced by a stopwatch. Used when no audio device is available and in tests.</summary>
public sealed class ClockAudioSink(int sampleRate, double bufferSeconds = 0.25) : IAudioSink
{
    private readonly Stopwatch _clock = new();
    private long _written;

    public int SampleRate { get; } = sampleRate;
    public string Description => "no audio device (silent clock)";
    public long WrittenSamples => Interlocked.Read(ref _written);
    public long PlayedSamples => Math.Min(WrittenSamples, (long)(_clock.Elapsed.TotalSeconds * SampleRate));

    public void Write(ReadOnlySpan<float> stereo, CancellationToken ct)
    {
        while (_clock.IsRunning && WrittenSamples - PlayedSamples > SampleRate * bufferSeconds)
        {
            ct.ThrowIfCancellationRequested();
            Thread.Sleep(5);
        }
        Interlocked.Add(ref _written, stereo.Length / 2);
    }

    public void Flush(CancellationToken ct) { }
    public void Start() => _clock.Start();
    public void Dispose() => _clock.Stop();
}

/// <summary>
/// Windows audio output through the WinMM waveOut API (part of every Windows install, no extra dependency).
/// 16-bit stereo PCM, a ring of fixed buffers polled for completion; the clock comes from waveOutGetPosition.
/// </summary>
public sealed class WinMmAudioSink : IAudioSink
{
    private const int BufferCount = 6;
    private const uint WaveMapper = 0xFFFFFFFF;
    private const uint WhdrDone = 1;
    private const uint TimeSamples = 2;

    private readonly IntPtr _device;
    private readonly IntPtr[] _headers = new IntPtr[BufferCount];
    private readonly IntPtr[] _data = new IntPtr[BufferCount];
    private readonly bool[] _queued = new bool[BufferCount];
    private readonly int _bufferFrames;
    private readonly short[] _pending;
    private int _pendingFrames;
    private int _next;
    private long _written;
    private bool _started;
    private bool _disposed;
    private readonly int _flagsOffset = (int)Marshal.OffsetOf<WaveHdr>(nameof(WaveHdr.dwFlags));

    public int SampleRate { get; }
    public string Description => $"Windows audio (WinMM), {SampleRate} Hz stereo";
    public long WrittenSamples => Interlocked.Read(ref _written);

    private WinMmAudioSink(IntPtr device, int sampleRate)
    {
        _device = device;
        SampleRate = sampleRate;
        _bufferFrames = sampleRate / 25; // 40 ms per buffer, 240 ms queued at most
        _pending = new short[_bufferFrames * 2];
        for (var i = 0; i < BufferCount; i++)
        {
            _data[i] = Marshal.AllocHGlobal(_bufferFrames * 4);
            _headers[i] = Marshal.AllocHGlobal(Marshal.SizeOf<WaveHdr>());
            Marshal.StructureToPtr(new WaveHdr { lpData = _data[i], dwBufferLength = (uint)(_bufferFrames * 4) }, _headers[i], false);
            Check(waveOutPrepareHeader(_device, _headers[i], (uint)Marshal.SizeOf<WaveHdr>()), "prepare");
        }
    }

    /// <summary>Opens the default output device paused, or returns null when there is none.</summary>
    public static WinMmAudioSink? TryOpen(int sampleRate)
    {
        if (!OperatingSystem.IsWindows()) return null;
        var fmt = new WaveFormatEx { wFormatTag = 1, nChannels = 2, nSamplesPerSec = (uint)sampleRate, wBitsPerSample = 16, nBlockAlign = 4, nAvgBytesPerSec = (uint)sampleRate * 4 };
        try
        {
            if (waveOutOpen(out var dev, WaveMapper, ref fmt, IntPtr.Zero, IntPtr.Zero, 0) != 0) return null;
            waveOutPause(dev);
            return new WinMmAudioSink(dev, sampleRate);
        }
        catch (DllNotFoundException) { return null; }
    }

    public long PlayedSamples
    {
        get
        {
            if (_disposed) return WrittenSamples;
            var t = new MmTime { wType = TimeSamples };
            if (waveOutGetPosition(_device, ref t, (uint)Marshal.SizeOf<MmTime>()) != 0 || t.wType != TimeSamples) return 0;
            return Math.Min(t.sample, WrittenSamples);
        }
    }

    public void Write(ReadOnlySpan<float> stereo, CancellationToken ct)
    {
        var i = 0;
        while (i < stereo.Length)
        {
            var take = Math.Min(stereo.Length - i, (_bufferFrames - _pendingFrames) * 2);
            for (var k = 0; k < take; k++)
            {
                var v = stereo[i + k];
                _pending[_pendingFrames * 2 + k] = (short)Math.Round(Math.Clamp(v, -1f, 1f) * 32767f);
            }
            _pendingFrames += take / 2;
            i += take;
            if (_pendingFrames == _bufferFrames) Submit(ct);
        }
    }

    public void Flush(CancellationToken ct)
    {
        if (_pendingFrames > 0) Submit(ct);
    }

    private void Submit(CancellationToken ct)
    {
        var slot = _next;
        while (_queued[slot] && (Marshal.ReadInt32(_headers[slot], _flagsOffset) & WhdrDone) == 0)
        {
            ct.ThrowIfCancellationRequested();
            Thread.Sleep(3);
        }
        Marshal.Copy(_pending, 0, _data[slot], _pendingFrames * 2);
        Marshal.WriteInt32(_headers[slot], (int)Marshal.OffsetOf<WaveHdr>(nameof(WaveHdr.dwBufferLength)), _pendingFrames * 4);
        Marshal.WriteInt32(_headers[slot], _flagsOffset, Marshal.ReadInt32(_headers[slot], _flagsOffset) & ~(int)WhdrDone);
        Check(waveOutWrite(_device, _headers[slot], (uint)Marshal.SizeOf<WaveHdr>()), "write");
        _queued[slot] = true;
        Interlocked.Add(ref _written, _pendingFrames);
        _pendingFrames = 0;
        _next = (slot + 1) % BufferCount;
    }

    public void Start()
    {
        if (_started) return;
        _started = true;
        waveOutRestart(_device);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        waveOutReset(_device);
        for (var i = 0; i < BufferCount; i++)
        {
            waveOutUnprepareHeader(_device, _headers[i], (uint)Marshal.SizeOf<WaveHdr>());
            Marshal.FreeHGlobal(_headers[i]);
            Marshal.FreeHGlobal(_data[i]);
        }
        waveOutClose(_device);
    }

    private static void Check(int result, string op)
    {
        if (result != 0) throw new IOException($"Audio device error during {op} (MMRESULT {result}).");
    }

    [StructLayout(LayoutKind.Sequential, Pack = 2)]
    private struct WaveFormatEx
    {
        public ushort wFormatTag;
        public ushort nChannels;
        public uint nSamplesPerSec;
        public uint nAvgBytesPerSec;
        public ushort nBlockAlign;
        public ushort wBitsPerSample;
        public ushort cbSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WaveHdr
    {
        public IntPtr lpData;
        public uint dwBufferLength;
        public uint dwBytesRecorded;
        public IntPtr dwUser;
        public uint dwFlags;
        public uint dwLoops;
        public IntPtr lpNext;
        public IntPtr reserved;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct MmTime
    {
        [FieldOffset(0)] public uint wType;
        [FieldOffset(4)] public uint sample;
        [FieldOffset(8)] public uint pad;
    }

    [DllImport("winmm.dll")] private static extern int waveOutOpen(out IntPtr hwo, uint device, ref WaveFormatEx fmt, IntPtr callback, IntPtr instance, uint flags);
    [DllImport("winmm.dll")] private static extern int waveOutPrepareHeader(IntPtr hwo, IntPtr hdr, uint size);
    [DllImport("winmm.dll")] private static extern int waveOutUnprepareHeader(IntPtr hwo, IntPtr hdr, uint size);
    [DllImport("winmm.dll")] private static extern int waveOutWrite(IntPtr hwo, IntPtr hdr, uint size);
    [DllImport("winmm.dll")] private static extern int waveOutPause(IntPtr hwo);
    [DllImport("winmm.dll")] private static extern int waveOutRestart(IntPtr hwo);
    [DllImport("winmm.dll")] private static extern int waveOutReset(IntPtr hwo);
    [DllImport("winmm.dll")] private static extern int waveOutClose(IntPtr hwo);
    [DllImport("winmm.dll")] private static extern int waveOutGetPosition(IntPtr hwo, ref MmTime time, uint size);
}
