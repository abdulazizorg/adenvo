using System.Text.Json;
using Adenvo.Frame.Media.Audio;
using Adenvo.Frame.Media.Playback;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace Adenvo.Frame.App.Controls;

/// <summary>
/// Sound-effect library: original synthesised effects by category with search, favourites, preview playback,
/// waveform, duration and licence. Drag onto the timeline or double-click to place at the playhead.
/// </summary>
public sealed class SoundsPanel : DockPanel
{
    public const string SfxFormat = "adenvo-sfx-id";
    private readonly TextBox _search = new() { Watermark = "Search sounds (whoosh, impact, rain…)", FontSize = 12, Margin = new Thickness(8, 8, 8, 4) };
    private readonly CheckBox _favOnly = new() { Content = "Favourites only", FontSize = 11.5, Margin = new Thickness(8, 0, 8, 4) };
    private readonly StackPanel _list = new() { Margin = new Thickness(6, 0, 6, 6) };
    private readonly HashSet<string> _favorites;
    private readonly SoundPlayer _player = new();
    private readonly TextBlock _nowName = new() { Text = "Select a sound to preview", FontSize = 12, Foreground = Ui.B(Ui.TextDim), TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _time = new() { FontSize = 11, Foreground = Ui.B(Ui.TextDim), FontFamily = new FontFamily("Consolas, Menlo, monospace"), VerticalAlignment = VerticalAlignment.Center, Text = "0:00.0 / 0:00.0" };
    private readonly Slider _seek = new() { Minimum = 0, Maximum = 1, Margin = new Thickness(0), MinHeight = 24 };
    private readonly Slider _volume = new() { Minimum = 0, Maximum = 100, Value = 80, Width = 80, MinHeight = 24 };
    private readonly Button _playPause;
    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromMilliseconds(40) };
    private bool _updatingSeek;

    public event Action<string>? PlaceRequested;
    public event Action<string>? ErrorRaised;
    /// <summary>A sound is being dragged (kind, sound id, pointer, released).</summary>
    public event Action<string, string, PointerEventArgs, bool>? ItemDragging;

    private static string FavoritesFile => Path.Combine(RecentProjects.Folder, "sfx-favorites.json");

    public SoundsPanel()
    {
        _favorites = LoadFavorites();
        _search.TextChanged += (_, _) => Refresh();
        _favOnly.IsCheckedChanged += (_, _) => Refresh();
        var top = new StackPanel();
        top.Children.Add(_search);
        top.Children.Add(_favOnly);
        SetDock(top, Dock.Top);
        Children.Add(top);
        var note = new TextBlock
        {
            Text = "Original sounds made in code by Adenvo Frame – free to use. Drag onto an audio track or double-click.",
            FontSize = 10.5, Foreground = Ui.B(Ui.TextDim), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(8, 4, 8, 6),
        };
        SetDock(note, Dock.Bottom);
        Children.Add(note);

        // Player bar: Play/Pause, Stop, seek, current/total time, volume.
        _playPause = Icons.Button(Icons.Play, "Play / pause the selected sound", (_, _) => TogglePlay(), 14);
        var stop = Icons.Button(Icons.ToStart, "Stop (back to the start)", (_, _) => { _player.Stop(); UpdatePlayer(); }, 14);
        ToolTip.SetTip(_seek, "Seek within the sound");
        ToolTip.SetTip(_volume, "Preview volume (does not change the sound on the timeline)");
        _seek.ValueChanged += (_, e) => { if (!_updatingSeek && _player.SoundId is not null) { _player.Seek(e.NewValue); UpdatePlayer(); } };
        _volume.ValueChanged += (_, e) => _player.Volume = e.NewValue / 100;
        _player.Stopped += msg => { if (msg is not null) ErrorRaised?.Invoke(msg); UpdatePlayer(); };
        _clock.Tick += (_, _) => UpdatePlayer();
        var transport = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
        transport.Children.Add(_playPause);
        transport.Children.Add(stop);
        var vol = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        vol.Children.Add(Icons.Of(Icons.Speaker, 13, Ui.B(Ui.TextDim)));
        vol.Children.Add(_volume);
        var row1 = new DockPanel();
        SetDock(transport, Dock.Left);
        row1.Children.Add(transport);
        SetDock(vol, Dock.Right);
        row1.Children.Add(vol);
        _time.Margin = new Thickness(6, 0);
        row1.Children.Add(_time);
        var player = new StackPanel { Margin = new Thickness(8, 6, 8, 4), Spacing = 2 };
        player.Children.Add(_nowName);
        player.Children.Add(_seek);
        player.Children.Add(row1);
        var playerBox = new Border { Child = player, Background = Ui.B(Ui.Panel), BorderBrush = Ui.B(Ui.Divider), BorderThickness = new Thickness(0, 1, 0, 1) };
        SetDock(playerBox, Dock.Bottom);
        Children.Add(playerBox);
        Children.Add(new ScrollViewer { Content = _list });
        Refresh();
        DetachedFromVisualTree += (_, _) => { _player.Stop(); _clock.Stop(); };
    }

