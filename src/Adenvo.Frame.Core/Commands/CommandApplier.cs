using System.Collections.Immutable;
using Adenvo.Frame.Core.Model;
using Adenvo.Frame.Core.Time;
using static Adenvo.Frame.Core.Commands.ErrorCodes;

namespace Adenvo.Frame.Core.Commands;

/// <summary>Public value ranges for clip properties (used by UI controls and validation).</summary>
public static class ClipLimits
{
    public const double MinGainDb = -60, MaxGainDb = 24;
}

internal sealed class ApplyContext
{
    public List<string> Created { get; } = [];
    public HashSet<string> Changed { get; } = [];
}

/// <summary>Pure functions that turn (project, command) into a new project or throw <see cref="EditException"/>.</summary>
internal static class CommandApplier
{
    public const double MinGainDb = ClipLimits.MinGainDb, MaxGainDb = ClipLimits.MaxGainDb;
    public const int DefaultStillSeconds = 5;

    public static Project Apply(Project p, EditCommand command, ApplyContext ctx) => command switch
    {
        RenameProject c => Rename(p, c, ctx),
        AddMedia c => AddMediaAsset(p, c, ctx),
        RemoveMedia c => RemoveMediaAsset(p, c, ctx),
        RelinkMedia c => Relink(p, c, ctx),
        SetSequenceFormat c => SetFormat(p, c, ctx),
        AddTrack c => AddTrackTo(p, c, ctx),
        SetTrackState c => SetTrack(p, c, ctx),
        PlaceMedia c => Place(p, c, ctx),
        MoveClip c => Move(p, c, ctx),
        TrimClip c => Trim(p, c, ctx),
        SplitClip c => Split(p, c, ctx),
        DeleteClip c => Delete(p, c, ctx),
        SetClipProperties c => SetProperties(p, c, ctx),
        AddTitle c => AddTitleClip(p, c, ctx),
        MoveClips c => MoveMany(p, c, ctx),
        DuplicateClips c => Duplicate(p, c, ctx),
        InsertClips c => Insert(p, c, ctx),
        SetClipSpeed c => SetSpeed(p, c, ctx),
        RemoveTrack c => RemoveTrackFrom(p, c, ctx),
        PasteEffects c => EffectEdits.Paste(p, c, ctx),
        LinkClips c => Link(p, c, ctx),
        UnlinkClips c => Unlink(p, c, ctx),
        AddTransition c => TransitionEdits.Add(p, c, ctx),
        SetTransition c => TransitionEdits.Set(p, c, ctx),
        RemoveTransition c => TransitionEdits.Remove(p, c, ctx),
        SetTitle c => SetTitleContent(p, c, ctx),
        AddEffect c => EffectEdits.Add(p, c, ctx),
        AddMask c => EffectEdits.AddMask(p, c, ctx),
        RemoveMask c => EffectEdits.RemoveMask(p, c, ctx),
        SetMask c => EffectEdits.SetMask(p, c, ctx),
        SetMaskPoints c => EffectEdits.SetMaskPoints(p, c, ctx),
        RemoveEffect c => EffectEdits.Remove(p, c, ctx),
        MoveEffect c => EffectEdits.Move(p, c, ctx),
        SetEffectEnabled c => EffectEdits.SetEnabled(p, c, ctx),
        SetParam c => EffectEdits.SetParam(p, c, ctx),
        SetKeyframe c => EffectEdits.SetKey(p, c, ctx),
        RemoveKeyframe c => EffectEdits.RemoveKey(p, c, ctx),
        ClearKeyframes c => EffectEdits.ClearKeys(p, c, ctx),
        _ => throw new EditException(InvalidArgument, $"Unknown command '{command.GetType().Name}'."),
    };

    private static Project Rename(Project p, RenameProject c, ApplyContext ctx)
    {
        var name = c.NewName?.Trim() ?? "";
        if (name.Length is 0 or > 200) throw new EditException(InvalidArgument, "Project name must be 1-200 characters.");
        ctx.Changed.Add(p.Id);
        return p with { Name = name };
    }

    private static Project AddMediaAsset(Project p, AddMedia c, ApplyContext ctx)
    {
        var a = c.Asset ?? throw new EditException(InvalidArgument, "Asset is required.");
        MediaRules.Validate(a);
        if (p.Media.Any(m => m.Id == a.Id)) throw new EditException(DuplicateId, $"Media id '{a.Id}' already exists.", a.Id);
        ctx.Created.Add(a.Id);
        return p with { Media = p.Media.Add(a) };
    }

