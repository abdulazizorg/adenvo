namespace Adenvo.Frame.Core.Effects;

/// <summary>
/// "Fit" and "Fill" for a clip's transform. The clip picture is the fitted picture (w×h sequence pixels, already
/// aspect-fitted into the frame by the decoder) or a title/shape layer. Semantics:
/// - Rotation and anchor point are kept. Stretch (scale width/height) is reset to 100 %.
/// - Uniform scale is chosen so the rotated picture's bounding box fits inside (Fit) or covers (Fill) the frame.
/// - Position is set so the picture's centre lands on the frame centre, whatever the anchor is.
/// Compositor transform (sequence pixels): p' = R·S·(p − a) + c + pos + a − size/2, with c the frame centre.
/// For the picture centre m = size/2: m' = c ⇔ pos = (m − a) − R·S·(m − a).
/// </summary>
public static class TransformFit
{
    public const double MinScale = 1, MaxScale = 2000;

    /// <returns>Scale in percent and position (sequence pixels from the frame centre).</returns>
    public static (double Scale, double PositionX, double PositionY) Compute(
        double pictureWidth, double pictureHeight, int frameWidth, int frameHeight,
        double rotationDeg, double anchorXPercent, double anchorYPercent, bool fill)
    {
        if (pictureWidth <= 0 || pictureHeight <= 0) throw new ArgumentException("The picture has no size.");
        var r = rotationDeg * Math.PI / 180;
        var cos = Math.Abs(Math.Cos(r));
        var sin = Math.Abs(Math.Sin(r));
        var boxW = pictureWidth * cos + pictureHeight * sin;
        var boxH = pictureWidth * sin + pictureHeight * cos;
        var sx = frameWidth / boxW;
        var sy = frameHeight / boxH;
        var s = Math.Clamp(fill ? Math.Max(sx, sy) : Math.Min(sx, sy), MinScale / 100, MaxScale / 100);
        // Offset of the picture centre from the anchor, before transform.
        var dx = pictureWidth / 2 - anchorXPercent / 100 * pictureWidth;
        var dy = pictureHeight / 2 - anchorYPercent / 100 * pictureHeight;
        var c = Math.Cos(r);
        var sn = Math.Sin(r);
        var tx = s * (dx * c - dy * sn);
        var ty = s * (dx * sn + dy * c);
        return (s * 100, dx - tx, dy - ty);
    }

    /// <summary>
    /// Position change that keeps the picture exactly where it is on screen when the anchor point moves from
    /// <paramref name="oldAnchor"/> to <paramref name="newAnchor"/> (picture pixels). From
    /// p' = R·S·(p − a) + c + pos + a − size/2 for every p: pos' = pos + (I − R·S)(a − a').
    /// </summary>
    public static (double DX, double DY) AnchorCompensation((double X, double Y) oldAnchor, (double X, double Y) newAnchor,
        double scalePct, double stretchWidthPct, double stretchHeightPct, double rotationDeg)
    {
        var dx = oldAnchor.X - newAnchor.X;
        var dy = oldAnchor.Y - newAnchor.Y;
        var sx = scalePct / 100 * stretchWidthPct / 100;
        var sy = scalePct / 100 * stretchHeightPct / 100;
        var r = rotationDeg * Math.PI / 180;
        var c = Math.Cos(r);
        var s = Math.Sin(r);
        var rx = c * sx * dx - s * sy * dy;
        var ry = s * sx * dx + c * sy * dy;
        return (dx - rx, dy - ry);
    }
}
