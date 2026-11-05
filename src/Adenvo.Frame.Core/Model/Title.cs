using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Adenvo.Frame.Core.Model;

[JsonConverter(typeof(JsonStringEnumConverter<TextAlign>))]
public enum TextAlign { Left, Center, Right }

/// <summary>
/// Content and style of a title clip. Sizes are in sequence pixels (they scale with the preview).
/// Colors are "#RRGGBB" or "#AARRGGBB". Position, scale, rotation, opacity and their keyframes come from the
/// clip's <see cref="ClipTransform"/>, exactly as for video clips.
/// </summary>
public sealed partial record TitleContent
{
    public const int MaxTextLength = 4000;

    public string Text { get; init; } = "Title";
    public string FontFamily { get; init; } = "Segoe UI";
    public double FontSize { get; init; } = 96;
    public bool Bold { get; init; } = true;
    public bool Italic { get; init; }
    public TextAlign Align { get; init; } = TextAlign.Center;
    public string Color { get; init; } = "#FFFFFFFF";
    /// <summary>Line height as a multiple of the font size.</summary>
    public double LineSpacing { get; init; } = 1.2;
    /// <summary>Extra space between characters in sequence pixels.</summary>
    public double LetterSpacing { get; init; }
    /// <summary>Wrap width as a percentage of the frame width (0 = no wrapping).</summary>
    public double WrapWidth { get; init; } = 90;
    public double OutlineWidth { get; init; }
    public string OutlineColor { get; init; } = "#FF000000";
    public double ShadowOpacity { get; init; } = 60;
    public double ShadowDistance { get; init; } = 4;
    public double ShadowBlur { get; init; } = 6;
    public string ShadowColor { get; init; } = "#FF000000";
    /// <summary>Background box opacity in percent (0 = none).</summary>
    public double BackgroundOpacity { get; init; }
    public string BackgroundColor { get; init; } = "#FF000000";
    public double BackgroundPadding { get; init; } = 24;

    /// <summary>
    /// Vector shape instead of text (pen tool, decorative frames): SVG path data in sequence pixels, origin at the frame's
    /// top-left. Filled with <see cref="Color"/> (even-odd rule) when <see cref="ShapeFilled"/>, stroked with
    /// <see cref="OutlineColor"/> at <see cref="OutlineWidth"/>. Null = an ordinary text title.
    /// </summary>
    public string? ShapePath { get; init; }
    public bool ShapeFilled { get; init; } = true;
    public const int MaxShapePathLength = 20000;
    [System.Text.Json.Serialization.JsonIgnore] public bool IsShape => ShapePath is not null;

    public static readonly TitleContent Default = new();

    [GeneratedRegex(@"^[MmLlHhVvCcSsQqTtAaZz0-9eE.,+\-\s]+$")]
    private static partial Regex ShapePattern();

    [GeneratedRegex("^#([0-9A-Fa-f]{6}|[0-9A-Fa-f]{8})$")]
    private static partial Regex ColorPattern();

    public static bool IsColor(string? s) => s is not null && ColorPattern().IsMatch(s);

    /// <summary>Returns the first problem, or null when the content is valid.</summary>
    public string? Problem()
    {
        if (Text is null || Text.Length > MaxTextLength) return $"Title text must be at most {MaxTextLength} characters.";
        if (string.IsNullOrWhiteSpace(FontFamily) || FontFamily.Length > 200) return "Font family is required (at most 200 characters).";
        if (!(FontSize is >= 4 and <= 1000)) return "Font size must be 4..1000 px.";
        if (!(LineSpacing is >= 0.5 and <= 4)) return "Line spacing must be 0.5..4.";
        if (!(LetterSpacing is >= -50 and <= 500)) return "Letter spacing must be -50..500 px.";
        if (!(WrapWidth is >= 0 and <= 100)) return "Wrap width must be 0..100 %.";
        if (!(OutlineWidth is >= 0 and <= 100)) return "Outline width must be 0..100 px.";
        if (!(ShadowOpacity is >= 0 and <= 100) || !(ShadowDistance is >= 0 and <= 500) || !(ShadowBlur is >= 0 and <= 200)) return "Shadow values are out of range.";
        if (!(BackgroundOpacity is >= 0 and <= 100) || !(BackgroundPadding is >= 0 and <= 500)) return "Background values are out of range.";
        if (ShapePath is not null && (ShapePath.Length is 0 or > MaxShapePathLength || !ShapePattern().IsMatch(ShapePath)))
            return $"Shape path must be 1..{MaxShapePathLength} characters of SVG path data (commands M L H V C S Q T A Z and numbers).";
        foreach (var c in new[] { Color, OutlineColor, ShadowColor, BackgroundColor })
            if (!IsColor(c)) return $"'{c}' is not a #RRGGBB or #AARRGGBB color.";
        return null;
    }
}
