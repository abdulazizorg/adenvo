using Adenvo.Frame.Core.Commands;
using Adenvo.Frame.Core.Model;
using Adenvo.Frame.Core.Time;

namespace Adenvo.Frame.Core.Effects;

public sealed record AnimationPreset(string Id, string Label, string Group, string Description);

/// <summary>
/// One-click animations. Each preset is only a list of ordinary transform keyframes (with easing), so the result is
/// visible and editable in Effect Controls, undoable in one step and identical in preview and export.
/// A preset replaces any existing animation of the properties it uses.
/// </summary>
public static class AnimationPresets
{
    public static readonly IReadOnlyList<AnimationPreset> All =
    [
        new("fade_in", "Fade in", "Fade", "Opacity rises from 0 at the start."),
        new("fade_out", "Fade out", "Fade", "Opacity falls to 0 at the end."),
        new("fade_in_out", "Fade in and out", "Fade", "Fades at both ends."),
        new("zoom_in", "Slow zoom in", "Zoom", "Scale grows 15 % over the whole clip (Ken Burns style)."),
        new("zoom_out", "Slow zoom out", "Zoom", "Starts 15 % larger and settles to normal size over the whole clip."),
        new("pop_in", "Pop in", "Zoom", "Grows from nothing, overshoots slightly and settles."),
        new("slide_in_left", "Slide in from left", "Slide", "Enters from outside the left edge."),
        new("slide_in_right", "Slide in from right", "Slide", "Enters from outside the right edge."),
        new("slide_in_bottom", "Slide in from bottom", "Slide", "Rises in from below the frame."),
        new("slide_out_right", "Slide out to right", "Slide", "Leaves through the right edge at the end."),
        new("spin_in", "Spin in", "Rotate", "Spins half a turn while growing into place."),
    ];

    public static AnimationPreset? Find(string id) => All.FirstOrDefault(p => p.Id == id);

    /// <summary>
    /// Commands for <paramref name="presetId"/> on <paramref name="clip"/>. <paramref name="seconds"/> is the length of
    /// entrance/exit moves (clamped to half the clip).
    /// </summary>
    public static IReadOnlyList<EditCommand> Build(Clip clip, string presetId, int width, int height, Rational fps, double seconds = 0.6)
    {
        _ = Find(presetId) ?? throw new ArgumentException($"Unknown animation preset '{presetId}'.", nameof(presetId));
        var t = clip.Transform ?? ClipTransform.Identity;
        var last = clip.Length - 1;
        if (last < 1) throw new ArgumentException("The clip is too short to animate (needs at least 2 frames).");
        var d = (long)Math.Clamp(Math.Round(seconds * fps.ToDouble()), 1, Math.Max(1, last / 2));
        var opacity = t.Opacity.At(0);
        var scale = t.Scale.At(0);
        var x = t.PositionX.At(0);
        var y = t.PositionY.At(0);
        var rot = t.Rotation.At(0);
        var cmds = new List<EditCommand>();
        var cleared = new HashSet<string>();

        void Key(string prop, long frame, double value, Easing easing = Easing.Linear)
        {
            var path = $"transform.{prop}";
            var current = prop switch
            {
                "opacity" => t.Opacity, "scale" => t.Scale, "positionX" => t.PositionX, "positionY" => t.PositionY, _ => t.Rotation,
            };
            if (current.IsAnimated && cleared.Add(path)) cmds.Add(new ClearKeyframes(clip.Id, path, 0));
            cmds.Add(new SetKeyframe(clip.Id, path, frame, value, easing));
        }

        switch (presetId)
        {
            case "fade_in":
                Key("opacity", 0, 0, Easing.EaseOut); Key("opacity", d, opacity);
                break;
            case "fade_out":
                Key("opacity", last - d, opacity, Easing.EaseIn); Key("opacity", last, 0);
                break;
            case "fade_in_out":
                Key("opacity", 0, 0, Easing.EaseOut); Key("opacity", d, opacity);
                Key("opacity", last - d, opacity, Easing.EaseIn); Key("opacity", last, 0);
                break;
            case "zoom_in":
                Key("scale", 0, scale, Easing.EaseInOut); Key("scale", last, Math.Min(2000, scale * 1.15));
                break;
            case "zoom_out":
                Key("scale", 0, Math.Min(2000, scale * 1.15), Easing.EaseInOut); Key("scale", last, scale);
                break;
            case "pop_in":
                var peak = Math.Max(1, (long)Math.Round(d * 0.7));
                Key("scale", 0, 0, Easing.EaseOut); Key("scale", peak, Math.Min(2000, scale * 1.1), Easing.EaseInOut); Key("scale", Math.Max(peak + 1, d), scale);
                Key("opacity", 0, 0, Easing.EaseOut); Key("opacity", Math.Max(1, d / 2), opacity);
                break;
            case "slide_in_left":
                Key("positionX", 0, x - width, Easing.EaseOut); Key("positionX", d, x);
                break;
            case "slide_in_right":
                Key("positionX", 0, x + width, Easing.EaseOut); Key("positionX", d, x);
                break;
            case "slide_in_bottom":
                Key("positionY", 0, y + height, Easing.EaseOut); Key("positionY", d, y);
                break;
            case "slide_out_right":
                Key("positionX", last - d, x, Easing.EaseIn); Key("positionX", last, x + width);
                break;
            case "spin_in":
                Key("rotation", 0, rot - 180, Easing.EaseOut); Key("rotation", d, rot);
                Key("scale", 0, 0, Easing.EaseOut); Key("scale", d, scale);
                break;
        }
        return cmds;
    }
}
