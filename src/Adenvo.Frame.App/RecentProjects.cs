using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Adenvo.Frame.App;

public sealed record RecentProject(string Path, string Name, DateTimeOffset LastOpened, string Format, string? Thumbnail);

/// <summary>
/// The recent-projects list shown on the home screen, stored per user in %APPDATA%\AdenvoFrame\recent.json
/// (never inside project folders). Thumbnails live in %LOCALAPPDATA%\AdenvoFrame\thumbs. The file is untrusted:
/// a damaged list is ignored, entries are capped and paths are only shown, never executed.
/// </summary>
public static class RecentProjects
{
    public const int MaxEntries = 40;
    private static readonly object Gate = new();

    /// <summary>Overridable for tests so they never touch the user's real list.</summary>
    public static string Folder { get; set; } = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AdenvoFrame");
    public static string ThumbFolder { get; set; } = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AdenvoFrame", "thumbs");
    private static string File => System.IO.Path.Combine(Folder, "recent.json");

    public static IReadOnlyList<RecentProject> Load()
    {
        lock (Gate)
        {
            try
            {
                if (!System.IO.File.Exists(File)) return [];
                var list = JsonSerializer.Deserialize<List<RecentProject>>(System.IO.File.ReadAllText(File)) ?? [];
                return [.. list.Where(r => !string.IsNullOrWhiteSpace(r.Path)).Take(MaxEntries)];
            }
            catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return []; }
        }
    }

    public static void Touch(string path, string name, string format, string? thumbnail = null)
    {
        lock (Gate)
        {
            var full = System.IO.Path.GetFullPath(path);
            var list = Load().ToList();
            var old = list.Find(r => string.Equals(r.Path, full, StringComparison.OrdinalIgnoreCase));
            list.RemoveAll(r => string.Equals(r.Path, full, StringComparison.OrdinalIgnoreCase));
            list.Insert(0, new RecentProject(full, name, DateTimeOffset.UtcNow, format, thumbnail ?? old?.Thumbnail));
            Write(list);
        }
    }

    public static void Remove(string path)
    {
        lock (Gate)
        {
            var list = Load().ToList();
            list.RemoveAll(r => string.Equals(r.Path, path, StringComparison.OrdinalIgnoreCase));
            Write(list);
        }
    }

    /// <summary>The files that belong to a project: the project file, its .bak, its autosave and its home-screen preview. Media is never included.</summary>
    public static IReadOnlyList<string> FilesOf(string projectPath)
    {
        var full = System.IO.Path.GetFullPath(projectPath);
        return new[] { full, Core.Persistence.ProjectStore.BackupPath(full), Core.Persistence.ProjectStore.AutosavePathFor(full), ThumbnailPathFor(full) }
            .Where(System.IO.File.Exists).ToList();
    }

    /// <summary>
    /// Deletes a project's own files (see <see cref="FilesOf"/>) and removes it from the list. On Windows they go to the
    /// Recycle Bin so the user can restore them; elsewhere they are deleted. Returns the files removed.
    /// </summary>
    public static IReadOnlyList<string> DeleteProject(string projectPath, bool recycle = true)
    {
        var files = FilesOf(projectPath);
        foreach (var f in files)
        {
            if (recycle && OperatingSystem.IsWindows())
                Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(f, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
            else System.IO.File.Delete(f);
        }
        Remove(projectPath);
        return files;
    }

    public static string ThumbnailPathFor(string projectPath)
    {
        var hash = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(System.IO.Path.GetFullPath(projectPath).ToLowerInvariant())))[..16];
        return System.IO.Path.Combine(ThumbFolder, hash + ".png");
    }

    private static void Write(List<RecentProject> list)
    {
        try
        {
            Directory.CreateDirectory(Folder);
            var tmp = File + ".tmp";
            System.IO.File.WriteAllText(tmp, JsonSerializer.Serialize(list.Take(MaxEntries).ToList(), new JsonSerializerOptions { WriteIndented = true }));
            System.IO.File.Move(tmp, File, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* the list is a convenience */ }
    }
}
