using Adenvo.Frame.Media.Render;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace Adenvo.Frame.App.Controls;

public enum ScopeKind { Waveform, Parade, Histogram, Vectorscope }

/// <summary>
/// Video scopes of the frame the Program monitor shows (see <see cref="ScopeMath"/> for the exact signal): luma
/// waveform, RGB parade, RGB histogram and vectorscope (BT.709 Cb/Cr with 75 % colour-bar targets). The input is the
/// composited picture over black at preview resolution, 8-bit full-range gamma-encoded R′G′B′ — the same pixels export
/// encodes, before export's conversion to limited-range Y′CbCr. 0 % / 100 % lines are code values 0 and 255.
/// </summary>
public sealed class ScopesControl : Control
{
    private const int Bins = 256;
    private WriteableBitmap? _image;
    private RenderedFrame? _frame;

    public ScopeKind Kind { get; private set; } = ScopeKind.Waveform;

    /// <summary>Share of pure-black / pure-white pixels in the last frame (letterbox bars count as black).</summary>
    public double ClippedLow { get; private set; }
    public double ClippedHigh { get; private set; }

    public ScopesControl() { Height = 150; ClipToBounds = true; }

    public void SetKind(ScopeKind kind) { Kind = kind; Rebuild(); }

    public void Show(RenderedFrame? frame) { _frame = frame; Rebuild(); }

    private void Rebuild()
    {
        if (_frame is not { } f) { _image = null; InvalidateVisual(); return; }
        const int W = 256, H = 128;
        var acc = new int[W * H * 3];
        var rgba = f.Rgba;
        var step = ScopeMath.Step(f.Width * f.Height);
        long n = 0;
        var hist = Kind == ScopeKind.Histogram ? ScopeMath.Histogram(rgba, f.Width * f.Height, step) : new int[3, Bins];
        (ClippedLow, ClippedHigh) = ScopeMath.Clipping(rgba, f.Width * f.Height, step);
        for (var i = 0; i < f.Width * f.Height; i += step)
        {
            var o = i * 4;
            int r = rgba[o], g = rgba[o + 1], b = rgba[o + 2];
            n++;
            var x = i % f.Width;
            switch (Kind)
            {
                case ScopeKind.Waveform:
                {
                    var col = x * W / f.Width;
                    var row = ScopeMath.Row(ScopeMath.Luma(r, g, b), H);
                    for (var c = 0; c < 3; c++) acc[(row * W + col) * 3 + c]++;
                    break;
                }
                case ScopeKind.Parade:
                {
                    var col = x * (W / 3) / f.Width;
                    int[] v = [r, g, b];
                    for (var c = 0; c < 3; c++)
                    {
                        var row = ScopeMath.Row(v[c], H);
                        acc[(row * W + c * (W / 3) + col) * 3 + c]++;
                    }
                    break;
                }
                case ScopeKind.Histogram:
                    break; // counted above with the same sampling
                default:
                {
                    // Rec.709 Cb/Cr, centred, scaled to the square.
                    var (cb, cr) = ScopeMath.Chroma(r, g, b);
                    var px = (int)Math.Clamp(W / 2 + cb / 255 * H * 0.95, 0, W - 1);
                    var py = (int)Math.Clamp(H / 2 - cr / 255 * H * 0.95, 0, H - 1);
                    acc[(py * W + px) * 3]++; acc[(py * W + px) * 3 + 1]++; acc[(py * W + px) * 3 + 2]++;
                    break;
                }
            }
        }
        var bmp = new WriteableBitmap(new PixelSize(W, H), new Vector(96, 96), PixelFormat.Rgba8888, AlphaFormat.Premul);
        var pixels = new byte[W * H * 4];
        if (Kind == ScopeKind.Histogram)
        {
            var max = 1;
            for (var c = 0; c < 3; c++) for (var v = 1; v < Bins - 1; v++) max = Math.Max(max, hist[c, v]);
            for (var c = 0; c < 3; c++)
                for (var v = 0; v < Bins; v++)
                {
                    var hgt = (int)Math.Min(H - 1, (double)hist[c, v] / max * (H - 1));
                    for (var y = H - 1; y >= H - 1 - hgt; y--) { var o = (y * W + v) * 4; pixels[o + c] = 200; pixels[o + 3] = 255; }
                }
        }
        else
        {
            var scale = 255.0 / Math.Max(1, Math.Log(1 + n / (double)W * 0.6));
            for (var i = 0; i < W * H; i++)
            {
                var any = false;
                for (var c = 0; c < 3; c++)
                {
                    var v = acc[i * 3 + c];
                    if (v == 0) continue;
                    any = true;
                    var bright = (byte)Math.Min(255, 60 + Math.Log(1 + v) * scale);
                    // Waveform and vectorscope draw in green-white; the parade keeps each channel's colour.
                    if (Kind == ScopeKind.Parade) pixels[i * 4 + c] = bright;
                    else { pixels[i * 4] = (byte)(bright * 0.75); pixels[i * 4 + 1] = bright; pixels[i * 4 + 2] = (byte)(bright * 0.8); }
                }
                if (any) pixels[i * 4 + 3] = 255;
            }
        }
        using (var fb = bmp.Lock())
            for (var y = 0; y < H; y++) System.Runtime.InteropServices.Marshal.Copy(pixels, y * W * 4, fb.Address + y * fb.RowBytes, W * 4);
        _image = bmp;
        InvalidateVisual();
    }

