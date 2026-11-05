using System.Text.Json.Nodes;
using Adenvo.Frame.Core;
using Adenvo.Frame.Core.Commands;
using Adenvo.Frame.Core.Model;
using Adenvo.Frame.Core.Persistence;

namespace Adenvo.Frame.Tests;

public static class Json
{
    public static string Of(Project p) => ProjectSchema.Serialize(p);
}

public sealed class TempDir : IDisposable
{
    public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "adenvo-tests", Guid.NewGuid().ToString("N"));
    public TempDir() => Directory.CreateDirectory(Path);
    public string File(string name) => System.IO.Path.Combine(Path, name);
    public void Dispose()
    {
        try { Directory.Delete(Path, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}

public class PersistenceTests
{
    private static Project SampleProject(string mediaPath)
    {
        var e = new EditEngine(Project.CreateNew("Round trip"));
        var media = EngineTests.VideoAsset(path: mediaPath);
        var seq = e.Project.ActiveSequence;
        Assert.True(e.Execute("Import", new AddMedia(media)).Success);
        var placed = e.Execute("Place", new PlaceMedia(seq.Id, media.Id, 12, seq.Tracks[0].Id, seq.Tracks[1].Id, SourceIn: 5, Length: 40));
        Assert.True(placed.Success, placed.ErrorSummary);
        Assert.True(e.Execute("Gain", new SetClipProperties(placed.CreatedIds[1], GainDb: -6.5)).Success);
        return e.Project;
    }

    [Fact]
    public void Save_and_reopen_round_trips_and_keeps_backup()
    {
        using var dir = new TempDir();
        var mediaPath = dir.File("clip.mp4");
        File.WriteAllText(mediaPath, "placeholder");
        var project = SampleProject(mediaPath);
        var path = dir.File("film.afproj");

        var saved = ProjectStore.Save(project, path);
        var loaded = ProjectStore.Load(path);
        Assert.Empty(loaded.MissingMediaIds);
        Assert.Equal(Json.Of(saved), Json.Of(loaded.Project));
        Assert.Equal("clip.mp4", loaded.Project.Media[0].RelativePath);
        Assert.Contains("\"format\": \"adenvo-frame-project\"", File.ReadAllText(path));

        ProjectStore.Save(saved with { Name = "Renamed" }, path);
        Assert.True(File.Exists(ProjectStore.BackupPath(path)));
        Assert.Equal("Round trip", ProjectStore.Load(ProjectStore.BackupPath(path)).Project.Name);
        Assert.Empty(Directory.GetFiles(dir.Path, "*.tmp"));
    }

    [Fact]
    public void Moved_project_folder_relocates_media_and_reports_missing()
    {
        using var dir = new TempDir();
        var a = Path.Combine(dir.Path, "a");
        Directory.CreateDirectory(Path.Combine(a, "media"));
        var mediaPath = Path.Combine(a, "media", "clip.mp4");
        File.WriteAllText(mediaPath, "placeholder");
        ProjectStore.Save(SampleProject(mediaPath), Path.Combine(a, "p.afproj"));

        var b = Path.Combine(dir.Path, "b");
        Directory.Move(a, b);
        var moved = ProjectStore.Load(Path.Combine(b, "p.afproj"));
        Assert.Single(moved.RelocatedMediaIds);
        Assert.Equal(Path.Combine(b, "media", "clip.mp4"), moved.Project.Media[0].Path);

        File.Delete(Path.Combine(b, "media", "clip.mp4"));
        var missing = ProjectStore.Load(Path.Combine(b, "p.afproj"));
        Assert.Single(missing.MissingMediaIds);
    }

    [Fact]
    public void Rejects_newer_corrupt_and_foreign_files()
    {
        using var dir = new TempDir();
        var path = dir.File("p.afproj");
        var json = ProjectSchema.Serialize(Project.CreateNew("x"));

        File.WriteAllText(path, json.Replace($"\"schemaVersion\": {ProjectSchema.CurrentVersion}", "\"schemaVersion\": 99"));
        Assert.Contains("newer", Assert.Throws<ProjectFormatException>(() => ProjectStore.Load(path)).Message);

        File.WriteAllText(path, json[..(json.Length / 2)]);
        Assert.Throws<ProjectFormatException>(() => ProjectStore.Load(path));

        File.WriteAllText(path, "{\"hello\": 1}");
        Assert.Throws<ProjectFormatException>(() => ProjectStore.Load(path));

        // Structurally valid JSON with broken invariants (overlapping clips) is refused too.
        var good = SampleProject(dir.File("m.mp4"));
        var seq = good.ActiveSequence;
        var clip = seq.Tracks[0].Clips[0];
        var bad = good with
        {
            Sequences = [seq with { Tracks = seq.Tracks.SetItem(0, seq.Tracks[0] with { Clips = seq.Tracks[0].Clips.Add(clip with { Id = Ids.New("clp"), LinkId = null }) }) }],
        };
        File.WriteAllText(path, ProjectSchema.Serialize(bad));
        Assert.Throws<ProjectFormatException>(() => ProjectStore.Load(path));
    }

    [Fact]
    public void Migration_pipeline_runs_steps_in_order()
    {
        // Pretend a future format N+1 upper-cases "name": proves the mechanism end to end.
        var n = ProjectSchema.CurrentVersion;
        var old = ProjectSchema.Serialize(Project.CreateNew("old name"));
        var migrations = new Dictionary<int, Func<JsonObject, JsonObject>>
        {
            [n] = o => { o["name"] = o["name"]!.GetValue<string>().ToUpperInvariant(); return o; },
        };
        var migrated = ProjectSchema.Deserialize(old, migrations, currentVersion: n + 1);
        Assert.Equal("OLD NAME", migrated.Name);
        Assert.Equal(n + 1, migrated.SchemaVersion);
        Assert.Throws<ProjectFormatException>(() => ProjectSchema.Deserialize(old, new Dictionary<int, Func<JsonObject, JsonObject>>(), currentVersion: n + 1));
    }

    [Fact]
    public void Version_1_clip_opacity_migrates_to_transform_opacity()
    {
        using var dir = new TempDir();
        var current = SampleProject(dir.File("m.mp4"));
        var root = JsonNode.Parse(ProjectSchema.Serialize(current))!.AsObject();
        root["schemaVersion"] = 1;
        var clips = root["sequences"]![0]!["tracks"]!.AsArray().SelectMany(t => t!["clips"]!.AsArray()).OfType<JsonObject>().ToList();
        foreach (var c in clips) { c.Remove("transform"); c.Remove("effects"); }
        var videoClip = current.ActiveSequence.Tracks.First(t => t.Kind == TrackKind.Video).Clips[0].Id;
        clips.First(c => c["id"]!.GetValue<string>() == videoClip)["opacity"] = 0.5;
        var loaded = ProjectSchema.Deserialize(root.ToJsonString());
        Assert.Equal(ProjectSchema.CurrentVersion, loaded.SchemaVersion);
        var migratedClip = loaded.ActiveSequence.FindClip(videoClip)!.Value.Clip;
        Assert.Equal(50, migratedClip.Transform.Opacity.Value);
        Assert.Equal(100, migratedClip.Transform.Scale.Value);
        Assert.Empty(migratedClip.Effects);
        Assert.Empty(ProjectValidator.Validate(loaded));
    }

    [Fact]
    public void Autosave_newer_than_project_is_offered_for_recovery()
    {
        using var dir = new TempDir();
        var path = dir.File("p.afproj");
        var project = Project.CreateNew("x");
        ProjectStore.Save(project, path);
        Assert.Null(ProjectStore.FindRecovery(path));

        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(-5));
        ProjectStore.WriteAutosave(project with { Revision = 7 }, ProjectStore.AutosavePathFor(path));
        var rec = ProjectStore.FindRecovery(path);
        Assert.NotNull(rec);
        Assert.Equal(7, rec.AutosaveRevision);

        // Saving again makes the autosave stale.
        ProjectStore.Save(project, path);
        Assert.Null(ProjectStore.FindRecovery(path));
    }
}
