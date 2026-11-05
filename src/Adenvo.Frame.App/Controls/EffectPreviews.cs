using System.Collections.Immutable;
using System.Runtime.InteropServices;
using Adenvo.Frame.Core.Effects;
using Adenvo.Frame.Core.Model;
using Adenvo.Frame.Media.Compose;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using SkiaSharp;

namespace Adenvo.Frame.App.Controls;

/// <summary>
/// Picture previews for the Effects browser: each effect is run through the real <see cref="EffectProcessor"/> on a
/// small built-in sample scene (sky, sun, hills, colour strip), with example settings strong enough to see.
/// Transitions get a still of their halfway point between two sample shots.
/// </summary>
public static class EffectPreviews
{
    public const int W = 96, H = 54;
    private static readonly Dictionary<string, Bitmap> Cache = [];

    /// <summary>Example settings used for thumbnails and hover previews (defaults are often "no change").</summary>
    public static Effect Demo(string type)
    {
        var fx = EffectCatalog.Create(type);
        (string, double)[] values = type switch
        {
            "gaussian_blur" => [("radius", 6)],
            "directional_blur" => [("length", 18)],
            "mosaic" => [("cell", 8)],
            "sharpen" => [("amount", 150)],
            "color" => [("saturation", 170), ("temperature", 45), ("contrast", 20)],
            "curves" => [("rgb25", 12), ("rgb75", 88)],
            "shadows_highlights" => [("shadows", 90), ("highlights", -60)],
            "glow" => [("threshold", 45), ("radius", 8), ("intensity", 180)],
            "vignette" => [("amount", 85), ("size", 70)],
            "light" => [("intensity", 120), ("ambient", 45)],
            "crop" => [("left", 12), ("right", 12)],
            "radial_blur" => [("amount", 50)],
            "film_grain" => [("amount", 70), ("size", 1)],
            "drop_shadow" => [("distance", 6), ("softness", 4)],
            "color_wheels" => [("liftHue", 200), ("liftAmount", 60), ("gainHue", 35), ("gainAmount", 70)],
            "hsl_secondary" => [("hue", 215), ("range", 60), ("saturation", 90), ("hueShift", 25), ("lightness", -20)],
            _ => [],
        };
        return fx with { Params = values.Aggregate(fx.Params, (p, v) => p.SetItem(v.Item1, new AnimatedValue(v.Item2))) };
    }

    /// <summary>The selected clip's frame (when set), used instead of the built-in scene so cards show your own shot.</summary>
    private static SKImage? _source;
    private static string _sourceKey = "scene";

    /// <summary>Uses <paramref name="rgba"/> (w×h, straight alpha) as the preview picture; null returns to the built-in scene.</summary>
    public static void SetSource(byte[]? rgba, int w, int h, string key)
    {
        _source?.Dispose();
        _source = null;
        _sourceKey = "scene";
        if (rgba is null) return;
        var info = new SKImageInfo(w, h, SKColorType.Rgba8888, SKAlphaType.Unpremul);
        var pin = GCHandle.Alloc(rgba, GCHandleType.Pinned);
        try
        {
            using var pixmap = new SKPixmap(info, pin.AddrOfPinnedObject(), info.RowBytes);
            _source = SKImage.FromPixelCopy(pixmap);
            _sourceKey = key;
        }
        finally { pin.Free(); }
    }

    /// <summary>Preview picture at the given size: the selected clip's frame or the built-in scene.</summary>
    private static SKImage Picture(int w, int h)
    {
        if (_source is null) return Sample(w, h);
        using var surface = SKSurface.Create(new SKImageInfo(w, h, SKColorType.Rgba8888, SKAlphaType.Premul))!;
        var scale = Math.Max((float)w / _source.Width, (float)h / _source.Height);
        var dw = _source.Width * scale;
        var dh = _source.Height * scale;
        using var paint = new SKPaint { FilterQuality = SKFilterQuality.High };
        surface.Canvas.DrawImage(_source, new SKRect((w - dw) / 2, (h - dh) / 2, (w + dw) / 2, (h + dh) / 2), paint);
        return surface.Snapshot();
    }

