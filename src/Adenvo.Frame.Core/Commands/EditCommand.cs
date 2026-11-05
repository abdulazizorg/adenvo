using System.Text.Json.Serialization;
using Adenvo.Frame.Core.Model;

namespace Adenvo.Frame.Core.Commands;

/// <summary>
/// A typed, serializable edit. The UI, AI planner and MCP server all submit these same
/// commands to <see cref="EditEngine"/>; there is no other way to change a project.
/// The "type" discriminator is the public command name.
/// </summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(RenameProject), "project.rename")]
[JsonDerivedType(typeof(AddMedia), "media.add")]
[JsonDerivedType(typeof(RemoveMedia), "media.remove")]
[JsonDerivedType(typeof(RelinkMedia), "media.relink")]
[JsonDerivedType(typeof(SetSequenceFormat), "sequence.set_format")]
[JsonDerivedType(typeof(AddTrack), "track.add")]
[JsonDerivedType(typeof(SetTrackState), "track.set_state")]
[JsonDerivedType(typeof(PlaceMedia), "clip.place")]
[JsonDerivedType(typeof(MoveClip), "clip.move")]
[JsonDerivedType(typeof(TrimClip), "clip.trim")]
[JsonDerivedType(typeof(SplitClip), "clip.split")]
[JsonDerivedType(typeof(DeleteClip), "clip.delete")]
[JsonDerivedType(typeof(SetClipProperties), "clip.set_properties")]
[JsonDerivedType(typeof(MoveClips), "clip.move_many")]
[JsonDerivedType(typeof(DuplicateClips), "clip.duplicate")]
[JsonDerivedType(typeof(InsertClips), "clip.insert")]
[JsonDerivedType(typeof(SetClipSpeed), "clip.set_speed")]
[JsonDerivedType(typeof(RemoveTrack), "track.remove")]
[JsonDerivedType(typeof(PasteEffects), "effect.paste")]
[JsonDerivedType(typeof(LinkClips), "clip.link")]
[JsonDerivedType(typeof(UnlinkClips), "clip.unlink")]
[JsonDerivedType(typeof(AddTitle), "title.add")]
[JsonDerivedType(typeof(SetTitle), "title.set")]
[JsonDerivedType(typeof(AddTransition), "transition.add")]
[JsonDerivedType(typeof(SetTransition), "transition.set")]
[JsonDerivedType(typeof(RemoveTransition), "transition.remove")]
[JsonDerivedType(typeof(AddMask), "mask.add")]
[JsonDerivedType(typeof(RemoveMask), "mask.remove")]
[JsonDerivedType(typeof(SetMask), "mask.set")]
[JsonDerivedType(typeof(SetMaskPoints), "mask.set_points")]
[JsonDerivedType(typeof(AddEffect), "effect.add")]
[JsonDerivedType(typeof(RemoveEffect), "effect.remove")]
[JsonDerivedType(typeof(MoveEffect), "effect.move")]
[JsonDerivedType(typeof(SetEffectEnabled), "effect.set_enabled")]
[JsonDerivedType(typeof(SetParam), "param.set")]
[JsonDerivedType(typeof(SetKeyframe), "keyframe.set")]
[JsonDerivedType(typeof(RemoveKeyframe), "keyframe.remove")]
[JsonDerivedType(typeof(ClearKeyframes), "keyframe.clear")]
public abstract record EditCommand
{
    [JsonIgnore] public abstract string Name { get; }
}

public sealed record RenameProject(string NewName) : EditCommand
{
    public override string Name => "project.rename";
}

/// <summary>Registers an already probed media file. Probing happens outside the engine (it does I/O).</summary>
public sealed record AddMedia(MediaAsset Asset) : EditCommand
{
    public override string Name => "media.add";
}

/// <summary>Removes media that no clip references.</summary>
public sealed record RemoveMedia(string MediaId) : EditCommand
{
    public override string Name => "media.remove";
}

/// <summary>Points an asset at a new file. The replacement must be the same kind and long enough for every clip using it.</summary>
public sealed record RelinkMedia(string MediaId, MediaAsset Replacement) : EditCommand
{
    public override string Name => "media.relink";
}

/// <summary>
/// Changes picture size and timing of a sequence. Frame rate and sample rate can only change while the
/// sequence is empty, because clip positions are stored in sequence frames.
/// </summary>
public sealed record SetSequenceFormat(string SequenceId, int? Width = null, int? Height = null, Time.Rational? FrameRate = null, int? SampleRate = null) : EditCommand
{
    public override string Name => "sequence.set_format";
}

public sealed record AddTrack(string SequenceId, TrackKind Kind, string? TrackName = null) : EditCommand
{
    public override string Name => "track.add";
}

