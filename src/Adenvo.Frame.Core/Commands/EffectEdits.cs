using System.Collections.Immutable;
using Adenvo.Frame.Core.Effects;
using Adenvo.Frame.Core.Model;
using static Adenvo.Frame.Core.Commands.ErrorCodes;

namespace Adenvo.Frame.Core.Commands;

/// <summary>Effect stack, animatable property and keyframe edits on video clips.</summary>
internal static class EffectEdits
{
    public const int MaxEffectsPerClip = 32;
    public const int MaxKeysPerProperty = 10_000;

    public static Project Add(Project p, AddEffect c, ApplyContext ctx) => Update(p, c.ClipId, ctx, clip =>
    {
        if (EffectCatalog.Find(c.EffectType) is null) throw new EditException(InvalidArgument, $"Unknown effect type '{c.EffectType}'. Known: {string.Join(", ", EffectCatalog.All.Select(d => d.Type))}.");
        if (clip.Effects.Count >= MaxEffectsPerClip) throw new EditException(InvalidArgument, $"A clip can have at most {MaxEffectsPerClip} effects.", clip.Id);
        var index = c.Index ?? clip.Effects.Count;
        if (index < 0 || index > clip.Effects.Count) throw new EditException(InvalidArgument, $"Index must be 0..{clip.Effects.Count}.", clip.Id);
        var fx = EffectCatalog.Create(c.EffectType);
        ctx.Created.Add(fx.Id);
        return clip with { Effects = clip.Effects.Insert(index, fx) };
    });

    public static Project Paste(Project p, PasteEffects c, ApplyContext ctx) => Update(p, c.ClipId, ctx, clip =>
    {
        if (c.Effects is null || c.Effects.Count == 0) throw new EditException(InvalidArgument, "No effects to paste.", clip.Id);
        if (clip.Effects.Count + c.Effects.Count > MaxEffectsPerClip) throw new EditException(InvalidArgument, $"A clip can have at most {MaxEffectsPerClip} effects.", clip.Id);
        var copies = c.Effects.Select(e =>
        {
            if (e is null || EffectCatalog.Find(e.Type) is null) throw new EditException(InvalidArgument, $"Unknown effect type '{e?.Type}'.", clip.Id);
            var copy = e with { Id = Ids.New("fx") };
            ctx.Created.Add(copy.Id);
            return copy;
        });
        return clip with { Effects = clip.Effects.AddRange(copies) };
    });

    public static Project Remove(Project p, RemoveEffect c, ApplyContext ctx) => Update(p, c.ClipId, ctx, clip =>
        clip with { Effects = clip.Effects.Remove(RequireEffect(clip, c.EffectId)) });

    public static Project Move(Project p, MoveEffect c, ApplyContext ctx) => Update(p, c.ClipId, ctx, clip =>
    {
        var fx = RequireEffect(clip, c.EffectId);
        if (c.NewIndex < 0 || c.NewIndex >= clip.Effects.Count) throw new EditException(InvalidArgument, $"NewIndex must be 0..{clip.Effects.Count - 1}.", clip.Id);
        return clip with { Effects = clip.Effects.Remove(fx).Insert(c.NewIndex, fx) };
    });

    public static Project SetEnabled(Project p, SetEffectEnabled c, ApplyContext ctx) => Update(p, c.ClipId, ctx, clip =>
    {
        var fx = RequireEffect(clip, c.EffectId);
        return clip with { Effects = clip.Effects.Replace(fx, fx with { Enabled = c.Enabled }) };
    });

    public static Project SetParam(Project p, SetParam c, ApplyContext ctx) => Update(p, c.ClipId, ctx, clip =>
    {
        var (def, current) = Resolve(clip, c.Path);
        var value = Validate(def, c.Value, clip.Id);
        AnimatedValue next;
        if (current.IsAnimated)
        {
            if (c.AtFrame is not { } f) throw new EditException(InvalidArgument, $"'{c.Path}' is animated; give AtFrame to set a keyframe.", clip.Id);
            next = current.WithKey(CheckFrame(clip, f), value, current.Keys.LastOrDefault(k => k.Frame <= f)?.Easing ?? Easing.Linear);
        }
        else next = current with { Value = value };
        return Write(clip, c.Path, next);
    });

    public static Project SetKey(Project p, SetKeyframe c, ApplyContext ctx) => Update(p, c.ClipId, ctx, clip =>
    {
        var (def, current) = Resolve(clip, c.Path);
        var value = Validate(def, c.Value, clip.Id);
        if (current.Keys.Count >= MaxKeysPerProperty) throw new EditException(InvalidArgument, "Too many keyframes on one property.", clip.Id);
        return Write(clip, c.Path, current.WithKey(CheckFrame(clip, c.Frame), value, c.Easing));
    });

