using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Adenvo.Frame.Core.Model;

namespace Adenvo.Frame.Core;

/// <summary>Project file format version and the JSON migrations between versions.</summary>
public static class ProjectSchema
{
    public const string FormatId = "adenvo-frame-project";
    /// <summary>
    /// Adenvo Frame's own file type. A project file is small JSON that points at the media; a shared package
    /// (<see cref="Persistence.ProjectPackage"/>) uses the same extension but is a ZIP with the media inside.
    /// Opening tells them apart by content.
    /// </summary>
    public const string FileExtension = ".adenvo";
    /// <summary>Extension used by earlier builds; such projects still open.</summary>
    public const string LegacyExtension = ".afproj";

    public static bool IsProjectFile(string path) =>
        path.EndsWith(FileExtension, StringComparison.OrdinalIgnoreCase) || path.EndsWith(LegacyExtension, StringComparison.OrdinalIgnoreCase);
    public const int CurrentVersion = 4;

    /// <summary>
    /// Migration from version N (key) to N+1. Each takes and returns the raw JSON object so old files
    /// never need old C# types.
    /// </summary>
    public static IReadOnlyDictionary<int, Func<JsonObject, JsonObject>> Migrations { get; } = new Dictionary<int, Func<JsonObject, JsonObject>>
    {
        [1] = V1ToV2,
        // v3 adds optional title clips and track transitions; older readers must not open v3 files and drop them.
        [2] = root => root,
        // v4 adds optional clip masks.
        [3] = root => root,
    };

    /// <summary>v2 adds transforms and effect stacks; the v1 clip "opacity" (0..1) becomes transform.opacity (0..100 %).</summary>
    internal static JsonObject V1ToV2(JsonObject root)
    {
        foreach (var seq in root["sequences"]?.AsArray() ?? [])
            foreach (var track in seq?["tracks"]?.AsArray() ?? [])
                foreach (var clip in track?["clips"]?.AsArray() ?? [])
                {
                    if (clip is not JsonObject c || c["opacity"] is not { } o) continue;
                    var value = o.GetValue<double>() * 100;
                    c.Remove("opacity");
                    if (value != 100) c["transform"] = new JsonObject { ["opacity"] = new JsonObject { ["value"] = value } };
                }
        return root;
    }

    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        AllowTrailingCommas = false,
        ReadCommentHandling = JsonCommentHandling.Disallow,
        MaxDepth = 64,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Skip,
    };

    public static string Serialize(Project project)
    {
        var node = JsonSerializer.SerializeToNode(project, JsonOptions)!.AsObject();
        var root = new JsonObject { ["format"] = FormatId };
        foreach (var kv in node.ToList())
        {
            node.Remove(kv.Key);
            root[kv.Key] = kv.Value;
        }
        return root.ToJsonString(JsonOptions);
    }

    /// <summary>Parses, migrates and deserializes a project. Throws <see cref="ProjectFormatException"/> on any problem.</summary>
    public static Project Deserialize(string json, IReadOnlyDictionary<int, Func<JsonObject, JsonObject>>? migrations = null, int currentVersion = CurrentVersion)
    {
        migrations ??= Migrations;
        JsonObject root;
        try
        {
            root = JsonNode.Parse(json, documentOptions: new JsonDocumentOptions { MaxDepth = 64 }) as JsonObject
                ?? throw new ProjectFormatException("Project file is not a JSON object.");
        }
        catch (JsonException e)
        {
            throw new ProjectFormatException($"Project file is not valid JSON: {e.Message}");
        }

        if (root["format"]?.GetValue<string>() != FormatId) throw new ProjectFormatException("This is not an Adenvo Frame project file.");
        var versionNode = root["schemaVersion"] ?? throw new ProjectFormatException("Project file has no schemaVersion.");
        int version;
        try { version = versionNode.GetValue<int>(); }
        catch (Exception) { throw new ProjectFormatException("schemaVersion must be an integer."); }

        if (version > currentVersion)
            throw new ProjectFormatException($"Project was saved by a newer Adenvo Frame (format {version}); this version reads up to {currentVersion}.");
        if (version < 1) throw new ProjectFormatException($"Unknown project format version {version}.");

        while (version < currentVersion)
        {
            if (!migrations.TryGetValue(version, out var step))
                throw new ProjectFormatException($"No migration from format {version} to {version + 1}.");
            root = step(root);
            version++;
            root["schemaVersion"] = version;
        }

        root.Remove("format");
        try
        {
            return root.Deserialize<Project>(JsonOptions) ?? throw new ProjectFormatException("Project file is empty.");
        }
        catch (JsonException e)
        {
            throw new ProjectFormatException($"Project file has invalid content: {e.Message}");
        }
    }
}

public sealed class ProjectFormatException(string message) : Exception(message);
