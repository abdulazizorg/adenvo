using System.Globalization;
using System.Text;
using Adenvo.Frame.Core.Model;
using Adenvo.Frame.Core.Time;
using Adenvo.Frame.Media.Ffmpeg;

namespace Adenvo.Frame.Media.Render;

/// <summary>
/// Builds the one FFmpeg audio graph used by playback and export (pictures come from
/// <see cref="Compose.Compositor"/>). Sharing it guarantees playback/export agreement on mixing.
///
/// Semantics:
/// - A muted audio track is silent.
/// - Audio is resampled to the sequence rate, converted to stereo, gain applied in dB, placed at
///   the exact sample of its start frame (floor(frame * rate / fps)) and summed without normalization.
/// </summary>
public sealed class RenderGraph
{
    public required IReadOnlyList<string> InputArgs { get; init; }
    public required string FilterGraph { get; init; }
    public string? AudioLabel { get; init; }
    public long StartFrame { get; init; }
    public long EndFrame { get; init; }
    public required Sequence Sequence { get; init; }
    public long FrameCount => EndFrame - StartFrame;
    public long SampleCount => Timebase.SampleCount(StartFrame, EndFrame, Sequence.FrameRate, Sequence.SampleRate);

    /// <summary>Builds the stereo mix of sequence frames [start, end) at the sequence sample rate.</summary>
    public static RenderGraph Build(Project project, Sequence seq, long start, long end)
    {
        if (start < 0 || end <= start) throw new ArgumentException($"Invalid render range {start}-{end}.");
        var fps = seq.FrameRate;
        var inputs = new List<string>();
        var g = new StringBuilder();
        var inputIndex = 0;
        string? aLabel = null;

        {
            var sr = seq.SampleRate;
            var total = Timebase.SampleCount(start, end, fps, sr);
            var rangeStartSample = Timebase.FrameToSample(start, fps, sr);
            g.Append(CultureInfo.InvariantCulture, $"anullsrc=r={sr}:cl=stereo,atrim=end_sample={total}[abase];\n");
            var labels = new List<string> { "abase" };
            var n = 0;
            // Solo: when any audio track is solo, only solo tracks are heard.
            foreach (var track in seq.Tracks.Where(t => t.Kind == TrackKind.Audio && seq.Plays(t)))
            {
                foreach (var clip in track.Clips)
                {
                    if (!Clamp(clip, start, end, out var s, out var e)) continue;
                    var media = project.FindMedia(clip.MediaId) ?? throw new InvalidOperationException($"Missing media for clip {clip.Id}.");
                    EnsureExists(media);
                    // Clip gain plus the track's volume (track mixer).
                    var db = clip.GainDb + track.VolumeDb;
                    var gain = db == 0 ? "" : $"volume={db.ToString("0.###", CultureInfo.InvariantCulture)}dB,";
                    // A constant speed is one piece; a speed ramp becomes short pieces, each stretched by its own
                    // average speed (pitch kept), so the sound follows the ramp like the picture does.
                    var piece = clip.HasRamp ? Math.Max(6, (e - s) / 48) : e - s;
                    for (var a = s; a < e; a += piece)
                    {
                        var b = Math.Min(e, a + piece);
                        var p0 = clip.SourcePosition(a - clip.Start);
                        var p1 = clip.SourcePosition(b - clip.Start);
                        var tempo = Math.Clamp((p1 - p0) / (b - a), Clip.MinSpeed, Clip.MaxSpeed);
                        // Source time (exact, not rounded to frames) so audio stays in sync with picture.
                        var srcSeconds = (clip.SourceIn + p0) / fps.ToDouble();
                        var samples = Timebase.SampleCount(a, b, fps, sr);
                        var delay = Timebase.FrameToSample(a, fps, sr) - rangeStartSample;
                        // Read a little more than needed; atrim cuts at the exact sample count.
                        var readSec = ((b - a + 1) * tempo / fps.ToDouble() + 0.05).ToString("0.######", CultureInfo.InvariantCulture);
                        inputs.AddRange(["-ss", srcSeconds.ToString("0.######", CultureInfo.InvariantCulture), "-t", readSec, "-i", FfmpegTools.FileUrl(media.Path)]);
                        g.Append(CultureInfo.InvariantCulture,
                            $"[{inputIndex}:a]aresample={sr},aformat=sample_fmts=fltp:channel_layouts=stereo,{Tempo(tempo)}asetpts=PTS-STARTPTS,atrim=end_sample={samples},{gain}adelay={delay}S:all=1[a{n}];\n");
                        labels.Add($"a{n}");
                        inputIndex++;
                        n++;
                    }
                }
            }
            var mixIn = string.Concat(labels.Select(l => $"[{l}]"));
            g.Append(CultureInfo.InvariantCulture, $"{mixIn}amix=inputs={labels.Count}:normalize=0:duration=first:dropout_transition=0,atrim=end_sample={total}[aout];\n");
            aLabel = "aout";
        }

        return new RenderGraph
        {
            InputArgs = inputs,
            FilterGraph = g.ToString().TrimEnd(';', '\n'),
            AudioLabel = aLabel,
            StartFrame = start,
            EndFrame = end,
            Sequence = seq,
        };
    }

    /// <summary>atempo stages (each 0.5..2, pitch kept) giving the clip's speed; empty at normal speed.</summary>
    public static string Tempo(double speed)
    {
        if (Math.Abs(speed - 1) < 1e-9) return "";
        var sb = new StringBuilder();
        var rest = speed;
        while (rest > 2) { sb.Append("atempo=2,"); rest /= 2; }
        while (rest < 0.5) { sb.Append("atempo=0.5,"); rest /= 0.5; }
        sb.Append(CultureInfo.InvariantCulture, $"atempo={rest:0.######},");
        return sb.ToString();
    }

    private static bool Clamp(Clip clip, long start, long end, out long s, out long e)
    {
        s = Math.Max(clip.Start, start);
        e = Math.Min(clip.End, end);
        return e > s;
    }

    private static void EnsureExists(MediaAsset m)
    {
        if (!File.Exists(m.Path)) throw new MediaOfflineException(m);
    }

    internal static string Sec(Rational seconds) => seconds.ToDouble().ToString("0.######", CultureInfo.InvariantCulture);
}

public sealed class MediaOfflineException(MediaAsset media) : Exception($"Media '{media.Name}' is offline ({media.Path}). Relink it before rendering.")
{
    public MediaAsset Media { get; } = media;
}
