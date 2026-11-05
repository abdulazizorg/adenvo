namespace Adenvo.Frame.Media.Render;

/// <summary>
/// Measurements behind the Color tab scopes. Input: the Program monitor's composited frame (all tracks, effects and
/// transitions) drawn over black, at preview resolution, as 8-bit full-range R′G′B′ (gamma-encoded, display-referred,
/// 0 = black, 255 = white). This is not the exported Y′CbCr signal: export maps 0–255 to 16–235 (BT.709 limited range).
/// Luma and chroma use BT.709 coefficients on the encoded values (Y′, not linear luminance).
/// </summary>
public static class ScopeMath
{
    public const double Kr = 0.2126, Kg = 0.7152, Kb = 0.0722;

    /// <summary>BT.709 luma Y′ of encoded 8-bit RGB, 0–255.</summary>
    public static double Luma(int r, int g, int b) => Kr * r + Kg * g + Kb * b;

    /// <summary>BT.709 colour-difference values (Cb, Cr) of encoded 8-bit RGB, each about −127.5…+127.5.</summary>
    public static (double Cb, double Cr) Chroma(int r, int g, int b)
    {
        var y = Luma(r, g, b);
        return ((b - y) / 1.8556, (r - y) / 1.5748);
    }

    /// <summary>Row (0 = top) of a 0–255 level in a scope that is <paramref name="height"/> rows tall.</summary>
    public static int Row(double level, int height) => height - 1 - (int)Math.Round(Math.Clamp(level, 0, 255) / 255 * (height - 1));

    /// <summary>Per-channel 256-bin histograms of every <paramref name="step"/>-th pixel.</summary>
    public static int[,] Histogram(byte[] rgba, int pixels, int step = 1)
    {
        var hist = new int[3, 256];
        for (var i = 0; i < pixels; i += step)
        {
            var o = i * 4;
            hist[0, rgba[o]]++;
            hist[1, rgba[o + 1]]++;
            hist[2, rgba[o + 2]]++;
        }
        return hist;
    }

    /// <summary>Share of sampled pixels at or below 1 (all channels) and at or above 254 (all channels).</summary>
    public static (double Low, double High) Clipping(byte[] rgba, int pixels, int step = 1)
    {
        long low = 0, high = 0, n = 0;
        for (var i = 0; i < pixels; i += step)
        {
            var o = i * 4;
            int r = rgba[o], g = rgba[o + 1], b = rgba[o + 2];
            n++;
            if (r <= 1 && g <= 1 && b <= 1) low++;
            if (r >= 254 && g >= 254 && b >= 254) high++;
        }
        return n == 0 ? (0, 0) : ((double)low / n, (double)high / n);
    }

    /// <summary>Sampling step that keeps the scopes to about 60 000 pixels per frame.</summary>
    public static int Step(int pixels) => Math.Max(1, pixels / 60000);
}
