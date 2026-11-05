namespace Adenvo.Frame.Media.Ffmpeg;

/// <summary>
/// Locates ffmpeg/ffprobe. Order: explicit folder, ADENVO_FFMPEG_DIR, "ffmpeg" folder next to the app, PATH.
/// FFmpeg is not bundled yet; see docs/DEPENDENCIES.md for the licensing decision that must precede bundling.
/// </summary>
public sealed class FfmpegTools
{
    public string FfmpegPath { get; }
    public string FfprobePath { get; }

    public FfmpegTools(string ffmpegPath, string ffprobePath)
    {
        FfmpegPath = ffmpegPath;
        FfprobePath = ffprobePath;
    }

    public static FfmpegTools Locate(string? folder = null)
    {
        var exe = OperatingSystem.IsWindows() ? ".exe" : "";
        var candidates = new List<string?>
        {
            folder,
            Environment.GetEnvironmentVariable("ADENVO_FFMPEG_DIR"),
            Path.Combine(AppContext.BaseDirectory, "ffmpeg"),
        };
        foreach (var dir in candidates.Where(d => !string.IsNullOrWhiteSpace(d)))
        {
            var ff = Path.Combine(dir!, "ffmpeg" + exe);
            var fp = Path.Combine(dir!, "ffprobe" + exe);
            if (File.Exists(ff) && File.Exists(fp)) return new FfmpegTools(ff, fp);
        }
        var pathFf = FindOnPath("ffmpeg" + exe);
        var pathFp = FindOnPath("ffprobe" + exe);
        if (pathFf is not null && pathFp is not null) return new FfmpegTools(pathFf, pathFp);
        throw new ToolNotFoundException("FFmpeg was not found. Install FFmpeg or set ADENVO_FFMPEG_DIR to the folder containing ffmpeg and ffprobe.");
    }

    private static string? FindOnPath(string file)
    {
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var p = Path.Combine(dir.Trim('"'), file);
                if (File.Exists(p)) return p;
            }
            catch (ArgumentException) { }
        }
        return null;
    }

    /// <summary>
    /// Media paths are always passed with the "file:" protocol so a file name can never be read as an
    /// option ("-i -foo") or as a network/device URL.
    /// </summary>
    public static string FileUrl(string path) => "file:" + Path.GetFullPath(path);

    public async Task<string> VersionAsync(CancellationToken ct = default)
    {
        var r = await ProcessRunner.RunAsync(FfmpegPath, ["-hide_banner", "-version"], ct, TimeSpan.FromSeconds(15)).ConfigureAwait(false);
        return r.StdOutText.Split('\n').FirstOrDefault()?.Trim() ?? "unknown";
    }

    public async Task<bool> HasEncoderAsync(string name, CancellationToken ct = default)
    {
        var r = await ProcessRunner.RunAsync(FfmpegPath, ["-hide_banner", "-encoders"], ct, TimeSpan.FromSeconds(15)).ConfigureAwait(false);
        return r.StdOutText.Split('\n').Any(l => l.Split(' ', StringSplitOptions.RemoveEmptyEntries) is { Length: > 1 } parts && parts[1] == name);
    }
}
