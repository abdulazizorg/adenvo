using Adenvo.Frame.App.Controls;
using Adenvo.Frame.Core;
using Adenvo.Frame.Core.Commands;
using Adenvo.Frame.Core.Model;
using Adenvo.Frame.Core.Persistence;
using Adenvo.Frame.Media.Ffmpeg;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Threading;

namespace Adenvo.Frame.App;

/// <summary>
/// The application window: menu, a tab strip (Home + one tab per open project) and the active tab's content.
/// Each project tab is an <see cref="EditorView"/> with its own session, undo history and autosave.
/// </summary>
public sealed class MainWindow : Window
{
    private readonly FfmpegTools? _tools;
    private readonly HomeView _home = new();
    private readonly List<EditorView> _editors = [];
    private readonly StackPanel _tabs = new() { Orientation = Orientation.Horizontal, Spacing = 2 };
    private readonly ContentControl _host = new();
    private EditorView? _active;
    private string _ffmpegVersion = "";
    private bool _closeConfirmed;

    public MainWindow(string? openPath)
    {
        Title = "Adenvo Frame";
        Width = 1480;
        Height = 920;
        MinWidth = 1000;
        MinHeight = 620;
        Background = Ui.B(Ui.Background);
        try { Icon = new WindowIcon(AssetLoader.Open(new Uri("avares://AdenvoFrame/Assets/adenvo-frame.ico"))); } catch (Exception) { }

        try
        {
            _tools = FfmpegTools.Locate();
        }
        catch (ToolNotFoundException ex)
        {
            Content = new TextBlock { Text = ex.Message, Margin = new Thickness(32), TextWrapping = TextWrapping.Wrap, Foreground = Ui.B(Ui.Error), FontSize = 15 };
            return;
        }

        _home.NewRequested += () => _ = NewProjectAsync();
        _home.OpenRequested += () => _ = OpenAsync();
        _home.OpenPathRequested += p => _ = OpenPathAsync(p);
        _home.DeleteRequested += p => _ = DeleteProjectAsync(p);
        _home.RecoverRequested += RecoverUntitled;
        _home.SettingsRequested += () => _ = OpenSettingsAsync();
        _home.HelpRequested += () => _ = ShowShortcutsAsync();
        _home.TemplateRequested += (preset, name) => _ = NewProjectAsync(preset, name);
        Content = BuildLayout();
        ShowTab(null);

        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DragOverEvent, (_, e) => e.DragEffects = e.Data.Contains(DataFormats.Files) ? DragDropEffects.Copy : DragDropEffects.None);
        AddHandler(DragDrop.DropEvent, async (_, e) =>
        {
            var dropped = e.Data.GetFiles()?.Select(f => f.TryGetLocalPath()).OfType<string>().Where(File.Exists).ToList() ?? [];
            var projects = dropped.Where(ProjectSchema.IsProjectFile).ToList();
            foreach (var p in projects) await OpenPathAsync(p);
            var media = dropped.Except(projects).ToList();
            if (media.Count == 0) return;
            await (_active ?? NewUntitledTab()).ImportPathsAsync(media);
        });

