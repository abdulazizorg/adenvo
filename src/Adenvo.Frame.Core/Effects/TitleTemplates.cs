using Adenvo.Frame.Core.Model;

namespace Adenvo.Frame.Core.Effects;

/// <summary>
/// A ready-made title: text style, where it sits (offset from the frame centre as a fraction of the frame size)
/// and an entrance animation. Applying one creates an ordinary, fully editable title clip.
/// </summary>
public sealed record TitleTemplate(string Id, string Label, string Description, TitleContent Content, double OffsetX, double OffsetY, string? Animation, double Seconds = 5);

public static class TitleTemplates
{
    public static readonly IReadOnlyList<TitleTemplate> All =
    [
        new("lower_third", "Lower third", "Name and role at the lower left, on a dark bar; slides in.",
            TitleContent.Default with { Text = "Your Name\nTitle or role", FontSize = 46, Align = TextAlign.Left, WrapWidth = 45, BackgroundOpacity = 75, BackgroundColor = "#FF101418", BackgroundPadding = 18, ShadowOpacity = 0 },
            -0.22, 0.32, "slide_in_left"),
        new("big_title", "Big title", "Large bold headline in the centre; pops in.",
            TitleContent.Default with { Text = "BIG TITLE", FontSize = 150, LetterSpacing = 4, ShadowOpacity = 70, ShadowBlur = 12 },
            0, 0, "pop_in"),
        new("subtitle_bar", "Caption bar", "A caption line near the bottom on a translucent bar; fades in and out.",
            TitleContent.Default with { Text = "A caption line goes here", FontSize = 42, Bold = false, BackgroundOpacity = 55, BackgroundColor = "#FF000000", BackgroundPadding = 12, ShadowOpacity = 0 },
            0, 0.38, "fade_in_out"),
        new("quote", "Quote", "Italic quote with an outline, centred; fades in and out.",
            TitleContent.Default with { Text = "“Something worth remembering.”", FontSize = 72, Bold = false, Italic = true, OutlineWidth = 2, WrapWidth = 70 },
            0, 0, "fade_in_out"),
        new("chapter", "Chapter heading", "Wide-spaced chapter title for sections; fades in and out.",
            TitleContent.Default with { Text = "CHAPTER ONE", FontSize = 88, LetterSpacing = 18, ShadowOpacity = 40 },
            0, -0.05, "fade_in_out"),
        new("subscribe", "Call to action", "Bold call to action on a red box at the lower right; pops in.",
            TitleContent.Default with { Text = "SUBSCRIBE", FontSize = 64, BackgroundOpacity = 100, BackgroundColor = "#FFE5322D", BackgroundPadding = 20, ShadowOpacity = 0 },
            0.3, 0.33, "pop_in"),
        new("corner_tag", "Corner tag", "Small label at the top left (location, date); slides in from the left.",
            TitleContent.Default with { Text = "TASHKENT · 2026", FontSize = 34, Align = TextAlign.Left, LetterSpacing = 3, BackgroundOpacity = 60, BackgroundColor = "#FF000000", BackgroundPadding = 10, ShadowOpacity = 0 },
            -0.36, -0.40, "slide_in_left"),
    ];

    public static TitleTemplate? Find(string id) => All.FirstOrDefault(t => t.Id == id);
}
