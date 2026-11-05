using Adenvo.Frame.Core.Effects;
using Adenvo.Frame.Core.Model;
using SkiaSharp;

namespace Adenvo.Frame.Media.Compose;

/// <summary>
/// Applies a clip's effect stack to its fitted picture with Skia (CPU raster). Pixel-sized parameters are
/// given in sequence pixels and multiplied by <c>k</c> (canvas width / sequence width), so a preview at half
/// size and the full-size export show the same result.
/// </summary>
public static class EffectProcessor
{
    /// <param name="allowGrow">
    /// When true, a drop shadow first centres the picture on a transparent border wide enough for the shadow, so the
    /// result can be larger than the input (by the same amount on every side). Effects after it see the larger image.
    /// </param>
    public static SKImage Apply(SKImage image, IReadOnlyList<Effect> effects, double clipFrame, double k, bool allowGrow = false)
    {
        var current = image;
        var grown = false;
        foreach (var fx in effects)
        {
            if (!fx.Enabled) continue;
            double P(string name) => EffectCatalog.Value(fx, name, clipFrame);
            if (allowGrow && !grown && fx.Type == "drop_shadow" && Margin([fx], clipFrame, k) is var m and > 0)
            {
                grown = true;
                var padded = Pad(current, m);
                if (!ReferenceEquals(current, image)) current.Dispose();
                current = padded;
            }
            var next = fx.Type switch
            {
                "gaussian_blur" => Blur(current, P("radius") * k),
                "directional_blur" => Directional(current, P("length") * k, P("angle")),
                "mosaic" => Mosaic(current, Math.Max(1, P("cell") * k)),
                "sharpen" => Sharpen(current, P("amount") / 100),
                "color" => ColorCorrect(current, P("exposure"), P("contrast"), P("brightness"), P("saturation"), P("temperature"), P("tint")),
                "curves" => Curves(current, fx, clipFrame),
                "color_wheels" => Wheels(current, fx, clipFrame),
                "corner_pin" => Pin(current, PinCorners(fx, clipFrame, current.Width, current.Height)),
                "sky" => Sky(current, (int)Math.Round(P("preset")), P("strength") / 100, P("horizon") / 100, P("sensitivity") / 100, P("softness") / 100, P("clouds") / 100, P("relight") / 100),
                "hsl_secondary" => Hsl(current, P("hue"), P("range"), P("softness") / 100, P("minSat") / 100, P("hueShift"), P("saturation") / 100, P("lightness") / 100),
                "black_white" =>Matrix(current, BlackWhiteMatrix(P("amount") / 100)),
                "tint" => Matrix(current, TintMatrix(P("hue"), P("saturation") / 100, P("amount") / 100)),
                "invert" => Matrix(current, InvertMatrix(P("amount") / 100)),
                "shadows_highlights" => Table(current, ShadowsHighlights(P("shadows") / 100, P("highlights") / 100)),
                "radial_blur" => Radial(current, P("amount") / 100, P("centerX") / 100, P("centerY") / 100),
                "film_grain" => Grain(current, P("amount") / 100, P("size") * k, clipFrame),
                "drop_shadow" => Shadow(current, P("distance") * k, P("angle"), P("softness") * k, P("opacity") / 100),
                "glow" =>Glow(current, P("threshold") / 100, P("radius") * k, P("intensity") / 100),
                "vignette" => Vignette(current, P("amount") / 100, P("size") / 100, P("softness") / 100),
                "light" => Light(current, P("x") / 100, P("y") / 100, P("radius") / 100, P("intensity") / 100, P("warmth") / 100, P("ambient") / 100),
                "crop" => Crop(current, P("left") / 100, P("right") / 100, P("top") / 100, P("bottom") / 100),
                _ => current,
            };
            if (!ReferenceEquals(next, current) && !ReferenceEquals(current, image)) current.Dispose();
            current = next;
        }
        return current;
    }

    private static SKImage Draw(SKImage src, Action<SKCanvas> draw, SKColorType type = SKColorType.Rgba8888)
    {
        using var surface = SKSurface.Create(new SKImageInfo(src.Width, src.Height, type, SKAlphaType.Premul))
            ?? throw new InvalidOperationException("Could not allocate an effect surface.");
        surface.Canvas.Clear(SKColors.Transparent);
        draw(surface.Canvas);
        surface.Canvas.Flush();
        var snap = surface.Snapshot();
        if (type == SKColorType.Rgba8888) return snap;
        // Back to 8-bit after high-precision accumulation.
        using (snap) return Convert(snap);
    }

    private static SKImage Convert(SKImage src)
    {
        using var surface = SKSurface.Create(new SKImageInfo(src.Width, src.Height, SKColorType.Rgba8888, SKAlphaType.Premul))!;
        surface.Canvas.DrawImage(src, 0, 0);
        return surface.Snapshot();
    }

    // Blur: sigma = radius / 2. Clamp tile mode repeats edge pixels so the clip's border does not darken.
    private static SKImage Blur(SKImage src, double radius)
    {
        var sigma = (float)(radius / 2);
        if (sigma < 0.05f) return src;
        return Draw(src, c =>
        {
            using var paint = new SKPaint { ImageFilter = SKImageFilter.CreateBlur(sigma, sigma, SKShaderTileMode.Clamp, null) };
            c.DrawImage(src, 0, 0, paint);
        });
    }