    private void Refresh()
    {
        _list.Children.Clear();
        var q = _search.Text?.Trim() ?? "";
        var items = SfxLibrary.All.Where(d =>
            (q.Length == 0 || d.Name.Contains(q, StringComparison.OrdinalIgnoreCase) || d.Category.Contains(q, StringComparison.OrdinalIgnoreCase) || d.Tags.Any(t => t.Contains(q, StringComparison.OrdinalIgnoreCase)))
            && (_favOnly.IsChecked != true || _favorites.Contains(d.Id))).ToList();
        foreach (var group in items.GroupBy(d => d.Category))
        {
            _list.Children.Add(new TextBlock { Text = group.Key.ToUpperInvariant(), FontSize = 10.5, FontWeight = FontWeight.SemiBold, LetterSpacing = 1, Foreground = Ui.B(Ui.TextDim), Margin = new Thickness(4, 10, 0, 3) });
            foreach (var d in group) _list.Children.Add(Row(d));
        }
        if (items.Count == 0)
            _list.Children.Add(new TextBlock { Text = _favOnly.IsChecked == true && q.Length == 0 ? "No favourites yet – click ☆ on a sound." : $"Nothing matches \"{q}\".", FontSize = 12, Foreground = Ui.B(Ui.TextDim), Margin = new Thickness(4, 8) });
    }

    private Control Row(SfxDef d)
    {
        var playing = _player.SoundId == d.Id && _player.IsPlaying;
        var play = Icons.Button(playing ? Icons.Pause : Icons.Play, playing ? $"Pause {d.Name}" : $"Preview {d.Name}", (_, _) => { if (_player.SoundId == d.Id) TogglePlay(); else { Select(d); TogglePlay(); } }, 12);
        var fav = new Button
        {
            Content = _favorites.Contains(d.Id) ? "★" : "☆", FontSize = 13, Width = 24, Height = 24, Padding = new Thickness(0),
            Background = Brushes.Transparent, BorderThickness = new Thickness(0), Foreground = Ui.B(_favorites.Contains(d.Id) ? Ui.Accent : Ui.TextDim),
        };
        ToolTip.SetTip(fav, "Favourite");
        fav.Click += (_, _) =>
        {
            if (!_favorites.Remove(d.Id)) _favorites.Add(d.Id);
            SaveFavorites();
            Refresh();
        };
        var wave = new MiniWave(d) { Width = 70, Height = 22, Margin = new Thickness(6, 0) };
        var name = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        name.Children.Add(new TextBlock { Text = d.Name, FontSize = 12.5, Foreground = Ui.B(Ui.Text), TextTrimming = TextTrimming.CharacterEllipsis });
        name.Children.Add(new TextBlock { Text = $"{d.Seconds:0.##} s · {string.Join(", ", d.Tags.Take(3))}", FontSize = 10.5, Foreground = Ui.B(Ui.TextDim), TextTrimming = TextTrimming.CharacterEllipsis });
        var row = new DockPanel();
        SetDock(play, Dock.Left);
        row.Children.Add(play);
        SetDock(fav, Dock.Right);
        row.Children.Add(fav);
        SetDock(wave, Dock.Right);
        row.Children.Add(wave);
        row.Children.Add(name);
        var box = new Border { Child = row, Padding = new Thickness(2, 3), CornerRadius = new CornerRadius(4), Background = Brushes.Transparent, Cursor = new Cursor(StandardCursorType.Hand) };
        ToolTip.SetTip(box, $"{d.Description}\nLicence: {SfxDef.License}\nDrag onto the timeline, or double-click to place at the playhead.");
        box.PointerEntered += (_, _) => box.Background = Ui.B(Ui.PanelRaised);
        box.PointerExited += (_, _) => box.Background = Brushes.Transparent;
        ItemDrag.Wire(box, SfxFormat, d.Id, (k, p, e, released) => ItemDragging?.Invoke(k, p, e, released), pressed: () => Select(d), doubleClick: () => PlaceRequested?.Invoke(d.Id));
        return box;
    }

