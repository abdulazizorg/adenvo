namespace Adenvo.Frame.Core.Effects;

/// <summary>Suggested Color Correction values for one frame, with what was measured.</summary>
public sealed record AutoColorResult(double Exposure, double Contrast, double Temperature, double Tint, double Saturation, string Summary)
{
    public IReadOnlyList<(string Param, double Value)> Values =>
        [("exposure", Exposure), ("contrast", Contrast), ("temperature", Temperature), ("tint", Tint), ("saturation", Saturation)];
}

/// <summary>
/// Automatic light and colour balance from a real rendered frame: exposure from the median brightness, contrast from
/// the 2nd–98th percentile spread, white balance by the grey-world assumption (the average colour should be neutral)
/// and a small saturation lift for flat pictures. It is a measured starting point, not scene understanding: a frame
/// that is meant to be dark, warm or monochrome will be "corrected" too, so the result stays editable.
/// </summary>
public static class AutoColor
{
    public static AutoColorResult Analyze(byte[] rgba, int width, int height)
    {
        if (rgba.Length < width * height * 4 || width <= 0 || height <= 0) throw new ArgumentException("Frame data does not match its size.");
        var hist = new int[256];
        double r = 0, g = 0, b = 0, sat = 0;
        long n = 0;
        var step = Math.Max(1, width * height / 40000); // ~40k samples are plenty
        for (var i = 0; i < width * height; i += step)
        {
            var o = i * 4;
            if (rgba[o + 3] < 128) continue;
            double R = rgba[o], G = rgba[o + 1], B = rgba[o + 2];
            var luma = 0.2126 * R + 0.7152 * G + 0.0722 * B;
            hist[(int)Math.Clamp(Math.Round(luma), 0, 255)]++;
            // Grey world on mid tones only: clipped and near-black pixels carry no colour information.
            if (luma is > 20 and < 235) { r += R; g += G; b += B; n++; }
            var max = Math.Max(R, Math.Max(G, B));
            var min = Math.Min(R, Math.Min(G, B));
            sat += max <= 0 ? 0 : (max - min) / max;
        }
        var total = hist.Sum();
        if (total == 0) return new AutoColorResult(0, 0, 0, 0, 100, "The frame is empty or transparent; nothing to measure.");
        double Percentile(double p)
        {
            var target = p * total;
            var acc = 0;
            for (var v = 0; v < 256; v++) { acc += hist[v]; if (acc >= target) return v / 255.0; }
            return 1;
        }
        var lo = Percentile(0.02);
        var median = Percentile(0.5);
        var hi = Percentile(0.98);

        // Exposure is a gain on encoded values (see the Color Correction note): bring the median towards 0.45.
        var exposure = Math.Clamp(Math.Log2(0.45 / Math.Max(0.02, median)), -2, 2);
        exposure = Math.Abs(exposure) < 0.1 ? 0 : Math.Round(exposure, 2);
        var spread = Math.Max(0.05, Math.Min(1, (hi - lo) * Math.Pow(2, exposure)));
        var contrast = Math.Round(Math.Clamp((0.88 / spread - 1) * 100, -30, 50));
        if (Math.Abs(contrast) < 4) contrast = 0;

        double temperature = 0, tint = 0;
        if (n > 0)
        {
            r /= n; g /= n; b /= n;
            temperature = Math.Round(Math.Clamp((b - r) / (0.25 * (r + b)) * 100, -60, 60));
            var avg = (r + g + b) / 3;
            tint = Math.Round(Math.Clamp((1 - avg / Math.Max(1, g)) / 0.25 * 100, -50, 50));
            if (Math.Abs(temperature) < 3) temperature = 0;
            if (Math.Abs(tint) < 3) tint = 0;
        }
        var meanSat = sat / total;
        var saturation = meanSat < 0.18 ? 120 : meanSat > 0.6 ? 95 : 105;

        var parts = new List<string>
        {
            $"brightness median {median * 100:0}% → exposure {exposure:+0.00;-0.00;0} stops",
            $"range {lo * 100:0}–{hi * 100:0}% → contrast {contrast:+0;-0;0}",
        };
        if (temperature != 0) parts.Add(temperature > 0 ? $"bluish cast → warmer ({temperature:+0})" : $"warm cast → cooler ({temperature:0})");
        if (tint != 0) parts.Add(tint > 0 ? "green cast → magenta" : "magenta cast → green");
        return new AutoColorResult(exposure, contrast, temperature, tint, saturation, string.Join("; ", parts) + ".");
    }

    /// <summary>One-click looks: values for the Color Correction effect and, optionally, Curves.</summary>
    public static readonly IReadOnlyList<(string Id, string Label, (string Param, double Value)[] Color, (string Param, double Value)[] Curves)> Looks =
    [
        ("natural", "Natural", [("contrast", 8), ("saturation", 108)], []),
        ("warm", "Warm sunset", [("temperature", 35), ("tint", 5), ("saturation", 112)], []),
        ("cool", "Cool blue", [("temperature", -35), ("saturation", 95)], []),
        ("punchy", "Punchy", [("contrast", 30), ("saturation", 135)], [("rgb25", 21), ("rgb75", 80)]),
        ("cinematic", "Cinematic", [("contrast", 15), ("saturation", 90), ("temperature", -8)], [("rgb0", 4), ("rgb25", 20), ("rgb75", 79), ("r75", 79), ("b25", 29)]),
        ("faded", "Faded film", [("contrast", -20), ("saturation", 80), ("temperature", 10)], [("rgb0", 10), ("rgb100", 94)]),
        ("mono", "Black & white", [("saturation", 0), ("contrast", 20)], []),
    ];
}