    // Directional blur: average of N edge-clamped copies along the direction, accumulated in half-float.
    private static SKImage Directional(SKImage src, double length, double angleDeg)
    {
        if (length < 0.5) return src;
        var n = (int)Math.Clamp(Math.Ceiling(length), 2, 96);
        var rad = angleDeg * Math.PI / 180;
        var (dx, dy) = (Math.Cos(rad) * length, Math.Sin(rad) * length);
        var w = 1f / n;
        return Draw(src, c =>
        {
            using var paint = new SKPaint { BlendMode = SKBlendMode.Plus, ColorFilter = SKColorFilter.CreateColorMatrix(Scale(1, w)) };
            for (var i = 0; i < n; i++)
            {
                var t = i / (double)(n - 1) - 0.5;
                using var shader = src.ToShader(SKShaderTileMode.Clamp, SKShaderTileMode.Clamp, SKMatrix.CreateTranslation((float)(dx * t), (float)(dy * t)));
                paint.Shader = shader;
                c.DrawRect(0, 0, src.Width, src.Height, paint);
            }
        }, SKColorType.RgbaF16);
    }

    // Mosaic: area-average into cells, then nearest-neighbour back up.
    private static SKImage Mosaic(SKImage src, double cell)
    {
        var w = Math.Max(1, (int)Math.Ceiling(src.Width / cell));
        var h = Math.Max(1, (int)Math.Ceiling(src.Height / cell));
        using var small = SKSurface.Create(new SKImageInfo(w, h, SKColorType.Rgba8888, SKAlphaType.Premul))!;
        using (var p = new SKPaint { FilterQuality = SKFilterQuality.High })
            small.Canvas.DrawImage(src, new SKRect(0, 0, (float)(src.Width / cell), (float)(src.Height / cell)), p);
        using var cells = small.Snapshot();
        return Draw(src, c =>
        {
            using var p = new SKPaint { FilterQuality = SKFilterQuality.None };
            c.DrawImage(cells, new SKRect(0, 0, (float)(w * cell), (float)(h * cell)), p);
        });
    }

    private static SKImage Sharpen(SKImage src, double amount)
    {
        if (amount <= 0) return src;
        var a = (float)amount;
        float[] kernel = [0, -a, 0, -a, 1 + 4 * a, -a, 0, -a, 0];
        return Draw(src, c =>
        {
            using var paint = new SKPaint { ImageFilter = SKImageFilter.CreateMatrixConvolution(new SKSizeI(3, 3), kernel, 1, 0, new SKPointI(1, 1), SKShaderTileMode.Clamp, false) };
            c.DrawImage(src, 0, 0, paint);
        });
    }

    private static float[] Scale(float rgb, float alpha) =>
    [
        rgb, 0, 0, 0, 0,
        0, rgb, 0, 0, 0,
        0, 0, rgb, 0, 0,
        0, 0, 0, alpha, 0,
    ];

    /// <summary>Builds the 4×5 colour matrix (Skia: normalised 0..1 offsets) for the Color Correction effect.</summary>
    public static float[] ColorMatrix(double exposure, double contrast, double brightness, double saturation, double temperature, double tint)
    {
        var gain = Math.Pow(2, exposure);
        var c = 1 + contrast / 100;              // contrast pivots around mid grey
        var b = brightness / 100 * 0.5;
        var s = saturation / 100;
        // Rec.709 luma weights for saturation.
        const double lr = 0.2126, lg = 0.7152, lb = 0.0722;
        double[,] sat =
        {
            { lr * (1 - s) + s, lg * (1 - s), lb * (1 - s) },
            { lr * (1 - s), lg * (1 - s) + s, lb * (1 - s) },
            { lr * (1 - s), lg * (1 - s), lb * (1 - s) + s },
        };
        // White balance: warm raises red and lowers blue; tint moves green against magenta.
        double[] wb = [1 + temperature / 100 * 0.25, 1 - tint / 100 * 0.25, 1 - temperature / 100 * 0.25];
        var m = new float[20];
        for (var r = 0; r < 3; r++)
        {
            for (var col = 0; col < 3; col++) m[r * 5 + col] = (float)(sat[r, col] * wb[r] * gain * c);
            m[r * 5 + 4] = (float)(0.5 - 0.5 * c + b);
        }
        m[18] = 1;
        return m;
    }

    private static SKImage ColorCorrect(SKImage src, double exposure, double contrast, double brightness, double saturation, double temperature, double tint)
    {
        if (exposure == 0 && contrast == 0 && brightness == 0 && saturation == 100 && temperature == 0 && tint == 0) return src;
        var matrix = ColorMatrix(exposure, contrast, brightness, saturation, temperature, tint);
        return Draw(src, c =>
        {
            using var paint = new SKPaint { ColorFilter = SKColorFilter.CreateColorMatrix(matrix) };
            c.DrawImage(src, 0, 0, paint);
        });
    }

    private const double Lr = 0.2126, Lg = 0.7152, Lb = 0.0722;

    private static SKImage Matrix(SKImage src, float[]? m)
    {
        if (m is null) return src;
        return Draw(src, c =>
        {
            using var paint = new SKPaint { ColorFilter = SKColorFilter.CreateColorMatrix(m) };
            c.DrawImage(src, 0, 0, paint);
        });
    }