public sealed record SetTrackState(string TrackId, bool? Muted = null, bool? Locked = null, bool? Solo = null, string? TrackName = null, double? VolumeDb = null) : EditCommand
{
    public override string Name => "track.set_state";
}

/// <summary>Removes an empty track (a track with clips must be cleared first).</summary>
public sealed record RemoveTrack(string TrackId) : EditCommand
{
    public override string Name => "track.remove";
}

/// <summary>
/// Places media on the timeline (overwrite is rejected: the target range must be free).
/// Video media with audio creates a linked video+audio pair when both tracks are given.
/// Length defaults to the remaining source duration (5 s for stills).
/// </summary>
public sealed record PlaceMedia(
    string SequenceId,
    string MediaId,
    long Start,
    string? VideoTrackId = null,
    string? AudioTrackId = null,
    long SourceIn = 0,
    long? Length = null) : EditCommand
{
    public override string Name => "clip.place";
}

/// <summary>Moves a clip (and its linked partners by the same delta). TargetTrackId moves only this clip to another track of the same kind.</summary>
public sealed record MoveClip(string ClipId, long NewStart, string? TargetTrackId = null) : EditCommand
{
    public override string Name => "clip.move";
}

[JsonConverter(typeof(JsonStringEnumConverter<TrimEdge>))]
public enum TrimEdge { Start, End }

/// <summary>Moves one edge of a clip to a sequence frame. Trimming the start also advances the source in point.</summary>
public sealed record TrimClip(string ClipId, TrimEdge Edge, long Frame) : EditCommand
{
    public override string Name => "clip.trim";
}

/// <summary>Splits a clip (and linked partners) at a sequence frame strictly inside the clip.</summary>
public sealed record SplitClip(string ClipId, long AtFrame) : EditCommand
{
    public override string Name => "clip.split";
}

/// <summary>Deletes a clip and its linked partners. Ripple closes the gap on the affected tracks.</summary>
public sealed record DeleteClip(string ClipId, bool Ripple = false) : EditCommand
{
    public override string Name => "clip.delete";
}

public sealed record SetClipProperties(string ClipId, double? GainDb = null) : EditCommand
{
    public override string Name => "clip.set_properties";
}

/// <summary>Moves several clips (and their linked partners) by the same number of frames, as one atomic move.</summary>
public sealed record MoveClips(IReadOnlyList<string> ClipIds, long Delta) : EditCommand
{
    public override string Name => "clip.move_many";
}

/// <summary>
/// Copies clips (with their link partners, effects, masks and keyframes) onto the same tracks so the earliest copy
/// starts at <see cref="Start"/>; relative timing is kept. Copies get new ids; transitions are not copied.
/// Fails when a copy would overlap an existing clip.
/// </summary>
public sealed record DuplicateClips(IReadOnlyList<string> ClipIds, long Start) : EditCommand
{
    public override string Name => "clip.duplicate";
}

/// <summary>
/// Changes a clip's speed (with its linked partners). The same source range is kept, so the clip gets shorter when
/// faster and longer when slower; keyframes are rescaled to stay on the same source moments. With
/// <see cref="Ripple"/> later clips move by the length change; without it the longer clip must fit before the next one.
/// </summary>
public sealed record SetClipSpeed(string ClipId, double Speed, bool Ripple = true) : EditCommand
{
    public override string Name => "clip.set_speed";
}

/// <summary>A copied clip and where it goes: the <see cref="KindIndex"/>-th video or audio track (0 = V1 / A1).</summary>
public sealed record ClipPlacement(TrackKind Kind, int KindIndex, Clip Clip);

/// <summary>
/// Inserts copies of clips (possibly from another project) so the earliest starts at <see cref="Start"/>, keeping
/// relative timing, effects, masks, keyframes and link groups. Copies get new ids; missing tracks are added.
/// Media must already be in the project (add it with media.add in the same request). Fails on overlap.
/// </summary>
public sealed record InsertClips(string SequenceId, long Start, IReadOnlyList<ClipPlacement> Clips) : EditCommand
{
    public override string Name => "clip.insert";
}

/// <summary>Appends copies of effects (with their keyframes) to a video clip ("paste attributes").</summary>
public sealed record PasteEffects(string ClipId, IReadOnlyList<Effect> Effects) : EditCommand
{
    public override string Name => "effect.paste";
}

/// <summary>Links (groups) clips so they move, trim, split and delete together.</summary>
public sealed record LinkClips(IReadOnlyList<string> ClipIds) : EditCommand
{
    public override string Name => "clip.link";
}