    private static Project RemoveMediaAsset(Project p, RemoveMedia c, ApplyContext ctx)
    {
        var media = RequireMedia(p, c.MediaId);
        var user = p.Sequences.SelectMany(s => s.Tracks).SelectMany(t => t.Clips).FirstOrDefault(cl => cl.MediaId == media.Id);
        if (user is not null) throw new EditException(MediaInUse, $"Media '{media.Name}' is used by clip '{user.Id}'.", media.Id);
        ctx.Changed.Add(media.Id);
        return p with { Media = p.Media.Remove(media) };
    }

    private static Project Relink(Project p, RelinkMedia c, ApplyContext ctx)
    {
        var media = RequireMedia(p, c.MediaId);
        var replacement = (c.Replacement ?? throw new EditException(InvalidArgument, "Replacement is required.")) with { Id = media.Id, Name = media.Name };
        MediaRules.Validate(replacement);
        if (replacement.Kind != media.Kind)
            throw new EditException(KindMismatch, $"Replacement is {replacement.Kind}, expected {media.Kind}.", media.Id);
        if (media.HasAudio && !replacement.HasAudio)
            throw new EditException(KindMismatch, "Replacement has no audio stream but the original had one.", media.Id);
        foreach (var seq in p.Sequences)
            foreach (var clip in seq.Tracks.SelectMany(t => t.Clips).Where(cl => cl.MediaId == media.Id))
                if (clip.SourceIn + clip.SourceLength > MediaRules.MaxSourceFrames(replacement, seq.FrameRate))
                    throw new EditException(OutOfSourceRange, $"Replacement is too short for clip '{clip.Id}'.", clip.Id);
        ctx.Changed.Add(media.Id);
        return p with { Media = p.Media.Replace(media, replacement) };
    }

    private static Project SetFormat(Project p, SetSequenceFormat c, ApplyContext ctx)
    {
        var seq = RequireSequence(p, c.SequenceId);
        var timingChanges = (c.FrameRate is { } fr && fr != seq.FrameRate) || (c.SampleRate is { } sr && sr != seq.SampleRate);
        if (timingChanges && seq.Tracks.Any(t => t.Clips.Count > 0))
            throw new EditException(InvalidArgument, "Frame rate and sample rate can only change while the sequence is empty.", seq.Id);
        ctx.Changed.Add(seq.Id);
        // Range checks (even size, supported rates) are enforced by ProjectValidator after the transaction.
        return ReplaceSequence(p, seq with
        {
            Width = c.Width ?? seq.Width,
            Height = c.Height ?? seq.Height,
            FrameRate = c.FrameRate ?? seq.FrameRate,
            SampleRate = c.SampleRate ?? seq.SampleRate,
        });
    }

    private static Project AddTrackTo(Project p, AddTrack c, ApplyContext ctx)
    {
        var seq = RequireSequence(p, c.SequenceId);
        var count = seq.Tracks.Count(t => t.Kind == c.Kind);
        if (count >= 32) throw new EditException(InvalidArgument, "A sequence supports at most 32 tracks of each kind.");
        var name = string.IsNullOrWhiteSpace(c.TrackName) ? $"{(c.Kind == TrackKind.Video ? "V" : "A")}{count + 1}" : c.TrackName.Trim();
        var track = new Track { Id = Ids.New("trk"), Kind = c.Kind, Name = name };
        ctx.Created.Add(track.Id);
        return ReplaceSequence(p, seq with { Tracks = seq.Tracks.Add(track) });
    }

    private static Project RemoveTrackFrom(Project p, RemoveTrack c, ApplyContext ctx)
    {
        var (seq, track) = RequireTrack(p, c.TrackId);
        if (track.Clips.Count > 0) throw new EditException(InvalidArgument, $"Track '{track.Name}' still has clips; delete or move them first.", track.Id);
        if (seq.Tracks.Count(t => t.Kind == track.Kind) <= 1) throw new EditException(InvalidArgument, $"A sequence keeps at least one {track.Kind.ToString().ToLowerInvariant()} track.", track.Id);
        ctx.Changed.Add(track.Id);
        return ReplaceSequence(p, seq with { Tracks = seq.Tracks.Remove(track) });
    }