    /// <summary>Mix of identity and a luma-only matrix that outputs <paramref name="color"/> × luma.</summary>
    private static float[] LumaTo(double amount, double cr, double cg, double cb)
    {
        var m = new float[20];
        double[] col = [cr, cg, cb];
        for (var r = 0; r < 3; r++)
        {
            m[r * 5 + 0] = (float)((1 - amount) * (r == 0 ? 1 : 0) + amount * Lr * col[r]);
            m[r * 5 + 1] = (float)((1 - amount) * (r == 1 ? 1 : 0) + amount * Lg * col[r]);
            m[r * 5 + 2] = (float)((1 - amount) * (r == 2 ? 1 : 0) + amount * Lb * col[r]);
        }
        m[18] = 1;
        return m;
    }

    public static float[]? BlackWhiteMatrix(double amount) => amount <= 0 ? null : LumaTo(amount, 1, 1, 1);

    public static float[]? TintMatrix(double hueDeg, double saturation, double amount)
    {
        if (amount <= 0) return null;
        // Colour of full brightness with the given hue and saturation; luma keeps the picture's tones.
        var h = (hueDeg % 360 + 360) % 360 / 60;
        var x = 1 - Math.Abs(h % 2 - 1);
        var (r, g, b) = h switch { < 1 => (1.0, x, 0.0), < 2 => (x, 1.0, 0.0), < 3 => (0.0, 1.0, x), < 4 => (0.0, x, 1.0), < 5 => (x, 0.0, 1.0), _ => (1.0, 0.0, x) };
        r = 1 - saturation + saturation * r; g = 1 - saturation + saturation * g; b = 1 - saturation + saturation * b;
        // Normalise so the tint keeps the luma of grey.
        var luma = Lr * r + Lg * g + Lb * b;
        return LumaTo(amount, r / luma, g / luma, b / luma);
    }

    public static float[]? InvertMatrix(double amount)
    {
        if (amount <= 0) return null;
        var s = (float)(1 - 2 * amount);
        var o = (float)amount;
        return [s, 0, 0, 0, o, 0, s, 0, 0, o, 0, 0, s, 0, o, 0, 0, 0, 1, 0];
    }

    /// <summary>Tone table: shadows weight peaks near 1/3, highlights weight near 2/3 (both 0 at black and white).</summary>
    public static byte[]? ShadowsHighlights(double shadows, double highlights)
    {
        if (shadows == 0 && highlights == 0) return null;
        var t = new byte[256];
        for (var i = 0; i < 256; i++)
        {
            var x = i / 255.0;
            var ws = 6.75 * x * (1 - x) * (1 - x); // max 1 at x = 1/3
            var wh = 6.75 * x * x * (1 - x);       // max 1 at x = 2/3
            t[i] = (byte)Math.Round(Math.Clamp(x + 0.25 * shadows * ws + 0.25 * highlights * wh, 0, 1) * 255);
        }
        return t;
    }

    /// <summary>Corner Pin destination corners (top-left, top-right, bottom-right, bottom-left) in picture pixels.</summary>
    public static SKPoint[] PinCorners(Effect fx, double clipFrame, double w, double h)
    {
        double P(string n) => EffectCatalog.Value(fx, n, clipFrame) / 100;
        return
        [
            new((float)(P("tlX") * w), (float)(P("tlY") * h)),
            new((float)(w + P("trX") * w), (float)(P("trY") * h)),
            new((float)(w + P("brX") * w), (float)(h + P("brY") * h)),
            new((float)(P("blX") * w), (float)(h + P("blY") * h)),
        ];
    }

    /// <summary>Perspective matrix taking the w×h rectangle onto the quad (Heckbert's square-to-quad).</summary>
    public static SKMatrix QuadMatrix(float w, float h, SKPoint[] q)
    {
        double x0 = q[0].X, y0 = q[0].Y, x1 = q[1].X, y1 = q[1].Y, x2 = q[2].X, y2 = q[2].Y, x3 = q[3].X, y3 = q[3].Y;
        double dx1 = x1 - x2, dx2 = x3 - x2, dx3 = x0 - x1 + x2 - x3;
        double dy1 = y1 - y2, dy2 = y3 - y2, dy3 = y0 - y1 + y2 - y3;
        double g = 0, k = 0;
        if (Math.Abs(dx3) > 1e-9 || Math.Abs(dy3) > 1e-9)
        {
            var den = dx1 * dy2 - dx2 * dy1;
            if (Math.Abs(den) < 1e-12) den = 1e-12;
            g = (dx3 * dy2 - dx2 * dy3) / den;
            k = (dx1 * dy3 - dx3 * dy1) / den;
        }
        double a = x1 - x0 + g * x1, b = x3 - x0 + k * x3, c = x0;
        double d = y1 - y0 + g * y1, e = y3 - y0 + k * y3, f = y0;
        return new SKMatrix((float)(a / w), (float)(b / h), (float)c, (float)(d / w), (float)(e / h), (float)f, (float)(g / w), (float)(k / h), 1);
    }

