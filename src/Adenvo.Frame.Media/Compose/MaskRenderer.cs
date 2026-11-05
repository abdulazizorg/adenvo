using Adenvo.Frame.Core.Effects;
using Adenvo.Frame.Core.Model;
using SkiaSharp;

namespace Adenvo.Frame.Media.Compose;

/// <summary>
/// Builds a clip's combined alpha matte from its masks and applies it to the processed picture.
/// Combination (top to bottom): Add = union (a + b − ab), Subtract = a × (1 − b), Intersect = a × b.
/// A list that starts with Subtract starts from a full matte. Feather is a Gaussian blur of the shape edge,
/// expansion grows the shape outward (negative shrinks). Sizes in sequence pixels scale with k.
/// </summary>
public static class MaskRenderer
{
    public static SKImage Apply(SKImage image, IReadOnlyList<Mask> masks, double clipFrame, double k)
    {
        if (masks.Count == 0) return image;
        var w = image.Width;
        var h = image.Height;
        var info = new SKImageInfo(w, h, SKColorType.Rgba8888, SKAlphaType.Premul);
        using var matte = SKSurface.Create(info) ?? throw new Render.RenderException("Could not allocate a mask surface.");
        matte.Canvas.Clear(masks[0].Mode == MaskMode.Subtract ? SKColors.White : SKColors.Transparent);

        foreach (var m in masks)
        {
            using var shape = Shape(m, w, h, clipFrame, k);
            using var paint = new SKPaint
            {
                BlendMode = m.Mode switch { MaskMode.Subtract => SKBlendMode.DstOut, MaskMode.Intersect => SKBlendMode.DstIn, _ => SKBlendMode.SrcOver },
            };
            matte.Canvas.DrawImage(shape, 0, 0, paint);
        }
        matte.Canvas.Flush();
        using var matteImage = matte.Snapshot();

        using var result = SKSurface.Create(info)!;
        result.Canvas.Clear(SKColors.Transparent);
        result.Canvas.DrawImage(image, 0, 0);
        using (var p = new SKPaint { BlendMode = SKBlendMode.DstIn })
            result.Canvas.DrawImage(matteImage, 0, 0, p);
        result.Canvas.Flush();
        return result.Snapshot();
    }

    /// <summary>
    /// The closed outline of a path mask in pixels of a w×h picture: straight segments where both inner handles are zero,
    /// cubic Bézier segments otherwise (control points = vertex + handle).
    /// </summary>
    public static SKPath BuildPath(IReadOnlyList<MaskPoint> pts, int w, int h)
    {
        SKPoint P(double x, double y) => new((float)(x / 100 * w), (float)(y / 100 * h));
        var path = new SKPath { FillType = SKPathFillType.Winding };
        path.MoveTo(P(pts[0].X, pts[0].Y));
        for (var i = 0; i < pts.Count; i++)
        {
            var a = pts[i];
            var b = pts[(i + 1) % pts.Count];
            if (a.OutX == 0 && a.OutY == 0 && b.InX == 0 && b.InY == 0) path.LineTo(P(b.X, b.Y));
            else path.CubicTo(P(a.X + a.OutX, a.Y + a.OutY), P(b.X + b.InX, b.Y + b.InY), P(b.X, b.Y));
        }
        path.Close();
        return path;
    }

    /// <summary>One mask as a white-on-transparent image (inversion and opacity applied).</summary>
    private static SKImage Shape(Mask m, int w, int h, double t, double k)
    {
        double P(string name) => EffectCatalog.MaskValue(m, name, t);
        var cx = (float)(P("centerX") / 100 * w);
        var cy = (float)(P("centerY") / 100 * h);
        var expansion = P("expansion") * k;
        var mw = (float)Math.Max(0, P("width") / 100 * w + 2 * expansion);
        var mh = (float)Math.Max(0, P("height") / 100 * h + 2 * expansion);
        var feather = (float)(P("feather") * k);
        var alpha = (byte)Math.Round(255 * Math.Clamp(P("opacity") / 100, 0, 1));

        using var s = SKSurface.Create(new SKImageInfo(w, h, SKColorType.Rgba8888, SKAlphaType.Premul))!;
        var c = s.Canvas;
        c.Clear(m.Inverted ? SKColors.White.WithAlpha(alpha) : SKColors.Transparent);
        using var paint = new SKPaint
        {
            IsAntialias = true,
            Color = SKColors.White.WithAlpha(m.Inverted ? (byte)255 : alpha),
            BlendMode = m.Inverted ? SKBlendMode.DstOut : SKBlendMode.SrcOver,
            MaskFilter = feather > 0.05f ? SKMaskFilter.CreateBlur(SKBlurStyle.Normal, feather / 2) : null,
        };
        if (m.Shape == MaskShape.Path)
        {
            // Path masks: vertices in picture space; expansion strokes the outline outward (or cuts it inward).
            if (m.Points is not { Count: >= Mask.MinPathPoints } pts) { c.Flush(); return s.Snapshot(); }
            using var path = BuildPath(pts, w, h);
            c.DrawPath(path, paint);
            if (Math.Abs(expansion) > 0.05)
            {
                using var edge = new SKPaint
                {
                    IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = (float)(2 * Math.Abs(expansion)), StrokeJoin = SKStrokeJoin.Round,
                    Color = paint.Color, MaskFilter = paint.MaskFilter,
                    // Growing adds the stroke like the fill; shrinking removes it (inverse for an inverted mask).
                    BlendMode = (expansion > 0) != m.Inverted ? SKBlendMode.SrcOver : SKBlendMode.DstOut,
                };
                // Removing uses full strength; adding back uses the mask's opacity (inside for normal, outside for inverted).
                edge.Color = edge.BlendMode == SKBlendMode.DstOut ? SKColors.White : SKColors.White.WithAlpha(alpha);
                c.DrawPath(path, edge);
            }
            c.Flush();
            return s.Snapshot();
        }
        c.Save();
        c.Translate(cx, cy);
        c.RotateDegrees((float)P("rotation"));
        var rect = new SKRect(-mw / 2, -mh / 2, mw / 2, mh / 2);
        if (m.Shape == MaskShape.Ellipse) c.DrawOval(rect, paint);
        else c.DrawRect(rect, paint);
        c.Restore();
        c.Flush();
        return s.Snapshot();
    }
}