        Closing += OnClosing;
        Opened += async (_, _) =>
        {
            _ffmpegVersion = (await _tools.VersionAsync()).Replace("ffmpeg version ", "FFmpeg ").Split(' ').Take(2).Aggregate((a, b) => a + " " + b);
            foreach (var editor in _editors) editor.SetToolVersion(_ffmpegVersion);
            if (openPath is not null) await OpenPathAsync(openPath);
        };
    }

    // ---- test hooks: the active project tab --------------------------------------------------

    /// <summary>Test hook: answers the delete confirmation instead of showing it.</summary>
    internal static bool AutoConfirmDelete { get; set; }

    /// <summary>
    /// Deletes a project from the home screen after confirmation: its own files (project, .bak, autosave, preview) go to the
    /// Recycle Bin. Media files are never touched. A project open in a tab must be closed first.
    /// </summary>
    internal async Task DeleteProjectAsync(string path)
    {
        var full = Path.GetFullPath(path);
        if (_editors.Any(e => string.Equals(e.Session.ProjectPath, full, StringComparison.OrdinalIgnoreCase)))
        {
            await Dialogs.InfoAsync(this, "Project is open", $"\"{Path.GetFileName(full)}\" is open in a tab. Close it first, then delete it.");
            return;
        }
        var files = RecentProjects.FilesOf(full);
        var list = string.Join("\n", files.Select(f => "  • " + f));
        var answer = AutoConfirmDelete ? "Delete" : await Dialogs.AskAsync(this, "Delete project",
            $"Delete \"{Path.GetFileNameWithoutExtension(full)}\"? These files go to the Recycle Bin (you can restore them from there):\n\n{list}\n\nYour video, audio and image files are not deleted.", "Delete", "Cancel");
        if (answer != "Delete") return;
        try
        {
            RecentProjects.DeleteProject(full);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException)
        {
            await Dialogs.InfoAsync(this, "Could not delete", ex.Message);
        }
        _home.Refresh();
    }

    internal EditorView? ActiveEditor => _active;
    internal IReadOnlyList<EditorView> Editors => _editors;
    internal EditorSession? Session => _active?.Session;
    internal TimelineControl Timeline => _active!.Timeline;
    internal ViewerPanel Viewer => _active!.Viewer;
    internal string StatusText => _active?.StatusText ?? "";
    internal bool IsPlaying => _active?.IsPlaying ?? false;
    internal static bool SilentPlayback { get => EditorView.SilentPlayback; set => EditorView.SilentPlayback = value; }
    internal void PlaceMediaAtPlayhead(string mediaId) => _active!.PlaceAtPlayhead(mediaId);
    internal void AddTitleAtPlayhead() => _active!.AddTitleAtPlayhead();
    internal void AddDefaultTransition() => _active!.AddDefaultTransition();
    internal Task OpenProjectAsync(string path) => OpenPathAsync(path);
    internal HomeView Home => _home;

    /// <summary>Opens an empty untitled project in a new tab (Ctrl+Shift+N; tests use it to get an editor).</summary>
    internal EditorView NewUntitledTab()
    {
        var editor = AddEditor(new EditorSession(_tools!));
        ShowTab(editor);
        return editor;
    }

    internal void DiscardAndClose()
    {
        foreach (var e in _editors) e.Discard();
        _closeConfirmed = true;
        Close();
    }

    // ---- layout ----------------------------------------------------------------------------

    private Control BuildLayout()
    {
        var root = new DockPanel();
        var bar = new DockPanel { Background = Ui.B(Ui.PanelRaised), Height = 38 };
        var brand = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(10, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
        try
        {
            using var s = AssetLoader.Open(new Uri("avares://AdenvoFrame/Assets/adenvo-frame-mark.png"));
            brand.Children.Add(new Image { Source = new Bitmap(s), Width = 20, Height = 20 });
        }
        catch (Exception) { }
        DockPanel.SetDock(brand, Dock.Left);
        bar.Children.Add(brand);
        var menu = BuildMenu();
        menu.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(menu, Dock.Left);
        bar.Children.Add(menu);
        // Right: workspace presets (only those with real panels behind them) and Export.
        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, Margin = new Thickness(8, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
        foreach (var ws in new[] { "Editing", "Effects" })
        {
            var b = new Button { Content = ws, FontSize = 12, Padding = new Thickness(10, 3), Background = Brushes.Transparent, Foreground = Ui.B(Ui.TextDim) };
            ToolTip.SetTip(b, ws == "Editing" ? "Editing workspace: Project panel, Program monitor, Effect Controls, Timeline" : "Effects workspace: Effects browser and a wider Effect Controls panel");
            b.Click += (_, _) => _active?.SetWorkspace(ws);
            right.Children.Add(b);
        }
        var find = new Button { Content = "⌕  Commands", FontSize = 12, Padding = new Thickness(10, 3), Margin = new Thickness(0, 0, 6, 0), Background = Ui.B(Ui.Panel), Foreground = Ui.B(Ui.TextDim), VerticalAlignment = VerticalAlignment.Center };
        ToolTip.SetTip(find, "Search every command, effect and transition (Ctrl+Shift+P)");
        find.Click += (_, _) => _ = ShowPaletteAsync();
        DockPanel.SetDock(find, Dock.Right);
        var export = new Button { Content = "Export", FontSize = 12, FontWeight = FontWeight.SemiBold, Padding = new Thickness(14, 3), Margin = new Thickness(8, 0, 0, 0), Background = Ui.B(Ui.Accent), Foreground = Brushes.White };
        ToolTip.SetTip(export, "Export the active sequence (Ctrl+E)");
        export.Click += (_, _) => { if (_active is not null) _ = _active.ExportAsync(); };
        right.Children.Add(export);
        DockPanel.SetDock(right, Dock.Right);
        bar.Children.Add(right);
        bar.Children.Add(find);
        _editorOnly = right;
        _menu = menu;
        var tabScroll = new ScrollViewer { Content = _tabs, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Hidden, VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled, Margin = new Thickness(12, 0, 0, 0) };
        bar.Children.Add(tabScroll);
        DockPanel.SetDock(bar, Dock.Top);
        root.Children.Add(bar);
        root.Children.Add(new Border { Height = 1, Background = Ui.B(Ui.Border) }.Also(b => DockPanel.SetDock(b, Dock.Top)));
        root.Children.Add(_host);
        return root;
    }

    private void RebuildTabs()
    {
        _tabs.Children.Clear();
        _tabs.Children.Add(Tab("⌂  Home", _active is null, () => ShowTab(null), null, "Recent projects, new and open"));
        foreach (var e in _editors)
        {
            var editor = e;
            _tabs.Children.Add(Tab(editor.DisplayName + (editor.IsDirty ? "  •" : ""), editor == _active, () => ShowTab(editor), () => _ = CloseTabAsync(editor),
                editor.Session.ProjectPath ?? "Unsaved project"));
        }
    }

    private static Control Tab(string text, bool active, Action select, Action? close, string tip)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        row.Children.Add(new TextBlock { Text = text, FontSize = 12.5, FontWeight = active ? FontWeight.SemiBold : FontWeight.Normal, Foreground = Ui.B(active ? Ui.Text : Ui.TextDim), VerticalAlignment = VerticalAlignment.Center, MaxWidth = 220, TextTrimming = TextTrimming.CharacterEllipsis });
        if (close is not null)
        {
            var x = new Button { Content = "✕", FontSize = 10, Padding = new Thickness(4, 1), Background = Brushes.Transparent, Foreground = Ui.B(Ui.TextDim), MinWidth = 0, MinHeight = 0 };
            ToolTip.SetTip(x, "Close tab (Ctrl+W)");
            x.Click += (_, e) => { e.Handled = true; close(); };
            row.Children.Add(x);
        }
        var tab = new Border
        {
            Child = row, Padding = new Thickness(12, 0, close is null ? 12 : 6, 0), Height = 38,
            Background = Ui.B(active ? Ui.Background : Colors.Transparent),
            BorderBrush = Ui.B(active ? Ui.Accent : Colors.Transparent), BorderThickness = new Thickness(0, 2, 0, 0),
            Cursor = new Cursor(StandardCursorType.Hand),
        };
        ToolTip.SetTip(tab, tip);
        tab.PointerPressed += (_, e) =>
        {
            if (e.GetCurrentPoint(tab).Properties.IsMiddleButtonPressed) close?.Invoke();
            else select();
        };
        return tab;
    }

    private void ShowTab(EditorView? editor)
    {
        _active?.StopPlayback();
        _active = editor;
        if (editor is null) _home.Refresh();
        _host.Content = (Control?)editor ?? _home;
        // Home shows no editing tools: workspace/export buttons and editing menus appear only in a project tab.
        if (_editorOnly is not null) _editorOnly.IsVisible = editor is not null;
        _menu?.SetEditorMode(editor is not null);
        UpdateTitle();
        RebuildTabs();
    }

    private Control? _editorOnly;
    private MainMenu? _menu;

    internal async Task OpenSettingsAsync()
    {
        var w = new SettingsWindow();
        await w.ShowDialog(this);
        if (!w.Saved) return;
        foreach (var e in _editors) e.ApplySettings();
    }

    private Task ShowShortcutsAsync() => Dialogs.InfoAsync(this, "Keyboard shortcuts", ShortcutText);

    /// <summary>Menu commands available now plus the active editor's effects, transitions and panels.</summary>
    internal List<PaletteCommand> PaletteCommands() =>
    [
        .. (_menu?.Commands ?? []).Where(c => !c.NeedsEditor || _active is not null).Select(c => c.Command),
        .. _active?.PaletteCommands() ?? [],
    ];

    private bool _paletteOpen;

    internal async Task ShowPaletteAsync()
    {
        if (_paletteOpen || _tools is null) return;
        _paletteOpen = true;
        try
        {
            var palette = new CommandPalette(PaletteCommands());
            await palette.ShowDialog(this);
            palette.Chosen?.Run();
        }
        finally { _paletteOpen = false; }
    }

    internal const string ShortcutText =
        "Ctrl+Shift+P or F1 command palette (search every command) · right-click a clip for its menu\n" +
        "Ctrl+C / Ctrl+V copy and paste clips at the playhead · Ctrl+Shift+D duplicate after the selection\n" +
        "Ctrl+N new project ·Ctrl+Shift+N untitled tab · Ctrl+O open · Ctrl+W close tab · Ctrl+Tab next tab\n" +
        "Ctrl+S / Ctrl+Shift+S save · Ctrl+I import (or drag files in) · Ctrl+E export\nCtrl+T add title · Ctrl+D cross dissolve at nearest edit\nCtrl+Z undo · Ctrl+Shift+Z or Ctrl+Y redo\n" +
        "Space play / pause · L play · K stop · Left / Right frame step (Shift = 10) · Home / End\nV selection tool · C razor tool · S or Ctrl+K split at playhead\n" +
        "Click · Ctrl+Click · Shift+Click · drag a box to select clips · Delete / Shift+Delete delete / ripple delete\n" +
        "Wheel scroll tracks · Shift+Wheel scroll time · Ctrl+Wheel zoom · Alt+Wheel track height · Shift+Z fit";

    private void UpdateTitle() =>
        Title = _active is null ? "Adenvo Frame" : $"{_active.DisplayName}{(_active.IsDirty ? " •" : "")} — Adenvo Frame";

    private EditorView AddEditor(EditorSession session)
    {
        var editor = new EditorView(session, _ffmpegVersion);
        editor.ChromeChanged += () => { if (editor == _active) UpdateTitle(); RebuildTabs(); };
        editor.Saved += path => Remember(editor, path);
        _editors.Add(editor);
        return editor;
    }

    private void Remember(EditorView editor, string path)
    {
        var seq = editor.Session.Project.ActiveSequence;
        var format = $"{seq.Width}×{seq.Height} · {seq.FrameRate.ToDouble():0.###} fps";
        RecentProjects.Touch(path, Path.GetFileNameWithoutExtension(path), format);
        _ = Task.Run(async () =>
        {
            if (await HomeView.CreateThumbnailAsync(editor.Session, path) is { } thumb)
            {
                RecentProjects.Touch(path, Path.GetFileNameWithoutExtension(path), format, thumb);
                Dispatcher.UIThread.Post(() => { if (_active is null) _home.Refresh(); });
            }
        });
    }

    private MainMenu BuildMenu() => new(this);

    // ---- project tabs ------------------------------------------------------------------------

    internal async Task NewProjectAsync(string? preset = null, string? name = null)
    {
        var dialog = preset is null ? new NewProjectWindow() : new NewProjectWindow(preset, name ?? "Untitled project");
        await dialog.ShowDialog(this);
        if (dialog.Result is not { } r) return;
        var session = new EditorSession(_tools!);
        try { session.CreateAt(r.Path, r.Settings); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await Dialogs.InfoAsync(this, "Could not create project", ex.Message);
            return;
        }
        var editor = AddEditor(session);
        ShowTab(editor);
        Remember(editor, r.Path);
    }

    internal async Task OpenAsync()
    {
        var both = new FilePickerFileType("Adenvo Frame projects (.adenvo)") { Patterns = ["*" + ProjectSchema.FileExtension, "*" + ProjectSchema.LegacyExtension] };
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = "Open project", AllowMultiple = true, FileTypeFilter = [both] });
        foreach (var f in files)
            if (f.TryGetLocalPath() is { } path) await OpenPathAsync(path);
    }

    internal async Task OpenPathAsync(string path)
    {
        var full = Path.GetFullPath(path);
        if (full.EndsWith(ProjectPackage.FileExtension, StringComparison.OrdinalIgnoreCase) && ProjectPackage.LooksLikePackage(full))
        {
            if (await UnpackAsync(full) is not { } unpacked) return;
            full = unpacked;
        }
        if (_editors.FirstOrDefault(e => string.Equals(e.Session.ProjectPath, full, StringComparison.OrdinalIgnoreCase)) is { } already)
        {
            ShowTab(already);
            return;
        }
        var editor = AddEditor(new EditorSession(_tools!));
        ShowTab(editor);
        if (!await editor.OpenPathAsync(full))
        {
            editor.Discard();
            _editors.Remove(editor);
            ShowTab(null);
            return;
        }
        Remember(editor, full);
        RebuildTabs();
        UpdateTitle();
    }

    /// <summary>Test hook: unpacks without asking (the folder is chosen automatically).</summary>
    internal static bool AutoConfirmUnpack { get; set; }

    /// <summary>
    /// Unpacks a .adenvo package into a new folder next to it (verifying every file) and returns the project file
    /// to open, or null when the user cancelled or the package was rejected.
    /// </summary>
    private async Task<string?> UnpackAsync(string package)
    {
        PackageManifest manifest;
        try { manifest = ProjectPackage.ReadManifest(package); }
        catch (Exception ex) when (ex is PackageException or IOException or UnauthorizedAccessException)
        {
            await Dialogs.InfoAsync(this, "Could not open package", ex.Message);
            return null;
        }
        var folder = ProjectPackage.DefaultUnpackFolder(package);
        var mb = manifest.Media.Sum(m => m.Bytes) / 1048576.0;
        if (!AutoConfirmUnpack)
        {
            var answer = await Dialogs.AskAsync(this, "Open Adenvo package",
                $"'{manifest.ProjectName}' with {manifest.Media.Count} media file(s) ({mb:0.#} MB).\n\nIt will be unpacked into a new folder and opened for editing:\n{folder}\n\nThe package file itself is not changed.",
                "Unpack and open", "Cancel");
            if (answer != "Unpack and open") return null;
        }
        try
        {
            return await Dialogs.ProgressAsync(this, "Unpacking package", $"Checking and unpacking {manifest.Media.Count} media file(s) ({mb:0.#} MB)…",
                (progress, ct) => ProjectPackage.Unpack(package, folder, progress, ct));
        }
        catch (OperationCanceledException) { return null; }
        catch (Exception ex) when (ex is PackageException or IOException or UnauthorizedAccessException)
        {
            await Dialogs.InfoAsync(this, "Could not open package", ex.Message);
            return null;
        }
    }

    private void RecoverUntitled(string autosave)
    {
        var session = new EditorSession(_tools!);
        try { session.OpenRecoveredUntitled(autosave); }
        catch (Exception ex) when (ex is ProjectFormatException or IOException or EditException)
        {
            _ = Dialogs.InfoAsync(this, "Recovery failed", ex.Message);
            return;
        }
        ShowTab(AddEditor(session));
    }

    internal async Task CloseTabAsync(EditorView editor)
    {
        ShowTab(editor);
        if (!await editor.ConfirmCloseAsync()) return;
        var index = _editors.IndexOf(editor);
        _editors.Remove(editor);
        ShowTab(_editors.Count == 0 ? null : _editors[Math.Clamp(index - 1, 0, _editors.Count - 1)]);
    }

    private async void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        if (_closeConfirmed || _editors.All(x => !x.IsDirty)) { foreach (var x in _editors) x.Discard(); return; }
        e.Cancel = true;
        foreach (var editor in _editors.ToList())
        {
            if (!editor.IsDirty) continue;
            ShowTab(editor);
            if (!await editor.ConfirmCloseAsync()) return;
        }
        foreach (var x in _editors) x.Discard();
        _closeConfirmed = true;
        Close();
    }

    // ---- keyboard ------------------------------------------------------------------------------

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || _tools is null) return;
        var ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta);
        var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        e.Handled = true;
        switch (e.Key)
        {
            case Key.N when ctrl && shift: NewUntitledTab(); break;
            case Key.N when ctrl: _ = NewProjectAsync(); break;
            case Key.O when ctrl: _ = OpenAsync(); break;
            case Key.W when ctrl: if (_active is not null) _ = CloseTabAsync(_active); break;
            case Key.Tab when ctrl: CycleTab(shift ? -1 : 1); break;
            case Key.P when ctrl && shift: _ = ShowPaletteAsync(); break;
            case Key.F1: _ = ShowPaletteAsync(); break;
            default:
                e.Handled = false;
                _active?.HandleKey(e);
                break;
        }
    }

    private void CycleTab(int dir)
    {
        var order = new List<EditorView?> { null };
        order.AddRange(_editors);
        var i = order.IndexOf(_active);
        ShowTab(order[(i + dir + order.Count) % order.Count]);
    }

    /// <summary>The menu bar: project-level items act on the window, editing items on the active tab.</summary>
    private sealed class MainMenu : Menu
    {
        // Use the theme's Menu template (styles are matched by type).
        protected override Type StyleKeyOverride => typeof(Menu);

        private readonly List<MenuItem> _editorItems = [];
        private readonly List<MenuItem> _editorMenus = [];

        /// <summary>On Home the editing menus are hidden and project-only commands are disabled.</summary>
        public void SetEditorMode(bool editor)
        {
            foreach (var m in _editorMenus) m.IsVisible = editor;
            foreach (var m in _editorItems) m.IsEnabled = editor;
        }

        /// <summary>Every menu command, for the command palette (editor-only ones flagged).</summary>
        public List<(PaletteCommand Command, bool NeedsEditor)> Commands { get; } = [];

        public MainMenu(MainWindow w)
        {
            Background = Brushes.Transparent;
            var category = "File";
            MenuItem Item(string header, string? gesture, Action action, bool needsEditor = true)
            {
                var mi = new MenuItem { Header = header };
                if (gesture is not null) mi.InputGesture = KeyGesture.Parse(gesture);
                void Run() { if (!needsEditor || w._active is not null) action(); }
                mi.Click += (_, _) => Run();
                if (needsEditor) _editorItems.Add(mi);
                Commands.Add((new PaletteCommand(category, header.TrimEnd('…'), gesture?.Replace("OemComma", ",").Replace("OemPlus", "+").Replace("OemMinus", "−").Replace("OemCloseBrackets", "]").Replace("OemOpenBrackets", "["), Run), needsEditor));
                return mi;
            }
            EditorView A() => w._active!;

            var file = new MenuItem { Header = "_File" };
            file.Items.Add(Item("New project…", "Ctrl+N", () => _ = w.NewProjectAsync(), false));
            file.Items.Add(Item("New untitled tab", "Ctrl+Shift+N", () => w.NewUntitledTab(), false));
            file.Items.Add(Item("Open…", "Ctrl+O", () => _ = w.OpenAsync(), false));
            file.Items.Add(Item("Home", null, () => w.ShowTab(null), false));
            file.Items.Add(new Separator());
            file.Items.Add(Item("Save", "Ctrl+S", () => _ = A().SaveAsync(false)));
            file.Items.Add(Item("Save as…", "Ctrl+Shift+S", () => _ = A().SaveAsync(true)));
            file.Items.Add(Item("Close tab", "Ctrl+W", () => _ = w.CloseTabAsync(A())));
            file.Items.Add(new Separator());
            file.Items.Add(Item("Import media…", "Ctrl+I", () => _ = A().ImportAsync()));
            file.Items.Add(Item("Export…", "Ctrl+E", () => _ = A().ExportAsync()));
            file.Items.Add(Item("Share as .adenvo package…", null, () => _ = A().SharePackageAsync()));
            file.Items.Add(new Separator());
            file.Items.Add(Item("Settings…", "Ctrl+OemComma", () => _ = w.OpenSettingsAsync(), false));
            file.Items.Add(new Separator());
            file.Items.Add(Item("Exit", null, w.Close, false));

            category = "Edit";
            var edit = new MenuItem { Header = "_Edit" };
            edit.Items.Add(Item("Undo", "Ctrl+Z", () => A().Undo()));
            edit.Items.Add(Item("Redo", "Ctrl+Shift+Z", () => A().Redo()));
            edit.Items.Add(new Separator());
            edit.Items.Add(Item("Copy clips", "Ctrl+C", () => A().CopySelected()));
            edit.Items.Add(Item("Paste clips at playhead", "Ctrl+V", () => A().PasteAtPlayhead()));
            edit.Items.Add(Item("Duplicate clips after selection", "Ctrl+Shift+D", () => A().DuplicateSelected()));
            edit.Items.Add(Item("Bring clip forward (track above)", "Ctrl+OemCloseBrackets", () => A().Reorder(+1)));
            edit.Items.Add(Item("Send clip backward (track below)", "Ctrl+OemOpenBrackets", () => A().Reorder(-1)));
            edit.Items.Add(Item("Copy effects", "Ctrl+Alt+C", () => A().CopyEffects()));
            edit.Items.Add(Item("Paste effects onto selected clips", "Ctrl+Alt+V", () => A().PasteEffects()));
            edit.Items.Add(new Separator());
            edit.Items.Add(Item("Split at playhead", "S", () => A().SplitAtPlayhead()));
            edit.Items.Add(Item("Delete clip", "Delete", () => A().DeleteSelected(false)));
            edit.Items.Add(Item("Ripple delete clip", "Shift+Delete", () => A().DeleteSelected(true)));
            edit.Items.Add(new Separator());
            edit.Items.Add(Item("Select all clips", "Ctrl+A", () => A().SelectAll()));
            edit.Items.Add(Item("Group (link) selected clips", "Ctrl+G", () => A().GroupSelected(true)));
            edit.Items.Add(Item("Ungroup selected clips", "Ctrl+Shift+G", () => A().GroupSelected(false)));

            category = "Sequence";
            var seq = new MenuItem { Header = "_Sequence" };
            seq.Items.Add(Item("Add title at playhead", "Ctrl+T", () => A().AddTitleAtPlayhead()));
            seq.Items.Add(Item("Apply cross dissolve at nearest edit", "Ctrl+D", () => A().AddDefaultTransition()));
            seq.Items.Add(Item("Freeze frame at playhead (3 s)", "Shift+F", () => _ = A().FreezeFrameAsync()));
            seq.Items.Add(Item("Script editor (edit with commands)…", "Ctrl+Shift+R", () => _ = A().OpenScriptAsync()));
            seq.Items.Add(new Separator());
            seq.Items.Add(Item("Add video track", null, () => A().Run("Add video track", new AddTrack(A().Session.Project.ActiveSequenceId, TrackKind.Video))));
            seq.Items.Add(Item("Add audio track", null, () => A().Run("Add audio track", new AddTrack(A().Session.Project.ActiveSequenceId, TrackKind.Audio))));

            category = "View";
            var view = new MenuItem { Header = "_View" };
            view.Items.Add(Item("Command palette…", "Ctrl+Shift+P", () => _ = w.ShowPaletteAsync(), false));
            view.Items.Add(new Separator());
            view.Items.Add(Item("Zoom in", "OemPlus", () => A().Timeline.Zoom(1.5, TimelineControl.HeaderWidth + A().Timeline.Bounds.Width / 3)));
            view.Items.Add(Item("Zoom out", "OemMinus", () => A().Timeline.Zoom(1 / 1.5, TimelineControl.HeaderWidth + A().Timeline.Bounds.Width / 3)));
            view.Items.Add(Item("Zoom to fit", "Shift+Z", () => A().Timeline.ZoomToFit()));
            view.Items.Add(new Separator());
            view.Items.Add(Item("Next tab", "Ctrl+Tab", () => w.CycleTab(1), false));

            category = "Help";
            var help = new MenuItem { Header = "_Help" };
            help.Items.Add(Item("Keyboard shortcuts", null, () => _ = w.ShowShortcutsAsync(), false));
            help.Items.Add(Item("About Adenvo Frame", null, () => _ = Dialogs.InfoAsync(w, "Adenvo Frame",
                $"Adenvo Frame – desktop video editor (early development build).\n{w._ffmpegVersion} (system installation, not bundled).\n\n" +
                "Works offline. No account, no telemetry. Feature status is tracked honestly in docs/STATUS.md."), false));

            Items.Add(file);
            Items.Add(edit);
            Items.Add(seq);
            Items.Add(view);
            _editorMenus.AddRange([edit, seq, view]);
            Items.Add(help);
        }
    }
}

internal static class ControlExtensions
{
    public static T Also<T>(this T value, Action<T> action)
    {
        action(value);
        return value;
    }
}