    private static SKImage Pin(SKImage src, SKPoint[] corners)
    {
        var w = src.Width;
        var h = src.Height;
        if (Math.Abs(corners[0].X) < 0.01 && Math.Abs(corners[0].Y) < 0.01 && Math.Abs(corners[1].X - w) < 0.01 && Math.Abs(corners[1].Y) < 0.01 &&
            Math.Abs(corners[2].X - w) < 0.01 && Math.Abs(corners[2].Y - h) < 0.01 && Math.Abs(corners[3].X) < 0.01 && Math.Abs(corners[3].Y - h) < 0.01) return src;
        var m = QuadMatrix(w, h, corners);
        return Draw(src, c =>
        {
            c.SetMatrix(m);
            using var paint = new SKPaint { FilterQuality = SKFilterQuality.High, IsAntialias = true };
            c.DrawImage(src, 0, 0, paint);
        });
    }

    /// <summary>Unit colour direction of a hue with the mean removed, so pushing it keeps a grey's brightness.</summary>
    public static (double R, double G, double B) HueDirection(double hueDeg)
    {
        var h = (hueDeg % 360 + 360) % 360 / 60;
        var x = 1 - Math.Abs(h % 2 - 1);
        var (r, g, b) = h switch { < 1 => (1.0, x, 0.0), < 2 => (x, 1.0, 0.0), < 3 => (0.0, 1.0, x), < 4 => (0.0, x, 1.0), < 5 => (x, 0.0, 1.0), _ => (1.0, 0.0, x) };
        var mean = (r + g + b) / 3;
        return (r - mean, g - mean, b - mean);
    }

    /// <summary>Lift / gamma / gain tables per channel: y = x·gain + lift·(1 − x), then y^(1/γ).</summary>
    public static (byte[] R, byte[] G, byte[] B)? WheelTables(Effect fx, double clipFrame)
    {
        double P(string n) => EffectCatalog.Value(fx, n, clipFrame);
        var (lh, la, ll) = (P("liftHue"), P("liftAmount") / 100, P("liftLuma") / 100);
        var (mh, ma, ml) = (P("gammaHue"), P("gammaAmount") / 100, P("gammaLuma") / 100);
        var (gh, ga, gl) = (P("gainHue"), P("gainAmount") / 100, P("gainLuma") / 100);
        if (la == 0 && ll == 0 && ma == 0 && ml == 0 && ga == 0 && gl == 0) return null;
        var ld = HueDirection(lh); var md = HueDirection(mh); var gd = HueDirection(gh);
        byte[] Channel(double l, double m, double g)
        {
            var lift = ll * 0.25 + la * 0.3 * l;
            var gain = 1 + gl * 0.5 + ga * 0.4 * g;
            var gamma = Math.Pow(2, ml + ma * 0.8 * m); // >1 brightens midtones
            var t = new byte[256];
            for (var i = 0; i < 256; i++)
            {
                var x = i / 255.0;
                var y = Math.Clamp(x * gain + lift * (1 - x), 0, 1);
                t[i] = (byte)Math.Round(Math.Pow(y, 1 / gamma) * 255);
            }
            return t;
        }
        return (Channel(ld.R, md.R, gd.R), Channel(ld.G, md.G, gd.G), Channel(ld.B, md.B, gd.B));
    }

    private static SKImage Wheels(SKImage src, Effect fx, double clipFrame)
    {
        if (WheelTables(fx, clipFrame) is not { } t) return src;
        var alpha = Enumerable.Range(0, 256).Select(i => (byte)i).ToArray();
        return Draw(src, c =>
        {
            using var paint = new SKPaint { ColorFilter = SKColorFilter.CreateTable(alpha, t.R, t.G, t.B) };
            c.DrawImage(src, 0, 0, paint);
        });
    }

