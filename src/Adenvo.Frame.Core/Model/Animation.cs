using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace Adenvo.Frame.Core.Model;

/// <summary>Interpolation used from a keyframe to the next one.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<Easing>))]
public enum Easing { Linear, Hold, EaseIn, EaseOut, EaseInOut }

/// <summary>A keyframe at a clip-relative frame (0 = the clip's first frame). Easing shapes the segment that starts here.</summary>
public sealed record Keyframe(long Frame, double Value, Easing Easing = Easing.Linear);

/// <summary>
/// A numeric property that is either constant (<see cref="Value"/>) or animated by keyframes.
/// Before the first key the first value holds; after the last key the last value holds.
/// Preview, playback and export all evaluate through <see cref="At"/>.
/// </summary>
public sealed record AnimatedValue
{
    public double Value { get; init; }
    /// <summary>Sorted by frame, unique frames. Empty = not animated.</summary>
    public ImmutableList<Keyframe> Keys { get; init; } = [];

    public AnimatedValue() { }
    public AnimatedValue(double value) => Value = value;

    [JsonIgnore] public bool IsAnimated => Keys.Count > 0;

    public double At(double clipFrame)
    {
        if (Keys.Count == 0) return Value;
        if (clipFrame <= Keys[0].Frame) return Keys[0].Value;
        if (clipFrame >= Keys[^1].Frame) return Keys[^1].Value;
        for (var i = 0; i < Keys.Count - 1; i++)
        {
            var a = Keys[i];
            var b = Keys[i + 1];
            if (clipFrame < a.Frame || clipFrame >= b.Frame) continue;
            var t = (clipFrame - a.Frame) / (b.Frame - a.Frame);
            return a.Value + (b.Value - a.Value) * Ease(a.Easing, t);
        }
        return Keys[^1].Value;
    }

    public static double Ease(Easing e, double t) => e switch
    {
        Easing.Hold => 0,
        Easing.EaseIn => t * t * t,
        Easing.EaseOut => 1 - Math.Pow(1 - t, 3),
        Easing.EaseInOut => t < 0.5 ? 4 * t * t * t : 1 - Math.Pow(-2 * t + 2, 3) / 2,
        _ => t,
    };

    /// <summary>Adds or replaces the key at <paramref name="frame"/>.</summary>
    public AnimatedValue WithKey(long frame, double value, Easing easing)
    {
        var keys = Keys.RemoveAll(k => k.Frame == frame).Add(new Keyframe(frame, value, easing));
        return this with { Keys = [.. keys.OrderBy(k => k.Frame)] };
    }
}

/// <summary>
/// Geometry and opacity of a visual clip, in sequence pixels. Position is the offset of the clip's centre
/// from the frame centre (+X right, +Y down). Scale and opacity are percentages; rotation is degrees clockwise.
/// The clip is first fitted inside the frame (aspect preserved), then this transform is applied.
/// </summary>
public sealed record ClipTransform
{
    public AnimatedValue PositionX { get; init; } = new(0);
    public AnimatedValue PositionY { get; init; } = new(0);
    public AnimatedValue Scale { get; init; } = new(100);
    public AnimatedValue Rotation { get; init; } = new(0);
    public AnimatedValue Opacity { get; init; } = new(100);
    /// <summary>Pivot for rotation and scale, in % of the fitted clip picture (50/50 = centre). Moving it does not move the picture.</summary>
    public AnimatedValue AnchorX { get; init; } = new(50);
    public AnimatedValue AnchorY { get; init; } = new(50);
    /// <summary>Extra horizontal / vertical stretch in % on top of <see cref="Scale"/> (100 = none). Missing in older files = 100.</summary>
    public AnimatedValue ScaleWidth { get; init; } = new(100);
    public AnimatedValue ScaleHeight { get; init; } = new(100);

    public static readonly ClipTransform Identity = new();

    /// <summary>Property names used in "transform.&lt;name&gt;" paths.</summary>
    public static readonly string[] Names = ["positionX", "positionY", "scale", "scaleWidth", "scaleHeight", "rotation", "opacity", "anchorX", "anchorY"];

    public AnimatedValue Get(string name) => name switch
    {
        "positionX" => PositionX, "positionY" => PositionY, "scale" => Scale, "scaleWidth" => ScaleWidth, "scaleHeight" => ScaleHeight,
        "rotation" => Rotation, "anchorX" => AnchorX, "anchorY" => AnchorY, "opacity" => Opacity,
        _ => throw new ArgumentException($"Unknown transform property '{name}'.", nameof(name)),
    };

    public ClipTransform With(string name, AnimatedValue v) => name switch
    {
        "positionX" => this with { PositionX = v }, "positionY" => this with { PositionY = v }, "scale" => this with { Scale = v },
        "scaleWidth" => this with { ScaleWidth = v }, "scaleHeight" => this with { ScaleHeight = v }, "rotation" => this with { Rotation = v },
        "anchorX" => this with { AnchorX = v }, "anchorY" => this with { AnchorY = v }, "opacity" => this with { Opacity = v },
        _ => throw new ArgumentException($"Unknown transform property '{name}'.", nameof(name)),
    };

    /// <summary>Applies <paramref name="map"/> to every property.</summary>
    public ClipTransform Map(Func<AnimatedValue, AnimatedValue> map) => Names.Aggregate(this, (t, n) => t.With(n, map(t.Get(n))));
}

/// <summary>One entry of a clip's ordered, non-destructive effect stack.</summary>
public sealed record Effect
{
    public required string Id { get; init; }
    /// <summary>Catalog type id, e.g. "gaussian_blur". See <see cref="Effects.EffectCatalog"/>.</summary>
    public required string Type { get; init; }
    public bool Enabled { get; init; } = true;
    public ImmutableDictionary<string, AnimatedValue> Params { get; init; } = ImmutableDictionary<string, AnimatedValue>.Empty;
}
