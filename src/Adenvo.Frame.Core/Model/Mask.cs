using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace Adenvo.Frame.Core.Model;

[JsonConverter(typeof(JsonStringEnumConverter<MaskShape>))]
public enum MaskShape { Rectangle, Ellipse }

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
}
