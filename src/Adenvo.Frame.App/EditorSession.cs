using Adenvo.Frame.Core;
using Adenvo.Frame.Core.Commands;
using Adenvo.Frame.Core.Model;
using Adenvo.Frame.Core.Persistence;
using Adenvo.Frame.Media;
using Adenvo.Frame.Media.Export;
using Adenvo.Frame.Media.Ffmpeg;
using Adenvo.Frame.Media.Render;

namespace Adenvo.Frame.App;

/// <summary>
/// One open project: the edit engine, its file location, dirty state and autosave.
/// The UI never mutates the project directly; every change goes through <see cref="Engine"/>.
/// </summary>
public sealed class EditorSession
{
    public FfmpegTools Tools { get; }
    public MediaProbe Probe { get; }
    public FrameRenderer Renderer { get; }
    public Exporter Exporter { get; }
    public MediaPreviews Previews { get; }

    public EditEngine Engine { get; private set; }
    public string? ProjectPath { get; private set; }
    public HashSet<string> OfflineMedia { get; } = [];
    private long _savedRevision;
    private long _autosavedRevision;

    public event Action? SessionChanged;

    public EditorSession(FfmpegTools tools)
    {
        Tools = tools;
        Probe = new MediaProbe(tools);
        Renderer = new FrameRenderer(tools);
        Exporter = new Exporter(tools);
        Previews = new MediaPreviews(tools);
        Engine = new EditEngine(Project.CreateNew("Untitled"));
        _savedRevision = _autosavedRevision = Engine.Revision;
    }

    /// <summary>
    /// Auto-key (record) mode: while on, a UI change to a property writes a keyframe at the playhead instead of a constant,
    /// so animating is "move the playhead, change the value". Off by default; the command engine itself is unchanged.
    /// </summary>
    public bool AutoKey { get; set; }

    /// <summary>The sequence frame under the playhead (set by the editor view).</summary>
    public Func<long> Playhead { get; set; } = () => 0;

    /// <summary>Runs a UI edit through the engine, applying auto-key when it is on.</summary>
    public EditResult Execute(EditRequest request) => Engine.Execute(AutoKey ? WithAutoKeys(request) : request);

    internal EditRequest WithAutoKeys(EditRequest request)
    {
        var seq = Project.ActiveSequence;
        var at = Playhead();
        var cmds = request.Commands.Select(c =>
        {
            if (c is not SetParam p || seq.FindClip(p.ClipId) is not { } hit) return c;
            var rel = at - hit.Clip.Start;
            if (rel < 0 || rel >= hit.Clip.Length) return c; // the playhead is not over this clip
            return new SetKeyframe(p.ClipId, p.Path, rel, p.Value);
        }).ToList();
        return request with { Commands = cmds };
    }

    public Project Project => Engine.Project;
    public bool IsDirty => Engine.Revision != _savedRevision;
    public string DisplayName => ProjectPath is null ? Project.Name : Path.GetFileNameWithoutExtension(ProjectPath);
    public string AutosavePath => ProjectPath is null ? ProjectStore.UntitledAutosavePath(Project.Id) : ProjectStore.AutosavePathFor(ProjectPath);

    public void NewProject()
    {
        ProjectStore.DeleteAutosave(AutosavePath);
        Replace(new EditEngine(Project.CreateNew("Untitled")), null);
    }

    /// <summary>Starts a fresh project with the given format and saves it at <paramref name="path"/> (its folder is created).</summary>
    public void CreateAt(string path, SequenceSettings settings)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        Replace(new EditEngine(Project.CreateNew(Path.GetFileNameWithoutExtension(path), settings)), null);
        Save(path);
    }

    public LoadedProject Open(string path, Project? recovered = null)
    {
        var loaded = ProjectStore.Load(path);
        var project = recovered ?? loaded.Project;
        Replace(new EditEngine(project), loaded.Path);
        if (recovered is not null) _savedRevision = -1; // recovered content is unsaved
        RefreshOffline();
        return loaded;
    }

    /// <summary>Opens an untitled project from its autosave (crash recovery). It stays unsaved.</summary>
    public void OpenRecoveredUntitled(string autosavePath)
    {
        var project = ProjectSchema.Deserialize(File.ReadAllText(autosavePath));
        var errors = ProjectValidator.Validate(project);
        if (errors.Count > 0) throw new ProjectFormatException(errors[0].Message);
        Replace(new EditEngine(project), null);
        _savedRevision = -1;
        RefreshOffline();
    }

    public void Save(string? path = null)
    {
        path ??= ProjectPath ?? throw new InvalidOperationException("Choose a file name first.");
        var oldAutosave = AutosavePath;
        // Relative media paths are recomputed on every save; they are bookkeeping, not an edit.
        ProjectStore.Save(Project, path);
        ProjectPath = Path.GetFullPath(path);
        _savedRevision = Engine.Revision;
        ProjectStore.DeleteAutosave(oldAutosave);
        ProjectStore.DeleteAutosave(AutosavePath);
    }

    /// <summary>Writes the autosave file if anything changed since the last one. Safe to call from a timer.</summary>
    public void AutosaveIfNeeded()
    {
        var project = Project;
        if (!IsDirty || project.Revision == _autosavedRevision) return;
        ProjectStore.WriteAutosave(project, AutosavePath);
        _autosavedRevision = project.Revision;
    }

    public void RefreshOffline()
    {
        OfflineMedia.Clear();
        foreach (var m in Project.Media)
            if (!File.Exists(m.Path)) OfflineMedia.Add(m.Id);
    }

    private void Replace(EditEngine engine, string? path)
    {
        Engine = engine;
        ProjectPath = path is null ? null : Path.GetFullPath(path);
        _savedRevision = _autosavedRevision = engine.Revision;
        OfflineMedia.Clear();
        SessionChanged?.Invoke();
    }

    public static IEnumerable<string> UntitledAutosaves()
    {
        var dir = Path.GetDirectoryName(ProjectStore.UntitledAutosavePath("x"))!;
        return Directory.Exists(dir) ? Directory.GetFiles(dir, "*.autosave").OrderByDescending(File.GetLastWriteTimeUtc) : [];
    }
}