    /// <summary>
    /// The built-in sample scene (deterministic): sunset sky with a sun glow, layered mountains, a lake with the sky's
    /// reflection, pine silhouettes and a small colour strip so colour effects are easy to read.
    /// </summary>
    public static SKImage Sample(int w, int h, bool warm = false)
    {
        using var surface = SKSurface.Create(new SKImageInfo(w, h, SKColorType.Rgba8888, SKAlphaType.Premul))!;
        var c = surface.Canvas;
        SKColor[] skyColors = warm ? [new SKColor(70, 40, 110), new SKColor(235, 110, 90), new SKColor(255, 200, 120)] : [new SKColor(30, 70, 150), new SKColor(110, 160, 220), new SKColor(250, 210, 160)];
        using (var sky = new SKPaint { Shader = SKShader.CreateLinearGradient(new SKPoint(0, 0), new SKPoint(0, h * 0.62f), skyColors, [0, 0.6f, 1], SKShaderTileMode.Clamp) })
            c.DrawRect(0, 0, w, h * 0.62f, sky);
        var sunX = w * 0.68f;
        var sunY = h * 0.42f;
        using (var glow = new SKPaint { Shader = SKShader.CreateRadialGradient(new SKPoint(sunX, sunY), h * 0.45f, [new SKColor(255, 240, 200, 200), new SKColor(255, 200, 140, 0)], SKShaderTileMode.Clamp) })
            c.DrawRect(0, 0, w, h * 0.62f, glow);
        using (var sun = new SKPaint { Color = new SKColor(255, 246, 220), IsAntialias = true }) c.DrawCircle(sunX, sunY, h * 0.07f, sun);
        void Ridge(float baseY, float amp, float phase, SKColor color)
        {
            using var path = new SKPath();
            path.MoveTo(0, h * 0.62f);
            for (var x = 0; x <= w; x += Math.Max(1, w / 24))
                path.LineTo(x, h * (baseY - amp * (float)(0.5 + 0.5 * Math.Sin(x / (double)w * 7 + phase) * Math.Cos(x / (double)w * 3.1 + phase * 2))));
            path.LineTo(w, h * 0.62f);
            path.Close();
            using var p = new SKPaint { Color = color, IsAntialias = true };
            c.DrawPath(path, p);
        }
        Ridge(0.56f, 0.22f, 0.3f, warm ? new SKColor(110, 70, 110) : new SKColor(90, 110, 150));
        Ridge(0.62f, 0.16f, 1.7f, warm ? new SKColor(70, 40, 70) : new SKColor(50, 75, 105));
        // Lake: the sky mirrored, darker.
        c.Save();
        c.ClipRect(new SKRect(0, h * 0.62f, w, h));
        c.Scale(1, -1, 0, h * 0.62f);
        using (var water = new SKPaint { Shader = SKShader.CreateLinearGradient(new SKPoint(0, 0), new SKPoint(0, h * 0.62f), skyColors, [0, 0.6f, 1], SKShaderTileMode.Clamp), ColorFilter = SKColorFilter.CreateBlendMode(new SKColor(0, 20, 40, 90), SKBlendMode.SrcOver) })
            c.DrawRect(0, 0, w, h * 0.62f, water);
        c.Restore();
        using (var shore = new SKPaint { Color = new SKColor(25, 40, 30), IsAntialias = true })
        {
            c.DrawRect(0, h * 0.86f, w, h * 0.14f, shore);
            for (var i = 0; i < 6; i++)
            {
                var x = w * (0.04f + i * 0.055f);
                var top = h * (0.58f + (i % 3) * 0.04f);
                using var tree = new SKPath();
                tree.MoveTo(x, top);
                tree.LineTo(x + w * 0.035f, h * 0.9f);
                tree.LineTo(x - w * 0.035f, h * 0.9f);
                tree.Close();
                c.DrawPath(tree, shore);
            }
        }
        SKColor[] strip = [SKColors.Red, SKColors.Yellow, SKColors.Lime, SKColors.Cyan, SKColors.Blue, SKColors.Magenta];
        for (var i = 0; i < strip.Length; i++)
            using (var p = new SKPaint { Color = strip[i] }) c.DrawRect(w * 0.72f + i * w * 0.04f, h * 0.9f, w * 0.04f, h * 0.06f, p);
        return surface.Snapshot();
    }

