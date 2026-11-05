using Adenvo.Frame.Core.Model;
using Adenvo.Frame.Media.Ffmpeg;
using Adenvo.Frame.Media.Render;

namespace Adenvo.Frame.Media.Compose;

/// <summary>
/// Produces composited frames [start, end) in order for playback and export. One decoder per visible clip
/// is opened shortly before the clip (or its incoming transition) starts and closed after it ends, so memory
/// stays bounded by the number of simultaneously visible clips.
/// </summary>
public sealed class FrameStream(FfmpegTools tools, Project project, Sequence seq, long start, long end, int width, int height) : IDisposable
{
    private const int Lookahead = 8;
    private readonly Dictionary<string, (ClipStream Stream, long Until)> _open = [];
    private readonly Dictionary<string, LayerInput> _titles = [];
    private long _next = start;

    public long Start => start;
    public long End => end;

    /// <summary>Returns the next frame, or null after the last one.</summary>
    public RenderedFrame? Next(CancellationToken ct)
    {
        if (_next >= end) return null;
        var frame = _next++;
        var plans = FramePlanner.Plan(project, seq, frame);
        Prepare(frame, plans);
        var layers = plans.Select(p => (p, p.Clip.IsTitle
            ? Title(p.Clip)
            : new LayerInput(p.Clip, _open[p.Clip.Id].Stream.Size, _open[p.Clip.Id].Stream.Get(frame, ct)))).ToList();
        foreach (var stale in _open.Where(kv => kv.Value.Until <= frame + 1).Select(kv => kv.Key).ToList())
        {
            _open[stale].Stream.Dispose();
            _open.Remove(stale);
        }
        return Compositor.Compose(seq, frame, width, height, layers);
    }

    private LayerInput Title(Clip clip)
    {
        if (!_titles.TryGetValue(clip.Id, out var layer)) _titles[clip.Id] = layer = TitleRenderer.Render(clip, seq, width);
        return layer;
    }

    private void Prepare(long frame, List<LayerPlan> plans)
    {
        foreach (var plan in plans) Open(plan.Clip, frame);
        // Start decoders for clips (or their transition handles) that begin soon, so startup overlaps current work.
        foreach (var track in seq.Tracks.Where(t => t.Kind == TrackKind.Video && seq.Plays(t)))
            foreach (var clip in track.Clips)
            {
                var (s, _) = FramePlanner.Extent(project, track, clip);
                if (s > frame && s <= frame + Lookahead && s < end) Open(clip, s);
            }
    }

    private void Open(Clip clip, long from)
    {
        if (clip.IsTitle || _open.ContainsKey(clip.Id)) return;
        var track = seq.Tracks.First(t => t.Clips.Contains(clip));
        var (_, until) = FramePlanner.Extent(project, track, clip);
        var media = project.FindMedia(clip.MediaId) ?? throw new InvalidOperationException($"Missing media for clip {clip.Id}.");
        _open[clip.Id] = (new ClipStream(tools, media, seq, clip, from, until, FitSize.For(media, width, height)), until);
    }

    public void Dispose()
    {
        foreach (var s in _open.Values) s.Stream.Dispose();
        _open.Clear();
    }
}