    private static Project SetTrack(Project p, SetTrackState c, ApplyContext ctx)
    {
        var (seq, track) = RequireTrack(p, c.TrackId);
        var name = c.TrackName?.Trim();
        if (name is not null && name.Length is 0 or > 40) throw new EditException(InvalidArgument, "Track names are 1–40 characters.", track.Id);
        if (c.VolumeDb is { } v && (track.Kind != TrackKind.Audio || !(v is >= Track.MinVolumeDb and <= Track.MaxVolumeDb)))
            throw new EditException(InvalidArgument, $"Track volume applies to audio tracks and must be {Track.MinVolumeDb}..+{Track.MaxVolumeDb} dB.", track.Id);
        var updated = track with { Muted = c.Muted ?? track.Muted, Locked = c.Locked ?? track.Locked, Solo = c.Solo ?? track.Solo, Name = name ?? track.Name, VolumeDb = c.VolumeDb is { } vol ? Math.Round(vol, 2) : track.VolumeDb };
        ctx.Changed.Add(track.Id);
        return ReplaceSequence(p, seq with { Tracks = seq.Tracks.Replace(track, updated) });
    }

    private static Project Place(Project p, PlaceMedia c, ApplyContext ctx)
    {
        var seq = RequireSequence(p, c.SequenceId);
        var media = RequireMedia(p, c.MediaId);
        if (c.VideoTrackId is null && c.AudioTrackId is null)
            throw new EditException(InvalidArgument, "Give a video track, an audio track, or both.");
        if (c.Start < 0) throw new EditException(InvalidArgument, "Start must be >= 0.");
        if (c.SourceIn < 0) throw new EditException(InvalidArgument, "SourceIn must be >= 0.");

        var maxFrames = MediaRules.MaxSourceFrames(media, seq.FrameRate);
        var length = c.Length ?? (media.IsStill ? (Rational.FromInt(DefaultStillSeconds) * seq.FrameRate).Round() : maxFrames - c.SourceIn);
        if (length < 1) throw new EditException(OutOfSourceRange, "Nothing left to place after the source in point.", media.Id);
        if (!media.IsStill && c.SourceIn + length > maxFrames)
            throw new EditException(OutOfSourceRange, $"Source has {maxFrames} frames at sequence rate; requested {c.SourceIn + length}.", media.Id);

        var wantVideo = c.VideoTrackId is not null;
        var wantAudio = c.AudioTrackId is not null;
        if (wantVideo && !media.HasVideo) throw new EditException(KindMismatch, $"'{media.Name}' has no picture.", media.Id);
        if (wantAudio && !media.HasAudio) throw new EditException(KindMismatch, $"'{media.Name}' has no audio.", media.Id);

        var linkId = wantVideo && wantAudio ? Ids.New("lnk") : null;
        foreach (var (trackId, kind) in new[] { (c.VideoTrackId, TrackKind.Video), (c.AudioTrackId, TrackKind.Audio) })
        {
            if (trackId is null) continue;
            var track = seq.FindTrack(trackId) ?? throw new EditException(NotFound, $"Track '{trackId}' not found.", trackId);
            if (track.Kind != kind) throw new EditException(KindMismatch, $"Track '{track.Name}' is not a {kind.ToString().ToLowerInvariant()} track.", track.Id);
            EnsureUnlocked(track);
            var clip = new Clip { Id = Ids.New("clp"), MediaId = media.Id, Start = c.Start, Length = length, SourceIn = c.SourceIn, LinkId = linkId };
            EnsureFree(track, clip.Start, clip.End, null);
            seq = seq with { Tracks = seq.Tracks.Replace(track, WithClips(track, track.Clips.Add(clip))) };
            ctx.Created.Add(clip.Id);
        }
        return ReplaceSequence(p, seq);
    }

    private static Project Move(Project p, MoveClip c, ApplyContext ctx)
    {
        var (seq, track, clip) = RequireClip(p, c.ClipId);
        var delta = c.NewStart - clip.Start;
        if (c.NewStart < 0) throw new EditException(InvalidArgument, "A clip cannot start before frame 0.", clip.Id);

        var group = LinkGroup(seq, clip);
        // Remove the whole group first so members can move past each other's old positions.
        foreach (var (t, cl) in group)
        {
            EnsureUnlocked(t);
            seq = RemoveClip(seq, t.Id, cl.Id);
        }
        foreach (var (t, cl) in group)
        {
            var destId = cl.Id == clip.Id && c.TargetTrackId is not null ? c.TargetTrackId : t.Id;
            var dest = seq.FindTrack(destId) ?? throw new EditException(NotFound, $"Track '{destId}' not found.", destId);
            if (dest.Kind != t.Kind) throw new EditException(KindMismatch, "Clips can only move to a track of the same kind.", dest.Id);
            EnsureUnlocked(dest);
            var moved = cl with { Start = cl.Start + delta };
            if (moved.Start < 0) throw new EditException(InvalidArgument, "A linked clip would start before frame 0.", cl.Id);
            EnsureFree(dest, moved.Start, moved.End, null);
            seq = seq with { Tracks = seq.Tracks.Replace(dest, WithClips(dest, dest.Clips.Add(moved))) };
            ctx.Changed.Add(cl.Id);
        }
        return ReplaceSequence(p, seq);
    }