    /// <summary>
    /// HSL secondary: pixels whose hue is within ±range/2 of the target (with a soft edge, and not near-grey) get their
    /// hue, saturation and lightness changed. CPU per pixel on unpremultiplied colour.
    /// </summary>
    private static SKImage Hsl(SKImage src, double targetHue, double range, double softness, double minSat, double hueShift, double sat, double light)
    {
        if (hueShift == 0 && sat == 0 && light == 0) return src;
        var info = new SKImageInfo(src.Width, src.Height, SKColorType.Rgba8888, SKAlphaType.Unpremul);
        var px = new byte[info.BytesSize];
        var handle = System.Runtime.InteropServices.GCHandle.Alloc(px, System.Runtime.InteropServices.GCHandleType.Pinned);
        try { if (!src.ReadPixels(info, handle.AddrOfPinnedObject(), info.RowBytes, 0, 0)) return src; }
        finally { handle.Free(); }
        var half = range / 2;
        var feather = Math.Max(1e-6, half * softness);
        for (var i = 0; i < px.Length; i += 4)
        {
            double r = px[i] / 255.0, g = px[i + 1] / 255.0, b = px[i + 2] / 255.0;
            var max = Math.Max(r, Math.Max(g, b));
            var min = Math.Min(r, Math.Min(g, b));
            var d = max - min;
            var l = (max + min) / 2;
            var s = d == 0 ? 0 : d / (1 - Math.Abs(2 * l - 1));
            if (s < minSat * 0.5) continue;
            double h;
            if (d == 0) continue;
            if (max == r) h = 60 * (((g - b) / d) % 6);
            else if (max == g) h = 60 * ((b - r) / d + 2);
            else h = 60 * ((r - g) / d + 4);
            if (h < 0) h += 360;
            var dist = Math.Abs(((h - targetHue) % 360 + 540) % 360 - 180);
            var w = dist <= half - feather ? 1 : dist >= half ? 0 : (half - dist) / feather;
            if (s < minSat) w *= Math.Clamp((s - minSat * 0.5) / (minSat * 0.5), 0, 1);
            if (w <= 0) continue;
            var nh = (h + hueShift * w + 360) % 360;
            var ns = Math.Clamp(s * (1 + sat * w), 0, 1);
            var nl = Math.Clamp(l + light * w * 0.5 * (light > 0 ? 1 - l : l), 0, 1);
            var c2 = (1 - Math.Abs(2 * nl - 1)) * ns;
            var x2 = c2 * (1 - Math.Abs(nh / 60 % 2 - 1));
            var m2 = nl - c2 / 2;
            var (r2, g2, b2) = nh switch { < 60 => (c2, x2, 0.0), < 120 => (x2, c2, 0.0), < 180 => (0.0, c2, x2), < 240 => (0.0, x2, c2), < 300 => (x2, 0.0, c2), _ => (c2, 0.0, x2) };
            px[i] = (byte)Math.Round(Math.Clamp(r2 + m2, 0, 1) * 255);
            px[i + 1] = (byte)Math.Round(Math.Clamp(g2 + m2, 0, 1) * 255);
            px[i + 2] = (byte)Math.Round(Math.Clamp(b2 + m2, 0, 1) * 255);
        }
        var pin = System.Runtime.InteropServices.GCHandle.Alloc(px, System.Runtime.InteropServices.GCHandleType.Pinned);
        try
        {
            using var pixmap = new SKPixmap(info, pin.AddrOfPinnedObject(), info.RowBytes);
            using var image = SKImage.FromPixelCopy(pixmap);
            return Draw(src, c => c.DrawImage(image, 0, 0));
        }
        finally { pin.Free(); }
    }

    /// <summary>Sky presets: colour at the top of the frame and at the horizon (0..1 RGB).</summary>
    public static readonly (string Name, (double R, double G, double B) Top, (double R, double G, double B) Horizon)[] SkyPresets =
    [
        ("Clear blue", (0.16, 0.38, 0.78), (0.62, 0.80, 0.95)),
        ("Sunset", (0.22, 0.20, 0.48), (1.00, 0.55, 0.25)),
        ("Golden hour", (0.45, 0.55, 0.80), (1.00, 0.82, 0.50)),
        ("Dusk", (0.10, 0.10, 0.30), (0.75, 0.38, 0.55)),
        ("Overcast", (0.55, 0.58, 0.62), (0.82, 0.84, 0.86)),
        ("Night", (0.01, 0.02, 0.07), (0.08, 0.12, 0.25)),
    ];

    /// <summary>Soft sky mask (0..255) from colour and position, blurred by <paramref name="softness"/>.</summary>
    public static byte[] SkyMask(byte[] px, int w, int h, double horizon, double sensitivity, double softness)
    {
        var mask = new byte[w * h];
        var limit = Math.Max(1, horizon * h);
        var thresh = 0.55 - 0.35 * sensitivity;   // brightness needed
        for (var y = 0; y < h && y < limit; y++)
        {
            // Fade out over the last 15 % above the horizon line.
            var pos = Math.Clamp((limit - y) / (limit * 0.15), 0, 1);
            for (var x = 0; x < w; x++)
            {
                var i = (y * w + x) * 4;
                double r = px[i] / 255.0, g = px[i + 1] / 255.0, b = px[i + 2] / 255.0;
                var l = 0.2126 * r + 0.7152 * g + 0.0722 * b;
                var max = Math.Max(r, Math.Max(g, b));
                var sat = max <= 0 ? 0 : (max - Math.Min(r, Math.Min(g, b))) / max;
                var blue = b > r * 1.05 && b >= g * 0.85 ? Math.Clamp((b - r) * 4, 0, 1) : 0;
                var bright = Math.Clamp((l - thresh) / 0.15, 0, 1);
                var white = sat < 0.25 ? Math.Clamp((l - (thresh + 0.15)) / 0.15, 0, 1) : 0; // clouds / hazy sky
                var score = Math.Max(blue * Math.Clamp((l - thresh * 0.6) / 0.15, 0, 1), white) * Math.Max(bright, blue * 0.8);
                mask[y * w + x] = (byte)Math.Round(Math.Clamp(score, 0, 1) * pos * 255);
            }
        }
        var sigma = (float)(softness * 0.02 * Math.Max(w, h) + 0.5);
        var info = new SKImageInfo(w, h, SKColorType.Alpha8, SKAlphaType.Premul);
        var pin = System.Runtime.InteropServices.GCHandle.Alloc(mask, System.Runtime.InteropServices.GCHandleType.Pinned);
        try
        {
            using var pixmap = new SKPixmap(info, pin.AddrOfPinnedObject(), w);
            using var image = SKImage.FromPixelCopy(pixmap);
            using var surface = SKSurface.Create(info)!;
            surface.Canvas.Clear(SKColors.Transparent);
            using var paint = new SKPaint { ImageFilter = SKImageFilter.CreateBlur(sigma, sigma, SKShaderTileMode.Clamp, null) };
            surface.Canvas.DrawImage(image, 0, 0, paint);
            surface.Canvas.Flush();
            surface.ReadPixels(info, pin.AddrOfPinnedObject(), w, 0, 0);
        }
        finally { pin.Free(); }
        return mask;
    }

