using System.Diagnostics;
using Adenvo.Frame.App.Controls;
using Adenvo.Frame.Media.Render;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using SkiaSharp;

namespace Adenvo.Frame.App;

/// <summary>Start screen: brand, new/open actions and the recent projects as cards with thumbnails.</summary>
public sealed class HomeView : UserControl
{
    private readonly WrapPanel _cards = new() { Orientation = Orientation.Horizontal };
    private readonly TextBox _search = new() { Watermark = "Search projects", Width = 260, FontSize = 13 };
    private readonly TextBlock _empty = new()
    {
        Text = "No recent projects yet. Create a new project or open an existing .adenvo file — you can also drag a project file onto this window.",
        Foreground = Ui.B(Ui.TextDim), FontSize = 13, TextWrapping = TextWrapping.Wrap, MaxWidth = 520, Margin = new Thickness(0, 24, 0, 0),
    };
    private readonly StackPanel _recovery = new() { Spacing = 6, Margin = new Thickness(0, 18, 0, 0) };

    public event Action? NewRequested;
    public event Action? OpenRequested;
    public event Action<string>? OpenPathRequested;
    /// <summary>Delete a project (its own files to the Recycle Bin) after confirmation: its path.</summary>
    public event Action<string>? DeleteRequested;
    public event Action<string>? RecoverRequested;
    public event Action? SettingsRequested;
    public event Action? HelpRequested;
    /// <summary>A format template was chosen: sequence preset label and suggested project name.</summary>
    public event Action<string, string>? TemplateRequested;

    /// <summary>Format templates: each opens New Project preset to a real sequence format.</summary>
    public static readonly (string Title, string Detail, string Preset, string Name)[] Templates =
    [
        ("YouTube video", "16:9 · 1920×1080 · 30 fps", "1080p 30", "YouTube video"),
        ("Shorts · Reels · TikTok", "9:16 · 1080×1920 · 30 fps", "Vertical 1080×1920 30", "Vertical short"),
        ("Instagram square", "1:1 · 1080×1080 · 30 fps", "Square 1080×1080 30", "Square post"),
        ("Instagram portrait", "4:5 · 1080×1350 · 30 fps", "Portrait 4:5 1080×1350 30", "Portrait post"),
        ("Cinematic", "21:9 · 2560×1080 · 24 fps", "Cinema 21:9 2560×1080 24", "Cinematic"),
        ("4K UHD", "16:9 · 3840×2160 · 30 fps", "2160p 30", "4K project"),
    ];