    private static Project Trim(Project p, TrimClip c, ApplyContext ctx)
    {
        var (seq, _, clip) = RequireClip(p, c.ClipId);
        var delta = c.Edge == TrimEdge.Start ? c.Frame - clip.Start : c.Frame - clip.End;
        if (delta == 0) return p;
        foreach (var (t, cl) in LinkGroup(seq, clip))
        {
            EnsureUnlocked(t);
            var m = cl.IsTitle ? null : RequireMedia(p, cl.MediaId);
            var still = m is null || m.IsStill; // titles and stills have no source range
            Clip trimmed = c.Edge == TrimEdge.Start
                ? EffectEdits.ShiftKeys(cl, delta) with { Start = cl.Start + delta, Length = cl.Length - delta, SourceIn = still ? 0 : cl.SourceIn + (long)Math.Round(delta * cl.Speed) }
                : cl with { Length = cl.Length + delta };
            if (trimmed.Length < 1) throw new EditException(InvalidArgument, "A clip must stay at least one frame long.", cl.Id);
            if (trimmed.Start < 0) throw new EditException(InvalidArgument, "A clip cannot start before frame 0.", cl.Id);
            if (trimmed.SourceIn < 0) throw new EditException(OutOfSourceRange, "No more source media before the in point.", cl.Id);
            if (!still && trimmed.SourceIn + trimmed.SourceLength > MediaRules.MaxSourceFrames(m!, seq.FrameRate))
                throw new EditException(OutOfSourceRange, "No more source media after the out point.", cl.Id);
            var current = seq.FindTrack(t.Id)!;
            EnsureFree(current, trimmed.Start, trimmed.End, cl.Id);
            seq = seq with { Tracks = seq.Tracks.Replace(current, WithClips(current, current.Clips.Replace(current.Clips.Find(x => x.Id == cl.Id)!, trimmed))) };
            ctx.Changed.Add(cl.Id);
        }
        return ReplaceSequence(p, seq);
    }

    private static Project Split(Project p, SplitClip c, ApplyContext ctx)
    {
        var (seq, _, clip) = RequireClip(p, c.ClipId);
        var group = LinkGroup(seq, clip);
        var newLink = clip.LinkId is null ? null : Ids.New("lnk");
        foreach (var (t, cl) in group)
        {
            EnsureUnlocked(t);
            if (c.AtFrame <= cl.Start || c.AtFrame >= cl.End)
                throw new EditException(InvalidArgument, $"Split frame {c.AtFrame} is not inside clip '{cl.Id}' ({cl.Start}-{cl.End}).", cl.Id);
            var still = cl.IsTitle || RequireMedia(p, cl.MediaId).IsStill;
            var left = cl with { Length = c.AtFrame - cl.Start };
            var right = EffectEdits.ShiftKeys(cl, c.AtFrame - cl.Start) with
            {
                Id = Ids.New("clp"),
                Start = c.AtFrame,
                Length = cl.End - c.AtFrame,
                SourceIn = still ? 0 : cl.SourceFrameAt(c.AtFrame - cl.Start),
                LinkId = newLink,
            };
            var current = seq.FindTrack(t.Id)!;
            var clips = current.Clips.Replace(current.Clips.Find(x => x.Id == cl.Id)!, left).Add(right);
            // A transition at the clip's end now belongs to the right part.
            var transitions = current.Transitions.Select(x => x.FromClipId == cl.Id ? x with { FromClipId = right.Id } : x).ToImmutableList();
            seq = seq with { Tracks = seq.Tracks.Replace(current, WithClips(current, clips) with { Transitions = transitions }) };
            ctx.Changed.Add(cl.Id);
            ctx.Created.Add(right.Id);
        }
        return ReplaceSequence(p, seq);
    }