    public static Bitmap Effect(string type)
    {
        if (Cache.TryGetValue($"fx:{type}:{_sourceKey}", out var cached)) return cached;
        using var sample = Picture(W * 2, H * 2);
        var fx = Demo(type);
        if (type == "drop_shadow")
        {
            // A shadow needs transparency around the picture: show it on a smaller card.
            using var card = Picture(W, H);
            using var shadowed = EffectProcessor.Apply(card, [fx], 0, 1, allowGrow: true);
            using var surface = SKSurface.Create(new SKImageInfo(W * 2, H * 2))!;
            surface.Canvas.Clear(new SKColor(70, 74, 82));
            surface.Canvas.DrawImage(shadowed, (W * 2 - shadowed.Width) / 2f, (H * 2 - shadowed.Height) / 2f);
            using var shot = surface.Snapshot();
            return Remember($"fx:{type}:{_sourceKey}", ToBitmap(shot));
        }
        using var result = EffectProcessor.Apply(sample, [fx], 3, 1);
        return Remember($"fx:{type}:{_sourceKey}", ToBitmap(result));
    }

    /// <summary>Bounded cache: clip-frame previews come and go with the selection.</summary>
    private static Bitmap Remember(string key, Bitmap bmp)
    {
        if (Cache.Count > 400) Cache.Clear();
        return Cache[key] = bmp;
    }

    public static Bitmap TitleTemplate(string id)
    {
        if (Cache.TryGetValue("title:" + id, out var cached)) return cached;
        var tpl = TitleTemplates.Find(id)!;
        int w = W * 2, h = H * 2;
        using var sample = Sample(w, h);
        var seq = Project.CreateNew("Preview", new SequenceSettings(1920, 1080, new Core.Time.Rational(30, 1), 48000)).ActiveSequence;
        var layer = TitleRenderer.Render(new Clip { Id = "preview", MediaId = "", Start = 0, Length = 1, Title = tpl.Content }, seq, w);
        using var surface = SKSurface.Create(new SKImageInfo(w, h, SKColorType.Rgba8888, SKAlphaType.Premul))!;
        var c = surface.Canvas;
        using (var dim = new SKPaint { Color = SKColors.White.WithAlpha(150) }) c.DrawImage(sample, 0, 0, dim);
        var info = new SKImageInfo(layer.Size.Width, layer.Size.Height, SKColorType.Rgba8888, SKAlphaType.Unpremul);
        var pin = GCHandle.Alloc(layer.Rgba, GCHandleType.Pinned);
        try
        {
            using var pixmap = new SKPixmap(info, pin.AddrOfPinnedObject(), info.RowBytes);
            using var image = SKImage.FromPixelCopy(pixmap);
            c.DrawImage(image, (float)((w - layer.Size.Width) / 2.0 + tpl.OffsetX * w), (float)((h - layer.Size.Height) / 2.0 + tpl.OffsetY * h));
        }
        finally { pin.Free(); }
        using var shot = surface.Snapshot();
        return Cache["title:" + id] = ToBitmap(shot);
    }

    /// <summary>A decorative frame drawn over the sample scene, rendered by the same shape renderer as the timeline.</summary>
    public static Bitmap Frame(string id)
    {
        if (Cache.TryGetValue("frame:" + id, out var cached)) return cached;
        var frame = ShapeFrames.Find(id)!;
        int w = W * 2, h = H * 2;
        using var sample = Sample(w, h);
        var seq = Project.CreateNew("Preview", new SequenceSettings(1920, 1080, new Core.Time.Rational(30, 1), 48000)).ActiveSequence;
        var content = ShapeFrames.ContentFor(frame, seq.Width, seq.Height);
        var layer = TitleRenderer.Render(new Clip { Id = "preview", MediaId = "", Start = 0, Length = 1, Title = content }, seq, w);
        var b = TitleRenderer.ShapeBounds(content.ShapePath!);
        var k = w / (double)seq.Width;
        using var surface = SKSurface.Create(new SKImageInfo(w, h, SKColorType.Rgba8888, SKAlphaType.Premul))!;
        var c = surface.Canvas;
        c.DrawImage(sample, 0, 0);
        var info = new SKImageInfo(layer.Size.Width, layer.Size.Height, SKColorType.Rgba8888, SKAlphaType.Unpremul);
        var pin = GCHandle.Alloc(layer.Rgba, GCHandleType.Pinned);
        try
        {
            using var pixmap = new SKPixmap(info, pin.AddrOfPinnedObject(), info.RowBytes);
            using var image = SKImage.FromPixelCopy(pixmap);
            var cx = (b.X + b.W / 2) * k;
            var cy = (b.Y + b.H / 2) * k;
            c.DrawImage(image, (float)(cx - layer.Size.Width / 2.0), (float)(cy - layer.Size.Height / 2.0));
        }
        finally { pin.Free(); }
        using var shot = surface.Snapshot();
        return Cache["frame:" + id] = ToBitmap(shot);
    }

