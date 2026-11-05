namespace Adenvo.Frame.Core.Effects;

/// <summary>
/// Tone curves for the Curves effect. Each channel (RGB master, red, green, blue) has five control points at fixed
/// inputs 0, 25, 50, 75 and 100 %; their outputs are ordinary numeric parameters, so they validate, save, undo
/// and keyframe like any other parameter. The curve through them is a monotone cubic (Fritsch–Carlson), so it
/// never overshoots between points.
/// </summary>
public static class CurveMath
{
    public static readonly string[] Channels = ["rgb", "r", "g", "b"];
    public static readonly int[] Inputs = [0, 25, 50, 75, 100];

    public static string ParamName(string channel, int input) => $"{channel}{input}";

    /// <summary>The 20 curve parameters: output (0..100 %) at each fixed input; identity by default.</summary>
    public static IReadOnlyList<ParamDef> Params { get; } =
        Channels.SelectMany(ch => Inputs.Select(i => new ParamDef(ParamName(ch, i), $"{ChannelLabel(ch)} {i} %", 0, 100, i, "%", 0.5))).ToList();

    public static string ChannelLabel(string channel) => channel switch { "rgb" => "RGB", "r" => "Red", "g" => "Green", _ => "Blue" };

    /// <summary>Monotone cubic through (Inputs, outputs in %); returns 256 entries in 0..255.</summary>
    public static byte[] Lut(IReadOnlyList<double> outputs)
    {
        if (outputs.Count != Inputs.Length) throw new ArgumentException($"A curve needs {Inputs.Length} points.", nameof(outputs));
        var n = Inputs.Length;
        var x = Inputs.Select(i => i / 100.0).ToArray();
        var y = outputs.Select(v => Math.Clamp(v, 0, 100) / 100).ToArray();
        var d = new double[n - 1];
        for (var i = 0; i < n - 1; i++) d[i] = (y[i + 1] - y[i]) / (x[i + 1] - x[i]);
        var m = new double[n];
        m[0] = d[0];
        m[n - 1] = d[n - 2];
        for (var i = 1; i < n - 1; i++) m[i] = d[i - 1] * d[i] <= 0 ? 0 : (d[i - 1] + d[i]) / 2;
        for (var i = 0; i < n - 1; i++)
        {
            if (d[i] == 0) { m[i] = 0; m[i + 1] = 0; continue; }
            var a = m[i] / d[i];
            var b = m[i + 1] / d[i];
            var s = a * a + b * b;
            if (s > 9)
            {
                var t = 3 / Math.Sqrt(s);
                m[i] = t * a * d[i];
                m[i + 1] = t * b * d[i];
            }
        }
        var lut = new byte[256];
        for (var v = 0; v < 256; v++)
        {
            var px = v / 255.0;
            var k = Math.Min(n - 2, (int)(px / 0.25));
            var h = x[k + 1] - x[k];
            var t = (px - x[k]) / h;
            var t2 = t * t;
            var t3 = t2 * t;
            var py = (2 * t3 - 3 * t2 + 1) * y[k] + (t3 - 2 * t2 + t) * h * m[k] + (-2 * t3 + 3 * t2) * y[k + 1] + (t3 - t2) * h * m[k + 1];
            lut[v] = (byte)Math.Round(Math.Clamp(py, 0, 1) * 255);
        }
        return lut;
    }

    /// <summary>True when every output equals its input (the effect would do nothing).</summary>
    public static bool IsIdentity(IReadOnlyList<double> outputs) => outputs.Select((v, i) => Math.Abs(v - Inputs[i]) < 1e-9).All(b => b);
}