    private static Project Delete(Project p, DeleteClip c, ApplyContext ctx)
    {
        var (seq, _, clip) = RequireClip(p, c.ClipId);
        var group = LinkGroup(seq, clip);
        foreach (var (t, cl) in group)
        {
            EnsureUnlocked(t);
            seq = RemoveClip(seq, t.Id, cl.Id);
            ctx.Changed.Add(cl.Id);
        }
        if (c.Ripple)
        {
            var gapStart = group.Min(g => g.Clip.Start);
            var gapEnd = group.Max(g => g.Clip.End);
            var shift = gapEnd - gapStart;
            var affectedTracks = group.Select(g => g.Track.Id).ToHashSet();
            // Clips after the gap on affected tracks, plus their link partners so A/V sync is kept.
            var toShift = new HashSet<string>();
            foreach (var t in seq.Tracks.Where(t => affectedTracks.Contains(t.Id)))
                foreach (var cl in t.Clips.Where(cl => cl.Start >= gapEnd))
                    foreach (var (_, member) in LinkGroup(seq, cl))
                        toShift.Add(member.Id);
            var tracks = seq.Tracks;
            foreach (var t in seq.Tracks)
            {
                if (!t.Clips.Any(cl => toShift.Contains(cl.Id))) continue;
                EnsureUnlocked(t);
                var shifted = t.Clips.Select(cl => toShift.Contains(cl.Id) ? cl with { Start = cl.Start - shift } : cl).ToImmutableList();
                foreach (var cl in shifted.Where(cl => toShift.Contains(cl.Id))) ctx.Changed.Add(cl.Id);
                tracks = tracks.Replace(tracks.Find(x => x.Id == t.Id)!, WithClips(t, shifted));
            }
            seq = seq with { Tracks = tracks };
        }
        return ReplaceSequence(p, seq);
    }

    private static Project MoveMany(Project p, MoveClips c, ApplyContext ctx)
    {
        if (c.ClipIds is null || c.ClipIds.Count == 0) throw new EditException(InvalidArgument, "Give at least one clip.");
        var (seq, _, _) = RequireClip(p, c.ClipIds[0]);
        var members = new Dictionary<string, (Track Track, Clip Clip)>();
        foreach (var id in c.ClipIds)
        {
            var (s, _, clip) = RequireClip(p, id);
            if (s.Id != seq.Id) throw new EditException(InvalidArgument, "All clips must be in the same sequence.", id);
            foreach (var m in LinkGroup(seq, clip)) members[m.Clip.Id] = m;
        }
        foreach (var (t, cl) in members.Values)
        {
            EnsureUnlocked(t);
            if (cl.Start + c.Delta < 0) throw new EditException(InvalidArgument, $"Clip '{cl.Id}' would start before frame 0.", cl.Id);
        }
        // Remove everything first so selected clips can pass each other's old positions.
        foreach (var (t, cl) in members.Values) seq = RemoveClip(seq, t.Id, cl.Id);
        foreach (var (t, cl) in members.Values)
        {
            var dest = seq.FindTrack(t.Id)!;
            var moved = cl with { Start = cl.Start + c.Delta };
            EnsureFree(dest, moved.Start, moved.End, null);
            seq = seq with { Tracks = seq.Tracks.Replace(dest, WithClips(dest, dest.Clips.Add(moved))) };
            ctx.Changed.Add(cl.Id);
        }
        return ReplaceSequence(p, seq);
    }

    private static Project Duplicate(Project p, DuplicateClips c, ApplyContext ctx)
    {
        if (c.ClipIds is null || c.ClipIds.Count == 0) throw new EditException(InvalidArgument, "Give at least one clip.");
        if (c.Start < 0) throw new EditException(InvalidArgument, "Start must be >= 0.");
        var (seq, _, _) = RequireClip(p, c.ClipIds[0]);
        var members = new Dictionary<string, (Track Track, Clip Clip)>();
        foreach (var id in c.ClipIds)
        {
            var (s, _, clip) = RequireClip(p, id);
            if (s.Id != seq.Id) throw new EditException(InvalidArgument, "All clips must be in the same sequence.", id);
            foreach (var m in LinkGroup(seq, clip)) members[m.Clip.Id] = m;
        }
        var delta = c.Start - members.Values.Min(m => m.Clip.Start);
        var links = new Dictionary<string, string>();
        foreach (var (t, cl) in members.Values.OrderBy(m => m.Clip.Start))
        {
            var dest = seq.FindTrack(t.Id)!;
            EnsureUnlocked(dest);
            var copy = cl with
            {
                Id = Ids.New("clp"),
                Start = cl.Start + delta,
                LinkId = cl.LinkId is null ? null : links.TryGetValue(cl.LinkId, out var l) ? l : links[cl.LinkId] = Ids.New("lnk"),
                Effects = cl.Effects.Select(e => e with { Id = Ids.New("fx") }).ToImmutableList(),
                Masks = cl.Masks.Select(m => m with { Id = Ids.New("msk") }).ToImmutableList(),
            };
            EnsureFree(dest, copy.Start, copy.End, null);
            seq = seq with { Tracks = seq.Tracks.Replace(dest, WithClips(dest, dest.Clips.Add(copy))) };
            ctx.Created.Add(copy.Id);
        }
        return ReplaceSequence(p, seq);
    }