    private static SKImage Sky(SKImage src, int preset, double strength, double horizon, double sensitivity, double softness, double clouds, double relight)
    {
        if (strength <= 0) return src;
        var (_, top, hor) = SkyPresets[Math.Clamp(preset, 0, SkyPresets.Length - 1)];
        int w = src.Width, h = src.Height;
        var info = new SKImageInfo(w, h, SKColorType.Rgba8888, SKAlphaType.Unpremul);
        var px = new byte[info.BytesSize];
        var pin = System.Runtime.InteropServices.GCHandle.Alloc(px, System.Runtime.InteropServices.GCHandleType.Pinned);
        try
        {
            if (!src.ReadPixels(info, pin.AddrOfPinnedObject(), info.RowBytes, 0, 0)) return src;
            var mask = SkyMask(px, w, h, horizon, sensitivity, softness);
            // Average luma of the detected sky, so cloud detail is kept relative to it.
            double sum = 0, weight = 0;
            for (var i = 0; i < w * h; i += 7) { var m = mask[i] / 255.0; if (m <= 0) continue; sum += m * (0.2126 * px[i * 4] + 0.7152 * px[i * 4 + 1] + 0.0722 * px[i * 4 + 2]) / 255; weight += m; }
            var skyLuma = weight > 0 ? sum / weight : 0.6;
            var limit = Math.Max(1, horizon * h);
            for (var y = 0; y < h; y++)
            {
                var t = Math.Clamp(y / limit, 0, 1);
                var gr = top.R + (hor.R - top.R) * t;
                var gg = top.G + (hor.G - top.G) * t;
                var gb = top.B + (hor.B - top.B) * t;
                for (var x = 0; x < w; x++)
                {
                    var i = (y * w + x) * 4;
                    var m = mask[y * w + x] / 255.0 * strength;
                    double r = px[i] / 255.0, g = px[i + 1] / 255.0, b = px[i + 2] / 255.0;
                    var l = 0.2126 * r + 0.7152 * g + 0.0722 * b;
                    if (m > 0)
                    {
                        // Clouds: brightness relative to the sky's average modulates the new sky colour.
                        var detail = 1 + clouds * (l - skyLuma) * 1.6;
                        var sr = Math.Clamp(gr * detail + clouds * Math.Max(0, l - skyLuma) * 0.6, 0, 1);
                        var sg = Math.Clamp(gg * detail + clouds * Math.Max(0, l - skyLuma) * 0.6, 0, 1);
                        var sb = Math.Clamp(gb * detail + clouds * Math.Max(0, l - skyLuma) * 0.6, 0, 1);
                        r += (sr - r) * m; g += (sg - g) * m; b += (sb - b) * m;
                    }
                    if (relight > 0 && m < 1)
                    {
                        // The rest of the picture takes on the new light: a soft tint towards the horizon colour.
                        var k = relight * 0.35 * (1 - m);
                        var avg = (hor.R + hor.G + hor.B) / 3;
                        r *= 1 + k * (hor.R / Math.Max(0.01, avg) - 1);
                        g *= 1 + k * (hor.G / Math.Max(0.01, avg) - 1);
                        b *= 1 + k * (hor.B / Math.Max(0.01, avg) - 1);
                        var bright = 1 + k * (avg - 0.6) * 0.8; // night darkens, sunny skies brighten a little
                        r *= bright; g *= bright; b *= bright;
                    }
                    px[i] = (byte)Math.Round(Math.Clamp(r, 0, 1) * 255);
                    px[i + 1] = (byte)Math.Round(Math.Clamp(g, 0, 1) * 255);
                    px[i + 2] = (byte)Math.Round(Math.Clamp(b, 0, 1) * 255);
                }
            }
            using var pixmap = new SKPixmap(info, pin.AddrOfPinnedObject(), info.RowBytes);
            using var image = SKImage.FromPixelCopy(pixmap);
            return Draw(src, c => c.DrawImage(image, 0, 0));
        }
        finally { pin.Free(); }
    }

    private static SKImage Table(SKImage src, byte[]? t)
    {
        if (t is null) return src;
        var alpha = Enumerable.Range(0, 256).Select(i => (byte)i).ToArray();
        return Draw(src, c =>
        {
            using var paint = new SKPaint { ColorFilter = SKColorFilter.CreateTable(alpha, t, t, t) };
            c.DrawImage(src, 0, 0, paint);
        });
    }