    /// <summary>Loads a sound into the player (selection), without starting it.</summary>
    private void Select(SfxDef d)
    {
        if (_player.SoundId == d.Id) return;
        _player.Load(d);
        _nowName.Text = $"{d.Name} · {d.Category}";
        _nowName.Foreground = Ui.B(Ui.Text);
        _updatingSeek = true;
        _seek.Maximum = Math.Max(0.01, _player.DurationSeconds);
        _seek.Value = 0;
        _updatingSeek = false;
        UpdatePlayer();
    }

    private void TogglePlay()
    {
        if (_player.SoundId is null) { ErrorRaised?.Invoke("Select a sound first."); return; }
        if (_player.IsPlaying) _player.Pause(); else _player.Play();
        UpdatePlayer();
        Refresh(); // row icons show which sound is playing
    }

    private static string Clock(double s) => $"{(int)(s / 60)}:{s % 60:00.0}";

    private void UpdatePlayer()
    {
        var pos = _player.PositionSeconds;
        _time.Text = $"{Clock(pos)} / {Clock(_player.DurationSeconds)}";
        _updatingSeek = true;
        _seek.Value = Math.Min(_seek.Maximum, pos);
        _updatingSeek = false;
        _playPause.Content = Icons.Of(_player.IsPlaying ? Icons.Pause : Icons.Play, 14);
        ToolTip.SetTip(_playPause, _player.IsPlaying ? "Pause" : "Play");
        if (_player.IsPlaying) _clock.Start();
        else
        {
            if (_clock.IsEnabled) { _clock.Stop(); Refresh(); }
        }
    }

    internal SoundPlayer Player => _player;
    private static HashSet<string> LoadFavorites()
    {
        try { return File.Exists(FavoritesFile) ? JsonSerializer.Deserialize<HashSet<string>>(File.ReadAllText(FavoritesFile)) ?? [] : []; }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return []; }
    }

    private void SaveFavorites()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FavoritesFile)!);
            File.WriteAllText(FavoritesFile, JsonSerializer.Serialize(_favorites));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { ErrorRaised?.Invoke($"Could not save favourites: {e.Message}"); }
    }

    /// <summary>Tiny waveform of the synthesised sound (rendered once, cached).</summary>
    private sealed class MiniWave(SfxDef def) : Control
    {
        private static readonly Dictionary<string, float[]> Cache = [];

        public override void Render(DrawingContext ctx)
        {
            if (!Cache.TryGetValue(def.Id, out var peaks)) Cache[def.Id] = peaks = SfxLibrary.Peaks(SfxLibrary.Render(def), 70);
            var mid = Bounds.Height / 2;
            var pen = new Pen(Ui.B(Ui.AudioClipEdge), 1);
            for (var i = 0; i < peaks.Length && i < Bounds.Width; i++)
            {
                var h = Math.Max(0.5, peaks[i] * (mid - 1));
                ctx.DrawLine(pen, new Point(i + 0.5, mid - h), new Point(i + 0.5, mid + h));
            }
        }
    }
}
