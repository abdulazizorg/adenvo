using System.Collections.Immutable;
using Adenvo.Frame.Core.Model;

namespace Adenvo.Frame.Core.Effects;

/// <summary>Describes one effect parameter: its range, default and unit for UI, validation, AI and MCP.</summary>
public sealed record ParamDef(string Name, string Label, double Min, double Max, double Default, string Unit = "", double Step = 1);

/// <summary>
/// Describes an effect type. <see cref="Note"/> states model limits honestly (for example that a light is a
/// 2D composite, not physically based relighting).
/// </summary>
public sealed record EffectDef(string Type, string Label, string Category, string Description, IReadOnlyList<ParamDef> Params, string? Note = null)
{
    public ParamDef? Param(string name) => Params.FirstOrDefault(p => p.Name == name);
}

/// <summary>The built-in effects. Every entry has a real implementation in the compositor and a test.</summary>
public static class EffectCatalog
{
    public static readonly IReadOnlyList<EffectDef> All =
    [
        new("gaussian_blur", "Gaussian Blur", "Blur & Sharpen", "Soft blur of the whole clip. Edges repeat outward, so no dark halo.",
            [new("radius", "Blurriness", 0, 250, 10, "px", 0.5)]),
        new("directional_blur", "Directional Blur", "Blur & Sharpen", "Motion-style blur along one direction.",
            [new("length", "Blur length", 0, 250, 20, "px", 0.5), new("angle", "Direction", -180, 180, 0, "°")]),
        new("mosaic", "Mosaic", "Blur & Sharpen", "Pixelates the clip into square blocks (privacy blur).",
            [new("cell", "Block size", 2, 200, 24, "px")]),
        new("sharpen", "Sharpen", "Blur & Sharpen", "3×3 unsharp-style sharpening.",
            [new("amount", "Amount", 0, 300, 50, "%")]),
        new("color", "Color Correction", "Color", "Exposure, contrast, saturation, temperature and tint in one pass.",
            [
                new("exposure", "Exposure", -4, 4, 0, "stops", 0.05),
                new("contrast", "Contrast", -100, 100, 0, "", 1),
                new("brightness", "Brightness", -100, 100, 0, "", 1),
                new("saturation", "Saturation", 0, 300, 100, "%", 1),
                new("temperature", "Temperature", -100, 100, 0, "", 1),
                new("tint", "Tint", -100, 100, 0, "", 1),
            ],
            "Display-referred (Rec.709 gamma) adjustments; exposure is a gain on encoded values, not scene-linear."),
        new("curves", "Curves", "Color", "Tone curves for RGB together and for red, green and blue separately (five points each).",
            CurveMath.Params,
            "Applied to display-referred 8-bit values; each colour channel's curve runs first, then the RGB curve."),
        new("color_wheels", "Color Wheels (Lift / Gamma / Gain)", "Color", "Shadows, midtones and highlights each get a colour push (hue + amount) and a brightness offset.",
            [
                new("liftHue", "Shadows hue", 0, 360, 0, "°"), new("liftAmount", "Shadows colour", 0, 100, 0, "%"), new("liftLuma", "Shadows level", -100, 100, 0, ""),
                new("gammaHue", "Midtones hue", 0, 360, 0, "°"), new("gammaAmount", "Midtones colour", 0, 100, 0, "%"), new("gammaLuma", "Midtones level", -100, 100, 0, ""),
                new("gainHue", "Highlights hue", 0, 360, 0, "°"), new("gainAmount", "Highlights colour", 0, 100, 0, "%"), new("gainLuma", "Highlights level", -100, 100, 0, ""),
            ],
            "Per-channel lift / gamma / gain on display-referred values (like a primary grade); hues are balanced so a neutral grey keeps its brightness."),
        new("hsl_secondary", "HSL Secondary (one colour)", "Color", "Changes only one range of colours: pick a hue, then shift its hue, saturation and lightness (e.g. bluer sky, softer skin).",
            [
                new("hue", "Target hue", 0, 360, 210, "°"), new("range", "Hue range", 5, 180, 40, "°"), new("softness", "Softness", 0, 100, 50, "%"),
                new("minSat", "Ignore greys below", 0, 100, 15, "% sat"),
                new("hueShift", "Hue shift", -180, 180, 0, "°"), new("saturation", "Saturation", -100, 100, 0, ""), new("lightness", "Lightness", -100, 100, 0, ""),
            ],
            "Selects by hue only (no spatial mask); combine it with a mask to limit it to an area."),
        new("black_white", "Black & White", "Color", "Removes colour using Rec.709 luma weights.",
            [new("amount", "Amount", 0, 100, 100, "%")]),
        new("tint", "Tint", "Color", "Turns the picture into one colour of the chosen hue (monochrome tint).",
            [new("hue", "Hue", 0, 360, 30, "°"), new("saturation", "Colour strength", 0, 100, 60, "%"), new("amount", "Amount", 0, 100, 100, "%")]),
        new("invert", "Invert", "Color", "Inverts colours (negative).",
            [new("amount", "Amount", 0, 100, 100, "%")]),
        new("shadows_highlights", "Shadows / Highlights", "Color", "Lifts or darkens shadows and recovers or boosts highlights.",
            [new("shadows", "Shadows", -100, 100, 0, ""), new("highlights", "Highlights", -100, 100, 0, "")],
            "A global tone curve per channel; it does not adapt to neighbouring pixels like a local-contrast tool."),
        new("radial_blur", "Radial Blur (Zoom)", "Blur & Sharpen", "Zoom blur streaking outward from a centre point.",
            [new("amount", "Amount", 0, 100, 20, "%"), new("centerX", "Center X", 0, 100, 50, "% of clip"), new("centerY", "Center Y", 0, 100, 50, "% of clip")]),
        new("film_grain", "Film Grain", "Stylize", "Animated monochrome noise like film grain; the pattern changes every frame and is the same in preview and export.",
            [new("amount", "Amount", 0, 100, 25, "%"), new("size", "Grain size", 0.5, 8, 1.5, "px", 0.1)]),
        new("drop_shadow", "Drop Shadow", "Stylize", "Soft shadow behind the clip's opaque shape (best on titles and scaled-down or masked clips).",
            [new("distance", "Distance", 0, 500, 12, "px", 0.5), new("angle", "Direction", -180, 180, 135, "°"), new("softness", "Softness", 0, 200, 10, "px", 0.5), new("opacity", "Opacity", 0, 100, 70, "%")],
            "The clip's picture grows to make room for the shadow. On a clip with masks the shadow stays inside the masked area."),
        new("sky", "Sky Replace", "Light", "Finds the sky (bright blue or white areas in the upper part) and gives it a new sky colour, keeping cloud detail; the ground can take on the new light.",
            [
                new("preset", "Sky", 0, 5, 1, "", 1), new("strength", "Strength", 0, 100, 100, "%"),
                new("horizon", "Horizon", 5, 100, 60, "% from top"), new("sensitivity", "Detection", 0, 100, 50, "%"),
                new("softness", "Edge softness", 0, 100, 35, "%"), new("clouds", "Keep clouds", 0, 100, 70, "%"),
                new("relight", "Relight ground", 0, 100, 30, "%"),
            ],
            "Sky: 0 clear blue, 1 sunset, 2 golden hour, 3 dusk, 4 overcast, 5 night. Detection uses colour and position only (not scene understanding): trees, buildings or water that look like sky can be affected — add a mask, or lower Horizon / Detection."),
        new("glow", "Glow", "Light", "Blooms the brightest areas outward.",
            [new("threshold", "Threshold", 0, 100, 60, "%"), new("radius", "Radius", 1, 200, 20, "px", 0.5), new("intensity", "Intensity", 0, 400, 100, "%")]),
        new("vignette", "Vignette", "Light", "Darkens the clip towards its edges.",
            [new("amount", "Amount", 0, 100, 50, "%"), new("size", "Size", 10, 150, 75, "%"), new("softness", "Softness", 1, 100, 50, "%")]),
        new("light", "Point Light", "Light", "Adds a coloured light source on top of the clip, optionally dimming the rest.",
            [
                new("x", "Position X", 0, 100, 50, "% of clip"), new("y", "Position Y", 0, 100, 35, "% of clip"),
                new("radius", "Radius", 1, 150, 45, "% of clip"), new("intensity", "Intensity", 0, 300, 80, "%"),
                new("warmth", "Warmth", -100, 100, 20, ""), new("ambient", "Darken surroundings", 0, 100, 0, "%"),
            ],
            "Simulated 2D light composited in screen space. It does not know the scene's depth or surfaces, so it is not physically based relighting."),
        new("corner_pin", "Corner Pin (3D)", "Transform", "Moves each corner of the picture freely for a perspective (3D-like) look or to fit a screen or sign. Ctrl + drag a corner in the monitor.",
            [
                new("tlX", "Top-left X", -100, 200, 0, "%", 0.1), new("tlY", "Top-left Y", -100, 200, 0, "%", 0.1),
                new("trX", "Top-right X", -200, 100, 0, "%", 0.1), new("trY", "Top-right Y", -100, 200, 0, "%", 0.1),
                new("brX", "Bottom-right X", -200, 100, 0, "%", 0.1), new("brY", "Bottom-right Y", -200, 100, 0, "%", 0.1),
                new("blX", "Bottom-left X", -100, 200, 0, "%", 0.1), new("blY", "Bottom-left Y", -200, 100, 0, "%", 0.1),
            ],
            "Offsets are % of the picture from each original corner. A 2D perspective warp, not a 3D camera."),
        new("crop", "Crop", "Transform", "Hides the clip's edges (transparent, not stretched).",
            [new("left", "Left", 0, 100, 0, "%"), new("right", "Right", 0, 100, 0, "%"), new("top", "Top", 0, 100, 0, "%"), new("bottom", "Bottom", 0, 100, 0, "%")]),
    ];

