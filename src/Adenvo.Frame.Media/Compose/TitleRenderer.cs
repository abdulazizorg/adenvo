using System.Globalization;
using System.Runtime.InteropServices;
using Adenvo.Frame.Core.Model;
using Adenvo.Frame.Media.Render;
using SkiaSharp;

namespace Adenvo.Frame.Media.Compose;

/// <summary>
/// Rasterises a title clip into a transparent layer (straight-alpha RGBA) sized to the text block plus room for
/// outline, shadow and background. The compositor then centres it and applies the clip's effects and transform,
/// exactly like a video picture. All sizes are sequence pixels multiplied by k (canvas width / sequence width).
/// Text is drawn line by line without complex-script shaping (Latin, Cyrillic and similar scripts render
/// correctly; Arabic-style joining and Indic shaping are not supported yet).
/// </summary>
public static class TitleRenderer
{
    private const int MaxLayer = 8192;

    public static LayerInput Render(Clip clip, Sequence seq, int canvasWidth)
    {
        var t = clip.Title ?? throw new ArgumentException("Not a title clip.");
        var k = canvasWidth / (double)seq.Width;
        if (t.ShapePath is not null) return RenderShape(clip, t, seq, k);
        var style = new SKFontStyle(t.Bold ? SKFontStyleWeight.Bold : SKFontStyleWeight.Normal, SKFontStyleWidth.Normal, t.Italic ? SKFontStyleSlant.Italic : SKFontStyleSlant.Upright);
        using var baseFace = SKTypeface.FromFamilyName(t.FontFamily, style) ?? SKTypeface.Default;
        var size = (float)Math.Max(1, t.FontSize * k);
        var spacing = (float)(t.LetterSpacing * k);
        var lineHeight = size * (float)t.LineSpacing;
        var wrap = t.WrapWidth > 0 ? (float)(t.WrapWidth / 100 * canvasWidth) : float.MaxValue;

        // Lay out: paragraphs, then greedy word wrap.
        var lines = new List<(string Text, SKTypeface Face, float Width)>();
        var owned = new List<SKTypeface>();
        try
        {
            foreach (var paragraph in t.Text.Replace("\r\n", "\n").Split('\n'))
            {
                var face = FaceFor(paragraph, baseFace, t.FontFamily, style, owned);
                using var font = new SKFont(face, size);
                var current = "";
                foreach (var word in paragraph.Split(' '))
                {
                    var candidate = current.Length == 0 ? word : current + " " + word;
                    if (current.Length > 0 && Measure(font, candidate, spacing) > wrap)
                    {
                        lines.Add((current, face, Measure(font, current, spacing)));
                        current = word;
                    }
                    else current = candidate;
                }
                lines.Add((current, face, Measure(font, current, spacing)));
            }

            var blockW = Math.Max(1, lines.Max(l => l.Width));
            var blockH = Math.Max(1, lines.Count * lineHeight);
            var outline = (float)(t.OutlineWidth * k);
            var shadowOn = t.ShadowOpacity > 0;
            var shadowDist = shadowOn ? (float)(t.ShadowDistance * k) : 0;
            var shadowBlur = shadowOn ? (float)(t.ShadowBlur * k) : 0;
            var bgPad = t.BackgroundOpacity > 0 ? (float)(t.BackgroundPadding * k) : 0;
            var pad = (float)Math.Ceiling(Math.Max(bgPad, outline + shadowDist + shadowBlur * 3) + 2);
            var w = Math.Clamp((int)Math.Ceiling(blockW + 2 * pad) + 1 & ~1, 2, MaxLayer);
            var h = Math.Clamp((int)Math.Ceiling(blockH + 2 * pad) + 1 & ~1, 2, MaxLayer);

            var info = new SKImageInfo(w, h, SKColorType.Rgba8888, SKAlphaType.Premul);
            using var surface = SKSurface.Create(info) ?? throw new RenderException("Could not allocate the title layer.");
            var c = surface.Canvas;
            c.Clear(SKColors.Transparent);
            if (bgPad > 0 || t.BackgroundOpacity > 0)
            {
                using var bg = new SKPaint { Color = Parse(t.BackgroundColor).WithAlpha((byte)Math.Round(Parse(t.BackgroundColor).Alpha * t.BackgroundOpacity / 100)), IsAntialias = true };
                c.DrawRect(new SKRect(pad - bgPad, pad - bgPad, pad + blockW + bgPad, pad + blockH + bgPad), bg);
            }

            void DrawLines(SKPaint paint, float dx, float dy)
            {
                for (var i = 0; i < lines.Count; i++)
                {
                    var (text, face, width) = lines[i];
                    using var font = new SKFont(face, size) { Subpixel = true, Edging = SKFontEdging.Antialias };
                    var m = font.Metrics;
                    var baseline = pad + i * lineHeight + (lineHeight - (m.Descent - m.Ascent)) / 2 - m.Ascent;
                    var x = pad + (blockW - width) * (t.Align switch { TextAlign.Left => 0f, TextAlign.Right => 1f, _ => 0.5f });
                    if (spacing == 0) c.DrawText(text, x + dx, baseline + dy, font, paint);
                    else
                        foreach (var ch in EnumerateGraphemes(text))
                        {
                            c.DrawText(ch, x + dx, baseline + dy, font, paint);
                            x += Width(font, ch) + spacing;
                        }
                }
            }

            if (shadowOn)
            {
                var sc = Parse(t.ShadowColor);
                using var shadow = new SKPaint
                {
                    Color = sc.WithAlpha((byte)Math.Round(sc.Alpha * t.ShadowOpacity / 100)),
                    IsAntialias = true,
                    ImageFilter = shadowBlur > 0.05f ? SKImageFilter.CreateBlur(shadowBlur / 2, shadowBlur / 2) : null,
                };
                if (outline > 0) { shadow.Style = SKPaintStyle.StrokeAndFill; shadow.StrokeWidth = outline * 2; shadow.StrokeJoin = SKStrokeJoin.Round; }
                // Shadow falls down-right at 45°.
                DrawLines(shadow, shadowDist * 0.7071f, shadowDist * 0.7071f);
            }
            if (outline > 0)
            {
                using var stroke = new SKPaint { Color = Parse(t.OutlineColor), IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = outline * 2, StrokeJoin = SKStrokeJoin.Round };
                DrawLines(stroke, 0, 0);
            }
            using (var fill = new SKPaint { Color = Parse(t.Color), IsAntialias = true })
                DrawLines(fill, 0, 0);
            c.Flush();

            var rgba = new byte[w * h * 4];
            var handle = GCHandle.Alloc(rgba, GCHandleType.Pinned);
            try
            {
                if (!surface.ReadPixels(new SKImageInfo(w, h, SKColorType.Rgba8888, SKAlphaType.Unpremul), handle.AddrOfPinnedObject(), w * 4, 0, 0))
                    throw new RenderException("Could not read the title layer.");
            }
            finally { handle.Free(); }
            return new LayerInput(clip, new FitSize(w, h), rgba);
        }
        finally
        {
            foreach (var f in owned) f.Dispose();
        }
    }