    // Zoom blur: average of copies scaled up about the centre (1 … 1 + 0.4·amount), accumulated in half-float.
    private static SKImage Radial(SKImage src, double amount, double cx, double cy)
    {
        if (amount <= 0) return src;
        var px = (float)(cx * src.Width);
        var py = (float)(cy * src.Height);
        var maxScale = 1 + 0.4 * amount;
        var n = (int)Math.Clamp(Math.Ceiling(amount * 48), 4, 48);
        var w = 1f / n;
        return Draw(src, c =>
        {
            using var paint = new SKPaint { BlendMode = SKBlendMode.Plus, ColorFilter = SKColorFilter.CreateColorMatrix(Scale(1, w)) };
            for (var i = 0; i < n; i++)
            {
                var s = (float)(1 + (maxScale - 1) * i / (n - 1));
                // Scaling up about the centre always covers the whole frame, so no edge handling is needed.
                c.Save();
                c.Scale(s, s, px, py);
                c.DrawImage(src, 0, 0, paint);
                c.Restore();
            }
        }, SKColorType.RgbaF16);
    }

    // Grain: fractal noise seeded by the clip frame (deterministic), greyed, overlaid; source alpha is kept.
    private static SKImage Grain(SKImage src, double amount, double size, double clipFrame)
    {
        if (amount <= 0) return src;
        var freq = (float)(1 / Math.Max(0.5, size));
        // Skia maps seeds <= 1 to the same pattern, so start at 2.
        var seed = (float)(Math.Floor(clipFrame) % 1_000_000 + 2);
        return Draw(src, c =>
        {
            c.DrawImage(src, 0, 0);
            using var noise = SKShader.CreatePerlinNoiseFractalNoise(freq, freq, 2, seed);
            // Luma of the noise with its contrast raised ×4 around mid grey (raw fractal noise stays near 0.5).
            const float r = (float)(Lr * 4), g = (float)(Lg * 4), b = (float)(Lb * 4);
            float[] grey = [r, g, b, 0, -1.5f, r, g, b, 0, -1.5f, r, g, b, 0, -1.5f, 0, 0, 0, 0, (float)amount];
            using var paint = new SKPaint { Shader = noise, BlendMode = SKBlendMode.Overlay, ColorFilter = SKColorFilter.CreateColorMatrix(grey) };
            c.DrawRect(0, 0, src.Width, src.Height, paint);
            KeepAlpha(c, src);
        });
    }

    /// <summary>
    /// Transparent border (in canvas pixels) a clip needs around its picture so effects that draw outside it
    /// (drop shadow) are not cut off. 0 when no such effect is active.
    /// </summary>
    public static int Margin(IReadOnlyList<Effect> effects, double clipFrame, double k)
    {
        double m = 0;
        foreach (var fx in effects)
            if (fx.Enabled && fx.Type == "drop_shadow" && EffectCatalog.Value(fx, "opacity", clipFrame) > 0)
                m = Math.Max(m, (EffectCatalog.Value(fx, "distance", clipFrame) + EffectCatalog.Value(fx, "softness", clipFrame) * 1.5) * k + 2);
        return m <= 0 ? 0 : Math.Min(4096, (int)Math.Ceiling(m) + 1 & ~1);
    }

    /// <summary>The image centred on a transparent canvas <paramref name="margin"/> pixels larger on every side.</summary>
    public static SKImage Pad(SKImage src, int margin)
    {
        using var surface = SKSurface.Create(new SKImageInfo(src.Width + 2 * margin, src.Height + 2 * margin, SKColorType.Rgba8888, SKAlphaType.Premul))
            ?? throw new InvalidOperationException("Could not allocate an effect surface.");
        surface.Canvas.Clear(SKColors.Transparent);
        surface.Canvas.DrawImage(src, margin, margin);
        return surface.Snapshot();
    }

    private static SKImage Shadow(SKImage src, double distance, double angleDeg, double softness, double opacity)
    {
        if (opacity <= 0) return src;
        var rad = angleDeg * Math.PI / 180;
        var dx = (float)(Math.Cos(rad) * distance);
        var dy = (float)(Math.Sin(rad) * distance);
        var sigma = (float)Math.Max(0, softness / 2);
        return Draw(src, c =>
        {
            using var filter = SKImageFilter.CreateDropShadow(dx, dy, sigma, sigma, new SKColor(0, 0, 0, (byte)Math.Round(255 * opacity)));
            using var paint = new SKPaint { ImageFilter = filter };
            c.DrawImage(src, 0, 0, paint);
        });
    }

    /// <summary>Per-channel lookup tables for the Curves effect: channel curve first, then the RGB curve.</summary>
    public static (byte[] R, byte[] G, byte[] B)? CurveTables(Effect fx, double clipFrame)
    {
        double[] Points(string ch) => CurveMath.Inputs.Select(i => EffectCatalog.Value(fx, CurveMath.ParamName(ch, i), clipFrame)).ToArray();
        var rgb = Points("rgb");
        var (r, g, b) = (Points("r"), Points("g"), Points("b"));
        if (CurveMath.IsIdentity(rgb) && CurveMath.IsIdentity(r) && CurveMath.IsIdentity(g) && CurveMath.IsIdentity(b)) return null;
        var master = CurveMath.Lut(rgb);
        byte[] Table(double[] pts)
        {
            var ch = CurveMath.Lut(pts);
            return ch.Select(v => master[v]).ToArray();
        }
        return (Table(r), Table(g), Table(b));
    }