    private static readonly Dictionary<string, EffectDef> ByType = All.ToDictionary(d => d.Type);

    public static EffectDef? Find(string type) => ByType.GetValueOrDefault(type);

    public static Effect Create(string type)
    {
        var def = Find(type) ?? throw new ArgumentException($"Unknown effect type '{type}'.");
        return new Effect
        {
            Id = Ids.New("fx"),
            Type = type,
            Params = def.Params.ToImmutableDictionary(p => p.Name, p => new AnimatedValue(p.Default)),
        };
    }

    /// <summary>Value of a parameter at a clip-relative frame; missing parameters fall back to the default.</summary>
    public static double Value(Effect fx, string name, double clipFrame)
    {
        if (fx.Params.TryGetValue(name, out var v)) return v.At(clipFrame);
        return Find(fx.Type)?.Param(name)?.Default ?? 0;
    }

    /// <summary>Mask parameters (path "mask.{id}.{name}").</summary>
    public static readonly IReadOnlyList<ParamDef> MaskParams =
    [
        new("centerX", "Center X", -100, 200, 50, "%", 0.1),
        new("centerY", "Center Y", -100, 200, 50, "%", 0.1),
        new("width", "Width", 0, 300, 50, "%", 0.1),
        new("height", "Height", 0, 300, 50, "%", 0.1),
        new("rotation", "Rotation", -3600, 3600, 0, "°", 0.5),
        new("feather", "Feather", 0, 500, 20, "px", 0.5),
        new("expansion", "Expansion", -500, 500, 0, "px", 0.5),
        new("opacity", "Opacity", 0, 100, 100, "%"),
        new("anchorX", "Anchor X", -200, 300, 50, "%", 0.1),
        new("anchorY", "Anchor Y", -200, 300, 50, "%", 0.1),
    ];

