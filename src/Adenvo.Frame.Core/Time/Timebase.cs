using System.Globalization;

namespace Adenvo.Frame.Core.Time;

/// <summary>
/// Conversions between integer sequence frames, exact seconds and audio samples.
/// Sequence time is always an integer frame index at the sequence's rational frame rate.
/// Audio sample positions are derived per frame boundary with floor(), so the sample
/// count of a range is exact and cumulative error never exceeds one sample.
/// </summary>
public static class Timebase
{
    public static Rational FrameToSeconds(long frame, Rational fps) => Rational.FromInt(frame) / fps;

    public static long SecondsToFrameFloor(Rational seconds, Rational fps) => (seconds * fps).Floor();

    public static long SecondsToFrameCeiling(Rational seconds, Rational fps) => (seconds * fps).Ceiling();

    /// <summary>First audio sample of the given frame boundary.</summary>
    public static long FrameToSample(long frame, Rational fps, int sampleRate) =>
        (Rational.FromInt(frame) * Rational.FromInt(sampleRate) / fps).Floor();

    /// <summary>The frame whose sample range contains the given sample (inverse of <see cref="FrameToSample"/>).</summary>
    public static long SampleToFrame(long sample, Rational fps, int sampleRate)
    {
        var f = (Rational.FromInt(sample) * fps / Rational.FromInt(sampleRate)).Floor();
        while (FrameToSample(f + 1, fps, sampleRate) <= sample) f++;
        while (f > 0 && FrameToSample(f, fps, sampleRate) > sample) f--;
        return f;
    }

    public static long SampleCount(long startFrame, long endFrame, Rational fps, int sampleRate) =>
        FrameToSample(endFrame, fps, sampleRate) - FrameToSample(startFrame, fps, sampleRate);

    /// <summary>
    /// Non-drop-frame SMPTE-style timecode HH:MM:SS:FF using the nominal (rounded) frame rate.
    /// Drop-frame display for 29.97/59.94 is not implemented yet; the frame index stays exact.
    /// </summary>
    public static string ToTimecode(long frame, Rational fps)
    {
        var nominal = Math.Max(1, fps.Round());
        var sign = frame < 0 ? "-" : "";
        frame = Math.Abs(frame);
        var ff = frame % nominal;
        var totalSeconds = frame / nominal;
        var ss = totalSeconds % 60;
        var mm = totalSeconds / 60 % 60;
        var hh = totalSeconds / 3600;
        return string.Create(CultureInfo.InvariantCulture, $"{sign}{hh:00}:{mm:00}:{ss:00}:{ff:00}");
    }

    /// <summary>Parses HH:MM:SS:FF (non-drop) or a plain frame number.</summary>
    public static bool TryParseTimecode(string text, Rational fps, out long frame)
    {
        frame = 0;
        text = text.Trim();
        if (long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out frame)) return frame >= 0;
        var parts = text.Split(':', ';');
        if (parts.Length != 4) return false;
        var nums = new long[4];
        for (var i = 0; i < 4; i++)
            if (!long.TryParse(parts[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out nums[i]) || nums[i] < 0) return false;
        var nominal = Math.Max(1, fps.Round());
        if (nums[1] > 59 || nums[2] > 59 || nums[3] >= nominal) return false;
        frame = ((nums[0] * 60 + nums[1]) * 60 + nums[2]) * nominal + nums[3];
        return true;
    }

    public static string FormatSeconds(Rational seconds) =>
        seconds.ToDouble().ToString("0.###", CultureInfo.InvariantCulture) + " s";
}
