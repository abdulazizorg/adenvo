using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace Adenvo.Frame.Core.Model;

[JsonConverter(typeof(JsonStringEnumConverter<MaskShape>))]
public enum MaskShape { Rectangle, Ellipse, Path }

/// <summary>How a mask combines with the masks above it in the list (the first mask starts from empty).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<MaskMode>))]
public enum MaskMode { Add, Subtract, Intersect }

/// <summary>
/// An alpha mask on a visual clip, in the clip's own picture space: centre and size are percentages of the fitted
/// clip picture (0,0 = top-left), so masks follow the clip through transforms. Feather and expansion are in
/// sequence pixels. All numeric parameters are animatable (path "mask.{id}.{param}").
/// </summary>
public sealed record Mask
{
    public required string Id { get; init; }
    public MaskShape Shape { get; init; } = MaskShape.Ellipse;
    public MaskMode Mode { get; init; } = MaskMode.Add;
    public bool Inverted { get; init; }
    public ImmutableDictionary<string, AnimatedValue> Params { get; init; } = ImmutableDictionary<string, AnimatedValue>.Empty;

    /// <summary>
    /// Vertices of a <see cref="MaskShape.Path"/> mask (closed), in % of the fitted clip picture. Not animated in this
    /// version: the whole path is static over the clip (feather, expansion and opacity can still be keyframed).
    /// Null for rectangle and ellipse masks.
    /// </summary>
    public ImmutableList<MaskPoint>? Points { get; init; }

    public const int MinPathPoints = 3, MaxPathPoints = 256;
}

/// <summary>
/// A path vertex at (X, Y) % of the clip picture with Bézier tangent handles relative to it (InX/InY towards the previous
/// vertex, OutX/OutY towards the next). Zero handles make a sharp corner; a segment whose two inner handles are zero is
/// a straight line.
/// </summary>
public sealed record MaskPoint(double X, double Y, double InX = 0, double InY = 0, double OutX = 0, double OutY = 0)
{
    public bool IsCorner => InX == 0 && InY == 0 && OutX == 0 && OutY == 0;

    /// <summary>Returns the first problem, or null.</summary>
    public string? Problem()
    {
        foreach (var v in new[] { X, Y }) if (!double.IsFinite(v) || v < -100 || v > 200) return "Path points must be finite and within −100…200 % of the clip picture.";
        foreach (var v in new[] { InX, InY, OutX, OutY }) if (!double.IsFinite(v) || Math.Abs(v) > 300) return "Path handles must be finite and within ±300 %.";
        return null;
    }
}
