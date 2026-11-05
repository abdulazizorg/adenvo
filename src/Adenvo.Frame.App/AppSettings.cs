using System.Text.Json;

namespace Adenvo.Frame.App;

/// <summary>
/// Per-user preferences in %APPDATA%\AdenvoFrame\settings.json. Every value here is read by real code
/// (see the "Used by" notes); the file is untrusted, so values are clamped on load.
/// </summary>
public sealed record AppSettings
{
    /// <summary>Used by: New Project dialog (default location).</summary>
    public string DefaultProjectFolder { get; init; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Adenvo Frame");
    /// <summary>Used by: every editor tab's autosave timer.</summary>
    public int AutosaveSeconds { get; init; } = 20;
    /// <summary>Used by: Program monitor's initial resolution (0 Full, 1 Half, 2 Quarter).</summary>
    public int PreviewQuality { get; init; }
    /// <summary>Used by: timeline's initial track height.</summary>
    public double TrackHeight { get; init; } = 60;
    /// <summary>Saved workspace layout (restored when an editor opens).</summary>
    public double LeftPanelWidth { get; init; } = 300;
    public double RightPanelWidth { get; init; } = 340;
    /// <summary>Fraction of the editor height used by the timeline.</summary>
    public double TimelineFraction { get; init; } = 0.43;
    public string LeftTab { get; init; } = "Project";

    private static readonly object Gate = new();
    private static AppSettings? _current;

    public static string FilePath => Path.Combine(RecentProjects.Folder, "settings.json");

    public static AppSettings Current
    {
        get { lock (Gate) return _current ??= Load(); }
    }

    public static void Reset() { lock (Gate) _current = null; }

    private static AppSettings Load()
    {
        try
        {
            if (!File.Exists(FilePath)) return new AppSettings();
            return (JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) ?? new AppSettings()).Clamped();
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return new AppSettings(); }
    }

    public AppSettings Clamped() => this with
    {
        AutosaveSeconds = Math.Clamp(AutosaveSeconds, 5, 600),
        PreviewQuality = Math.Clamp(PreviewQuality, 0, 2),
        TrackHeight = Math.Clamp(TrackHeight, 36, 160),
        LeftPanelWidth = Math.Clamp(LeftPanelWidth, 200, 700),
        RightPanelWidth = Math.Clamp(RightPanelWidth, 240, 800),
        TimelineFraction = Math.Clamp(TimelineFraction, 0.2, 0.75),
        LeftTab = LeftTab is "Project" or "Effects" or "Sounds" ? LeftTab : "Project",
        DefaultProjectFolder = string.IsNullOrWhiteSpace(DefaultProjectFolder) ? new AppSettings().DefaultProjectFolder : DefaultProjectFolder,
    };

    public static void Save(AppSettings s)
    {
        lock (Gate)
        {
            _current = s.Clamped();
            try
            {
                Directory.CreateDirectory(RecentProjects.Folder);
                var tmp = FilePath + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(_current, new JsonSerializerOptions { WriteIndented = true }));
                File.Move(tmp, FilePath, overwrite: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* settings are a convenience; editing continues */ }
        }
    }

    public static void Update(Func<AppSettings, AppSettings> change) => Save(change(Current));
}
