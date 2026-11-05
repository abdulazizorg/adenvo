using System.Collections.Immutable;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Adenvo.Frame.Core.Commands;
using Adenvo.Frame.Core.Model;

namespace Adenvo.Frame.Core.Persistence;

/// <summary>What a package holds, written as <c>adenvo-package.json</c> inside the archive.</summary>
public sealed record PackageManifest
{
    public string Format { get; init; } = ProjectPackage.FormatId;
    public int Version { get; init; } = ProjectPackage.FormatVersion;
    public string ProjectName { get; init; } = "";
    public DateTime CreatedUtc { get; init; }
    public List<PackagedMedia> Media { get; init; } = [];
}

/// <summary>One media file in a package: where it is inside the archive, its size and SHA-256.</summary>
public sealed record PackagedMedia(string MediaId, string Entry, long Bytes, string Sha256);

public sealed record PackageResult(string Path, int MediaCount, long Bytes);

public sealed class PackageException(string message) : Exception(message);

/// <summary>
/// The shareable <c>.adenvo</c> file: one ZIP archive with the project (every edit, effect, keyframe, title and
/// transition), all of its media and a manifest with each file's SHA-256. Sending it to someone else gives them the
/// whole editable project. Opening unpacks it into a normal project folder, verifies every file and relinks the media.
/// Media is stored without recompression, so packaging is mostly a file copy.
/// </summary>
public static class ProjectPackage
{
    public const string FileExtension = ProjectSchema.FileExtension;
    public const string FormatId = "adenvo-frame-package";
    public const int FormatVersion = 1;
    public const string ManifestEntry = "adenvo-package.json";
    public const string ProjectEntry = "project.json";
    public const int MaxEntries = 20000;

