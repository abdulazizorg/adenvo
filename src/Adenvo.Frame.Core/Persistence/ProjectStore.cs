using System.Text;
using Adenvo.Frame.Core.Commands;
using Adenvo.Frame.Core.Model;

namespace Adenvo.Frame.Core.Persistence;

public sealed record LoadedProject(Project Project, string Path, IReadOnlyList<string> MissingMediaIds, IReadOnlyList<string> RelocatedMediaIds);

public sealed record RecoveryCandidate(string AutosavePath, DateTime AutosaveTimeUtc, long AutosaveRevision, DateTime? SavedTimeUtc);

/// <summary>
/// Disk I/O for projects: atomic save with a .bak of the previous file, validated load with
/// migrations, media path resolution, and autosave/recovery files.
/// </summary>
public static class ProjectStore
{
    public const long MaxProjectFileBytes = 64L * 1024 * 1024;

    public static string BackupPath(string path) => path + ".bak";
    public static string AutosavePathFor(string path) => path + ".autosave";

    /// <summary>Autosave location for a project that has never been saved.</summary>
    public static string UntitledAutosavePath(string projectId, string? root = null)
    {
        root ??= Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AdenvoFrame", "Autosave");
        return Path.Combine(root, projectId + ProjectSchema.FileExtension + ".autosave");
    }

    /// <summary>
    /// Writes the project atomically: temp file in the same folder, flushed to disk, then swapped in.
    /// The previous version is kept as &lt;file&gt;.bak. Media relative paths are refreshed for the new location.
    /// Returns the project as written (with updated relative paths).
    /// </summary>
    public static Project Save(Project project, string path)
    {
        path = Path.GetFullPath(path);
        var errors = ProjectValidator.Validate(project);
        if (errors.Count > 0) throw new InvalidOperationException("Refusing to save an invalid project: " + string.Join("; ", errors.Select(e => e.Message)));

        var dir = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(dir);
        var withPaths = project with
        {
            Media = project.Media.Select(m => m with { RelativePath = Path.GetRelativePath(dir, m.Path).Replace('\\', '/') }).ToImmutableListSafe(),
        };
        WriteAtomic(path, ProjectSchema.Serialize(withPaths), keepBackup: true);
        return withPaths;
    }

    public static void WriteAutosave(Project project, string autosavePath)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(autosavePath))!);
        WriteAtomic(autosavePath, ProjectSchema.Serialize(project), keepBackup: false);
    }

    public static void DeleteAutosave(string autosavePath)
    {
        try { if (File.Exists(autosavePath)) File.Delete(autosavePath); } catch (IOException) { }
    }

    /// <summary>Returns an autosave that is newer than the saved project (or exists without one), if any.</summary>
    public static RecoveryCandidate? FindRecovery(string projectPath)
    {
        var auto = AutosavePathFor(Path.GetFullPath(projectPath));
        if (!File.Exists(auto)) return null;
        var autoTime = File.GetLastWriteTimeUtc(auto);
        DateTime? savedTime = File.Exists(projectPath) ? File.GetLastWriteTimeUtc(projectPath) : null;
        if (savedTime is { } s && s >= autoTime) return null;
        long rev;
        try { rev = ProjectSchema.Deserialize(ReadText(auto)).Revision; }
        catch (ProjectFormatException) { return null; }
        return new RecoveryCandidate(auto, autoTime, rev, savedTime);
    }

    /// <summary>Loads, migrates and validates a project, then resolves media paths (absolute first, then relative).</summary>
    public static LoadedProject Load(string path)
    {
        path = Path.GetFullPath(path);
        var project = ProjectSchema.Deserialize(ReadText(path));
        var errors = ProjectValidator.Validate(project);
        if (errors.Count > 0) throw new ProjectFormatException("Project content is invalid: " + string.Join("; ", errors.Take(5).Select(e => e.Message)));

        var dir = Path.GetDirectoryName(path)!;
        var missing = new List<string>();
        var relocated = new List<string>();
        var media = project.Media.Select(m =>
        {
            if (File.Exists(m.Path)) return m;
            if (m.RelativePath is { Length: > 0 } rel)
            {
                var candidate = Path.GetFullPath(Path.Combine(dir, rel));
                if (File.Exists(candidate)) { relocated.Add(m.Id); return m with { Path = candidate }; }
            }
            missing.Add(m.Id);
            return m;
        }).ToImmutableListSafe();

        return new LoadedProject(project with { Media = media }, path, missing, relocated);
    }

    private static string ReadText(string path)
    {
        var info = new FileInfo(path);
        if (!info.Exists) throw new FileNotFoundException("Project file not found.", path);
        if (info.Length > MaxProjectFileBytes) throw new ProjectFormatException("Project file is larger than 64 MB and was not opened.");
        return File.ReadAllText(path, Encoding.UTF8);
    }

    private static void WriteAtomic(string path, string content, bool keepBackup)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(path))!;
        var tmp = Path.Combine(dir, $".{Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp");
        try
        {
            using (var fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            {
                var bytes = new UTF8Encoding(false).GetBytes(content);
                fs.Write(bytes);
                fs.Flush(flushToDisk: true);
            }
            if (File.Exists(path))
                File.Replace(tmp, path, keepBackup ? BackupPath(path) : null, ignoreMetadataErrors: true);
            else
                File.Move(tmp, path);
        }
        finally
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch (IOException) { }
        }
    }

    private static System.Collections.Immutable.ImmutableList<T> ToImmutableListSafe<T>(this IEnumerable<T> items) =>
        System.Collections.Immutable.ImmutableList.CreateRange(items);
}