    public static Mask CreateMask(MaskShape shape) => new()
    {
        Id = Ids.New("msk"),
        Shape = shape,
        Params = MaskParams.ToImmutableDictionary(p => p.Name, p => new AnimatedValue(p.Default)),
    };

    public static double MaskValue(Mask m, string name, double clipFrame) =>
        m.Params.TryGetValue(name, out var v) ? v.At(clipFrame) : MaskParams.First(p => p.Name == name).Default;

    /// <summary>Transform properties exposed through the same path scheme as effect parameters.</summary>
    /// <summary>The speed-ramp multiplier (path "time.speed"), shown as ×.</summary>
    public static readonly ParamDef SpeedRampDef = new("speed", "Speed ramp", Clip.MinSpeed, Clip.MaxSpeed, 1, "×", 0.05);

    public static readonly IReadOnlyList<ParamDef> TransformParams =
    [
        new("positionX", "Position X", -20000, 20000, 0, "px"),
        new("positionY", "Position Y", -20000, 20000, 0, "px"),
        new("scale", "Scale", 0, 2000, 100, "%", 0.5),
        new("scaleWidth", "Stretch width", 0, 1000, 100, "%", 0.5),
        new("scaleHeight", "Stretch height", 0, 1000, 100, "%", 0.5),
        new("rotation", "Rotation", -3600, 3600, 0, "°", 0.5),
        new("opacity", "Opacity", 0, 100, 100, "%"),
        new("anchorX", "Anchor X", -200, 300, 50, "%", 0.1),
        new("anchorY", "Anchor Y", -200, 300, 50, "%", 0.1),
    ];
}
