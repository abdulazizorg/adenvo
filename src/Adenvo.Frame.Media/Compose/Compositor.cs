using System.Runtime.InteropServices;
using Adenvo.Frame.Core.Model;
using Adenvo.Frame.Media.Render;
using SkiaSharp;

namespace Adenvo.Frame.Media.Compose;

/// <summary>A visual clip active at a frame, with its decoded fitted picture (RGBA, full range).</summary>
public sealed record LayerInput(Clip Clip, FitSize Size, byte[] Rgba);

/// <summary>
/// The one compositor used by the viewer, playback and export. Semantics:
/// - Video tracks composite bottom-up in track order over opaque black; hidden (muted) tracks are skipped.
/// - Each clip is fitted inside the frame, its effect stack runs on the fitted picture, then its transform
///   (position offset from centre, scale, rotation about the clip centre, opacity) places it.
/// - Positions and pixel-sized parameters are in sequence pixels, scaled by k = canvas width / sequence width.
/// - An identity transform places the picture at integer offsets with no resampling.
/// </summary>
public static class Compositor
{
    public static RenderedFrame Compose(Sequence seq, long frame, int width, int height, IReadOnlyList<(LayerPlan Plan, LayerInput Input)> layers, bool transparent = false)
    {
        var k = width / (double)seq.Width;
        var info = new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul);
        using var surface = SKSurface.Create(info) ?? throw new RenderException("Could not allocate the frame surface.");
        var canvas = surface.Canvas;
        canvas.Clear(transparent ? SKColors.Transparent : SKColors.Black);
        foreach (var (plan, layer) in layers)
        {
            var clip = plan.Clip;
            var rel = plan.Rel;
            var t = clip.Transform;
            var opacity = Math.Clamp(t.Opacity.At(rel) / 100 * plan.Mix, 0, 1);
            canvas.Save();
            if (plan.Reveal is { } r) canvas.ClipRect(new SKRect((float)(r.X0 * width), (float)(r.Y0 * height), (float)(r.X1 * width), (float)(r.Y1 * height)));
            if (plan.ShiftX != 0) canvas.Translate((float)(plan.ShiftX * width), 0);
            if (plan.Zoom != 1 || plan.Rotate != 0)
            {
                // Transition motion about the frame centre (zoom / spin).
                canvas.Translate(width / 2f, height / 2f);
                canvas.RotateDegrees((float)plan.Rotate);
                canvas.Scale((float)plan.Zoom);
                canvas.Translate(-width / 2f, -height / 2f);
            }
            if (opacity <= 0) { canvas.Restore(); Overlay(canvas, plan, width, height); continue; }
            using var source = ToImage(layer);
            // Effects that draw outside the picture (drop shadow) may return a larger image with a transparent
            // border. With masks the mask works on the picture area, so the picture is not enlarged.
            var effected = EffectProcessor.Apply(source, clip.Effects, rel, k, allowGrow: clip.Masks.Count == 0);
            var margin = (effected.Width - source.Width) / 2;
            var processed = MaskRenderer.Apply(effected, clip.Masks, rel, k);
            if (!ReferenceEquals(processed, effected) && !ReferenceEquals(effected, source)) effected.Dispose();
            try
            {
                var px = t.PositionX.At(rel) * k;
                var py = t.PositionY.At(rel) * k;
                var scale = t.Scale.At(rel) / 100;
                var sx = scale * t.ScaleWidth.At(rel) / 100;
                var sy = scale * t.ScaleHeight.At(rel) / 100;
                var rot = t.Rotation.At(rel);
                using var paint = new SKPaint { Color = SKColors.White.WithAlpha((byte)Math.Round(255 * opacity)), FilterQuality = SKFilterQuality.High };
                if (plan.Blur > 0) paint.ImageFilter = SKImageFilter.CreateBlur((float)(plan.Blur * width), (float)(plan.Blur * width), SKShaderTileMode.Clamp, null);
                if (px == 0 && py == 0 && sx == 1 && sy == 1 && rot == 0)
                {
                    canvas.DrawImage(processed, (width - layer.Size.Width) / 2 - margin, (height - layer.Size.Height) / 2 - margin, paint);
                }
                else if (sx > 0 && sy > 0)
                {
                    canvas.Save();
                    // Anchor = pivot in % of the fitted picture; it is placed where it would be untransformed, so moving it never moves the picture.
                    var ax = t.AnchorX.At(rel) / 100 * layer.Size.Width;
                    var ay = t.AnchorY.At(rel) / 100 * layer.Size.Height;
                    canvas.Translate((float)(width / 2.0 + px + ax - layer.Size.Width / 2.0), (float)(height / 2.0 + py + ay - layer.Size.Height / 2.0));
                    canvas.RotateDegrees((float)rot);
                    canvas.Scale((float)sx, (float)sy);
                    canvas.DrawImage(processed, (float)-ax - margin, (float)-ay - margin, paint);
                    canvas.Restore();
                }
            }
            finally
            {
                if (!ReferenceEquals(processed, source)) processed.Dispose();
            }
            canvas.Restore();
            Overlay(canvas, plan, width, height);
        }
        canvas.Flush();
        var rgba = new byte[width * height * 4];
        var handle = GCHandle.Alloc(rgba, GCHandleType.Pinned);
        try
        {
            // Opaque background: premultiplied and straight alpha are identical. Transparent: read straight alpha.
            var read = transparent ? info.WithAlphaType(SKAlphaType.Unpremul) : info;
            if (!surface.ReadPixels(read, handle.AddrOfPinnedObject(), width * 4, 0, 0)) throw new RenderException("Could not read the composited frame.");
        }
        finally { handle.Free(); }
        return new RenderedFrame(frame, width, height, rgba, transparent);
    }

    /// <summary>Dip transitions: a colour over the whole frame at the plan's alpha.</summary>
    private static void Overlay(SKCanvas canvas, LayerPlan plan, int width, int height)
    {
        if (plan.Overlay is not { } o || o.Alpha <= 0) return;
        using var paint = new SKPaint { Color = new SKColor(o.Argb).WithAlpha((byte)Math.Round(255 * Math.Clamp(o.Alpha, 0, 1))) };
        canvas.DrawRect(0, 0, width, height, paint);
    }

    private static SKImage ToImage(LayerInput layer)
    {
        var info = new SKImageInfo(layer.Size.Width, layer.Size.Height, SKColorType.Rgba8888, SKAlphaType.Unpremul);
        // Never hand Skia a buffer smaller than the size it is told (that would read past the array).
        if (layer.Rgba.LongLength < (long)info.RowBytes * info.Height)
            throw new RenderException($"Layer for clip '{layer.Clip.Id}' has {layer.Rgba.LongLength} bytes, expected {(long)info.RowBytes * info.Height} for {info.Width}×{info.Height}.");
        var handle = GCHandle.Alloc(layer.Rgba, GCHandleType.Pinned);
        try
        {
            using var pixmap = new SKPixmap(info, handle.AddrOfPinnedObject(), info.RowBytes);
            return SKImage.FromPixelCopy(pixmap) ?? throw new RenderException("Could not create a layer image.");
        }
        finally { handle.Free(); }
    }
}