    public static Bitmap Transition(string type)
    {
        if (Cache.TryGetValue("tr:" + type, out var cached)) return cached;
        int w = W * 2, h = H * 2;
        using var a = Sample(w, h);
        using var b = Sample(w, h, warm: true);
        using var surface = SKSurface.Create(new SKImageInfo(w, h, SKColorType.Rgba8888, SKAlphaType.Premul))!;
        var c = surface.Canvas;
        c.DrawImage(a, 0, 0);
        using var half = new SKPaint { Color = SKColors.White.WithAlpha(128) };
        switch (type)
        {
            case "cross_dissolve": c.DrawImage(b, 0, 0, half); break;
            case "dip_to_black": using (var p = new SKPaint { Color = SKColors.Black.WithAlpha(200) }) c.DrawRect(0, 0, w, h, p); break;
            case "dip_to_white": using (var p = new SKPaint { Color = SKColors.White.WithAlpha(200) }) c.DrawRect(0, 0, w, h, p); break;
            case "wipe_left": c.Save(); c.ClipRect(new SKRect(w / 2f, 0, w, h)); c.DrawImage(b, 0, 0); c.Restore(); break;
            case "wipe_right": c.Save(); c.ClipRect(new SKRect(0, 0, w / 2f, h)); c.DrawImage(b, 0, 0); c.Restore(); break;
            case "wipe_up": c.Save(); c.ClipRect(new SKRect(0, h / 2f, w, h)); c.DrawImage(b, 0, 0); c.Restore(); break;
            case "wipe_down": c.Save(); c.ClipRect(new SKRect(0, 0, w, h / 2f)); c.DrawImage(b, 0, 0); c.Restore(); break;
            case "push_left": c.Clear(); c.DrawImage(a, -w / 2f, 0); c.DrawImage(b, w / 2f, 0); break;
            case "push_right": c.Clear(); c.DrawImage(a, w / 2f, 0); c.DrawImage(b, -w / 2f, 0); break;
            case "slide_left": c.DrawImage(b, w / 2f, 0); break;
            case "slide_right": c.DrawImage(b, -w / 2f, 0); break;
            case "zoom_dissolve": c.Save(); c.Scale(1.12f, 1.12f, w / 2f, h / 2f); c.DrawImage(a, 0, 0); c.Restore(); c.Save(); c.Scale(1.12f, 1.12f, w / 2f, h / 2f); c.DrawImage(b, 0, 0, half); c.Restore(); break;
            case "blur_dissolve": using (var blur = new SKPaint { ImageFilter = SKImageFilter.CreateBlur(4, 4) }) { c.Clear(); c.DrawImage(a, 0, 0, blur); } using (var blur2 = new SKPaint { ImageFilter = SKImageFilter.CreateBlur(4, 4), Color = SKColors.White.WithAlpha(128) }) c.DrawImage(b, 0, 0, blur2); break;
            case "spin": c.Clear(SKColors.Black); c.Save(); c.RotateDegrees(-30, w / 2f, h / 2f); c.Scale(0.7f, 0.7f, w / 2f, h / 2f); c.DrawImage(b, 0, 0); c.Restore(); break;
            default: c.DrawImage(b, 0, 0, half); break;
        }
        using var shot2 = surface.Snapshot();
        return Cache["tr:" + type] = ToBitmap(shot2);
    }

    private static Bitmap ToBitmap(SKImage image)
    {
        using var bmp = new SKBitmap(new SKImageInfo(image.Width, image.Height, SKColorType.Rgba8888, SKAlphaType.Unpremul));
        image.ReadPixels(bmp.Info, bmp.GetPixels(), bmp.RowBytes, 0, 0);
        var wb = new WriteableBitmap(new PixelSize(image.Width, image.Height), new Vector(96, 96), PixelFormat.Rgba8888, AlphaFormat.Unpremul);
        using var fb = wb.Lock();
        var bytes = new byte[bmp.RowBytes * bmp.Height];
        Marshal.Copy(bmp.GetPixels(), bytes, 0, bytes.Length);
        for (var y = 0; y < image.Height; y++) Marshal.Copy(bytes, y * bmp.RowBytes, fb.Address + y * fb.RowBytes, image.Width * 4);
        return wb;
    }
}
