using Adenvo.Frame.Core.Effects;
using Adenvo.Frame.Core.Model;

namespace Adenvo.Frame.Media.Compose;

/// <summary>
/// How one clip contributes to a frame. Rel is the clip-relative frame (outside 0..Length-1 inside a
/// transition's handle). Mix multiplies opacity; ShiftX moves the layer by canvas widths (push); Reveal clips it
/// to a canvas rectangle in 0..1 coordinates (wipe); Overlay paints a colour over the frame after the layer (dip).
/// </summary>
/// Zoom and Rotate act about the frame centre; Blur is a Gaussian sigma as a fraction of the frame width.
public sealed record LayerPlan(Clip Clip, long Rel, double Mix = 1, double ShiftX = 0, (double X0, double Y0, double X1, double Y1)? Reveal = null, (uint Argb, double Alpha)? Overlay = null,
    double Zoom = 1, double Rotate = 0, double Blur = 0);

public static class FramePlanner
{
    /// <summary>Layers that contribute picture at a frame, bottom first, including both sides of active transitions.</summary>
    public static List<LayerPlan> Plan(Project project, Sequence seq, long frame)
    {
        var plans = new List<LayerPlan>();
        foreach (var track in seq.Tracks.Where(t => t.Kind == TrackKind.Video && seq.Plays(t)))
        {
            var hit = TransitionRules.Spans(project, track).FirstOrDefault(s => s.Span.Contains(frame));
            if (hit.T is null)
            {
                if (track.Clips.FirstOrDefault(c => c.Start <= frame && frame < c.End) is { } clip)
                    plans.Add(new LayerPlan(clip, frame - clip.Start));
                continue;
            }
            var (t, span) = hit;
            var p = AnimatedValue.Ease(t.Easing, span.Progress(frame));
            var a = span.From is { } from ? new LayerPlan(from, frame - from.Start) : null;
            var b = span.To is { } to ? new LayerPlan(to, frame - to.Start) : null;
            plans.AddRange(Apply(t.Type, p, a, b));
        }
        return plans;
    }

    private static IEnumerable<LayerPlan> Apply(string type, double p, LayerPlan? a, LayerPlan? b)
    {
        switch (type)
        {
            case "dip_to_black":
            case "dip_to_white":
            {
                var color = type == "dip_to_black" ? 0xFF000000u : 0xFFFFFFFFu;
                if (a is not null && b is not null)
                    yield return p < 0.5 ? a with { Overlay = (color, p * 2) } : b with { Overlay = (color, (1 - p) * 2) };
                else if (b is not null) yield return b with { Overlay = (color, 1 - p) };
                else yield return a! with { Overlay = (color, p) };
                break;
            }
            case "wipe_left":
            case "wipe_right":
            case "wipe_up":
            case "wipe_down":
            {
                (double, double, double, double) Rect(double q) => type switch
                {
                    "wipe_right" => (0, 0, q, 1),
                    "wipe_left" => (1 - q, 0, 1, 1),
                    "wipe_down" => (0, 0, 1, q),
                    _ => (0, 1 - q, 1, 1),
                };
                if (a is not null) yield return b is null ? a with { Reveal = Inverse(Rect(p)) } : a;
                if (b is not null) yield return b with { Reveal = Rect(p) };
                break;
            }
            case "push_left":
            case "push_right":
            {
                var dir = type == "push_left" ? -1 : 1;
                if (a is not null) yield return a with { ShiftX = dir * p };
                if (b is not null) yield return b with { ShiftX = -dir * (1 - p) };
                break;
            }
            case "slide_left":
            case "slide_right":
            {
                // The incoming shot slides in over the outgoing one, which stays still.
                var dir = type == "slide_left" ? 1 : -1;
                if (a is not null) yield return b is null ? a with { ShiftX = -dir * p } : a;
                if (b is not null) yield return b with { ShiftX = dir * (1 - p) };
                break;
            }
            case "zoom_dissolve":
                if (a is not null) yield return b is null ? a with { Zoom = 1 + 0.25 * p, Mix = 1 - p } : a with { Zoom = 1 + 0.25 * p };
                if (b is not null) yield return b with { Mix = p, Zoom = 1.25 - 0.25 * p };
                break;
            case "blur_dissolve":
                if (a is not null) yield return b is null ? a with { Blur = 0.025 * p, Mix = 1 - p } : a with { Blur = 0.025 * p };
                if (b is not null) yield return b with { Mix = p, Blur = 0.025 * (1 - p) };
                break;
            case "spin":
                if (a is not null) yield return a with { Rotate = 90 * p, Zoom = 1 - 0.6 * p, Mix = b is null ? 1 - p : 1 };
                if (b is not null) yield return b with { Rotate = -90 * (1 - p), Zoom = 0.4 + 0.6 * p, Mix = p };
                break;
            default: // cross_dissolve, and fades for one-sided transitions
                if (a is not null) yield return b is null ? a with { Mix = 1 - p } : a;
                if (b is not null) yield return b with { Mix = p };
                break;
        }
    }

    /// <summary>The part of the frame not yet wiped (for a one-sided wipe-out).</summary>
    private static (double, double, double, double) Inverse((double X0, double Y0, double X1, double Y1) r) =>
        r.X0 > 0 ? (0, 0, r.X0, 1) : r.X1 < 1 ? (r.X1, 0, 1, 1) : r.Y0 > 0 ? (0, 0, 1, r.Y0) : (0, r.Y1, 1, 1);

    /// <summary>Frames a clip is decoded for, including transition handles.</summary>
    public static (long Start, long End) Extent(Project project, Track track, Clip clip)
    {
        long s = clip.Start, e = clip.End;
        foreach (var (_, span) in TransitionRules.Spans(project, track))
        {
            if (span.From?.Id == clip.Id) e = Math.Max(e, span.End);
            if (span.To?.Id == clip.Id) s = Math.Min(s, span.Start);
        }
        return (s, e);
    }
}
