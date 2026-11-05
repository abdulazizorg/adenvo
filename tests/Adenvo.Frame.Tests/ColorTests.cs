using Adenvo.Frame.Core;
using Adenvo.Frame.Core.Commands;
using Adenvo.Frame.Core.Effects;
using Adenvo.Frame.Core.Model;
using Adenvo.Frame.Core.Time;
using Adenvo.Frame.Media;
using Adenvo.Frame.Media.Compose;
using Adenvo.Frame.Media.Export;
using Adenvo.Frame.Media.Render;

namespace Adenvo.Frame.Tests;

/// <summary>
/// Colour workflow foundation: scope maths on synthetic frames, the documented semantics of the existing colour effects
/// (unchanged, so old grades render as before), save/reopen, and preview/export agreement.
/// </summary>
[Collection("media")]
public class ColorTests(MediaFixture fx)
{
    private static byte[] Frame(int w, int h, Func<int, int, (byte R, byte G, byte B)> pixel)
    {
        var rgba = new byte[w * h * 4];
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
            {
                var (r, g, b) = pixel(x, y);
                var o = (y * w + x) * 4;
                rgba[o] = r; rgba[o + 1] = g; rgba[o + 2] = b; rgba[o + 3] = 255;
            }
        return rgba;
    }

    [Fact]
    public void Scope_maths_match_bt709_definitions_on_synthetic_frames()
    {
        // Luma: black, white and the BT.709 weights.
        Assert.Equal(0, ScopeMath.Luma(0, 0, 0));
        Assert.Equal(255, ScopeMath.Luma(255, 255, 255), 9);
        Assert.Equal(0.2126 * 255, ScopeMath.Luma(255, 0, 0), 9);
        Assert.Equal(0.7152 * 255, ScopeMath.Luma(0, 255, 0), 9);
        // Rows: 0 at the bottom row, 255 at the top row of a 128-row scope.
        Assert.Equal(127, ScopeMath.Row(0, 128));
        Assert.Equal(0, ScopeMath.Row(255, 128));
        Assert.Equal(63, ScopeMath.Row(127.5, 128)); // 63.5 rows from the top rounds to even
        // Chroma: greys sit in the centre; 100 % blue reaches Cb = +127.5, 100 % red Cr = +127.5.
        Assert.Equal((0, 0), (Math.Round(ScopeMath.Chroma(128, 128, 128).Cb, 9), Math.Round(ScopeMath.Chroma(128, 128, 128).Cr, 9)));
        Assert.Equal(127.5, ScopeMath.Chroma(0, 0, 255).Cb, 6);
        Assert.Equal(127.5, ScopeMath.Chroma(255, 0, 0).Cr, 6);
        // 75 % colour bars have 75 % of the 100 % chroma.
        Assert.InRange(ScopeMath.Chroma(191, 0, 0).Cr, 0.75 * ScopeMath.Chroma(255, 0, 0).Cr - 0.5, 0.75 * ScopeMath.Chroma(255, 0, 0).Cr + 0.5);

        // Half black / half white frame: histogram and clipping split exactly in half.
        const int w = 64, h = 32;
        var split = Frame(w, h, (x, _) => x < w / 2 ? ((byte)0, (byte)0, (byte)0) : ((byte)255, (byte)255, (byte)255));
        var hist = ScopeMath.Histogram(split, w * h);
        for (var c = 0; c < 3; c++)
        {
            Assert.Equal(w * h / 2, hist[c, 0]);
            Assert.Equal(w * h / 2, hist[c, 255]);
        }
        var (low, high) = ScopeMath.Clipping(split, w * h);
        Assert.Equal(0.5, low, 9);
        Assert.Equal(0.5, high, 9);
        // Mid grey ramp has no clipping.
        var ramp = Frame(w, h, (x, _) => { var v = (byte)(40 + x * 2); return (v, v, v); });
        Assert.Equal((0.0, 0.0), ScopeMath.Clipping(ramp, w * h));
        Assert.Equal(1, ScopeMath.Step(60000));
        Assert.Equal(34, ScopeMath.Step(1920 * 1080));
    }

    [Fact]
    public void Color_correction_matrix_keeps_its_documented_display_referred_semantics()
    {
        // Reference values computed by hand from the documented formula, so a silent change to old grades fails here.
        // Exposure: gain 2^EV on encoded values (0.5 → 1.0 at +1 stop, clipped later by the 8-bit surface).
        var plusOne = EffectProcessor.ColorMatrix(1, 0, 0, 100, 0, 0);
        Assert.Equal(2f, plusOne[0], 5);
        Assert.Equal(0f, plusOne[4], 5);
        // Contrast pivots around 0.5: c = 1.5 → offset 0.5 − 0.75 = −0.25.
        var contrast = EffectProcessor.ColorMatrix(0, 50, 0, 100, 0, 0);
        Assert.Equal(1.5f, contrast[0], 5);
        Assert.Equal(-0.25f, contrast[4], 5);
        // Brightness +100 adds 0.5 of full scale.
        Assert.Equal(0.5f, EffectProcessor.ColorMatrix(0, 0, 100, 100, 0, 0)[4], 5);
        // Saturation 0 → BT.709 luma in every channel.
        var grey = EffectProcessor.ColorMatrix(0, 0, 0, 0, 0, 0);
        Assert.Equal(0.2126f, grey[0], 4); Assert.Equal(0.7152f, grey[1], 4); Assert.Equal(0.0722f, grey[2], 4);
        // Temperature +100: red gain 1.25, blue gain 0.75; tint +100: green gain 0.75.
        var warm = EffectProcessor.ColorMatrix(0, 0, 0, 100, 100, 100);
        Assert.Equal(1.25f, warm[0], 5);
        Assert.Equal(0.75f, warm[6], 5);
        Assert.Equal(0.75f, warm[12], 5);
    }

