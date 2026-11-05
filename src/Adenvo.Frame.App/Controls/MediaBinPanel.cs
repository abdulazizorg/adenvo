using System.Runtime.InteropServices;
using Adenvo.Frame.Core.Model;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Threading;

namespace Adenvo.Frame.App.Controls;

/// <summary>
/// Project media as a thumbnail grid (icon view): real decoded thumbnails, duration badge, offline state, search.
/// Drag a tile onto the timeline, or double-click it to place it at the playhead.
/// </summary>
public sealed class MediaBinPanel : DockPanel
{
    private const int ThumbW = 128, ThumbH = 72;
    private readonly EditorSession _session;
    private readonly WrapPanel _grid = new() { Margin = new Thickness(8, 6, 4, 6) };
    private readonly Dictionary<string, Bitmap?> _thumbs = [];
    private readonly TextBox _search = new() { Watermark = "Search media", FontSize = 12, Margin = new Thickness(8, 8, 8, 2) };
    private readonly TextBlock _count = new() { FontSize = 11, Foreground = Ui.B(Ui.TextDim), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0) };
    private readonly TextBlock _empty = new()
    {
        Text = "No media yet. Drag video, audio or image files here from Explorer (or onto the timeline to place them right away).\n\nThen drag a clip onto the timeline, or double-click it to place it at the playhead.\n\nOriginal files are never modified.",
        Foreground = Ui.B(Ui.TextDim), FontSize = 12, Margin = new Thickness(12), TextWrapping = TextWrapping.Wrap,
    };

    public string? SelectedMediaId { get; private set; }
    public event Action<string>? PlaceRequested;
    public event Action? ImportRequested;
    public event Action? TitleRequested;
    public event Action<string>? RelinkRequested;
    public event Action<string>? RemoveRequested;
    /// <summary>A tile is being dragged (kind, media id, pointer, released).</summary>
    public event Action<string, string, PointerEventArgs, bool>? ItemDragging;
    /// <summary>Files dropped from the system file manager onto the panel.</summary>
    public event Action<IReadOnlyList<string>>? FilesDropped;
    private readonly Button _importBig = new()
    {
        Content = "⭳  Import media…", HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center,
        Padding = new Thickness(10, 10), Margin = new Thickness(12, 4, 12, 0), FontSize = 13, FontWeight = FontWeight.SemiBold,
    };
    private readonly Border _dropHint = new()
    {
        IsVisible = false, IsHitTestVisible = false, Background = new SolidColorBrush(Ui.Accent, 0.14), BorderBrush = Ui.B(Ui.Accent), BorderThickness = new Thickness(2), CornerRadius = new CornerRadius(6), Margin = new Thickness(4),
        Child = new TextBlock { Text = "Drop to import", FontSize = 15, FontWeight = FontWeight.SemiBold, Foreground = Ui.B(Ui.Text), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
    };

    public MediaBinPanel(EditorSession session)
    {
        _session = session;
        _search.TextChanged += (_, _) => Refresh();
        SetDock(_search, Dock.Top);
        Children.Add(_search);

        var footer = new DockPanel { Height = 32, Background = Ui.B(Ui.Panel) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 1, Margin = new Thickness(4, 0) };
        buttons.Children.Add(Icons.Button(Icons.Import, "Import media files (Ctrl+I) — or drag files from Explorer", (_, _) => ImportRequested?.Invoke(), 15));
        buttons.Children.Add(Icons.Button(Icons.Text, "New title at the playhead (Ctrl+T)", (_, _) => TitleRequested?.Invoke(), 15));
        buttons.Children.Add(Icons.Button(Icons.Plus, "Place the selected media at the playhead (Insert)", (_, _) => { if (SelectedMediaId is { } id) PlaceRequested?.Invoke(id); }, 15));
        buttons.Children.Add(Icons.Button(Icons.Film, "Relink the selected offline media to its new location", (_, _) => { if (SelectedMediaId is { } id) RelinkRequested?.Invoke(id); }, 15));
        var remove = Icons.Button(Icons.Trash, "Remove the selected media from the project (only when unused; the file stays on disk)", (_, _) => { if (SelectedMediaId is { } id) RemoveRequested?.Invoke(id); }, 15);
        buttons.Children.Add(remove);
        SetDock(buttons, Dock.Right);
        footer.Children.Add(buttons);
        footer.Children.Add(_count);
        var footerBox = new Border { Child = footer, BorderBrush = Ui.B(Ui.Divider), BorderThickness = new Thickness(0, 1, 0, 0) };
        SetDock(footerBox, Dock.Bottom);
        Children.Add(footerBox);

        var stack = new StackPanel();
        stack.Children.Add(_grid);
        _importBig.Click += (_, _) => ImportRequested?.Invoke();
        ToolTip.SetTip(_importBig, "Choose video, audio or image files (Ctrl+I). You can also drag them from Explorer onto this panel or straight onto the timeline.");
        stack.Children.Add(_importBig);
        stack.Children.Add(_empty);
        var area = new Grid();
        area.Children.Add(new ScrollViewer { Content = stack });
        area.Children.Add(_dropHint);
        Children.Add(area);
        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DragOverEvent, (_, e) =>
        {
            if (!e.Data.Contains(DataFormats.Files)) return;
            e.DragEffects = DragDropEffects.Copy;
            _dropHint.IsVisible = true;
            e.Handled = true;
        });
        AddHandler(DragDrop.DragLeaveEvent, (_, _) => _dropHint.IsVisible = false);
        AddHandler(DragDrop.DropEvent, (_, e) =>
        {
            _dropHint.IsVisible = false;
            if (!e.Data.Contains(DataFormats.Files)) return;
            var paths = e.Data.GetFiles()?.Select(f => f.TryGetLocalPath()).OfType<string>().Where(File.Exists).ToList() ?? [];
            e.Handled = true;
            if (paths.Count > 0) FilesDropped?.Invoke(paths);
        });
    }

    public void Refresh()
    {
        _grid.Children.Clear();
        var all = _session.Project.Media;
        var q = _search.Text?.Trim() ?? "";
        var media = all.Where(m => q.Length == 0 || m.Name.Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();
        _empty.IsVisible = all.Count == 0;
        _importBig.IsVisible = all.Count == 0;
        _count.Text = all.Count == 0 ? "" : q.Length == 0 ? $"{all.Count} item{(all.Count == 1 ? "" : "s")}" : $"{media.Count} of {all.Count}";
        if (SelectedMediaId is not null && all.All(m => m.Id != SelectedMediaId)) SelectedMediaId = null;
        foreach (var m in media) _grid.Children.Add(Tile(m));
    }

    private Control Tile(MediaAsset m)
    {
        var offline = _session.OfflineMedia.Contains(m.Id);
        var thumbHost = new Grid { Width = ThumbW, Height = ThumbH };
        var thumb = new Border { Background = Brushes.Black, CornerRadius = new CornerRadius(3), ClipToBounds = true };
        thumbHost.Children.Add(thumb);
        if (m.HasVideo && !offline)
        {
            if (_thumbs.TryGetValue(m.Id, out var bmp)) { if (bmp is not null) thumb.Child = new Image { Source = bmp, Stretch = Stretch.UniformToFill }; }
            else LoadThumb(m);
        }
        else
        {
            thumb.Background = Ui.B(offline ? Ui.Offline : Ui.AudioClip);
            thumb.Child = offline
                ? new TextBlock { Text = "OFFLINE", FontSize = 10, FontWeight = FontWeight.Bold, Foreground = Ui.B(Ui.Error), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
                : Icons.Of(Icons.Waveform, 28, Ui.B(Ui.AudioClipEdge));
        }
        if (!m.IsStill)
        {
            var badge = new Border
            {
                Background = new SolidColorBrush(Colors.Black, 0.72), CornerRadius = new CornerRadius(2), Padding = new Thickness(4, 1), Margin = new Thickness(4),
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom,
                Child = new TextBlock { Text = Duration(m), FontSize = 10, Foreground = Brushes.White, FontFamily = new FontFamily("Consolas, Menlo, monospace") },
            };
            thumbHost.Children.Add(badge);
        }
        var kind = m.Kind switch { MediaKind.Image => Icons.Guides, MediaKind.Audio => Icons.Speaker, _ => Icons.Film };
        var kindBadge = new Border
        {
            Background = new SolidColorBrush(Colors.Black, 0.6), CornerRadius = new CornerRadius(2), Padding = new Thickness(3), Margin = new Thickness(4),
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom, Child = Icons.Of(kind, 10, Brushes.White),
        };
        thumbHost.Children.Add(kindBadge);

        var name = new TextBlock { Text = m.Name, FontSize = 11.5, Foreground = Ui.B(offline ? Ui.Error : Ui.Text), TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(2, 4, 2, 0), Width = ThumbW };
        var stack = new StackPanel();
        stack.Children.Add(thumbHost);
        stack.Children.Add(name);
        var selected = m.Id == SelectedMediaId;
        var box = new Border
        {
            Child = stack, Padding = new Thickness(4), Margin = new Thickness(0, 0, 6, 6), CornerRadius = new CornerRadius(4),
            Background = Ui.B(selected ? Ui.PanelRaised : Colors.Transparent),
            BorderBrush = Ui.B(selected ? Ui.Accent : Colors.Transparent), BorderThickness = new Thickness(1),
            Cursor = new Cursor(StandardCursorType.Hand),
        };
        ToolTip.SetTip(box, $"{m.Name}\n{Details(m)}\n{m.Path}" + (offline ? "\nFile not found – select it and press Relink." : "\nDrag onto the timeline, or double-click to place at the playhead."));
        // Drag onto the timeline: dropped where released, on the track under the pointer.
        ItemDrag.Wire(box, TimelineControl.MediaFormat, m.Id, (k, p, e, released) => ItemDragging?.Invoke(k, p, e, released),
            pressed: () =>
            {
                SelectedMediaId = m.Id;
                foreach (var other in _grid.Children.OfType<Border>()) { other.BorderBrush = Ui.B(Colors.Transparent); other.Background = Ui.B(Colors.Transparent); }
                box.BorderBrush = Ui.B(Ui.Accent);
                box.Background = Ui.B(Ui.PanelRaised);
            },
            doubleClick: () => PlaceRequested?.Invoke(m.Id));
        return box;
    }

    private static string Details(MediaAsset m) => m.Kind switch
    {
        MediaKind.Image => $"Image · {m.Video!.Width}×{m.Video.Height}",
        MediaKind.Audio => $"Audio · {Duration(m)} · {m.Audio!.SampleRate / 1000.0:0.#} kHz · {m.Audio.Channels} ch · {m.Audio.Codec}",
        _ => $"Video · {Duration(m)} · {m.Video!.Width}×{m.Video.Height} · {m.Video.FrameRate.ToDouble():0.###} fps · {m.Video.Codec}" +
             (m.HasAudio ? $" · {m.Audio!.SampleRate / 1000.0:0.#} kHz {m.Audio.Channels} ch" : " · no audio"),
    };

    private static string Duration(MediaAsset m)
    {
        var s = m.Duration.ToDouble();
        return s >= 3600 ? TimeSpan.FromSeconds(s).ToString(@"h\:mm\:ss") : TimeSpan.FromSeconds(s).ToString(@"m\:ss");
    }

    private void LoadThumb(MediaAsset m)
    {
        _thumbs[m.Id] = null;
        _ = Task.Run(async () =>
        {
            try
            {
                var rgba = await _session.Previews.ThumbnailAsync(m, ThumbW * 2, ThumbH * 2);
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    var bmp = new WriteableBitmap(new PixelSize(ThumbW * 2, ThumbH * 2), new Vector(96, 96), PixelFormat.Rgba8888, AlphaFormat.Opaque);
                    using (var fb = bmp.Lock())
                        for (var y = 0; y < ThumbH * 2; y++)
                            Marshal.Copy(rgba, y * ThumbW * 8, fb.Address + y * fb.RowBytes, ThumbW * 8);
                    _thumbs[m.Id] = bmp;
                    Refresh();
                });
            }
            catch (Exception) { /* thumbnail is optional */ }
        });
    }
}