    public static Project RemoveKey(Project p, RemoveKeyframe c, ApplyContext ctx) => Update(p, c.ClipId, ctx, clip =>
    {
        var (_, current) = Resolve(clip, c.Path);
        var key = current.Keys.Find(k => k.Frame == c.Frame) ?? throw new EditException(NotFound, $"No keyframe at clip frame {c.Frame} on '{c.Path}'.", clip.Id);
        var keys = current.Keys.Remove(key);
        // Removing the last key leaves a constant property with that key's value.
        return Write(clip, c.Path, keys.Count == 0 ? new AnimatedValue(key.Value) : current with { Keys = keys });
    });

    public static Project ClearKeys(Project p, ClearKeyframes c, ApplyContext ctx) => Update(p, c.ClipId, ctx, clip =>
    {
        var (_, current) = Resolve(clip, c.Path);
        return Write(clip, c.Path, new AnimatedValue(current.At(c.AtFrame)));
    });

    // ---- helpers -------------------------------------------------------------------------

    private static Project Update(Project p, string clipId, ApplyContext ctx, Func<Clip, Clip> change)
    {
        var (seq, track, clip) = CommandApplier.RequireClip(p, clipId);
        if (track.Kind != TrackKind.Video) throw new EditException(KindMismatch, "Effects, transforms and keyframes apply to video clips.", clip.Id);
        CommandApplier.EnsureUnlocked(track);
        var updated = change(clip);
        ctx.Changed.Add(clip.Id);
        seq = seq with { Tracks = seq.Tracks.Replace(track, track with { Clips = track.Clips.Replace(clip, updated) }) };
        if (updated.SpeedRamp != clip.SpeedRamp && clip.LinkId is { } link)
        {
            // A speed ramp drives the linked audio too, so picture and sound stay in sync.
            foreach (var t in seq.Tracks.ToList())
                foreach (var partner in t.Clips.Where(c => c.LinkId == link && c.Id != clip.Id).ToList())
                {
                    CommandApplier.EnsureUnlocked(t);
                    var current = seq.FindTrack(t.Id)!;
                    seq = seq with { Tracks = seq.Tracks.Replace(current, current with { Clips = current.Clips.Replace(current.Clips.Find(c => c.Id == partner.Id)!, partner with { SpeedRamp = updated.SpeedRamp }) }) };
                    ctx.Changed.Add(partner.Id);
                }
        }
        return CommandApplier.ReplaceSequence(p, seq);
    }

    private static Effect RequireEffect(Clip clip, string id) =>
        clip.Effects.Find(e => e.Id == id) ?? throw new EditException(NotFound, $"Effect '{id}' not found on clip '{clip.Id}'.", id);

    private static long CheckFrame(Clip clip, long frame)
    {
        if (frame < 0 || frame >= clip.Length) throw new EditException(InvalidArgument, $"Keyframe frame {frame} is outside the clip (0..{clip.Length - 1}).", clip.Id);
        return frame;
    }

    private static double Validate(ParamDef def, double value, string clipId)
    {
        if (double.IsNaN(value) || double.IsInfinity(value) || value < def.Min || value > def.Max)
            throw new EditException(InvalidArgument, $"{def.Label} must be {def.Min}..{def.Max}{(def.Unit.Length > 0 ? " " + def.Unit : "")}.", clipId);
        return value;
    }

    /// <summary>Finds the definition and current value of a property path.</summary>
    public static (ParamDef Def, AnimatedValue Value) Resolve(Clip clip, string path)
    {
        var parts = (path ?? "").Split('.');
        if (parts is ["transform", var name])
        {
            var def = EffectCatalog.TransformParams.FirstOrDefault(d => d.Name == name)
                ?? throw new EditException(InvalidArgument, $"Unknown transform property '{name}'.", clip.Id);
            return (def, TransformValue(clip.Transform, name));
        }
        if (parts is ["effect", var id, var param])
        {
            var fx = RequireEffect(clip, id);
            var def = EffectCatalog.Find(fx.Type)!.Param(param) ?? throw new EditException(InvalidArgument, $"Effect '{fx.Type}' has no parameter '{param}'.", clip.Id);
            return (def, fx.Params.GetValueOrDefault(param) ?? new AnimatedValue(def.Default));
        }
        if (parts is ["mask", var maskId, var maskParam])
        {
            var mask = RequireMask(clip, maskId);
            var def = EffectCatalog.MaskParams.FirstOrDefault(d => d.Name == maskParam) ?? throw new EditException(InvalidArgument, $"Masks have no parameter '{maskParam}'.", clip.Id);
            return (def, mask.Params.GetValueOrDefault(maskParam) ?? new AnimatedValue(def.Default));
        }
        if (parts is ["time", "speed"])
        {
            if (clip.IsTitle) throw new EditException(KindMismatch, "Titles have no speed.", clip.Id);
            return (EffectCatalog.SpeedRampDef, clip.SpeedRamp);
        }
        throw new EditException(InvalidArgument, $"Invalid property path '{path}'. Use transform.<name>, effect.<effectId>.<param>, mask.<maskId>.<param> or time.speed.", clip.Id);
    }