    private async Task<(EditEngine E, string Clip)> Still(int w = 320, int h = 160)
    {
        var e = new EditEngine(Project.CreateNew("Color", new SequenceSettings(w, h, new Rational(30, 1), 48000)));
        var media = await new MediaProbe(fx.Tools).ProbeAsync(fx.Still);
        Assert.True(e.Execute("Import", new AddMedia(media)).Success);
        var seq = e.Project.ActiveSequence;
        var clip = e.Execute("Place", new PlaceMedia(seq.Id, media.Id, 0, seq.Tracks[0].Id, null, Length: 30)).CreatedIds[0];
        return (e, clip);
    }

    private static (int R, int G, int B) Centre(RenderedFrame f)
    {
        var i = (f.Height / 2 * f.Width + f.Width / 2) * 4;
        return (f.Rgba[i], f.Rgba[i + 1], f.Rgba[i + 2]);
    }

    [Fact]
    public async Task A_full_grade_renders_identically_after_save_and_reopen_and_matches_export()
    {
        var (e, clip) = await Still();
        var renderer = new FrameRenderer(fx.Tools);
        var plain = Centre(await renderer.RenderAsync(e.Project, e.Project.ActiveSequence, 5, 320, 160));
        foreach (var t in new[] { "color", "shadows_highlights", "curves", "color_wheels", "hsl_secondary", "vignette" })
            Assert.True(e.Execute("Add", new AddEffect(clip, t)).Success);
        var fxs = e.Project.ActiveSequence.FindClip(clip)!.Value.Clip.Effects;
        string P(string type, string param) => $"effect.{fxs.First(f => f.Type == type).Id}.{param}";
        Assert.True(e.Execute("Grade",
            new SetParam(clip, P("color", "exposure"), 0.4), new SetParam(clip, P("color", "temperature"), 30), new SetParam(clip, P("color", "saturation"), 120),
            new SetParam(clip, P("shadows_highlights", "shadows"), 20), new SetParam(clip, P("curves", "rgb75"), 80),
            new SetParam(clip, P("color_wheels", "gainAmount"), 30), new SetParam(clip, P("color_wheels", "gainHue"), 200),
            new SetParam(clip, P("hsl_secondary", "saturation"), 40)).Success);
        var graded = await renderer.RenderAsync(e.Project, e.Project.ActiveSequence, 5, 320, 160);
        Assert.NotEqual(plain, Centre(graded));

        // Save → reopen: byte-identical render (a fresh renderer, so nothing comes from the cache).
        var reopened = ProjectSchema.Deserialize(ProjectSchema.Serialize(e.Project));
        var again = await new FrameRenderer(fx.Tools).RenderAsync(reopened, reopened.ActiveSequence, 5, 320, 160);
        Assert.Equal(graded.Rgba, again.Rgba);

        // Undo returns the ungraded picture exactly.
        Assert.True(e.Undo().Success);
        Assert.Equal(plain, Centre(await new FrameRenderer(fx.Tools).RenderAsync(e.Project, e.Project.ActiveSequence, 5, 320, 160)));
        Assert.True(e.Redo().Success);

        // Export → decode: the centre pixel agrees with the preview within ±6 code values (8-bit 4:2:0 limited-range round trip).
        using var dir = new TempDir();
        var output = dir.File("graded.mp4");
        var report = await new Exporter(fx.Tools).ExportAsync(e.Project, e.Project.ActiveSequence, new ExportSettings { OutputPath = output, PresetId = "h264-high" });
        Assert.Equal(30, report.DecodedFrames);
        var back = new EditEngine(Project.CreateNew("Back", new SequenceSettings(320, 160, new Rational(30, 1), 48000)));
        var media = await new MediaProbe(fx.Tools).ProbeAsync(output);
        Assert.True(back.Execute("Import", new AddMedia(media)).Success);
        var bs = back.Project.ActiveSequence;
        Assert.True(back.Execute("Place", new PlaceMedia(bs.Id, media.Id, 0, bs.Tracks[0].Id, null, Length: 10)).Success);
        var exported = Centre(await new FrameRenderer(fx.Tools).RenderAsync(back.Project, back.Project.ActiveSequence, 5, 320, 160));
        var preview = Centre(graded);
        Assert.InRange(exported.R, preview.R - 6, preview.R + 6);
        Assert.InRange(exported.G, preview.G - 6, preview.G + 6);
        Assert.InRange(exported.B, preview.B - 6, preview.B + 6);
    }
}