    private static Project SetSpeed(Project p, SetClipSpeed c, ApplyContext ctx)
    {
        if (!(c.Speed >= Clip.MinSpeed && c.Speed <= Clip.MaxSpeed)) throw new EditException(InvalidArgument, $"Speed must be {Clip.MinSpeed * 100:0}..{Clip.MaxSpeed * 100:0} %.");
        var (seq, _, clip) = RequireClip(p, c.ClipId);
        if (clip.IsTitle || RequireMedia(p, clip.MediaId).IsStill) throw new EditException(KindMismatch, "Speed applies to video and audio clips (titles and stills have no motion).", clip.Id);
        var group = LinkGroup(seq, clip);
        // Keep the source range: new length = source frames / new speed.
        var newLength = Math.Max(1, (long)Math.Round(clip.SourceLength / c.Speed));
        var maxSource = MediaRules.MaxSourceFrames(RequireMedia(p, clip.MediaId), seq.FrameRate);
        while (newLength > 1 && clip.SourceIn + (long)Math.Ceiling(newLength * c.Speed - 1e-9) > maxSource) newLength--;
        var delta = newLength - clip.Length;
        var oldEnd = clip.End;
        if (delta != 0 && c.Ripple)
        {
            // Everything that starts at or after the old end (on unlocked tracks) moves by the change.
            var later = seq.Tracks.Where(t => !t.Locked).SelectMany(t => t.Clips).Where(x => x.Start >= oldEnd && group.All(g => g.Clip.Id != x.Id)).Select(x => x.Id).ToList();
            if (later.Count > 0) { p = MoveMany(p, new MoveClips(later, delta), ctx); seq = RequireSequence(p, seq.Id); }
        }
        foreach (var (t, cl) in LinkGroup(seq, seq.FindClip(clip.Id)!.Value.Clip))
        {
            EnsureUnlocked(t);
            var ratio = cl.Speed / c.Speed;
            AnimatedValue Scale(AnimatedValue v) => v.IsAnimated ? v with { Keys = [.. v.Keys.Select(k => k with { Frame = (long)Math.Round(k.Frame * ratio) }).GroupBy(k => k.Frame).Select(g => g.Last()).OrderBy(k => k.Frame)] } : v;
            var updated = cl with
            {
                Speed = c.Speed,
                Length = newLength,
                Transform = cl.Transform.Map(Scale),
                SpeedRamp = Scale(cl.SpeedRamp),
                Effects = [.. cl.Effects.Select(fx => fx with { Params = fx.Params.ToImmutableDictionary(kv => kv.Key, kv => Scale(kv.Value)) })],
                Masks = [.. cl.Masks.Select(m => m with { Params = m.Params.ToImmutableDictionary(kv => kv.Key, kv => Scale(kv.Value)) })],
            };
            var current = seq.FindTrack(t.Id)!;
            EnsureFree(current, updated.Start, updated.End, cl.Id);
            seq = seq with { Tracks = seq.Tracks.Replace(current, WithClips(current, current.Clips.Replace(current.Clips.Find(x => x.Id == cl.Id)!, updated))) };
            ctx.Changed.Add(cl.Id);
        }
        return ReplaceSequence(p, seq);
    }

