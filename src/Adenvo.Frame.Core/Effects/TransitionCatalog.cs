using Adenvo.Frame.Core.Model;

namespace Adenvo.Frame.Core.Effects;

public sealed record TransitionDef(string Type, string Label, string Description);

/// <summary>Built-in transitions. Every entry is implemented by the compositor and covered by a test.</summary>
public static class TransitionCatalog
{
    public static readonly IReadOnlyList<TransitionDef> All =
    [
        new("cross_dissolve", "Cross Dissolve", "Blends the outgoing picture into the incoming one."),
        new("dip_to_black", "Dip to Black", "Fades the outgoing picture to black, then the incoming one up from black."),
        new("dip_to_white", "Dip to White", "Fades through white."),
        new("wipe_left", "Wipe Left", "The incoming picture is revealed from right to left."),
        new("wipe_right", "Wipe Right", "The incoming picture is revealed from left to right."),
        new("wipe_up", "Wipe Up", "The incoming picture is revealed from bottom to top."),
        new("wipe_down", "Wipe Down", "The incoming picture is revealed from top to bottom."),
        new("push_left", "Push Left", "The incoming picture pushes the outgoing one out to the left."),
        new("push_right", "Push Right", "The incoming picture pushes the outgoing one out to the right."),
        new("slide_left", "Slide In (from right)", "The incoming picture slides in from the right over the outgoing one."),
        new("slide_right", "Slide In (from left)", "The incoming picture slides in from the left over the outgoing one."),
        new("zoom_dissolve", "Zoom Dissolve", "The outgoing picture pushes in while the incoming one settles from a zoom: a smooth, energetic blend."),
        new("blur_dissolve", "Blur Dissolve", "Both pictures blur through the change: a soft, dreamy cut."),
        new("spin", "Spin", "The outgoing picture spins away and shrinks; the incoming one spins in."),
    ];

    public static TransitionDef? Find(string type) => All.FirstOrDefault(d => d.Type == type);
}

/// <summary>Where a transition sits in sequence time and which source frames it needs.</summary>
public readonly record struct TransitionSpan(long Start, long End, Clip? From, Clip? To)
{
    public long Length => End - Start;
    /// <summary>Progress 0..1 at a frame (frame centre), before easing.</summary>
    public double Progress(long frame) => Math.Clamp((frame - Start + 0.5) / Length, 0, 1);
    public bool Contains(long frame) => frame >= Start && frame < End;
}

public static class TransitionRules
{
    public const long MaxDuration = 100_000;

    /// <summary>Computes the span, or returns an error message when the clips are not adjacent or lack handles.</summary>
    public static string? TrySpan(Project p, Track track, Transition t, out TransitionSpan span)
    {
        span = default;
        var from = t.FromClipId is null ? null : track.Clips.Find(c => c.Id == t.FromClipId);
        var to = t.ToClipId is null ? null : track.Clips.Find(c => c.Id == t.ToClipId);
        if (t.FromClipId is not null && from is null) return $"Clip '{t.FromClipId}' is not on track '{track.Name}'.";
        if (t.ToClipId is not null && to is null) return $"Clip '{t.ToClipId}' is not on track '{track.Name}'.";
        if (from is null && to is null) return "A transition needs at least one clip.";
        if (t.Duration < 1 || t.Duration > MaxDuration) return $"Transition duration must be 1..{MaxDuration} frames.";
        if (TransitionCatalog.Find(t.Type) is null) return $"Unknown transition type '{t.Type}'.";

        if (from is not null && to is not null)
        {
            if (from.End != to.Start) return "The clips are not adjacent (there is a gap or another clip between them).";
            var cut = from.End;
            var (s, e) = t.Alignment switch
            {
                TransitionAlignment.StartAtCut => (cut, cut + t.Duration),
                TransitionAlignment.EndAtCut => (cut - t.Duration, cut),
                _ => (cut - t.Duration / 2, cut - t.Duration / 2 + t.Duration),
            };
            var tail = e - cut;
            var head = cut - s;
            if (s < from.Start || e > to.End) return "The transition is longer than one of its clips.";
            // Missing source frames beyond a clip's ends are held (the last / first frame repeats), as in other
            // editors; HeldFrames reports how many so the UI can say so.
            span = new TransitionSpan(s, e, from, to);
            return null;
        }
        var clip = (from ?? to)!;
        if (t.Duration > clip.Length) return "A fade cannot be longer than its clip.";
        span = from is not null
            ? new TransitionSpan(from.End - t.Duration, from.End, from, null)
            : new TransitionSpan(to!.Start, to.Start + t.Duration, null, to);
        return null;
    }

    /// <summary>How many frames of a transition repeat a still frame because a clip has no spare source there (0 = none).</summary>
    public static long HeldFrames(Project p, Track track, Transition t)
    {
        if (TrySpan(p, track, t, out var span) is not null || span.From is null || span.To is null) return 0;
        var cut = span.From.End;
        var tail = Math.Max(0, span.End - cut - Handle(p, span.From, after: true, track));
        var head = Math.Max(0, cut - span.Start - Handle(p, span.To, after: false, track));
        return tail + head;
    }

    /// <summary>Source frames available beyond a clip's out point (after) or before its in point. Titles and stills are unlimited.</summary>
    public static long Handle(Project p, Clip clip, bool after, Track track)
    {
        if (clip.IsTitle) return long.MaxValue;
        var media = p.FindMedia(clip.MediaId);
        if (media is null) return 0;
        if (media.IsStill) return long.MaxValue;
        var seq = p.Sequences.First(s => s.Tracks.Contains(track));
        // Handles are measured at the clip's speed: at 2× each sequence frame uses two source frames.
        return after
            ? (long)Math.Floor(Math.Max(0, Commands.MediaRules.MaxSourceFrames(media, seq.FrameRate) - clip.SourceIn - clip.SourceLength) / clip.Speed)
            : (long)Math.Floor(clip.SourceIn / clip.Speed);
    }

    /// <summary>All valid spans of a track (invalid transitions are skipped; the validator reports them).</summary>
    public static IEnumerable<(Transition T, TransitionSpan Span)> Spans(Project p, Track track)
    {
        foreach (var t in track.Transitions)
            if (TrySpan(p, track, t, out var span) is null) yield return (t, span);
    }
}
