using System.Globalization;
using System.Text;
using Adenvo.Frame.Core.Model;

namespace Adenvo.Frame.Core.Effects;

/// <summary>
/// A decorative frame (border, bars, brackets…) drawn as a vector shape for a given sequence size. Applying one creates an
/// ordinary shape clip (a title clip with <see cref="TitleContent.ShapePath"/>): colours, stroke, shadow, transform,
/// effects and keyframes stay editable.
/// </summary>
public sealed record ShapeFrame(string Id, string Label, string Description, Func<double, double, string> Path, TitleContent Style);

public static class ShapeFrames
{
    private static readonly TitleContent Line = TitleContent.Default with { Text = "", ShapeFilled = false, OutlineWidth = 8, OutlineColor = "#FFFFFFFF", ShadowOpacity = 35, ShadowBlur = 8, ShadowDistance = 2 };
    private static readonly TitleContent Solid = TitleContent.Default with { Text = "", ShapeFilled = true, Color = "#FF000000", OutlineWidth = 0, ShadowOpacity = 0 };

    public static readonly IReadOnlyList<ShapeFrame> All =
    [
        new("frame_border", "Thin border", "A clean white line just inside the frame edge.", (w, h) => Rect(w * 0.035, h * 0.06, w * 0.93, h * 0.88), Line),
        new("frame_rounded", "Rounded frame", "A rounded-corner border, soft and modern.", (w, h) => RoundRect(w * 0.04, h * 0.07, w * 0.92, h * 0.86, h * 0.06), Line with { OutlineWidth = 10 }),
        new("frame_double", "Double line", "Two thin lines inside the edge, classic and elegant.",
            (w, h) => Rect(w * 0.03, h * 0.05, w * 0.94, h * 0.90) + " " + Rect(w * 0.045, h * 0.075, w * 0.91, h * 0.85), Line with { OutlineWidth = 4 }),
        new("frame_brackets", "Corner brackets", "Viewfinder-style L brackets at the four corners.", Brackets, Line with { OutlineWidth = 9 }),
        new("frame_cinema", "Cinema bars", "Black bars top and bottom for a 2.39:1 widescreen look.",
            (w, h) => { var bar = (h - w / 2.39) / 2; return Rect(0, 0, w, bar) + " " + Rect(0, h - bar, w, bar); }, Solid),
        new("frame_polaroid", "Photo border", "A thick white border with a deeper bottom, like a printed photo.",
            (w, h) => Rect(0, 0, w, h) + " " + Rect(w * 0.04, h * 0.06, w * 0.92, h * 0.76), Solid with { Color = "#FFF4F1EA", ShadowOpacity = 0 }),
        new("frame_film", "Film strip", "Black film edges with sprocket holes top and bottom.", Film, Solid),
        new("frame_vignette_box", "Spotlight box", "Darkens everything outside a rounded window in the centre.",
            (w, h) => Rect(0, 0, w, h) + " " + RoundRect(w * 0.12, h * 0.12, w * 0.76, h * 0.76, h * 0.08), Solid with { Color = "#B0000000" }),
    ];

    public static ShapeFrame? Find(string id) => All.FirstOrDefault(f => f.Id == id);

    /// <summary>The shape content for a frame at the given sequence size.</summary>
    public static TitleContent ContentFor(ShapeFrame frame, int width, int height) => frame.Style with { ShapePath = frame.Path(width, height) };

    private static string N(double v) => Math.Round(v, 2).ToString(CultureInfo.InvariantCulture);

    public static string Rect(double x, double y, double w, double h) => $"M{N(x)} {N(y)} H{N(x + w)} V{N(y + h)} H{N(x)} Z";

    public static string RoundRect(double x, double y, double w, double h, double r)
    {
        r = Math.Min(r, Math.Min(w, h) / 2);
        return $"M{N(x + r)} {N(y)} H{N(x + w - r)} A{N(r)} {N(r)} 0 0 1 {N(x + w)} {N(y + r)} V{N(y + h - r)} A{N(r)} {N(r)} 0 0 1 {N(x + w - r)} {N(y + h)} " +
               $"H{N(x + r)} A{N(r)} {N(r)} 0 0 1 {N(x)} {N(y + h - r)} V{N(y + r)} A{N(r)} {N(r)} 0 0 1 {N(x + r)} {N(y)} Z";
    }

    private static string Brackets(double w, double h)
    {
        double mx = w * 0.05, my = h * 0.08, len = h * 0.14;
        return $"M{N(mx)} {N(my + len)} V{N(my)} H{N(mx + len)} " +
               $"M{N(w - mx - len)} {N(my)} H{N(w - mx)} V{N(my + len)} " +
               $"M{N(w - mx)} {N(h - my - len)} V{N(h - my)} H{N(w - mx - len)} " +
               $"M{N(mx + len)} {N(h - my)} H{N(mx)} V{N(h - my - len)}";
    }

    private static string Film(double w, double h)
    {
        var bar = h * 0.11;
        var sb = new StringBuilder(Rect(0, 0, w, bar) + " " + Rect(0, h - bar, w, bar));
        var hole = bar * 0.42;
        var step = hole * 2.1;
        for (var x = step * 0.5; x + hole < w; x += step)
        {
            sb.Append(' ').Append(RoundRect(x, (bar - hole) / 2, hole, hole, hole * 0.2));
            sb.Append(' ').Append(RoundRect(x, h - bar + (bar - hole) / 2, hole, hole, hole * 0.2));
        }
        return sb.ToString();
    }

    /// <summary>SVG path data for points drawn with the pen tool (sequence pixels); closed shapes end with Z.</summary>
    public static string PenPath(IReadOnlyList<(double X, double Y)> points, bool closed)
    {
        if (points.Count < 2) throw new ArgumentException("A shape needs at least two points.");
        var sb = new StringBuilder($"M{N(points[0].X)} {N(points[0].Y)}");
        for (var i = 1; i < points.Count; i++) sb.Append($" L{N(points[i].X)} {N(points[i].Y)}");
        if (closed) sb.Append(" Z");
        return sb.ToString();
    }
}
