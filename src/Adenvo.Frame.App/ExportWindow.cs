using System.Diagnostics;
using Adenvo.Frame.Core.Time;
using Adenvo.Frame.Media.Export;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;

namespace Adenvo.Frame.App;

/// <summary>
/// Export dialog: format preset, output size, file, whole sequence or a timecode range; progress with frames,
/// percentage, elapsed and remaining time; cancel; overwrite confirmation; "Show in folder" when done.
/// The file only appears after it decodes completely with the expected frame count, size and duration.
/// </summary>
public sealed class ExportWindow : Window
{
    private readonly EditorSession _session;
    private readonly TextBox _path = new() { Watermark = "Choose an output file…" };
    private readonly ComboBox _preset = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly ComboBox _size = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly RadioButton _whole = new() { Content = "Whole sequence", IsChecked = true, GroupName = "range" };
    private readonly RadioButton _range = new() { Content = "Range", GroupName = "range" };
    private readonly RadioButton _each = new() { Content = "Each selected clip as its own file", GroupName = "range" };
    private readonly IReadOnlyList<string> _selected;
    private readonly TextBox _in = new() { Width = 104 };
    private readonly TextBox _out = new() { Width = 104 };
    private readonly ProgressBar _progress = new() { Minimum = 0, Maximum = 1, Height = 8 };
    private readonly TextBlock _percent = new() { FontSize = 12, FontWeight = FontWeight.SemiBold, Foreground = Ui.B(Ui.Text), Width = 48, TextAlignment = TextAlignment.Right };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, Foreground = Ui.B(Ui.TextDim), FontSize = 12, Text = "Ready." };
    private readonly Button _start = new() { Content = "Export", MinWidth = 110, HorizontalContentAlignment = HorizontalAlignment.Center, Background = Ui.B(Ui.Accent), Foreground = Brushes.White, FontWeight = FontWeight.SemiBold };
    private readonly Button _cancel = new() { Content = "Close", MinWidth = 96, HorizontalContentAlignment = HorizontalAlignment.Center };
    private readonly Button _reveal = new() { Content = "Show in folder", IsVisible = false };
    private readonly (string Label, double Factor)[] _sizes = [("Sequence size", 1), ("75 %", 0.75), ("50 %", 0.5), ("25 %", 0.25)];
    private CancellationTokenSource? _cts;
    private string? _lastOutput;

    public ExportWindow(EditorSession session, IReadOnlyList<string>? selectedClipIds = null)
    {
        _session = session;
        // Linked partners and duplicates collapse to one entry per time range; order follows the timeline.
        var s0 = session.Project.ActiveSequence;
        var seen = new HashSet<string>();
        _selected = (selectedClipIds ?? []).Select(id => s0.FindClip(id)?.Clip).OfType<Core.Model.Clip>()
            .Where(c => c.LinkId is null || seen.Add(c.LinkId)).OrderBy(c => c.Start).Select(c => c.Id).ToList();
        Title = "Export";
        Width = 660;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = Ui.B(Ui.Panel);

        var seq = session.Project.ActiveSequence;
        _preset.ItemsSource = ExportPreset.All.Select(p => p.Label).Append(PackageLabel).ToList();
        _preset.SelectedIndex = 0;
        _preset.SelectionChanged += (_, _) =>
        {
            FixExtension();
            _size.IsEnabled = !IsPackage && Preset.HasVideo;
            foreach (var r in new[] { _whole, _range, _each }) r.IsEnabled = !IsPackage;
            _each.IsEnabled = !IsPackage && _selected.Count > 0;
            UpdateSummary();
        };
        _size.ItemsSource = _sizes.Select(s => $"{s.Label} · {Even(seq.Width * s.Factor)}×{Even(seq.Height * s.Factor)}").ToList();
        _size.SelectedIndex = 0;
        _size.SelectionChanged += (_, _) => UpdateSummary();
        _in.Text = Timebase.ToTimecode(0, seq.FrameRate);
        _out.Text = Timebase.ToTimecode(seq.Duration, seq.FrameRate);
        var dir = session.ProjectPath is { } pp ? Path.GetDirectoryName(pp)! : Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
        _path.Text = Path.Combine(dir, session.DisplayName + ".mp4");

        var browse = new Button { Content = "Browse…", Margin = new Thickness(6, 0, 0, 0) };
        browse.Click += async (_, _) => await BrowseAsync();
        var pathRow = new DockPanel();
        DockPanel.SetDock(browse, Dock.Right);
        pathRow.Children.Add(browse);
        pathRow.Children.Add(_path);

        var rangeRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        rangeRow.Children.Add(_whole);
        rangeRow.Children.Add(_range);
        rangeRow.Children.Add(new TextBlock { Text = "In", VerticalAlignment = VerticalAlignment.Center, Foreground = Ui.B(Ui.TextDim) });
        rangeRow.Children.Add(_in);
        rangeRow.Children.Add(new TextBlock { Text = "Out", VerticalAlignment = VerticalAlignment.Center, Foreground = Ui.B(Ui.TextDim) });
        rangeRow.Children.Add(_out);
        _each.IsEnabled = _selected.Count > 0;
        _each.Content = _selected.Count > 0 ? $"Each selected clip as its own file ({_selected.Count})" : "Each selected clip as its own file (select clips first)";
        ToolTip.SetTip(_each, "One verified file per selected clip, covering that clip's time on the timeline (titles and layers above it included). Files are numbered after the name you give.");
        _each.IsCheckedChanged += (_, _) => UpdateSummary();
        var rangeBox = new StackPanel { Spacing = 6 };
        rangeBox.Children.Add(rangeRow);
        rangeBox.Children.Add(_each);
        _in.GotFocus += (_, _) => _range.IsChecked = true;
        _out.GotFocus += (_, _) => _range.IsChecked = true;

        _start.Click += async (_, _) => await StartAsync();
        _cancel.Click += (_, _) => { if (_cts is not null) _cts.Cancel(); else Close(); };
        _reveal.Click += (_, _) =>
        {
            if (_lastOutput is not null && OperatingSystem.IsWindows())
                Process.Start(new ProcessStartInfo("explorer.exe") { ArgumentList = { "/select,", _lastOutput }, UseShellExecute = false });
        };
        var buttons = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
        DockPanel.SetDock(_reveal, Dock.Left);
        buttons.Children.Add(_reveal);
        var right = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8 };
        right.Children.Add(_cancel);
        right.Children.Add(_start);
        buttons.Children.Add(right);

        var progressRow = new DockPanel { Margin = new Thickness(0, 12, 0, 0) };
        DockPanel.SetDock(_percent, Dock.Right);
        progressRow.Children.Add(_percent);
        _progress.VerticalAlignment = VerticalAlignment.Center;
        _progress.Margin = new Thickness(0, 0, 8, 0);
        progressRow.Children.Add(_progress);

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("110,*"), RowDefinitions = new RowDefinitions("Auto,Auto,Auto,Auto"), RowSpacing = 10 };
        void Row(int r, string label, Control c)
        {
            var l = new TextBlock { Text = label, Foreground = Ui.B(Ui.TextDim), FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetRow(l, r);
            grid.Children.Add(l);
            Grid.SetRow(c, r);
            Grid.SetColumn(c, 1);
            grid.Children.Add(c);
        }
        Row(0, "Format", _preset);
        Row(1, "Output size", _size);
        Row(2, "File", pathRow);
        Row(3, "Range", rangeBox);

        var stack = new StackPanel { Margin = new Thickness(22), Spacing = 6 };
        stack.Children.Add(new TextBlock { Text = "Export sequence", FontSize = 17, FontWeight = FontWeight.SemiBold });
        stack.Children.Add(_summary);
        stack.Children.Add(new Border { Height = 1, Background = Ui.B(Ui.Border), Margin = new Thickness(0, 8) });
        stack.Children.Add(grid);
        stack.Children.Add(progressRow);
        stack.Children.Add(_status);
        stack.Children.Add(buttons);
        Content = stack;
        UpdateSummary();
        Closing += (_, e) => { if (_cts is not null) { e.Cancel = true; _status.Text = "Cancel the export before closing."; } };
    }

    private readonly TextBlock _summary = new() { TextWrapping = TextWrapping.Wrap, Foreground = Ui.B(Ui.TextDim), FontSize = 12 };

    private static int Even(double v) => Math.Max(16, (int)Math.Round(v / 2) * 2);

    private const string PackageLabel = "Adenvo package (.adenvo) · editable project + all media, for sharing";
    private bool IsPackage => _preset.SelectedIndex == ExportPreset.All.Count;
    private ExportPreset Preset => ExportPreset.All[Math.Clamp(_preset.SelectedIndex, 0, ExportPreset.All.Count - 1)];

    private (int W, int H) OutputSize()
    {
        var seq = _session.Project.ActiveSequence;
        var f = _sizes[Math.Max(0, _size.SelectedIndex)].Factor;
        return (Even(seq.Width * f), Even(seq.Height * f));
    }

    private void UpdateSummary()
    {
        var seq = _session.Project.ActiveSequence;
        var (w, h) = OutputSize();
        if (IsPackage)
        {
            _summary.Text = "One .adenvo file with the whole project (every edit, effect, keyframe, title and transition) and all its media. Anyone with Adenvo Frame can open it and keep editing.";
            return;
        }
        var each = _each.IsChecked == true ? $"{_selected.Count} separate files · " : "";
        _summary.Text = each + (Preset.HasVideo
            ? $"{w}×{h} · {seq.FrameRate.ToDouble():0.###} fps · {Preset.VideoCodec} + {Preset.AudioCodec} {seq.SampleRate / 1000.0:0.#} kHz stereo · includes every edit, effect, mask, title, transition and the audio mix. Verified by full decode before the file appears."
            : $"Audio only · {Preset.AudioCodec} · {seq.SampleRate / 1000.0:0.#} kHz stereo mix.");
    }

    private void FixExtension()
    {
        if (string.IsNullOrWhiteSpace(_path.Text)) return;
        _path.Text = Path.ChangeExtension(_path.Text, IsPackage ? Core.Persistence.ProjectPackage.FileExtension : Preset.Container);
    }

    private async Task BrowseAsync()
    {
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Export to",
            SuggestedFileName = Path.GetFileName(_path.Text),
            DefaultExtension = IsPackage ? "adenvo" : Preset.Container,
            ShowOverwritePrompt = false, // overwrite is confirmed by Adenvo Frame itself
            FileTypeChoices = [IsPackage ? new FilePickerFileType("Adenvo package") { Patterns = ["*.adenvo"] } : new FilePickerFileType(Preset.Container.ToUpperInvariant()) { Patterns = [$"*.{Preset.Container}"] }],
        });
        if (file?.TryGetLocalPath() is { } p) _path.Text = p;
    }

    private static string Clock(TimeSpan t) => t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss");

    private async Task StartAsync()
    {
        var seq = _session.Project.ActiveSequence;
        var path = _path.Text?.Trim() ?? "";
        if (path.Length == 0 || !Path.IsPathFullyQualified(path)) { Fail("Enter a full output path, for example D:\\Videos\\clip.mp4."); return; }
        if (IsPackage) { await PackageAsync(path); return; }

        // What to write: one (path, range) per output file.
        var jobs = new List<(string Path, long? Start, long? End, string Name)>();
        if (_each.IsChecked == true)
        {
            var dir = Path.GetDirectoryName(path)!;
            var stem = Path.GetFileNameWithoutExtension(path);
            var ext = Path.GetExtension(path);
            for (var i = 0; i < _selected.Count; i++)
            {
                if (seq.FindClip(_selected[i]) is not { } hit) continue;
                var name = hit.Clip.IsTitle ? "title" : Path.GetFileNameWithoutExtension(_session.Project.FindMedia(hit.Clip.MediaId)?.Name ?? "clip");
                var safe = string.Concat(name.Select(ch => Path.GetInvalidFileNameChars().Contains(ch) ? '_' : ch));
                jobs.Add((Path.Combine(dir, $"{stem} - {i + 1:D2} {safe}{ext}"), hit.Clip.Start, hit.Clip.End, $"clip {i + 1} of {_selected.Count}"));
            }
            if (jobs.Count == 0) { Fail("The selected clips are no longer on the timeline."); return; }
        }
        else if (_range.IsChecked == true)
        {
            if (!Timebase.TryParseTimecode(_in.Text ?? "", seq.FrameRate, out var s) || !Timebase.TryParseTimecode(_out.Text ?? "", seq.FrameRate, out var e) || e <= s)
            {
                Fail("Range must be two valid timecodes (HH:MM:SS:FF or frame numbers) with Out after In.");
                return;
            }
            jobs.Add((path, s, Math.Min(e, seq.Duration), "range"));
        }
        else jobs.Add((path, null, null, "sequence"));

        var existing = jobs.Where(j => File.Exists(j.Path)).ToList();
        var overwrite = false;
        if (existing.Count > 0)
        {
            var names = string.Join("\n", existing.Take(6).Select(j => "• " + Path.GetFileName(j.Path))) + (existing.Count > 6 ? $"\n… and {existing.Count - 6} more" : "");
            var answer = await Dialogs.AskAsync(this, "Replace files?", $"These files already exist:\n{names}\n\nReplace them after each new export is verified?", "Replace", "Cancel");
            if (answer != "Replace") return;
            overwrite = true;
        }
        var (w, h) = OutputSize();

        _cts = new CancellationTokenSource();
        Begin();
        var clock = Stopwatch.StartNew();
        var project = _session.Project;
        var done = new List<string>();
        try
        {
            for (var k = 0; k < jobs.Count; k++)
            {
                var job = jobs[k];
                var prefix = jobs.Count > 1 ? $"File {k + 1} of {jobs.Count} · " : "";
                var progress = new Progress<ExportProgress>(p =>
                {
                    var overall = (k + p.Fraction) / jobs.Count;
                    _progress.Value = overall;
                    _percent.Text = $"{overall * 100:0} %";
                    var elapsed = clock.Elapsed;
                    var eta = overall is > 0.02 and < 1 ? TimeSpan.FromSeconds(elapsed.TotalSeconds / overall * (1 - overall)) : (TimeSpan?)null;
                    _status.Text = $"{prefix}{p.Stage} · frame {p.FramesDone} of {p.FramesTotal} · elapsed {Clock(elapsed)}" + (eta is { } r ? $" · about {Clock(r)} left" : "");
                });
                var settings = new ExportSettings { OutputPath = job.Path, PresetId = Preset.Id, RangeStart = job.Start, RangeEnd = job.End, Overwrite = overwrite, Width = Preset.HasVideo ? w : null, Height = Preset.HasVideo ? h : null };
                var report = await Task.Run(() => _session.Exporter.ExportAsync(project, project.ActiveSequence, settings, progress, _cts.Token));
                done.Add(report.OutputPath);
                if (jobs.Count == 1)
                    _status.Text = $"Done and verified in {Clock(clock.Elapsed)}: {(report.DecodedFrames is { } fr ? $"{fr} frames, {report.Width}×{report.Height}, " : "")}" +
                                   $"{report.ExpectedDuration.ToDouble():0.###} s, {report.VideoCodec ?? "audio"}/{report.AudioCodec}.\n{report.OutputPath}";
            }
            Finish(done, jobs.Count > 1 ? $"Done: {done.Count} files exported and verified in {Clock(clock.Elapsed)} into {Path.GetDirectoryName(done[0])}." : null);
        }
        catch (OperationCanceledException)
        {
            _progress.Value = 0;
            _percent.Text = "";
            _status.Text = done.Count == 0 ? "Export cancelled. No file was written." : $"Export cancelled after {done.Count} finished file(s); the unfinished one was not written.";
        }
        catch (ExportException ex)
        {
            Fail($"{(done.Count > 0 ? $"{done.Count} file(s) finished, then: " : "")}{ex.Message}{(ex.Diagnostics is { Length: > 0 } d ? "\n" + LastLines(d, 6) : "")}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or TimeoutException or Media.Ffmpeg.ToolNotFoundException)
        {
            Fail(ex.Message);
        }
        finally { End(); }
    }

    private async Task PackageAsync(string path)
    {
        if (!path.EndsWith(Core.Persistence.ProjectPackage.FileExtension, StringComparison.OrdinalIgnoreCase)) path += Core.Persistence.ProjectPackage.FileExtension;
        if (_session.ProjectPath is { } own && string.Equals(Path.GetFullPath(own), Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase))
        {
            Fail("That is this project's own file. Choose another name for the package, for example \"… (shared).adenvo\".");
            return;
        }
        if (File.Exists(path) && await Dialogs.AskAsync(this, "Replace file?", $"'{Path.GetFileName(path)}' already exists. Replace it?", "Replace", "Cancel") != "Replace") return;
        _cts = new CancellationTokenSource();
        Begin();
        var clock = Stopwatch.StartNew();
        var project = _session.Project;
        var progress = new Progress<double>(v => { _progress.Value = v; _percent.Text = $"{v * 100:0} %"; _status.Text = $"Packaging · elapsed {Clock(clock.Elapsed)}"; });
        try
        {
            var result = await Task.Run(() => Core.Persistence.ProjectPackage.Pack(project, path, progress, _cts.Token));
            _status.Text = $"Done: {result.MediaCount} media file(s), {result.Bytes / 1048576.0:0.#} MB, checksums recorded.\n{result.Path}";
            Finish([result.Path], null);
        }
        catch (OperationCanceledException) { _progress.Value = 0; _percent.Text = ""; _status.Text = "Packaging cancelled. No file was written."; }
        catch (Exception ex) when (ex is Core.Persistence.PackageException or IOException or UnauthorizedAccessException) { Fail(ex.Message); }
        finally { End(); }
    }

    private void Begin()
    {
        _start.IsEnabled = false;
        _reveal.IsVisible = false;
        _cancel.Content = "Cancel";
        _status.Foreground = Ui.B(Ui.TextDim);
        _status.Text = "Starting…";
        _progress.Value = 0;
        _percent.Text = "0 %";
    }

    private void Finish(IReadOnlyList<string> files, string? message)
    {
        _progress.Value = 1;
        _percent.Text = "100 %";
        _status.Foreground = Ui.B(Ui.Text);
        if (message is not null) _status.Text = message;
        _lastOutput = files[^1];
        Outputs = files;
        _reveal.IsVisible = OperatingSystem.IsWindows();
    }

    private void End()
    {
        _cts?.Dispose();
        _cts = null;
        Dispatcher.UIThread.Post(() => { _start.IsEnabled = true; _cancel.Content = "Close"; });
    }

    /// <summary>Files written by the last successful run.</summary>
    internal IReadOnlyList<string> Outputs { get; private set; } = [];

    /// <summary>UI test hook: per-clip export.</summary>
    internal async Task<string> RunEachForTestAsync(string path, int sizeIndex = 0)
    {
        _each.IsChecked = true;
        _size.SelectedIndex = sizeIndex;
        _path.Text = path;
        await StartAsync();
        return _status.Text ?? "";
    }

    /// <summary>UI test hook: package export.</summary>
    internal async Task<string> RunPackageForTestAsync(string path)
    {
        _preset.SelectedIndex = ExportPreset.All.Count;
        _path.Text = path;
        await StartAsync();
        return _status.Text ?? "";
    }
    /// <summary>UI test hook: fills the form like a user and runs the export.</summary>
    internal async Task<string> RunForTestAsync(string path, int sizeIndex, int presetIndex = 0)
    {
        _preset.SelectedIndex = presetIndex;
        _size.SelectedIndex = sizeIndex;
        _path.Text = path;
        await StartAsync();
        return _status.Text ?? "";
    }

    private void Fail(string message)
    {
        _status.Foreground = Ui.B(Ui.Error);
        _status.Text = message;
    }

    private static string LastLines(string text, int n) => string.Join('\n', text.Split('\n').TakeLast(n));
}