    /// <summary>The shape's bounds in sequence pixels (frame top-left origin); used to place a new shape clip.</summary>
    public static (double X, double Y, double W, double H) ShapeBounds(string svgPath)
    {
        using var path = SKPath.ParseSvgPathData(svgPath) ?? throw new RenderException("The shape path could not be read.");
        var b = path.Bounds;
        return (b.Left, b.Top, b.Width, b.Height);
    }

    /// <summary>
    /// A vector shape layer: the path's bounds plus room for stroke and shadow. The layer is centred like any title, so a
    /// shape clip's position is (bounds centre − frame centre); <see cref="ShapeBounds"/> gives that when the clip is made.
    /// </summary>
    private static LayerInput RenderShape(Clip clip, TitleContent t, Sequence seq, double k)
    {
        using var path = SKPath.ParseSvgPathData(t.ShapePath) ?? throw new RenderException("The shape path could not be read.");
        path.FillType = SKPathFillType.EvenOdd;
        path.Transform(SKMatrix.CreateScale((float)k, (float)k));
        var b = path.Bounds;
        var stroke = (float)(t.OutlineWidth * k);
        var shadowOn = t.ShadowOpacity > 0;
        var shadowDist = shadowOn ? (float)(t.ShadowDistance * k) : 0;
        var shadowBlur = shadowOn ? (float)(t.ShadowBlur * k) : 0;
        var pad = (float)Math.Ceiling(stroke / 2 + shadowDist + shadowBlur * 3 + 2);
        var w = Math.Clamp((int)Math.Ceiling(b.Width + 2 * pad) + 1 & ~1, 2, MaxLayer);
        var h = Math.Clamp((int)Math.Ceiling(b.Height + 2 * pad) + 1 & ~1, 2, MaxLayer);
        path.Offset(pad - b.Left, pad - b.Top);
        var info = new SKImageInfo(w, h, SKColorType.Rgba8888, SKAlphaType.Premul);
        using var surface = SKSurface.Create(info) ?? throw new RenderException("Could not allocate the shape layer.");
        var c = surface.Canvas;
        c.Clear(SKColors.Transparent);
        void Draw(SKPaint fill, SKPaint? line)
        {
            if (t.ShapeFilled) c.DrawPath(path, fill);
            if (line is not null) c.DrawPath(path, line);
        }
        SKPaint? Line(SKColor color) => stroke > 0 ? new SKPaint { Color = color, IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = stroke, StrokeJoin = SKStrokeJoin.Round, StrokeCap = SKStrokeCap.Round } : null;
        if (shadowOn)
        {
            var sc = Parse(t.ShadowColor);
            var col = sc.WithAlpha((byte)Math.Round(sc.Alpha * t.ShadowOpacity / 100));
            var blur = shadowBlur > 0.05f ? SKImageFilter.CreateBlur(shadowBlur / 2, shadowBlur / 2) : null;
            using var fill = new SKPaint { Color = col, IsAntialias = true, ImageFilter = blur };
            using var line = Line(col);
            if (line is not null) line.ImageFilter = blur;
            c.Save();
            c.Translate(shadowDist * 0.7071f, shadowDist * 0.7071f);
            Draw(fill, line);
            c.Restore();
        }
        using (var fill = new SKPaint { Color = Parse(t.Color), IsAntialias = true })
        using (var line = Line(Parse(t.OutlineColor)))
            Draw(fill, line);
        c.Flush();
        var rgba = new byte[w * h * 4];
        var handle = GCHandle.Alloc(rgba, GCHandleType.Pinned);
        try
        {
            if (!surface.ReadPixels(new SKImageInfo(w, h, SKColorType.Rgba8888, SKAlphaType.Unpremul), handle.AddrOfPinnedObject(), w * 4, 0, 0))
                throw new RenderException("Could not read the shape layer.");
        }
        finally { handle.Free(); }
        return new LayerInput(clip, new FitSize(w, h), rgba);
    }