/// <summary>Removes clips from their link group (they become independent).</summary>
public sealed record UnlinkClips(IReadOnlyList<string> ClipIds) : EditCommand
{
    public override string Name => "clip.unlink";
}

/// <summary>Adds a title (text) clip to a video track. Content defaults to <see cref="TitleContent.Default"/>.</summary>
public sealed record AddTitle(string SequenceId, string TrackId, long Start, long Length, TitleContent? Content = null) : EditCommand
{
    public override string Name => "title.add";
}

/// <summary>Replaces a title clip's text and style.</summary>
public sealed record SetTitle(string ClipId, TitleContent Content) : EditCommand
{
    public override string Name => "title.set";
}

[JsonConverter(typeof(JsonStringEnumConverter<ClipEdge>))]
public enum ClipEdge { Start, End }

/// <summary>
/// Adds a transition at a clip edge. If another clip touches that edge on the same track the transition
/// goes between them (needs source handles); otherwise it is a fade from/to black inside the clip.
/// </summary>
public sealed record AddTransition(string ClipId, ClipEdge Edge, string TransitionType = "cross_dissolve", long Duration = 30, TransitionAlignment Alignment = TransitionAlignment.Center) : EditCommand
{
    public override string Name => "transition.add";
}

public sealed record SetTransition(string TransitionId, string? TransitionType = null, long? Duration = null, TransitionAlignment? Alignment = null, Easing? Easing = null) : EditCommand
{
    public override string Name => "transition.set";
}

public sealed record RemoveTransition(string TransitionId) : EditCommand
{
    public override string Name => "transition.remove";
}

/// <summary>Adds a centred mask with default size (50 % × 50 %, feather 20 px) to a video clip or title.</summary>
/// <summary>Adds a mask. A <see cref="MaskShape.Path"/> mask needs <paramref name="Points"/> (3–256 vertices).</summary>
public sealed record AddMask(string ClipId, MaskShape Shape = MaskShape.Ellipse, IReadOnlyList<MaskPoint>? Points = null) : EditCommand
{
    public override string Name => "mask.add";
}

public sealed record RemoveMask(string ClipId, string MaskId) : EditCommand
{
    public override string Name => "mask.remove";
}

/// <summary>Changes a mask's shape, combination mode or inversion. Geometry uses <see cref="SetParam"/> with "mask.{id}.{param}".</summary>
/// <summary>Replaces the vertices of a path mask (dragging a vertex, a tangent handle or the whole path).</summary>
public sealed record SetMaskPoints(string ClipId, string MaskId, IReadOnlyList<MaskPoint> Points) : EditCommand
{
    public override string Name => "mask.set_points";
}

public sealed record SetMask(string ClipId, string MaskId, MaskShape? Shape = null, MaskMode? Mode = null, bool? Inverted = null) : EditCommand
{
    public override string Name => "mask.set";
}

/// <summary>Appends (or inserts at Index) an effect with default parameters to a video clip.</summary>
public sealed record AddEffect(string ClipId, string EffectType, int? Index = null) : EditCommand
{
    public override string Name => "effect.add";
}

public sealed record RemoveEffect(string ClipId, string EffectId) : EditCommand
{
    public override string Name => "effect.remove";
}

/// <summary>Moves an effect to a new position in the stack (0 = applied first).</summary>
public sealed record MoveEffect(string ClipId, string EffectId, int NewIndex) : EditCommand
{
    public override string Name => "effect.move";
}

public sealed record SetEffectEnabled(string ClipId, string EffectId, bool Enabled) : EditCommand
{
    public override string Name => "effect.set_enabled";
}

/// <summary>
/// Sets an animatable property. Path is "transform.positionX|positionY|scale|rotation|opacity" or
/// "effect.{effectId}.{param}". On an animated property, AtFrame (clip-relative) is required and the value
/// is written as a keyframe there; on a constant property the constant changes.
/// </summary>
public sealed record SetParam(string ClipId, string Path, double Value, long? AtFrame = null) : EditCommand
{
    public override string Name => "param.set";
}

/// <summary>Adds or replaces a keyframe at a clip-relative frame. The first keyframe turns animation on.</summary>
public sealed record SetKeyframe(string ClipId, string Path, long Frame, double Value, Easing Easing = Easing.Linear) : EditCommand
{
    public override string Name => "keyframe.set";
}

public sealed record RemoveKeyframe(string ClipId, string Path, long Frame) : EditCommand
{
    public override string Name => "keyframe.remove";
}

/// <summary>Turns animation off; the property keeps the value it had at AtFrame (clip-relative).</summary>
public sealed record ClearKeyframes(string ClipId, string Path, long AtFrame) : EditCommand
{
    public override string Name => "keyframe.clear";
}
