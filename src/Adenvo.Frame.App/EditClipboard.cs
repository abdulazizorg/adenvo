using Adenvo.Frame.Core.Commands;
using Adenvo.Frame.Core.Model;

namespace Adenvo.Frame.App;

/// <summary>Clips copied with Ctrl+C: full snapshots (not ids), so they paste into any open project tab.</summary>
public sealed record CopiedClips(IReadOnlyList<ClipPlacement> Clips, IReadOnlyList<MediaAsset> Media);

/// <summary>
/// The editor's clipboard, shared by every project tab in this window. It holds snapshots of clips (with their
/// media descriptions) and of effect stacks; nothing is put on the system clipboard.
/// </summary>
public static class EditClipboard
{
    public static CopiedClips? Clips { get; set; }
    public static IReadOnlyList<Effect>? Effects { get; set; }
    public static string? EffectsSource { get; set; }

    /// <summary>Snapshots clips (and their link partners) with their track kind and index in <paramref name="seq"/>.</summary>
    public static CopiedClips Snapshot(Project project, Sequence seq, IEnumerable<string> clipIds)
    {
        var ids = new HashSet<string>();
        foreach (var id in clipIds)
        {
            if (seq.FindClip(id) is not { } hit) continue;
            ids.Add(id);
            if (hit.Clip.LinkId is { } link)
                foreach (var c in seq.Tracks.SelectMany(t => t.Clips).Where(c => c.LinkId == link)) ids.Add(c.Id);
        }
        var placements = new List<ClipPlacement>();
        foreach (var kind in new[] { TrackKind.Video, TrackKind.Audio })
        {
            var tracks = seq.Tracks.Where(t => t.Kind == kind).ToList();
            for (var i = 0; i < tracks.Count; i++)
                placements.AddRange(tracks[i].Clips.Where(c => ids.Contains(c.Id)).Select(c => new ClipPlacement(kind, i, c)));
        }
        var media = placements.Where(p => !p.Clip.IsTitle).Select(p => p.Clip.MediaId).Distinct()
            .Select(project.FindMedia).OfType<MediaAsset>().ToList();
        return new CopiedClips(placements, media);
    }

    /// <summary>
    /// Commands that paste <paramref name="copied"/> into <paramref name="target"/> at <paramref name="start"/>: media the target
    /// lacks is added first (matched by id, then by file path), then one clip.insert. Run them as one request.
    /// </summary>
    public static List<EditCommand> PasteCommands(CopiedClips copied, Project target, long start)
    {
        var commands = new List<EditCommand>();
        var remap = new Dictionary<string, string>();
        foreach (var m in copied.Media)
        {
            if (target.FindMedia(m.Id) is not null) { remap[m.Id] = m.Id; continue; }
            var samePath = target.Media.FirstOrDefault(x => string.Equals(Path.GetFullPath(x.Path), Path.GetFullPath(m.Path), StringComparison.OrdinalIgnoreCase));
            if (samePath is not null) { remap[m.Id] = samePath.Id; continue; }
            commands.Add(new AddMedia(m with { RelativePath = null }));
            remap[m.Id] = m.Id;
        }
        var clips = copied.Clips.Select(p => p.Clip.IsTitle ? p : p with { Clip = p.Clip with { MediaId = remap[p.Clip.MediaId] } }).ToList();
        commands.Add(new InsertClips(target.ActiveSequenceId, start, clips));
        return commands;
    }
}
