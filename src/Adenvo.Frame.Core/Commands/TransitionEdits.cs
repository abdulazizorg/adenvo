using Adenvo.Frame.Core.Effects;
using Adenvo.Frame.Core.Model;
using static Adenvo.Frame.Core.Commands.ErrorCodes;

namespace Adenvo.Frame.Core.Commands;

internal static class TransitionEdits
{
    public static Project Add(Project p, AddTransition c, ApplyContext ctx)
    {
        var (seq, track, clip) = CommandApplier.RequireClip(p, c.ClipId);
        if (track.Kind != TrackKind.Video) throw new EditException(KindMismatch, "Transitions apply to video tracks.", clip.Id);
        CommandApplier.EnsureUnlocked(track);
        var neighbour = c.Edge == ClipEdge.End
            ? track.Clips.Find(o => o.Start == clip.End)
            : track.Clips.Find(o => o.End == clip.Start);
        var t = new Transition
        {
            Id = Ids.New("trn"),
            Type = c.TransitionType,
            Duration = c.Duration,
            Alignment = c.Alignment,
            FromClipId = c.Edge == ClipEdge.End ? clip.Id : neighbour?.Id,
            ToClipId = c.Edge == ClipEdge.Start ? clip.Id : neighbour?.Id,
        };
        if (neighbour is null) t = t with { Alignment = TransitionAlignment.Center };
        var clash = track.Transitions.Find(x => x.FromClipId == t.FromClipId && x.ToClipId == t.ToClipId);
        if (clash is not null) throw new EditException(InvalidArgument, "This edit point already has a transition. Change or remove it instead.", clash.Id);
        if (TransitionRules.TrySpan(p, track, t, out var span) is { } problem) throw new EditException(InvalidArgument, problem, clip.Id);
        if (TransitionRules.Spans(p, track).Any(s => s.Span.Start < span.End && span.Start < s.Span.End))
            throw new EditException(Overlap, "The transition would overlap another transition on this track.", clip.Id);
        ctx.Created.Add(t.Id);
        return CommandApplier.ReplaceSequence(p, seq with { Tracks = seq.Tracks.Replace(track, track with { Transitions = track.Transitions.Add(t) }) });
    }

    public static Project Set(Project p, SetTransition c, ApplyContext ctx)
    {
        var (seq, track, t) = Require(p, c.TransitionId);
        CommandApplier.EnsureUnlocked(track);
        var next = t with
        {
            Type = c.TransitionType ?? t.Type,
            Duration = c.Duration ?? t.Duration,
            Alignment = c.Alignment ?? t.Alignment,
            Easing = c.Easing ?? t.Easing,
        };
        if (TransitionRules.TrySpan(p, track, next, out var span) is { } problem) throw new EditException(InvalidArgument, problem, t.Id);
        if (TransitionRules.Spans(p, track).Any(s => s.T.Id != t.Id && s.Span.Start < span.End && span.Start < s.Span.End))
            throw new EditException(Overlap, "The transition would overlap another transition on this track.", t.Id);
        ctx.Changed.Add(t.Id);
        return CommandApplier.ReplaceSequence(p, seq with { Tracks = seq.Tracks.Replace(track, track with { Transitions = track.Transitions.Replace(t, next) }) });
    }

    public static Project Remove(Project p, RemoveTransition c, ApplyContext ctx)
    {
        var (seq, track, t) = Require(p, c.TransitionId);
        CommandApplier.EnsureUnlocked(track);
        ctx.Changed.Add(t.Id);
        return CommandApplier.ReplaceSequence(p, seq with { Tracks = seq.Tracks.Replace(track, track with { Transitions = track.Transitions.Remove(t) }) });
    }

    private static (Sequence, Track, Transition) Require(Project p, string id)
    {
        foreach (var s in p.Sequences)
            foreach (var tr in s.Tracks)
                if (tr.Transitions.Find(x => x.Id == id) is { } t) return (s, tr, t);
        throw new EditException(NotFound, $"Transition '{id}' not found.", id);
    }

    /// <summary>
    /// After other edits (move, trim, delete, ripple), removes transitions whose clips are no longer adjacent,
    /// lack handles or now overlap another transition, and says so in <paramref name="notes"/>.
    /// </summary>
    public static Project Prune(Project p, List<string> notes)
    {
        var result = p;
        foreach (var seq in p.Sequences)
            foreach (var track in seq.Tracks.Where(t => t.Transitions.Count > 0))
            {
                var keep = new List<Transition>();
                var spans = new List<TransitionSpan>();
                foreach (var t in track.Transitions)
                {
                    var problem = TransitionRules.TrySpan(p, track, t, out var span);
                    if (problem is null && spans.Any(s => s.Start < span.End && span.Start < s.End)) problem = "it overlaps another transition";
                    if (problem is null) { keep.Add(t); spans.Add(span); continue; }
                    notes.Add($"Removed {TransitionCatalog.Find(t.Type)?.Label ?? t.Type} on {track.Name}: {problem}");
                }
                if (keep.Count == track.Transitions.Count) continue;
                var current = result.Sequences.First(s => s.Id == seq.Id);
                var currentTrack = current.FindTrack(track.Id)!;
                result = CommandApplier.ReplaceSequence(result, current with { Tracks = current.Tracks.Replace(currentTrack, currentTrack with { Transitions = [.. keep] }) });
            }
        return result;
    }
}