    private static AnimatedValue TransformValue(ClipTransform t, string name) => t.Get(name);

    private static Clip Write(Clip clip, string path, AnimatedValue v)
    {
        var parts = path.Split('.');
        if (parts[0] == "time") return clip with { SpeedRamp = v };
        if (parts[0] == "transform")
        {
            return clip with { Transform = clip.Transform.With(parts[1], v) };
        }
        if (parts[0] == "mask")
        {
            var m = RequireMask(clip, parts[1]);
            return clip with { Masks = clip.Masks.Replace(m, m with { Params = m.Params.SetItem(parts[2], v) }) };
        }
        var fx = RequireEffect(clip, parts[1]);
        return clip with { Effects = clip.Effects.Replace(fx, fx with { Params = fx.Params.SetItem(parts[2], v) }) };
    }

    private static Mask RequireMask(Clip clip, string id) =>
        clip.Masks.Find(m => m.Id == id) ?? throw new EditException(NotFound, $"Mask '{id}' not found on clip '{clip.Id}'.", id);

    public static Project AddMask(Project p, AddMask c, ApplyContext ctx) => Update(p, c.ClipId, ctx, clip =>
    {
        if (clip.Masks.Count >= 16) throw new EditException(InvalidArgument, "A clip can have at most 16 masks.", clip.Id);
        var mask = EffectCatalog.CreateMask(c.Shape);
        if (c.Shape == MaskShape.Path)
            mask = mask with { Points = CheckedPoints(c.Points ?? throw new EditException(InvalidArgument, "A path mask needs its points.", clip.Id), clip.Id) };
        else if (c.Points is { Count: > 0 }) throw new EditException(InvalidArgument, "Only path masks have points.", clip.Id);
        ctx.Created.Add(mask.Id);
        return clip with { Masks = clip.Masks.Add(mask) };
    });

    public static Project RemoveMask(Project p, RemoveMask c, ApplyContext ctx) => Update(p, c.ClipId, ctx, clip =>
        clip with { Masks = clip.Masks.Remove(RequireMask(clip, c.MaskId)) });

    private static ImmutableList<MaskPoint> CheckedPoints(IReadOnlyList<MaskPoint> points, string clipId)
    {
        if (points.Count is < Mask.MinPathPoints or > Mask.MaxPathPoints)
            throw new EditException(InvalidArgument, $"A path mask needs {Mask.MinPathPoints}–{Mask.MaxPathPoints} points.", clipId);
        foreach (var pt in points)
        {
            var problem = pt is null ? "Missing path point." : pt.Problem();
            if (problem is not null) throw new EditException(InvalidArgument, problem, clipId);
        }
        return [.. points];
    }

    public static Project SetMaskPoints(Project p, SetMaskPoints c, ApplyContext ctx) => Update(p, c.ClipId, ctx, clip =>
    {
        var m = RequireMask(clip, c.MaskId);
        if (m.Shape != MaskShape.Path) throw new EditException(InvalidArgument, "Only path masks have points.", m.Id);
        return clip with { Masks = clip.Masks.Replace(m, m with { Points = CheckedPoints(c.Points, clip.Id) }) };
    });

    public static Project SetMask(Project p, SetMask c, ApplyContext ctx) => Update(p, c.ClipId, ctx, clip =>
    {
        var m = RequireMask(clip, c.MaskId);
        if (c.Shape == MaskShape.Path && m.Points is not { Count: >= Mask.MinPathPoints })
            throw new EditException(InvalidArgument, "Draw a path mask with the mask pen; a rectangle or ellipse cannot become a path.", m.Id);
        return clip with { Masks = clip.Masks.Replace(m, m with { Shape = c.Shape ?? m.Shape, Mode = c.Mode ?? m.Mode, Inverted = c.Inverted ?? m.Inverted }) };
    });

    /// <summary>
    /// Re-bases every keyframe when a clip's first frame moves by <paramref name="delta"/> sequence frames
    /// (split right half, start trim), so animation stays at the same sequence time. Keys that fall outside
    /// the clip are kept (evaluation holds the edge values), which keeps trims reversible.
    /// </summary>
    public static Clip ShiftKeys(Clip clip, long delta)
    {
        if (delta == 0) return clip;
        AnimatedValue S(AnimatedValue v) => v.IsAnimated ? v with { Keys = [.. v.Keys.Select(k => k with { Frame = k.Frame - delta })] } : v;
        return clip with
        {
            Transform = clip.Transform.Map(S),
            SpeedRamp = S(clip.SpeedRamp),
            Effects = [.. clip.Effects.Select(fx => fx with { Params = fx.Params.ToImmutableDictionary(kv => kv.Key, kv => S(kv.Value)) })],
            Masks = [.. clip.Masks.Select(m => m with { Params = m.Params.ToImmutableDictionary(kv => kv.Key, kv => S(kv.Value)) })],
        };
    }
}