    public HomeView()
    {
        var side = new StackPanel { Width = 260, Margin = new Thickness(28, 28, 20, 28), Spacing = 10 };
        try
        {
            // The full logo with its "Adenvo Frame" lettering.
            using var s = AssetLoader.Open(new Uri("avares://AdenvoFrame/Assets/adenvo-frame-logo.png"));
            side.Children.Add(new Image { Source = new Bitmap(s), Width = 170, Height = 170, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, -10, 0, 0) });
        }
        catch (Exception) { side.Children.Add(new TextBlock { Text = "Adenvo Frame", FontSize = 24, FontWeight = FontWeight.SemiBold, Foreground = Ui.B(Ui.Text) }); }
        side.Children.Add(new TextBlock { Text = "Desktop video editor · works offline", FontSize = 12, Foreground = Ui.B(Ui.TextDim), HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 18) });
        side.Children.Add(Primary("+  New project", "Create a project with a format and a location (Ctrl+N)", () => NewRequested?.Invoke()));
        side.Children.Add(Secondary("Open project…", "Open an .adenvo project or shared package (Ctrl+O)", () => OpenRequested?.Invoke()));
        side.Children.Add(_recovery);
        var bottom = new StackPanel { Spacing = 6, Margin = new Thickness(0, 24, 0, 0) };
        bottom.Children.Add(Secondary("Settings", "Default project folder, autosave, preview resolution, track height, layout", () => SettingsRequested?.Invoke()));
        bottom.Children.Add(Secondary("Keyboard shortcuts", "List of editing shortcuts", () => HelpRequested?.Invoke()));
        var version = typeof(HomeView).Assembly.GetName().Version;
        bottom.Children.Add(new TextBlock { Text = $"Version {version?.ToString(3) ?? "dev"} · early development build", FontSize = 11, Foreground = Ui.B(Ui.TextDim), Margin = new Thickness(0, 10, 0, 0) });
        side.Children.Add(bottom);

        _search.TextChanged += (_, _) => Refresh();
        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 14) };
        DockPanel.SetDock(_search, Dock.Right);
        head.Children.Add(_search);
        head.Children.Add(new TextBlock { Text = "Welcome", FontSize = 18, FontWeight = FontWeight.SemiBold, Foreground = Ui.B(Ui.Text), VerticalAlignment = VerticalAlignment.Center });

        var main = new DockPanel { Margin = new Thickness(8, 28, 28, 28) };
        DockPanel.SetDock(head, Dock.Top);
        main.Children.Add(head);
        var list = new StackPanel();
        list.Children.Add(new TextBlock { Text = "Start from a format", FontSize = 14, FontWeight = FontWeight.SemiBold, Foreground = Ui.B(Ui.Text), Margin = new Thickness(0, 0, 0, 8) });
        var templates = new WrapPanel { Margin = new Thickness(0, 0, 0, 22) };
        foreach (var tp in Templates)
        {
            var aspect = InspectorPanel.SequencePresets.First(p => p.Label == tp.Preset);
            var scale = Math.Min(64.0 / aspect.W, 40.0 / aspect.H);
            var frame = new Border { Width = aspect.W * scale, Height = aspect.H * scale, BorderBrush = Ui.B(Ui.Accent), BorderThickness = new Thickness(1.5), CornerRadius = new CornerRadius(2), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            var box = new StackPanel { Spacing = 2 };
            box.Children.Add(new Grid { Height = 44, Children = { frame } });
            box.Children.Add(new TextBlock { Text = tp.Title, FontSize = 12.5, FontWeight = FontWeight.SemiBold, Foreground = Ui.B(Ui.Text), HorizontalAlignment = HorizontalAlignment.Center });
            box.Children.Add(new TextBlock { Text = tp.Detail, FontSize = 10.5, Foreground = Ui.B(Ui.TextDim), HorizontalAlignment = HorizontalAlignment.Center });
            var b = new Button { Content = box, Width = 168, Height = 96, Margin = new Thickness(0, 0, 10, 10), Background = Ui.B(Ui.Panel) };
            ToolTip.SetTip(b, $"New project: {tp.Detail}");
            var chosen = tp;
            b.Click += (_, _) => TemplateRequested?.Invoke(chosen.Preset, chosen.Name);
            templates.Children.Add(b);
        }
        list.Children.Add(templates);
        list.Children.Add(new TextBlock { Text = "Recent projects", FontSize = 14, FontWeight = FontWeight.SemiBold, Foreground = Ui.B(Ui.Text), Margin = new Thickness(0, 0, 0, 8) });
        list.Children.Add(_cards);
        list.Children.Add(_empty);
        main.Children.Add(new ScrollViewer { Content = list });

        var root = new DockPanel { Background = Ui.B(Ui.Background) };
        var sideBox = new Border { Background = Ui.B(Ui.Panel), Child = side, BorderBrush = Ui.B(Ui.Border), BorderThickness = new Thickness(0, 0, 1, 0) };
        DockPanel.SetDock(sideBox, Dock.Left);
        root.Children.Add(sideBox);
        root.Children.Add(main);
        Content = root;
        Refresh();
    }

    public void Refresh()
    {
        _cards.Children.Clear();
        var q = _search.Text?.Trim() ?? "";
        var items = RecentProjects.Load().Where(r => q.Length == 0 || r.Name.Contains(q, StringComparison.OrdinalIgnoreCase) || r.Path.Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();
        foreach (var r in items) _cards.Children.Add(Card(r));
        _empty.IsVisible = items.Count == 0;
        if (q.Length > 0 && items.Count == 0) _empty.Text = $"No project matches \"{q}\".";

        _recovery.Children.Clear();
        var autosave = EditorSession.UntitledAutosaves().FirstOrDefault();
        if (autosave is not null)
        {
            _recovery.Children.Add(new TextBlock { Text = $"Unsaved project from {File.GetLastWriteTime(autosave):g} can be recovered.", FontSize = 12, Foreground = Ui.B(Ui.Playhead), TextWrapping = TextWrapping.Wrap });
            _recovery.Children.Add(Secondary("Recover unsaved project", "Open the autosaved copy in a new tab (it stays unsaved until you save it)", () => RecoverRequested?.Invoke(autosave)));
        }
    }

    private Control Card(RecentProject r)
    {
        var exists = File.Exists(r.Path);
        var thumb = new Border { Width = 256, Height = 144, Background = Brushes.Black, CornerRadius = new CornerRadius(6, 6, 0, 0), ClipToBounds = true };
        if (r.Thumbnail is { } tp && File.Exists(tp))
        {
            try { thumb.Child = new Image { Source = new Bitmap(tp), Stretch = Stretch.UniformToFill }; } catch (Exception) { }
        }
        if (thumb.Child is null)
            thumb.Child = new TextBlock { Text = exists ? "No preview yet" : "File not found", Foreground = Ui.B(exists ? Ui.TextDim : Ui.Error), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, FontSize = 12 };

        var info = new StackPanel { Margin = new Thickness(12, 10, 12, 12), Spacing = 2 };
        info.Children.Add(new TextBlock { Text = r.Name, FontSize = 14, FontWeight = FontWeight.SemiBold, Foreground = Ui.B(exists ? Ui.Text : Ui.TextDim), TextTrimming = TextTrimming.CharacterEllipsis });
        info.Children.Add(new TextBlock { Text = $"{r.Format}  ·  {Ago(r.LastOpened)}", FontSize = 11, Foreground = Ui.B(Ui.TextDim) });
        info.Children.Add(new TextBlock { Text = r.Path, FontSize = 10, Foreground = Ui.B(Ui.TextDim), TextTrimming = TextTrimming.CharacterEllipsis, Opacity = 0.8 });

        var stack = new StackPanel();
        stack.Children.Add(thumb);
        stack.Children.Add(info);
        var card = new Border
        {
            Width = 258, Margin = new Thickness(0, 0, 16, 16), Child = stack, CornerRadius = new CornerRadius(7),
            Background = Ui.B(Ui.Panel), BorderBrush = Ui.B(Ui.Border), BorderThickness = new Thickness(1),
            Cursor = new Cursor(StandardCursorType.Hand), Opacity = exists ? 1 : 0.6,
        };
        ToolTip.SetTip(card, exists ? $"Open {r.Path}" : $"{r.Path} was moved or deleted. Right-click to remove it from the list.");
        card.PointerEntered += (_, _) => card.BorderBrush = Ui.B(Ui.Accent);
        card.PointerExited += (_, _) => card.BorderBrush = Ui.B(Ui.Border);
        card.PointerReleased += (_, e) => { if (e.InitialPressMouseButton == MouseButton.Left && exists) OpenPathRequested?.Invoke(r.Path); };

        var menu = new ContextMenu();
        var open = new MenuItem { Header = "Open", IsEnabled = exists };
        open.Click += (_, _) => OpenPathRequested?.Invoke(r.Path);
        var reveal = new MenuItem { Header = "Show in Explorer", IsEnabled = exists && OperatingSystem.IsWindows() };
        reveal.Click += (_, _) => Process.Start(new ProcessStartInfo("explorer.exe") { ArgumentList = { "/select,", r.Path }, UseShellExecute = false });
        var remove = new MenuItem { Header = "Remove from list" };
        remove.Click += (_, _) => { RecentProjects.Remove(r.Path); Refresh(); };
        menu.Items.Add(open);
        menu.Items.Add(reveal);
        menu.Items.Add(new Separator());
        menu.Items.Add(remove);
        var delete = new MenuItem { Header = "Delete project…", IsEnabled = exists, Foreground = Ui.B(Ui.Error) };
        delete.Click += (_, _) => DeleteRequested?.Invoke(r.Path);
        menu.Items.Add(delete);

        // Trash button on the preview (shown on hover) for quick deletion.
        if (exists)
        {
            var trash = new Button
            {
                Content = Icons.Of(Icons.Trash, 14), Width = 30, Height = 28, Padding = new Thickness(0), Margin = new Thickness(0, 8, 8, 0),
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, IsVisible = false,
                Background = new SolidColorBrush(Color.FromArgb(0xD0, 0x14, 0x16, 0x1A)), HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
            };
            ToolTip.SetTip(trash, "Delete this project (its project file, backup, autosave and preview go to the Recycle Bin; media is kept)");
            trash.Click += (_, e) => { e.Handled = true; DeleteRequested?.Invoke(r.Path); };
            trash.PointerReleased += (_, e) => e.Handled = true;
            var layered = new Grid();
            var picture = thumb.Child;
            thumb.Child = layered;
            if (picture is not null) layered.Children.Add(picture);
            layered.Children.Add(trash);
            card.PointerEntered += (_, _) => trash.IsVisible = true;
            card.PointerExited += (_, _) => trash.IsVisible = false;
        }
        card.ContextMenu = menu;
        return card;
    }

    private static string Ago(DateTimeOffset t)
    {
        var s = (DateTimeOffset.UtcNow - t).TotalSeconds;
        if (s < 60) return "just now";
        if (s < 3600) return $"{(int)(s / 60)} min ago";
        if (s < 86400) return $"{(int)(s / 3600)} h ago";
        return t.LocalDateTime.ToString("d MMM yyyy");
    }

    private static Button Primary(string text, string tip, Action click)
    {
        var b = new Button { Content = text, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center, Padding = new Thickness(12, 9), FontWeight = FontWeight.SemiBold, Background = Ui.B(Ui.Accent), Foreground = Brushes.White };
        ToolTip.SetTip(b, tip);
        b.Click += (_, _) => click();
        return b;
    }

    private static Button Secondary(string text, string tip, Action click)
    {
        var b = new Button { Content = text, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center, Padding = new Thickness(12, 9) };
        ToolTip.SetTip(b, tip);
        b.Click += (_, _) => click();
        return b;
    }

    /// <summary>Writes a PNG preview of a project frame for its card. Best effort: failures leave the card without a picture.</summary>
    public static async Task<string?> CreateThumbnailAsync(EditorSession session, string projectPath)
    {
        try
        {
            var seq = session.Project.ActiveSequence;
            if (seq.Duration == 0 || session.OfflineMedia.Count > 0) return null;
            var w = 384;
            var h = Math.Max(2, (int)Math.Round(w * (double)seq.Height / seq.Width) & ~1);
            var frame = await session.Renderer.RenderAsync(session.Project, seq, seq.Duration / 3, w, h);
            var target = RecentProjects.ThumbnailPathFor(projectPath);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            using var bmp = new SKBitmap(new SKImageInfo(frame.Width, frame.Height, SKColorType.Rgba8888, SKAlphaType.Unpremul));
            System.Runtime.InteropServices.Marshal.Copy(frame.Rgba, 0, bmp.GetPixels(), frame.Rgba.Length);
            using var data = bmp.Encode(SKEncodedImageFormat.Png, 90);
            await using (var fs = File.Create(target)) data.SaveTo(fs);
            return target;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or RenderException or InvalidOperationException or TimeoutException) { return null; }
    }
}