    public override void Render(DrawingContext ctx)
    {
        var r = new Rect(Bounds.Size);
        ctx.FillRectangle(Brushes.Black, r);
        var grid = new Pen(new SolidColorBrush(Colors.White, 0.12), 1);
        if (Kind is ScopeKind.Waveform or ScopeKind.Parade)
            for (var k = 0; k <= 4; k++) ctx.DrawLine(grid, new Point(0, r.Height * k / 4), new Point(r.Width, r.Height * k / 4));
        if (Kind == ScopeKind.Vectorscope)
        {
            // Same mapping as the plotted points: image 256×128 drawn into a square-ish box of height H.
            var s = r.Height / 128;
            var x0 = r.Center.X - r.Height;
            Point Map(double cb, double cr) => new(x0 + (128 + cb * 128 * 0.95) * s, (64 - cr * 128 * 0.95) * s);
            var c = Map(0, 0);
            var rad = 0.5 * 128 * 0.95 * s;
            ctx.DrawEllipse(null, grid, c, rad, rad);
            ctx.DrawLine(grid, new Point(c.X - rad, c.Y), new Point(c.X + rad, c.Y));
            ctx.DrawLine(grid, new Point(c.X, c.Y - rad), new Point(c.X, c.Y + rad));
            // 75 % colour-bar targets: R, Mg, B, Cy, G, Yl. Skin tones fall near the line towards R–Yl.
            (double R, double G, double B)[] bars = [(.75, 0, 0), (.75, 0, .75), (0, 0, .75), (0, .75, .75), (0, .75, 0), (.75, .75, 0)];
            foreach (var (br, bg, bb) in bars)
            {
                var (tcb, tcr) = ScopeMath.Chroma((int)Math.Round(br * 255), (int)Math.Round(bg * 255), (int)Math.Round(bb * 255));
                var p = Map(tcb / 255, tcr / 255);
                ctx.DrawRectangle(null, new Pen(new SolidColorBrush(Colors.White, 0.45), 1), new Rect(p.X - 4, p.Y - 4, 8, 8));
            }
        }
        if (_image is not null)
        {
            var dest = Kind == ScopeKind.Vectorscope ? new Rect(r.Center.X - r.Height, 0, r.Height * 2, r.Height) : r;
            ctx.DrawImage(_image, new Rect(0, 0, 256, 128), dest);
        }
        else
        {
            var ft = new FormattedText("Scopes show the monitor's frame", System.Globalization.CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, new Typeface(FontFamily.Default), 11, new SolidColorBrush(Colors.White, 0.5));
            ctx.DrawText(ft, new Point(8, 8));
        }
    }
}