    private static readonly JsonSerializerOptions ManifestJson = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    /// <summary>
    /// Writes the package. Every media file must exist. The archive is written to a temporary file next to the target
    /// and moved into place only when complete, so a cancelled or failed run never leaves a broken package.
    /// </summary>
    public static PackageResult Pack(Project project, string packagePath, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        packagePath = Path.GetFullPath(packagePath);
        var errors = ProjectValidator.Validate(project);
        if (errors.Count > 0) throw new PackageException("The project is invalid: " + errors[0].Message);
        var missing = project.Media.Where(m => !File.Exists(m.Path)).Select(m => m.Name).ToList();
        if (missing.Count > 0) throw new PackageException("Relink these offline files before packaging: " + string.Join(", ", missing));

        // Unique, safe entry names: media/<index>-<file name>.
        var entries = project.Media.Select((m, i) => (Media: m, Entry: $"media/{i + 1:D3}-{SafeName(Path.GetFileName(m.Path))}")).ToList();
        var total = Math.Max(1, entries.Sum(e => new FileInfo(e.Media.Path).Length));
        var dir = Path.GetDirectoryName(packagePath)!;
        Directory.CreateDirectory(dir);
        var tmp = Path.Combine(dir, $".{Path.GetFileName(packagePath)}.{Guid.NewGuid():N}.tmp");
        try
        {
            var manifest = new PackageManifest { ProjectName = project.Name, CreatedUtc = DateTime.UtcNow };
            using (var zip = new ZipArchive(new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None), ZipArchiveMode.Create))
            {
                long done = 0;
                var buffer = new byte[1 << 20];
                foreach (var (m, entryName) in entries)
                {
                    var entry = zip.CreateEntry(entryName, CompressionLevel.NoCompression);
                    using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                    long bytes = 0;
                    using (var src = File.OpenRead(m.Path))
                    using (var dst = entry.Open())
                    {
                        int n;
                        while ((n = src.Read(buffer)) > 0)
                        {
                            ct.ThrowIfCancellationRequested();
                            dst.Write(buffer, 0, n);
                            sha.AppendData(buffer, 0, n);
                            bytes += n;
                            done += n;
                            progress?.Report((double)done / total);
                        }
                    }
                    manifest.Media.Add(new PackagedMedia(m.Id, entryName, bytes, Convert.ToHexString(sha.GetHashAndReset())));
                }
                // Inside the package media paths are relative to the archive root.
                var packaged = project with
                {
                    Media = project.Media.Select(m =>
                    {
                        var e = entries.First(x => x.Media.Id == m.Id).Entry;
                        return m with { Path = e, RelativePath = e };
                    }).ToImmutableList(),
                };
                WriteText(zip, ProjectEntry, ProjectSchema.Serialize(packaged));
                WriteText(zip, ManifestEntry, JsonSerializer.Serialize(manifest, ManifestJson));
            }
            ct.ThrowIfCancellationRequested();
            File.Move(tmp, packagePath, overwrite: true);
            progress?.Report(1);
            return new PackageResult(packagePath, entries.Count, new FileInfo(packagePath).Length);
        }
        finally
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch (IOException) { }
        }
    }

    /// <summary>True when the file starts like a ZIP archive (a plain JSON project renamed to .adenvo is not a package).</summary>
    public static bool LooksLikePackage(string path)
    {
        try
        {
            using var fs = File.OpenRead(path);
            Span<byte> head = stackalloc byte[2];
            return fs.Read(head) == 2 && head[0] == (byte)'P' && head[1] == (byte)'K';
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>A new, not yet existing folder next to the package for unpacking it ("Name", "Name (2)", …).</summary>
    public static string DefaultUnpackFolder(string packagePath)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(packagePath))!;
        var name = SafeName(Path.GetFileNameWithoutExtension(packagePath));
        var folder = Path.Combine(dir, name);
        for (var i = 2; Directory.Exists(folder) || File.Exists(folder); i++) folder = Path.Combine(dir, $"{name} ({i})");
        return folder;
    }

    /// <summary>
    /// Unpacks into <paramref name="folder"/> (created; must be empty or missing) and writes a normal project file there.
    /// Rejects archives with unexpected or unsafe entry names, size or checksum mismatches and invalid projects.
    /// Returns the path of the project file to open.
    /// </summary>
    public static string Unpack(string packagePath, string folder, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        packagePath = Path.GetFullPath(packagePath);
        folder = Path.GetFullPath(folder);
        if (Directory.Exists(folder) && Directory.EnumerateFileSystemEntries(folder).Any())
            throw new PackageException($"The folder '{folder}' is not empty; choose another one.");
        ZipArchive zip;
        try { zip = ZipFile.OpenRead(packagePath); }
        catch (InvalidDataException) { throw new PackageException("This file is not an Adenvo package (it is not a valid archive)."); }
        using (zip)
        {
            if (zip.Entries.Count > MaxEntries) throw new PackageException("The package has too many entries.");
            var manifest = ReadManifest(zip);
            var projectEntry = zip.GetEntry(ProjectEntry) ?? throw new PackageException("The package has no project.");
            if (projectEntry.Length > ProjectStore.MaxProjectFileBytes) throw new PackageException("The project inside the package is too large.");
            Project project;
            try { project = ProjectSchema.Deserialize(ReadText(projectEntry)); }
            catch (ProjectFormatException ex) { throw new PackageException("The project inside the package is damaged: " + ex.Message); }

            // Every media entry must be listed, live under media/, and match a project asset.
            var allowed = manifest.Media.ToDictionary(m => m.Entry, StringComparer.Ordinal);
            foreach (var e in zip.Entries)
            {
                if (e.FullName is ManifestEntry or ProjectEntry || e.FullName.EndsWith('/')) continue;
                if (!allowed.ContainsKey(e.FullName)) throw new PackageException($"Unexpected file in the package: '{e.FullName}'.");
            }
            foreach (var m in manifest.Media)
            {
                if (!IsSafeMediaEntry(m.Entry)) throw new PackageException($"Unsafe file name in the package: '{m.Entry}'.");
                if (project.FindMedia(m.MediaId) is null) throw new PackageException($"The package lists media '{m.MediaId}' that the project does not use.");
            }
            if (project.Media.Any(a => manifest.Media.All(m => m.MediaId != a.Id)))
                throw new PackageException("The package is missing some of the project's media files.");

            Directory.CreateDirectory(folder);
            var created = new List<string>();
            try
            {
                var total = Math.Max(1, manifest.Media.Sum(m => m.Bytes));
                long done = 0;
                var paths = new Dictionary<string, string>();
                var buffer = new byte[1 << 20];
                foreach (var m in manifest.Media)
                {
                    var entry = zip.GetEntry(m.Entry) ?? throw new PackageException($"'{m.Entry}' is missing from the package.");
                    if (entry.Length != m.Bytes) throw new PackageException($"'{m.Entry}' has the wrong size; the package is damaged.");
                    var target = Path.GetFullPath(Path.Combine(folder, m.Entry.Replace('/', Path.DirectorySeparatorChar)));
                    if (!target.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                        throw new PackageException($"Unsafe file name in the package: '{m.Entry}'.");
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                    long written = 0;
                    using (var src = entry.Open())
                    using (var dst = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        created.Add(target);
                        int n;
                        while ((n = src.Read(buffer)) > 0)
                        {
                            ct.ThrowIfCancellationRequested();
                            written += n;
                            if (written > m.Bytes) throw new PackageException($"'{m.Entry}' is larger than declared; the package is damaged.");
                            dst.Write(buffer, 0, n);
                            sha.AppendData(buffer, 0, n);
                            done += n;
                            progress?.Report((double)done / total);
                        }
                    }
                    if (!string.Equals(Convert.ToHexString(sha.GetHashAndReset()), m.Sha256, StringComparison.OrdinalIgnoreCase))
                        throw new PackageException($"'{m.Entry}' failed its checksum; the package is damaged.");
                    paths[m.MediaId] = target;
                }
                var opened = project with { Media = project.Media.Select(a => a with { Path = paths[a.Id] }).ToImmutableList() };
                var projectPath = Path.Combine(folder, SafeName(Path.GetFileNameWithoutExtension(packagePath)) + ProjectSchema.FileExtension);
                ProjectStore.Save(opened, projectPath);
                progress?.Report(1);
                return projectPath;
            }
            catch
            {
                // Leave nothing half-unpacked behind.
                foreach (var f in created) try { File.Delete(f); } catch (IOException) { }
                try { Directory.Delete(folder, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                throw;
            }
        }
    }

    /// <summary>Reads only the manifest (for showing what a package contains before unpacking).</summary>
    public static PackageManifest ReadManifest(string packagePath)
    {
        try
        {
            using var zip = ZipFile.OpenRead(packagePath);
            return ReadManifest(zip);
        }
        catch (InvalidDataException) { throw new PackageException("This file is not an Adenvo package (it is not a valid archive)."); }
    }

    private static PackageManifest ReadManifest(ZipArchive zip)
    {
        var e = zip.GetEntry(ManifestEntry) ?? throw new PackageException("This file is not an Adenvo package (no manifest).");
        if (e.Length > 16 * 1024 * 1024) throw new PackageException("The package manifest is too large.");
        PackageManifest? m;
        try { m = JsonSerializer.Deserialize<PackageManifest>(ReadText(e), ManifestJson); }
        catch (JsonException) { throw new PackageException("The package manifest is damaged."); }
        if (m is null || m.Format != FormatId) throw new PackageException("This file is not an Adenvo package.");
        if (m.Version > FormatVersion) throw new PackageException($"This package was made by a newer Adenvo Frame (format {m.Version}); update the app to open it.");
        if (m.Media.Select(x => x.Entry).Distinct(StringComparer.OrdinalIgnoreCase).Count() != m.Media.Count) throw new PackageException("The package manifest lists a file twice.");
        return m;
    }

    private static bool IsSafeMediaEntry(string entry) =>
        entry.StartsWith("media/", StringComparison.Ordinal) && entry.Count(c => c == '/') == 1 && entry.Length > 6 &&
        !entry.Contains("..", StringComparison.Ordinal) && !entry.Contains('\\') && !entry.Contains(':') &&
        entry[6..].IndexOfAny(Path.GetInvalidFileNameChars()) < 0;

    internal static string SafeName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars().Concat(['/', '\\', ':']).ToHashSet();
        var s = new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim(' ', '.');
        return s.Length == 0 ? "media" : s.Length > 120 ? s[..120] : s;
    }

    private static string ReadText(ZipArchiveEntry e)
    {
        using var r = new StreamReader(e.Open(), Encoding.UTF8);
        return r.ReadToEnd();
    }

    private static void WriteText(ZipArchive zip, string name, string text)
    {
        using var w = new StreamWriter(zip.CreateEntry(name, CompressionLevel.Optimal).Open(), new UTF8Encoding(false));
        w.Write(text);
    }
}