    private static Project Insert(Project p, InsertClips c, ApplyContext ctx)
    {
        if (c.Clips is null || c.Clips.Count == 0) throw new EditException(InvalidArgument, "Give at least one clip.");
        if (c.Clips.Count > 500) throw new EditException(InvalidArgument, "At most 500 clips can be inserted at once.");
        if (c.Start < 0) throw new EditException(InvalidArgument, "Start must be >= 0.");
        if (c.Clips.Any(x => x?.Clip is null || x.KindIndex is < 0 or >= 32)) throw new EditException(InvalidArgument, "Every clip needs a track index 0..31.");
        var seq = RequireSequence(p, c.SequenceId);
        // Add the tracks the copies need (V3 for a clip that came from V3, and so on).
        foreach (var kind in new[] { TrackKind.Video, TrackKind.Audio })
        {
            var need = c.Clips.Where(x => x.Kind == kind).Select(x => x.KindIndex + 1).DefaultIfEmpty(0).Max();
            while (seq.Tracks.Count(t => t.Kind == kind) < need)
            {
                p = AddTrackTo(p, new AddTrack(seq.Id, kind), ctx);
                seq = RequireSequence(p, c.SequenceId);
            }
        }
        var delta = c.Start - c.Clips.Min(x => x.Clip.Start);
        var links = new Dictionary<string, string>();
        foreach (var x in c.Clips.OrderBy(x => x.Clip.Start))
        {
            var dest = seq.Tracks.Where(t => t.Kind == x.Kind).ElementAt(x.KindIndex);
            EnsureUnlocked(dest);
            var src = x.Clip;
            if (!src.IsTitle && p.FindMedia(src.MediaId) is null)
                throw new EditException(NotFound, $"Media '{src.MediaId}' is not in this project; add it first.", src.MediaId);
            var copy = src with
            {
                Id = Ids.New("clp"),
                Start = src.Start + delta,
                LinkId = src.LinkId is null ? null : links.TryGetValue(src.LinkId, out var l) ? l : links[src.LinkId] = Ids.New("lnk"),
                Effects = (src.Effects ?? []).Select(e => e with { Id = Ids.New("fx") }).ToImmutableList(),
                Masks = (src.Masks ?? []).Select(m => m with { Id = Ids.New("msk") }).ToImmutableList(),
            };
            EnsureFree(dest, copy.Start, copy.End, null);
            seq = seq with { Tracks = seq.Tracks.Replace(dest, WithClips(dest, dest.Clips.Add(copy))) };
            ctx.Created.Add(copy.Id);
        }
        return ReplaceSequence(p, seq);
    }

    private static Project Link(Project p, LinkClips c, ApplyContext ctx)
    {
        if (c.ClipIds is null || c.ClipIds.Count < 2) throw new EditException(InvalidArgument, "Select at least two clips to link.");
        var link = Ids.New("lnk");
        foreach (var id in c.ClipIds)
        {
            var (seq, track, clip) = RequireClip(p, id);
            EnsureUnlocked(track);
            // A clip already linked brings its whole group into the new link.
            foreach (var (t, cl) in LinkGroup(seq, clip))
            {
                var current = p.Sequences.First(s => s.Id == seq.Id);
                var tr = current.FindTrack(t.Id)!;
                var now = tr.Clips.Find(x => x.Id == cl.Id)!;
                p = ReplaceSequence(p, current with { Tracks = current.Tracks.Replace(tr, tr with { Clips = tr.Clips.Replace(now, now with { LinkId = link }) }) });
                ctx.Changed.Add(cl.Id);
            }
        }
        return p;
    }

    private static Project Unlink(Project p, UnlinkClips c, ApplyContext ctx)
    {
        foreach (var id in c.ClipIds ?? [])
        {
            var (seq, track, clip) = RequireClip(p, id);
            EnsureUnlocked(track);
            p = ReplaceSequence(p, seq with { Tracks = seq.Tracks.Replace(track, track with { Clips = track.Clips.Replace(clip, clip with { LinkId = null }) }) });
            ctx.Changed.Add(clip.Id);
        }
        return p;
    }

    private static Project AddTitleClip(Project p, AddTitle c, ApplyContext ctx)
    {
        var seq = RequireSequence(p, c.SequenceId);
        var track = seq.FindTrack(c.TrackId) ?? throw new EditException(NotFound, $"Track '{c.TrackId}' not found.", c.TrackId);
        if (track.Kind != TrackKind.Video) throw new EditException(KindMismatch, "Titles go on video tracks.", track.Id);
        EnsureUnlocked(track);
        if (c.Start < 0 || c.Length < 1) throw new EditException(InvalidArgument, "Title start must be >= 0 and length >= 1 frame.");
        var content = c.Content ?? TitleContent.Default;
        if (content.Problem() is { } problem) throw new EditException(InvalidArgument, problem);
        EnsureFree(track, c.Start, c.Start + c.Length, null);
        var clip = new Clip { Id = Ids.New("clp"), MediaId = "", Start = c.Start, Length = c.Length, Title = content };
        ctx.Created.Add(clip.Id);
        return ReplaceSequence(p, seq with { Tracks = seq.Tracks.Replace(track, WithClips(track, track.Clips.Add(clip))) });
    }

