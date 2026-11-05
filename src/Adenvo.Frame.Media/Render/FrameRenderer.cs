using System.Text.Json;
using Adenvo.Frame.Core;
using Adenvo.Frame.Core.Model;
using Adenvo.Frame.Media.Compose;
using Adenvo.Frame.Media.Ffmpeg;

namespace Adenvo.Frame.Media.Render;

/// <param name="Transparent">
/// False (export, playback): composited on opaque black, alpha is 255 everywhere.
/// True (viewer checkerboard): composited on transparent, RGBA is straight (unpremultiplied) alpha; drawing it over
/// black gives the same picture as the opaque render (source-over is associative), within 8-bit rounding.
/// </param>
public sealed record RenderedFrame(long Frame, int Width, int Height, byte[] Rgba, bool Transparent = false)
{
    /// <summary>The picture over opaque black (what export produces); returns this frame when it is already opaque.</summary>
    public RenderedFrame OverBlack()
    {
        if (!Transparent) return this;
        var o = new byte[Rgba.Length];
        for (var i = 0; i < o.Length; i += 4)
        {
            var a = Rgba[i + 3];
            o[i] = (byte)((Rgba[i] * a + 127) / 255);
            o[i + 1] = (byte)((Rgba[i + 1] * a + 127) / 255);
            o[i + 2] = (byte)((Rgba[i + 2] * a + 127) / 255);
            o[i + 3] = 255;
        }
        return this with { Rgba = o, Transparent = false };
    }
}

/// <summary>
/// Renders one exact sequence frame through the shared <see cref="Compositor"/> (same path as playback and
/// export). Decoded clip pictures and finished frames are cached (bounded LRU); a cache key contains everything
/// that affects the picture, so any edit misses the cache.
/// </summary>
public sealed class FrameRenderer(FfmpegTools tools, int cacheCapacity = 48)
{
    private readonly LinkedList<(string Key, RenderedFrame Frame)> _lru = new();
    private readonly object _gate = new();

    /// <param name="transparent">Composite on transparent instead of black (viewer checkerboard only; export never sets it).</param>
    public async Task<RenderedFrame> RenderAsync(Project project, Sequence seq, long frame, int width, int height, CancellationToken ct = default, bool transparent = false)
    {
        width = Math.Max(2, width & ~1);
        height = Math.Max(2, height & ~1);
        var plans = FramePlanner.Plan(project, seq, frame);
        var key = (transparent ? "T|" : "") + Key(project, seq, frame, width, height, plans);
        lock (_gate)
        {
            for (var n = _lru.First; n is not null; n = n.Next)
            {
                if (n.Value.Key != key) continue;
                _lru.Remove(n);
                _lru.AddFirst(n);
                return n.Value.Frame with { Frame = frame };
            }
        }

        var decodes = plans.Select(async plan =>
        {
            var clip = plan.Clip;
            if (clip.IsTitle) return TitleRenderer.Render(clip, seq, width);
            var media = project.FindMedia(clip.MediaId) ?? throw new InvalidOperationException($"Missing media for clip {clip.Id}.");
            var size = FitSize.For(media, width, height);
            // Decoded pictures depend only on the file, source frame and size, so dragging a transform or effect
            // value re-composites from memory instead of decoding again (real-time feedback while editing).
            var source = media.IsStill ? 0 : clip.SourceFrameAt(frame - clip.Start);
            var pictureKey = $"{media.Path}|{File.GetLastWriteTimeUtc(media.Path).Ticks}|{source}|{size.Width}x{size.Height}|{seq.FrameRate}";
            if (CachedPicture(pictureKey) is { } cached) return new LayerInput(clip, size, cached);
            var rgba = await ClipDecoder.FrameAsync(tools, media, seq, clip, frame, size, ct).ConfigureAwait(false);
            StorePicture(pictureKey, rgba);
            return new LayerInput(clip, size, rgba);
        }).ToList();
        var layers = await Task.WhenAll(decodes).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        var result = await Task.Run(() => Compositor.Compose(seq, frame, width, height, plans.Zip(layers).ToList(), transparent), ct).ConfigureAwait(false);
        lock (_gate)
        {
            _lru.AddFirst((key, result));
            while (_lru.Count > cacheCapacity) _lru.RemoveLast();
        }
        return result;
    }

    private readonly LinkedList<(string Key, byte[] Rgba)> _pictures = new();
    private const int PictureCapacity = 24;

    private byte[]? CachedPicture(string key)
    {
        lock (_gate)
            for (var n = _pictures.First; n is not null; n = n.Next)
                if (n.Value.Key == key) { _pictures.Remove(n); _pictures.AddFirst(n); return n.Value.Rgba; }
        return null;
    }

    private void StorePicture(string key, byte[] rgba)
    {
        lock (_gate)
        {
            _pictures.AddFirst((key, rgba));
            while (_pictures.Count > PictureCapacity) _pictures.RemoveLast();
        }
    }

    private static string Key(Project project, Sequence seq, long frame, int w, int h, List<LayerPlan> plans)
    {
        var media = plans.Select(p => project.FindMedia(p.Clip.MediaId)?.Path ?? "");
        return $"{w}x{h}|{seq.Width}x{seq.Height}|{frame}|{string.Join('|', media)}|{JsonSerializer.Serialize(plans, ProjectSchema.JsonOptions)}";
    }

    internal static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}

public sealed class RenderException(string message) : Exception(message);