    private static SKImage Curves(SKImage src, Effect fx, double clipFrame)
    {
        if (CurveTables(fx, clipFrame) is not { } t) return src;
        var alpha = Enumerable.Range(0, 256).Select(i => (byte)i).ToArray();
        return Draw(src, c =>
        {
            // Skia applies table filters to unpremultiplied colour, so semi-transparent edges are not darkened.
            using var paint = new SKPaint { ColorFilter = SKColorFilter.CreateTable(alpha, t.R, t.G, t.B) };
            c.DrawImage(src, 0, 0, paint);
        });
    }

    // Glow: bright-pass above the threshold, blurred, screened back on top.
    private static SKImage Glow(SKImage src, double threshold, double radius, double intensity)
    {
        if (intensity <= 0) return src;
        var g = (float)(1 / Math.Max(0.01, 1 - threshold) * intensity);
        var o = (float)(-threshold * g);
        float[] brightPass =
        [
            g, 0, 0, 0, o,
            0, g, 0, 0, o,
            0, 0, g, 0, o,
            0, 0, 0, 1, 0,
        ];
        var sigma = (float)Math.Max(0.1, radius / 2);
        return Draw(src, c =>
        {
            c.DrawImage(src, 0, 0);
            using var bright = SKColorFilter.CreateColorMatrix(brightPass);
            using var paint = new SKPaint
            {
                BlendMode = SKBlendMode.Screen,
                ImageFilter = SKImageFilter.CreateBlur(sigma, sigma, SKShaderTileMode.Clamp, SKImageFilter.CreateColorFilter(bright)),
            };
            c.DrawImage(src, 0, 0, paint);
            KeepAlpha(c, src);
        });
    }

    private static SKImage Vignette(SKImage src, double amount, double size, double softness)
    {
        if (amount <= 0) return src;
        var cx = src.Width / 2f;
        var cy = src.Height / 2f;
        var r = (float)(Math.Sqrt(cx * cx + cy * cy) * size);
        var inner = (float)Math.Clamp(1 - softness, 0, 0.999);
        return Draw(src, c =>
        {
            c.DrawImage(src, 0, 0);
            using var shader = SKShader.CreateRadialGradient(new SKPoint(cx, cy), Math.Max(1, r),
                [SKColors.Transparent, new SKColor(0, 0, 0, (byte)Math.Round(255 * amount))], [inner, 1f], SKShaderTileMode.Clamp);
            using var paint = new SKPaint { Shader = shader, BlendMode = SKBlendMode.SrcATop };
            c.DrawRect(0, 0, src.Width, src.Height, paint);
        });
    }

    private static SKImage Light(SKImage src, double x, double y, double radius, double intensity, double warmth, double ambient)
    {
        var cx = (float)(x * src.Width);
        var cy = (float)(y * src.Height);
        var r = (float)Math.Max(1, radius * Math.Max(src.Width, src.Height));
        var warm = (float)Math.Clamp(warmth, -1, 1);
        var color = new SKColor(
            (byte)Math.Round(255 * (warm >= 0 ? 1 : 1 + warm * 0.35)),
            (byte)Math.Round(255 * (1 - Math.Abs(warm) * 0.12)),
            (byte)Math.Round(255 * (warm >= 0 ? 1 - warm * 0.4 : 1)));
        var a = (byte)Math.Round(255 * Math.Clamp(intensity, 0, 1));
        return Draw(src, c =>
        {
            c.DrawImage(src, 0, 0);
            if (ambient > 0)
            {
                using var shade = SKShader.CreateRadialGradient(new SKPoint(cx, cy), r,
                    [SKColors.Transparent, new SKColor(0, 0, 0, (byte)Math.Round(255 * ambient))], [0.15f, 1f], SKShaderTileMode.Clamp);
                using var p = new SKPaint { Shader = shade, BlendMode = SKBlendMode.SrcATop };
                c.DrawRect(0, 0, src.Width, src.Height, p);
            }
            // Intensities above 100 % stack a second pass.
            for (var pass = intensity; pass > 0.001; pass -= 1)
            {
                var alpha = pass >= 1 ? a : (byte)Math.Round(255 * pass);
                using var glow = SKShader.CreateRadialGradient(new SKPoint(cx, cy), r,
                    [color.WithAlpha(alpha), color.WithAlpha((byte)(alpha / 3)), color.WithAlpha(0)], [0f, 0.45f, 1f], SKShaderTileMode.Clamp);
                using var p = new SKPaint { Shader = glow, BlendMode = SKBlendMode.Screen };
                c.DrawRect(0, 0, src.Width, src.Height, p);
            }
            KeepAlpha(c, src);
        });
    }

    private static SKImage Crop(SKImage src, double left, double right, double top, double bottom)
    {
        if (left + right + top + bottom <= 0) return src;
        var rect = new SKRect((float)(left * src.Width), (float)(top * src.Height), (float)((1 - right) * src.Width), (float)((1 - bottom) * src.Height));
        return Draw(src, c =>
        {
            if (rect.Width <= 0 || rect.Height <= 0) return;
            c.ClipRect(rect);
            c.DrawImage(src, 0, 0);
        });
    }

    /// <summary>Screen/plus blends can paint into transparent pixels; restore the source's coverage.</summary>
    private static void KeepAlpha(SKCanvas c, SKImage src)
    {
        using var p = new SKPaint { BlendMode = SKBlendMode.DstIn };
        c.DrawImage(src, 0, 0, p);
    }
}
