using System.Text.Json.Serialization;

namespace Adenvo.Frame.Core.Model;

[JsonConverter(typeof(JsonStringEnumConverter<TransitionAlignment>))]
public enum TransitionAlignment { Center, StartAtCut, EndAtCut }

/// <summary>
/// A video transition on one track. Two-sided: between <see cref="FromClipId"/> (ends at the cut) and
/// <see cref="ToClipId"/> (starts at the cut); the overlap uses source frames beyond the clips' edit points
/// ("handles"). One-sided: only FromClipId = fade out at its end, only ToClipId = fade in at its start;
/// those stay inside the clip and need no handles.
/// </summary>
public sealed record Transition
{
    public required string Id { get; init; }
    /// <summary>Catalog type id, see <see cref="Effects.TransitionCatalog"/>.</summary>
    public required string Type { get; init; }
    public string? FromClipId { get; init; }
    public string? ToClipId { get; init; }
    public long Duration { get; init; }
    public TransitionAlignment Alignment { get; init; } = TransitionAlignment.Center;
    public Easing Easing { get; init; } = Easing.Linear;
}
