using Adenvo.Frame.Media.Ffmpeg;

namespace Adenvo.Frame.Tests;

/// <summary>
/// Generates small, real media files once per test run with FFmpeg's lavfi sources.
/// - ramp.mp4: 320x240 @30 fps, 3 s, lossless; luma of frame N is N*2+20 so frame identity is measurable; 440 Hz audio.
/// - sync.mp4: 320x240 @30 fps, 4 s; frames 60-62 are white and a 1 kHz beep starts at exactly 2.000 s.
/// - tone44k.wav: 44.1 kHz mono 2 s (mixed sample rate).
/// - still.png: 200x100 solid colour.
/// - truncated.mp4 / notmedia.mp4: corrupt inputs.
/// </summary>
public sealed class MediaFixture : IDisposable
{
    public FfmpegTools Tools { get; }
    public TempDir Dir { get; } = new();
    public string Ramp => Dir.File("ramp.mp4");
    public string Sync => Dir.File("sync.mp4");
    public string Tone => Dir.File("tone44k.wav");
    public string Still => Dir.File("still.png");
    public string Truncated => Dir.File("truncated.mp4");
    public string NotMedia => Dir.File("notmedia.mp4");

    public MediaFixture()
    {
        Tools = FfmpegTools.Locate();
        Gen("-f", "lavfi", "-i", "nullsrc=s=320x240:r=30:d=3,geq=lum='N*2+20':cb=128:cr=128",
            "-f", "lavfi", "-i", "sine=f=440:r=48000:d=3",
            "-c:v", "libx264", "-qp", "0", "-pix_fmt", "yuv420p", "-g", "15", "-c:a", "aac", "-t", "3", Ramp);
        Gen("-f", "lavfi", "-i", "color=c=black:s=320x240:r=30:d=4,drawbox=x=0:y=0:w=iw:h=ih:color=white:t=fill:enable='between(n,60,62)'",
            "-f", "lavfi", "-i", "aevalsrc='if(between(t,2,2.1),0.8*sin(2*PI*1000*t),0)':s=48000:d=4",
            "-c:v", "libx264", "-crf", "10", "-pix_fmt", "yuv420p", "-g", "30", "-c:a", "aac", "-b:a", "128k", "-t", "4", Sync); // FFmpeg 9.1 never finishes this mono beep at 192k.
        Gen("-f", "lavfi", "-i", "sine=f=330:r=44100:d=2", "-ac", "1", "-c:a", "pcm_s16le", Tone);
        Gen("-f", "lavfi", "-i", "color=c=0x3366cc:s=200x100:d=1", "-frames:v", "1", Still);
        var bytes = File.ReadAllBytes(Ramp);
        File.WriteAllBytes(Truncated, bytes[..Math.Min(3000, bytes.Length)]);
        File.WriteAllText(NotMedia, "this is not a video");
    }

    private void Gen(params string[] args)
    {
        var all = new List<string> { "-hide_banner", "-v", "error", "-y" };
        all.AddRange(args);
        var r = ProcessRunner.RunAsync(Tools.FfmpegPath, all, timeout: TimeSpan.FromMinutes(2)).GetAwaiter().GetResult();
        if (r.ExitCode != 0) throw new InvalidOperationException("Fixture generation failed: " + r.StdErrTail);
    }

    /// <summary>Mean luma (0-255) of every video frame, read from the decoded Y plane at 32x24.</summary>
    public List<double> FrameLumas(string file)
    {
        var r = ProcessRunner.RunAsync(Tools.FfmpegPath,
            ["-hide_banner", "-v", "error", "-i", FfmpegTools.FileUrl(file), "-map", "0:v:0", "-vf", "scale=32:24:flags=area", "-pix_fmt", "yuv420p", "-f", "rawvideo", "pipe:1"],
            timeout: TimeSpan.FromMinutes(2)).GetAwaiter().GetResult();
        Assert.Equal(0, r.ExitCode);
        // Raw limited-range Y plane (converting to "gray" would remap to full range).
        const int luma = 32 * 24, frame = luma * 3 / 2;
        return Enumerable.Range(0, r.StdOut.Length / frame).Select(i => r.StdOut.AsSpan(i * frame, luma).ToArray().Average(b => (double)b)).ToList();
    }

    /// <summary>Mono float samples of the first audio stream at the given rate.</summary>
    public float[] Samples(string file, int rate)
    {
        var r = ProcessRunner.RunAsync(Tools.FfmpegPath,
            ["-hide_banner", "-v", "error", "-i", FfmpegTools.FileUrl(file), "-map", "0:a:0", "-ac", "1", "-ar", rate.ToString(), "-f", "f32le", "pipe:1"],
            timeout: TimeSpan.FromMinutes(2)).GetAwaiter().GetResult();
        Assert.Equal(0, r.ExitCode);
        var samples = new float[r.StdOut.Length / 4];
        Buffer.BlockCopy(r.StdOut, 0, samples, 0, samples.Length * 4);
        return samples;
    }

    public void Dispose() => Dir.Dispose();
}

[CollectionDefinition("media")]
public class MediaCollection : ICollectionFixture<MediaFixture>;