    private static float Measure(SKFont font, string text, float spacing)
    {
        if (text.Length == 0) return 0;
        if (spacing == 0) return Width(font, text);
        var n = EnumerateGraphemes(text).Count();
        return Width(font, text) + spacing * Math.Max(0, n - 1);
    }

    private static float Width(SKFont font, string text)
    {
        if (text.Length == 0) return 0;
        using var p = new SKPaint { Typeface = font.Typeface, TextSize = font.Size, SubpixelText = true };
        return p.MeasureText(text);
    }

    private static IEnumerable<string> EnumerateGraphemes(string s)
    {
        var e = StringInfo.GetTextElementEnumerator(s);
        while (e.MoveNext()) yield return (string)e.Current;
    }

    /// <summary>Uses the requested font, or a system font that has the glyphs this line needs.</summary>
    private static SKTypeface FaceFor(string text, SKTypeface face, string family, SKFontStyle style, List<SKTypeface> owned)
    {
        if (text.Length == 0 || !face.GetGlyphs(text).Contains((ushort)0)) return face;
        foreach (var rune in text.EnumerateRunes())
        {
            if (rune.Value == 32 || face.GetGlyph(rune.Value) != 0) continue;
            var fallback = SKFontManager.Default.MatchCharacter(family, style, null, rune.Value);
            if (fallback is null) break;
            owned.Add(fallback);
            return fallback;
        }
        return face;
    }

    public static SKColor Parse(string hex)
    {
        var s = hex.TrimStart('#');
        var v = uint.Parse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        return s.Length == 6 ? new SKColor(v | 0xFF000000) : new SKColor(v);
    }
}