    private static Project SetTitleContent(Project p, SetTitle c, ApplyContext ctx)
    {
        var (seq, track, clip) = RequireClip(p, c.ClipId);
        if (!clip.IsTitle) throw new EditException(KindMismatch, "Only title clips have text.", clip.Id);
        EnsureUnlocked(track);
        if (c.Content is null) throw new EditException(InvalidArgument, "Content is required.", clip.Id);
        if (c.Content.Problem() is { } problem) throw new EditException(InvalidArgument, problem, clip.Id);
        ctx.Changed.Add(clip.Id);
        return ReplaceSequence(p, seq with { Tracks = seq.Tracks.Replace(track, track with { Clips = track.Clips.Replace(clip, clip with { Title = c.Content }) }) });
    }

    private static Project SetProperties(Project p, SetClipProperties c, ApplyContext ctx)
    {
        var (seq, track, clip) = RequireClip(p, c.ClipId);
        EnsureUnlocked(track);
        if (c.GainDb is { } g)
        {
            if (track.Kind != TrackKind.Audio) throw new EditException(KindMismatch, "Gain applies to audio clips.", clip.Id);
            if (double.IsNaN(g) || g < MinGainDb || g > MaxGainDb) throw new EditException(InvalidArgument, $"Gain must be {MinGainDb}..{MaxGainDb} dB.", clip.Id);
        }
        var updated = clip with { GainDb = c.GainDb ?? clip.GainDb };
        ctx.Changed.Add(clip.Id);
        return ReplaceSequence(p, seq with { Tracks = seq.Tracks.Replace(track, track with { Clips = track.Clips.Replace(clip, updated) }) });
    }

    // ---- helpers -------------------------------------------------------------------------

    internal static List<(Track Track, Clip Clip)> LinkGroup(Sequence seq, Clip clip)
    {
        if (clip.LinkId is null) return [(seq.Tracks.First(t => t.Clips.Contains(clip)), clip)];
        return seq.Tracks.SelectMany(t => t.Clips.Where(c => c.LinkId == clip.LinkId).Select(c => (t, c))).ToList();
    }

    private static Track WithClips(Track t, IEnumerable<Clip> clips) => t with { Clips = clips.OrderBy(c => c.Start).ToImmutableList() };

    private static Sequence RemoveClip(Sequence seq, string trackId, string clipId)
    {
        var t = seq.FindTrack(trackId)!;
        return seq with { Tracks = seq.Tracks.Replace(t, t with { Clips = t.Clips.RemoveAll(c => c.Id == clipId) }) };
    }

    internal static void EnsureUnlocked(Track t)
    {
        if (t.Locked) throw new EditException(TrackLocked, $"Track '{t.Name}' is locked.", t.Id);
    }

    private static void EnsureFree(Track t, long start, long end, string? ignoreClipId)
    {
        var hit = t.Clips.FirstOrDefault(c => c.Id != ignoreClipId && c.Start < end && start < c.End);
        if (hit is not null)
            throw new EditException(Overlap, $"Frames {start}-{end} overlap clip '{hit.Id}' on track '{t.Name}'.", hit.Id);
    }

    internal static Project ReplaceSequence(Project p, Sequence seq) =>
        p with { Sequences = p.Sequences.Replace(p.Sequences.First(s => s.Id == seq.Id), seq) };

    private static Sequence RequireSequence(Project p, string id) =>
        p.Sequences.Find(s => s.Id == id) ?? throw new EditException(NotFound, $"Sequence '{id}' not found.", id);

    private static MediaAsset RequireMedia(Project p, string id) =>
        p.FindMedia(id) ?? throw new EditException(NotFound, $"Media '{id}' not found.", id);

    private static (Sequence, Track) RequireTrack(Project p, string id)
    {
        foreach (var s in p.Sequences)
            if (s.FindTrack(id) is { } t) return (s, t);
        throw new EditException(NotFound, $"Track '{id}' not found.", id);
    }

    internal static (Sequence, Track, Clip) RequireClip(Project p, string id)
    {
        foreach (var s in p.Sequences)
            if (s.FindClip(id) is { } hit) return (s, hit.Track, hit.Clip);
        throw new EditException(NotFound, $"Clip '{id}' not found.", id);
    }
}
