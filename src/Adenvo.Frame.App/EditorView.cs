using Adenvo.Frame.App.Controls;
using Adenvo.Frame.Core;
using Adenvo.Frame.Core.Commands;
using Adenvo.Frame.Core.Model;
using Adenvo.Frame.Core.Persistence;
using Adenvo.Frame.Media;
using Adenvo.Frame.Media.Ffmpeg;
using Adenvo.Frame.Media.Playback;
using Adenvo.Frame.Media.Render;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Threading;

namespace Adenvo.Frame.App;

/// <summary>
/// One open project: media bin, viewer, inspector, timeline and status bar around one <see cref="EditorSession"/>.
/// The main window hosts several of these as tabs.
/// </summary>
public sealed class EditorView : UserControl
{
    internal static readonly FilePickerFileType ProjectType = new("Adenvo Frame project") { Patterns = ["*" + ProjectSchema.FileExtension, "*" + ProjectSchema.LegacyExtension] };
    private static readonly FilePickerFileType MediaType = new("Video, audio and images")
    {
        Patterns = ["*.mp4", "*.mov", "*.mkv", "*.webm", "*.avi", "*.m4v", "*.mxf", "*.mts", "*.wav", "*.mp3", "*.m4a", "*.aac", "*.flac", "*.ogg", "*.opus", "*.png", "*.jpg", "*.jpeg", "*.bmp", "*.tif", "*.tiff", "*.webp"],
    };

    private readonly EditorSession _session;
    private readonly TimelineControl _timeline;
    private readonly ViewerPanel _viewer;
    private readonly MediaBinPanel _bin;
    private readonly InspectorPanel _inspector;
    private readonly ColorPanel _color;
    private TabControl _right = null!;
    private readonly EffectsPanel _effects = new();
    private readonly EffectsPanel _transitions = new(EffectsPanel.Kind.Transitions);
    private readonly EffectsPanel _titles = new(EffectsPanel.Kind.Titles);
    private readonly SoundsPanel _sounds = new();
    private readonly StackPanel _tools = new() { Orientation = Orientation.Horizontal, Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
    private readonly Dictionary<TimelineControl.EditTool, Avalonia.Controls.Primitives.ToggleButton> _toolButtons = [];
    private readonly TextBlock _statusLeft = new() { FontSize = 12, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _statusRight = new() { FontSize = 12, Foreground = Ui.B(Ui.TextDim), VerticalAlignment = VerticalAlignment.Center };
    private readonly DispatcherTimer _autosave = new() { Interval = TimeSpan.FromSeconds(20) };
    private string _ffmpegVersion;

    internal void SetToolVersion(string version)
    {
        _ffmpegVersion = version;
        UpdateChrome();
    }

    /// <summary>Title, dirty state or undo label changed.</summary>
    public event Action? ChromeChanged;
    /// <summary>The project was saved to a path (for the recent-projects list).</summary>
    public event Action<string>? Saved;

    public EditorView(EditorSession session, string ffmpegVersion)
    {
        _session = session;
        _ffmpegVersion = ffmpegVersion;
        _timeline = new TimelineControl(_session);
        _session.Playhead = () => _timeline.Playhead;
        _viewer = new ViewerPanel(_session);
        _bin = new MediaBinPanel(_session);
        _inspector = new InspectorPanel(_session);
        _color = new ColorPanel(_session);
        BuildTools();
        Content = BuildLayout();
        _autosave.Interval = TimeSpan.FromSeconds(AppSettings.Current.AutosaveSeconds);
        _timeline.SetTrackHeight(AppSettings.Current.TrackHeight);
        _viewer.SetQuality(AppSettings.Current.PreviewQuality);
        ShowLeftTab(AppSettings.Current.LeftTab);
        _timeline.MediaDropped += (id, frame, track) => PlaceAt(id, frame, track);
        foreach (var panel in new[] { _effects, _transitions, _titles })
        {
            panel.EffectApplied += type => ApplyToSelected(clip => new AddEffect(clip, type), "Add effect");
            panel.TransitionApplied += type => ApplyToSelected(clip =>
            {
                var c = _session.Project.ActiveSequence.FindClip(clip)!.Value.Clip;
                var edge = Math.Abs(_timeline.Playhead - c.Start) <= Math.Abs(_timeline.Playhead - c.End) ? ClipEdge.Start : ClipEdge.End;
                return new AddTransition(clip, edge, type, Math.Max(1, _session.Project.ActiveSequence.FrameRate.Round()));
            }, "Add transition");
            panel.TitleRequested += AddTitleAtPlayhead;
            panel.EffectHovered += PreviewEffect;
            panel.TitleTemplateRequested += AddTitleTemplate;
            panel.FrameRequested += AddFrame;
            panel.PenRequested += StartPen;
            panel.ItemDragging += OnItemDrag;
        }
        _timeline.FrameDropped += (id, frame) => { _timeline.SetPlayhead(frame); AddFrame(id); };
        _viewer.MaskOverlay.ShapeDrawn += AddPenShape;
        _timeline.TitleTemplateDropped += (id, frame) => { _timeline.SetPlayhead(frame); AddTitleTemplate(id); };
        _sounds.PlaceRequested += id => _ = PlaceSoundAsync(id, _timeline.Playhead, null);
        _sounds.ErrorRaised += ShowError;
        _timeline.SoundDropped += (id, frame, track) => _ = PlaceSoundAsync(id, frame, track);

        _timeline.PlayheadChanged += f => { _viewer.Request(f); _color.SetPlayhead(f); if (_playback is null) _inspector.SetPlayhead(f); };
        _inspector.SeekRequested += f => _timeline.SetPlayhead(f);
        _timeline.SelectionChanged += id =>
        {
            _inspector.Show(id);
            _color.Show(id);
            _viewer.SetSelection(id);
            var hit = id is null ? null : _session.Project.ActiveSequence.FindClip(id);
            var target = hit is not { } h ? null : h.Clip.IsTitle ? (h.Clip.Title!.IsShape ? "a shape" : $"title \"{h.Clip.Title!.Text.Split('\n')[0]}\"") : h.Track.Kind == TrackKind.Audio ? "an audio clip (video effects need a video clip)" : _session.Project.FindMedia(h.Clip.MediaId)?.Name;
            _effects.SetTarget(target);
            _transitions.SetTarget(target);
            // Effect cards keep the built-in scene; hovering a card previews the effect on this clip in the monitor.
        };
        _color.ErrorRaised += ShowError;
        _viewer.FrameShown += _color.ShowFrame;
        _color.StatusRaised += ShowStatus;
        _color.PreviewRequested += (transform, label) => { if (!IsPlaying) _viewer.PreviewWith(transform, label); };
        _color.SeekRequested += f => _timeline.SetPlayhead(f);
        _viewer.MaskError += ShowError;
        _timeline.ErrorRaised += ShowError;
        _timeline.ClipMenuRequested += (clip, frame, at) => ShowTimelineMenu(clip, frame, _timeline.JunctionAt(at)?.Left.Id);
        _timeline.TrackMenuRequested += ShowTrackMenu;
        _timeline.JunctionTransitionRequested += AddTransitionAtCut;
        _timeline.FilesDropped += (paths, frame, track) => _ = ImportAndPlaceAsync(paths, frame, track);
        _inspector.ErrorRaised += ShowError;
        _inspector.AnimateRequested += ApplyAnimation;
        _inspector.MaskPenRequested += id =>
        {
            StopPlayback();
            _viewer.SetSelection(id);
            if (_viewer.MaskOverlay.StartMaskPen(id)) ShowStatus("Mask pen: click for corners, click-drag for curves, click the first point or press Enter to close. Esc cancels.");
        };
        _viewer.StepRequested += Step;
        _viewer.SeekRequested += f => { StopPlayback(); _timeline.SetPlayhead(f); };
        _viewer.PlayToggleRequested += TogglePlayback;
        _bin.ImportRequested += () => _ = ImportAsync();
        _bin.ItemDragging += OnItemDrag;
        _sounds.ItemDragging += OnItemDrag;
        _bin.FilesDropped += paths => _ = ImportPathsAsync(paths.Where(p => !ProjectSchema.IsProjectFile(p)).ToList());
        _bin.TitleRequested += AddTitleAtPlayhead;
        _bin.PlaceRequested += PlaceAtPlayhead;
        _bin.RelinkRequested += id => _ = RelinkAsync(id);
        _bin.RemoveRequested += id => _ = RemoveMediaAsync(id);
        _session.SessionChanged += Rebind;
        Rebind();
        _autosave.Tick += (_, _) => Autosave();
        _autosave.Start();
        DetachedFromVisualTree += (_, _) => { if (_closed) { _autosave.Stop(); _script?.Close(); } };
    }

    private bool _closed;
    private Window Owner => (TopLevel.GetTopLevel(this) as Window) ?? throw new InvalidOperationException("Editor is not in a window.");
    private IStorageProvider Storage => TopLevel.GetTopLevel(this)!.StorageProvider;

    public EditorSession Session => _session;
    public string DisplayName => _session.DisplayName;
    public bool IsDirty => _session.IsDirty;
    // Hooks for the headless UI integration tests (file pickers cannot be driven there).
    internal TimelineControl Timeline => _timeline;
    internal ViewerPanel Viewer => _viewer;
    internal ColorPanel ColorTab => _color;
    internal void ShowRightTab(string header) => _right.SelectedItem = _right.Items.OfType<TabItem>().First(i => (string?)i.Header == header);
    internal string StatusText => _statusLeft.Text ?? "";
    internal void PlaceMediaAtPlayhead(string mediaId) => PlaceAtPlayhead(mediaId);
    internal void TogglePlay() => TogglePlayback();

    /// <summary>Closes without saving: stops playback and autosave and removes this project's autosave.</summary>
    internal void Discard()
    {
        SaveLayout();
        StopPlayback();
        _closed = true;
        _autosave.Stop();
        _script?.Close();
        ProjectStore.DeleteAutosave(_session.AutosavePath);
    }

    /// <summary>Asks to save unsaved changes. False = the user cancelled closing.</summary>
    internal async Task<bool> ConfirmCloseAsync()
    {
        SaveLayout();
        StopPlayback();
        if (!_session.IsDirty) { _closed = true; _autosave.Stop(); return true; }
        if (!await ConfirmDiscardAsync()) return false;
        if (_session.IsDirty) ProjectStore.DeleteAutosave(_session.AutosavePath); // explicit "Don't save"
        _closed = true;
        _autosave.Stop();
        return true;
    }

    private TabControl _left = null!;
    private ColumnDefinition _rightColumn = null!;
    private ColumnDefinition _leftColumn = null!;
    private RowDefinition _topRow = null!;
    private RowDefinition _bottomRow = null!;

    /// <summary>Stores the current panel sizes and left tab so the next editor opens the same way.</summary>
    internal void SaveLayout()
    {
        var top = _topRow.ActualHeight;
        var bottom = _bottomRow.ActualHeight;
        if (top + bottom < 50) return; // never laid out
        AppSettings.Update(s => s with
        {
            LeftPanelWidth = _leftColumn.ActualWidth,
            RightPanelWidth = _rightColumn.ActualWidth,
            TimelineFraction = bottom / (top + bottom),
            LeftTab = (_left.SelectedItem as TabItem)?.Header as string ?? "Project",
            TrackHeight = _timeline.TrackHeight,
        });
    }

    /// <summary>Applies changed settings to this open editor.</summary>
    internal void ApplySettings()
    {
        var s = AppSettings.Current;
        _autosave.Interval = TimeSpan.FromSeconds(s.AutosaveSeconds);
        _timeline.SetTrackHeight(s.TrackHeight);
        _leftColumn.Width = new GridLength(s.LeftPanelWidth);
        _rightColumn.Width = new GridLength(s.RightPanelWidth);
        _topRow.Height = new GridLength(1 - s.TimelineFraction, GridUnitType.Star);
        _bottomRow.Height = new GridLength(s.TimelineFraction, GridUnitType.Star);
        ShowLeftTab(s.LeftTab);
    }

    private Control BuildLayout()
    {
        var root = new DockPanel();
        var status = new DockPanel { Background = Ui.B(Ui.Panel), Height = 24 };
        status.Children.Add(new Border { Width = 10 });
        DockPanel.SetDock(_statusRight, Dock.Right);
        _statusRight.Margin = new Thickness(0, 0, 12, 0);
        _statusRight.FontSize = 11.5;
        _statusLeft.FontSize = 11.5;
        status.Children.Add(_statusRight);
        status.Children.Add(_statusLeft);
        var statusBox = new Border { Child = status, BorderBrush = Ui.B(Ui.Divider), BorderThickness = new Thickness(0, 1, 0, 0) };
        DockPanel.SetDock(statusBox, Dock.Bottom);
        root.Children.Add(statusBox);

        // Monitors and panels take ~57 % of the height, the timeline ~43 %; every divider can be dragged.
        var settings = AppSettings.Current;
        _rightColumn = new ColumnDefinition(new GridLength(settings.RightPanelWidth));
        _leftColumn = new ColumnDefinition(new GridLength(settings.LeftPanelWidth));
        _topRow = new RowDefinition(new GridLength(1 - settings.TimelineFraction, GridUnitType.Star));
        _bottomRow = new RowDefinition(new GridLength(settings.TimelineFraction, GridUnitType.Star));
        var grid = new Grid
        {
            RowDefinitions = [_topRow, new RowDefinition(new GridLength(3)), _bottomRow],
            ColumnDefinitions = [_leftColumn, new ColumnDefinition(new GridLength(3)), new ColumnDefinition(GridLength.Star), new ColumnDefinition(new GridLength(3)), _rightColumn],
            Background = Ui.B(Ui.Divider),
        };
        void Place(Control c, int row, int col, int colSpan = 1)
        {
            Grid.SetRow(c, row);
            Grid.SetColumn(c, col);
            Grid.SetColumnSpan(c, colSpan);
            grid.Children.Add(c);
        }
        GridSplitter Split(GridResizeDirection d) => new() { ResizeDirection = d, Background = Ui.B(Ui.Divider) };

        // Left: Project (media) and Effects browser as tabs.
        _left = new TabControl { Padding = new Thickness(0), Margin = new Thickness(0) };
        _left.Items.Add(new TabItem { Header = "Project", Content = _bin, FontSize = 12.5, MinHeight = 30, Padding = new Thickness(10, 0) });
        _left.Items.Add(new TabItem { Header = "Effects", Content = _effects, FontSize = 12.5, MinHeight = 30, Padding = new Thickness(10, 0) });
        _left.Items.Add(new TabItem { Header = "Transitions", Content = _transitions, FontSize = 12.5, MinHeight = 30, Padding = new Thickness(10, 0) });
        _left.Items.Add(new TabItem { Header = "Titles", Content = _titles, FontSize = 12.5, MinHeight = 30, Padding = new Thickness(10, 0) });
        _left.Items.Add(new TabItem { Header = "Sounds", Content = _sounds, FontSize = 12.5, MinHeight = 30, Padding = new Thickness(10, 0) });
        Place(Ui.PanelBox(_left), 0, 0);
        Place(Split(GridResizeDirection.Columns), 0, 1);
        Place(Ui.PanelBox(_viewer, "Program", _viewer.HeaderTools), 0, 2);
        Place(Split(GridResizeDirection.Columns), 0, 3);
        // Right: Effect Controls (everything on the clip) and Color (light and colour in one place) as tabs.
        _right = new TabControl { Padding = new Thickness(0), Margin = new Thickness(0) };
        _right.Items.Add(new TabItem { Header = "Effect Controls", Content = _inspector, FontSize = 12.5, MinHeight = 30, Padding = new Thickness(10, 0) });
        _right.Items.Add(new TabItem { Header = "Color", Content = _color, FontSize = 12.5, MinHeight = 30, Padding = new Thickness(10, 0) });
        Place(Ui.PanelBox(_right), 0, 4);
        Place(Split(GridResizeDirection.Rows), 1, 0, 5);

        var timelineScroll = _timelineScroll = new ScrollViewer { Content = _timeline, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto };
        var timelineArea = new DockPanel();
        // Horizontal scrollbar in sequence frames (the clip area scrolls in time; tracks scroll vertically above).
        var hbar = new Avalonia.Controls.Primitives.ScrollBar { Orientation = Orientation.Horizontal, Margin = new Thickness(TimelineControl.HeaderWidth, 0, 14, 0), AllowAutoHide = false };
        ToolTip.SetTip(hbar, "Scroll the timeline (Shift + wheel). Ctrl + wheel zooms, Alt + wheel changes track height.");
        var syncing = false;
        void SyncBar()
        {
            syncing = true;
            hbar.Maximum = Math.Max(0, _timeline.ScrollExtent - _timeline.VisibleFrames);
            hbar.ViewportSize = _timeline.VisibleFrames;
            hbar.LargeChange = _timeline.VisibleFrames * 0.8;
            hbar.SmallChange = _timeline.VisibleFrames * 0.1;
            hbar.Value = _timeline.ScrollFrames;
            syncing = false;
        }
        _timeline.ViewChanged += SyncBar;
        _timeline.SizeChanged += (_, _) => SyncBar();
        hbar.ValueChanged += (_, e) => { if (!syncing) _timeline.ScrollTo(e.NewValue); };
        DockPanel.SetDock(hbar, Dock.Bottom);
        timelineArea.Children.Add(hbar);
        timelineArea.Children.Add(timelineScroll);
        // Timeline toolbar above the time ruler: tools (select, razor, rate stretch, title), split, zoom (buttons +
        // slider, centred on the playhead), snapping, track height.
        var tlTools = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        tlTools.Children.Add(_tools);
        tlTools.Children.Add(new Border { Width = 1, Height = 18, Background = Ui.B(Ui.Divider), Margin = new Thickness(6, 0) });
        tlTools.Children.Add(Icons.Button(Icons.Split, "Split at the red playhead (S or Ctrl+K)", (_, _) => SplitAtPlayhead(), 14));
        tlTools.Children.Add(new Border { Width = 1, Height = 18, Background = Ui.B(Ui.Divider), Margin = new Thickness(6, 0) });
        tlTools.Children.Add(Icons.Button(Icons.ZoomOut, "Zoom out (−, or Ctrl + wheel)", (_, _) => ZoomAtPlayhead(1 / 1.5), 14));
        _zoom = new ZoomBar { Minimum = Math.Log(0.02), Maximum = Math.Log(40), Width = 110, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0) };
        ToolTip.SetTip(_zoom, "Timeline zoom (keeps the playhead in place). Ctrl + wheel zooms at the pointer.");
        _zoom.ValueChanged += v => { if (!_zoomSyncing) ZoomAtPlayhead(Math.Exp(v) / _timeline.PixelsPerFrame); };
        tlTools.Children.Add(_zoom);
        tlTools.Children.Add(Icons.Button(Icons.ZoomIn, "Zoom in (+, or Ctrl + wheel)", (_, _) => ZoomAtPlayhead(1.5), 14));
        tlTools.Children.Add(Icons.Button(Icons.FitWidth, "Zoom to fit the whole sequence (Shift+Z)", (_, _) => _timeline.ZoomToFit(), 14));
        tlTools.Children.Add(new Border { Width = 1, Height = 18, Background = Ui.B(Ui.Divider), Margin = new Thickness(6, 0) });
        var snap = new Avalonia.Controls.Primitives.ToggleButton { Content = Icons.Of(Icons.Magnet, 14), IsChecked = true, Width = 30, Height = 26, Padding = new Thickness(0), HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center };
        ToolTip.SetTip(snap, "Snapping: clips and cuts stick to edges and the playhead (on/off)");
        snap.IsCheckedChanged += (_, _) => { _timeline.Snapping = snap.IsChecked == true; ShowStatus(_timeline.Snapping ? "Snapping on." : "Snapping off."); };
        tlTools.Children.Add(snap);
        // Auto-key (record): while on, any change in the monitor, Effect Controls or Color becomes a keyframe at the playhead.
        var rec = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5, VerticalAlignment = VerticalAlignment.Center };
        var dot = new Avalonia.Controls.Shapes.Ellipse { Width = 9, Height = 9, Fill = Ui.B(Ui.TextDim), VerticalAlignment = VerticalAlignment.Center };
        rec.Children.Add(dot);
        rec.Children.Add(new TextBlock { Text = "Auto-key", FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center });
        _autoKey = new Avalonia.Controls.Primitives.ToggleButton { Content = rec, Height = 26, Padding = new Thickness(8, 0), Margin = new Thickness(4, 0, 0, 0), VerticalContentAlignment = VerticalAlignment.Center };
        ToolTip.SetTip(_autoKey, "Auto-key (Shift+A): while on, every change you make (move, scale, effect or colour values) is saved as a keyframe at the playhead. Move the playhead, change the value — that's the animation.");
        _autoKey.IsCheckedChanged += (_, _) =>
        {
            _session.AutoKey = _autoKey.IsChecked == true;
            dot.Fill = _session.AutoKey ? new SolidColorBrush(Color.FromRgb(0xE5, 0x48, 0x4D)) : Ui.B(Ui.TextDim);
            ShowStatus(_session.AutoKey ? "Auto-key on: changes become keyframes at the playhead." : "Auto-key off: changes set constant values (or the keyframe under the playhead on animated properties).");
        };
        tlTools.Children.Add(_autoKey);
        tlTools.Children.Add(Icons.Button(Icons.TrackShorter, "Shorter tracks (Alt + wheel)", (_, _) => _timeline.SetTrackHeight(_timeline.TrackHeight - 12), 14));
        tlTools.Children.Add(Icons.Button(Icons.TrackTaller, "Taller tracks (Alt + wheel)", (_, _) => _timeline.SetTrackHeight(_timeline.TrackHeight + 12), 14));
        _timeline.ViewChanged += () => { _zoomSyncing = true; _zoom.Value = Math.Log(Math.Clamp(_timeline.PixelsPerFrame, 0.02, 40)); _zoomSyncing = false; };
        Place(Ui.PanelBox(timelineArea, $"Timeline · {_session.Project.ActiveSequence.Name}", tlTools, toolsLeft: true), 2, 0, 5);
        root.Children.Add(grid);
        return root;
    }

    private ZoomBar _zoom = null!;
    private Avalonia.Controls.Primitives.ToggleButton _autoKey = null!;
    internal bool AutoKey { get => _session.AutoKey; set => _autoKey.IsChecked = value; }
    private ScrollViewer _timelineScroll = null!;

    /// <summary>An item dragged from a panel: show where it would land on the timeline, drop it on release.</summary>
    internal void OnItemDrag(string kind, string payload, PointerEventArgs e, bool released)
    {
        var inView = new Rect(_timelineScroll.Bounds.Size).Contains(e.GetPosition(_timelineScroll));
        var p = e.GetPosition(_timeline);
        if (!released)
        {
            if (inView) _timeline.DragOver(kind, p); else _timeline.DragLeave();
            return;
        }
        _timeline.DragLeave();
        if (inView) { StopPlayback(); _timeline.Drop(kind, payload, p); }
        else ShowStatus("Drop onto the timeline to place it (or double-click the item).");
    }
    private bool _zoomSyncing;

    /// <summary>Zooms the timeline keeping the red playhead where it is on screen (or the centre when it is off screen).</summary>
    internal void ZoomAtPlayhead(double factor)
    {
        var x = TimelineControl.HeaderWidth + (_timeline.Playhead - _timeline.ScrollFrames) * _timeline.PixelsPerFrame;
        if (x < TimelineControl.HeaderWidth || x > _timeline.Bounds.Width) x = TimelineControl.HeaderWidth + (_timeline.Bounds.Width - TimelineControl.HeaderWidth) / 2;
        _timeline.Zoom(factor, x);
    }

    private static Button Small(string text, string tip, Action click)
    {
        var b = new Button { Content = text, FontSize = 12, MinWidth = 28, Height = 22, Padding = new Thickness(6, 0), Background = Brushes.Transparent, HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center };
        ToolTip.SetTip(b, tip);
        b.Click += (_, _) => click();
        return b;
    }

    internal void ShowLeftTab(string header) => _left.SelectedItem = _left.Items.OfType<TabItem>().First(i => (string?)i.Header == header);

    /// <summary>Workspace presets that rearrange existing panels (only ones whose tools exist).</summary>
    internal void SetWorkspace(string name)
    {
        _left.SelectedIndex = name == "Effects" ? 1 : 0;
        _rightColumn.Width = new GridLength(name == "Effects" ? 420 : 340);
        ShowStatus($"{name} workspace");
    }
    // ---- session wiring ------------------------------------------------------------------

    private EditEngine? _boundEngine;

    private void Rebind()
    {
        if (_boundEngine is not null) _boundEngine.Changed -= OnEngineChanged;
        _boundEngine = _session.Engine;
        _boundEngine.Changed += OnEngineChanged;
        _timeline.Select(null);
        _timeline.SetPlayhead(0);
        OnProjectChanged();
        _timeline.ZoomToFit();
    }

    private void OnEngineChanged(Project _) => Dispatcher.UIThread.Post(OnProjectChanged);

    private void OnProjectChanged()
    {
        StopPlayback(); // the running stream shows the old edit
        _session.RefreshOffline();
        _timeline.ProjectChanged();
        _timeline.InvalidateMeasure();
        _bin.Refresh();
        _inspector.Rebuild();
        _color.Rebuild();
        _viewer.Request(_timeline.Playhead);
        UpdateChrome();
    }

    private void UpdateChrome()
    {
        ChromeChanged?.Invoke();
        var undo = _session.Engine.UndoLabel is { } u ? $"Undo: {u}" : "Nothing to undo";
        _statusRight.Text = $"{undo}   ·   revision {_session.Engine.Revision}   ·   autosave on   ·   {_ffmpegVersion}";
    }

    private void ShowStatus(string text)
    {
        _statusLeft.Foreground = Ui.B(Ui.Text);
        _statusLeft.Text = text;
    }

    private void ShowError(string text)
    {
        _statusLeft.Foreground = Ui.B(Ui.Error);
        _statusLeft.Text = text;
    }

    internal bool Run(string label, params EditCommand[] commands)
    {
        var r = _session.Engine.Execute(label, commands);
        if (r.Success) ShowStatus(r.Notes.Count > 0 ? $"{label}. {string.Join(" ", r.Notes)}" : label);
        else ShowError($"{label} failed: {r.ErrorSummary}");
        return r.Success;
    }

    // ---- editing -------------------------------------------------------------------------

    internal void Undo()
    {
        var label = _session.Engine.UndoLabel;
        var r = _session.Engine.Undo();
        if (r.Success) ShowStatus($"Undid: {label}"); else ShowError("Nothing to undo.");
    }

    internal void Redo()
    {
        var label = _session.Engine.RedoLabel;
        var r = _session.Engine.Redo();
        if (r.Success) ShowStatus($"Redid: {label}"); else ShowError("Nothing to redo.");
    }

    // ---- playback ------------------------------------------------------------------------

    private PlaybackSession? _playback;
    private RenderedFrame? _latestPlayed;
    private int _framePosted;

    internal bool IsPlaying => _playback is not null;
    internal static bool SilentPlayback { get; set; } // UI tests: clock without the sound device

    private void TogglePlayback()
    {
        if (_playback is not null) StopPlayback();
        else StartPlayback();
    }

    internal void StartPlayback()
    {
        if (_playback is not null) return;
        var seq = _session.Project.ActiveSequence;
        if (seq.Duration == 0) { ShowError("The sequence is empty. Place media on the timeline first."); return; }
        if (_session.OfflineMedia.Count > 0) { ShowError("Relink offline media before playing."); return; }
        var start = _timeline.Playhead >= seq.Duration - 1 ? 0 : _timeline.Playhead;
        var (w, h) = _viewer.RenderSize();
        IAudioSink sink = (SilentPlayback ? null : WinMmAudioSink.TryOpen(seq.SampleRate)) ?? (IAudioSink)new ClockAudioSink(seq.SampleRate);
        PlaybackSession p;
        try
        {
            p = PlaybackSession.Start(_session.Tools, _session.Project, seq, start, seq.Duration, w, h, sink);
        }
        catch (Exception ex) when (ex is MediaOfflineException or ArgumentException or InvalidOperationException)
        {
            sink.Dispose();
            ShowError($"Playback could not start: {ex.Message}");
            return;
        }
        _playback = p;
        _viewer.BeginPlayback();
        ShowStatus($"Playing at {w}×{h} · audio: {sink.Description}");
        p.FramePresented += f =>
        {
            Volatile.Write(ref _latestPlayed, f);
            // Coalesce: at most one pending UI update; the UI always shows the newest due frame.
            if (Interlocked.Exchange(ref _framePosted, 1) == 0)
                Dispatcher.UIThread.Post(() =>
                {
                    Interlocked.Exchange(ref _framePosted, 0);
                    if (_playback != p || Volatile.Read(ref _latestPlayed) is not { } frame) return;
                    _viewer.ShowPlaybackFrame(frame);
                    _timeline.SetPlayhead(frame.Frame);
                }, DispatcherPriority.Render);
        };
        p.Finished += err => Dispatcher.UIThread.Post(() => { if (_playback == p) StopPlayback(err); });
    }

    internal void StopPlayback(string? error = null)
    {
        if (_playback is not { } p) return;
        _playback = null;
        var stats = p.Stats;
        var at = p.CurrentFrame;
        p.Dispose();
        _timeline.SetPlayhead(at);
        _inspector.SetPlayhead(at);
        _viewer.EndPlayback($"Played {stats.Presented} frames, dropped {stats.Dropped}");
        if (error is not null) ShowError($"Playback stopped: {error}");
        else ShowStatus($"Stopped at frame {at} · played {stats.Presented}, dropped {stats.Dropped} · audio: {stats.AudioOutput}");
    }

    private void Step(long delta)
    {
        StopPlayback();
        var seq = _session.Project.ActiveSequence;
        var target = delta switch
        {
            long.MinValue => 0,
            long.MaxValue => Math.Max(0, seq.Duration - 1),
            _ => _timeline.Playhead + delta,
        };
        _timeline.SetPlayhead(Math.Max(0, target));
    }

    internal void SplitAtPlayhead()
    {
        var seq = _session.Project.ActiveSequence;
        var at = _timeline.Playhead;
        List<string> targets;
        if (_timeline.SelectedClipId is { } sel && seq.FindClip(sel) is { } hit && at > hit.Clip.Start && at < hit.Clip.End)
            targets = [sel];
        else
        {
            var seenLinks = new HashSet<string>();
            targets = seq.Tracks.Where(t => !t.Locked).SelectMany(t => t.Clips)
                .Where(c => at > c.Start && at < c.End && (c.LinkId is null || seenLinks.Add(c.LinkId)))
                .Select(c => c.Id).ToList();
        }
        if (targets.Count == 0) { ShowError("No clip under the playhead to split."); return; }
        Run("Split at playhead", [.. targets.Select(id => new SplitClip(id, at))]);
    }

    /// <summary>Adds a 5 s title on the lowest free video track above existing picture (a new track if needed).</summary>
    internal void AddTitleAtPlayhead()
    {
        StopPlayback();
        var seq = _session.Project.ActiveSequence;
        var start = _timeline.Playhead;
        var length = (Core.Time.Rational.FromInt(CommandDefaults.StillSeconds) * seq.FrameRate).Round();
        var videoTracks = seq.Tracks.Where(t => t.Kind == TrackKind.Video).ToList();
        // Prefer a track above any track with picture at this range, so the title sits on top.
        var highestUsed = videoTracks.FindLastIndex(t => t.Clips.Any(c => c.Start < start + length && start < c.End));
        var free = videoTracks.Skip(highestUsed + 1).FirstOrDefault(t => !t.Locked && t.Clips.All(c => c.End <= start || c.Start >= start + length));
        if (free is null)
        {
            if (!Run("Add video track", new AddTrack(seq.Id, TrackKind.Video))) return;
            free = _session.Project.ActiveSequence.Tracks.Last(t => t.Kind == TrackKind.Video);
        }
        var r = _session.Engine.Execute("Add title", new AddTitle(seq.Id, free.Id, start, length, TitleContent.Default with { Text = "Your title" }));
        if (!r.Success) { ShowError($"Add title failed: {r.ErrorSummary}"); return; }
        ShowStatus("Title added. Edit its text and style in the Inspector.");
        _timeline.Select(r.CreatedIds[0]);
    }

    /// <summary>Removes media from the project; when clips use it, asks and removes those clips too (one undo step).</summary>
    internal async Task RemoveMediaAsync(string mediaId)
    {
        var project = _session.Project;
        if (project.FindMedia(mediaId) is not { } media) return;
        var seen = new HashSet<string>();
        var clips = project.Sequences.SelectMany(s => s.Tracks).SelectMany(t => t.Clips).Where(c => c.MediaId == mediaId && (c.LinkId is null || seen.Add(c.LinkId))).ToList();
        if (clips.Count > 0)
        {
            var answer = AutoConfirmRemove ? "Remove media and clips" : await Dialogs.AskAsync(Owner, "Media is in use",
                $"\"{media.Name}\" is used by {clips.Count} clip(s) on the timeline. Remove it and those clips? (The file on disk is not touched.)", "Remove media and clips", "Cancel");
            if (answer != "Remove media and clips") return;
        }
        StopPlayback();
        Run($"Remove {media.Name}", [.. clips.Select(c => (EditCommand)new DeleteClip(c.Id)), new RemoveMedia(mediaId)]);
    }

    internal static bool AutoConfirmRemove { get; set; }

    /// <summary>Adds a decorative frame (vector shape) over everything at the playhead, in one undo step.</summary>
    internal void AddFrame(string frameId)
    {
        if (Core.Effects.ShapeFrames.Find(frameId) is not { } frame) return;
        var seq = _session.Project.ActiveSequence;
        AddShapeClip(Core.Effects.ShapeFrames.ContentFor(frame, seq.Width, seq.Height), frame.Label, CommandDefaults.StillSeconds);
    }

    /// <summary>Turns the monitor's pen tool on: click points on the picture, close on the first point or press Enter.</summary>
    internal void StartPen()
    {
        StopPlayback();
        _viewer.MaskOverlay.PenMode = true;
        ShowStatus("Pen: click points in the monitor. Click the first point to close a filled shape, Enter for an open line, Esc to cancel.");
    }

    private void AddPenShape(IReadOnlyList<(double X, double Y)> points, bool closed)
    {
        var content = TitleContent.Default with
        {
            Text = "",
            ShapePath = Core.Effects.ShapeFrames.PenPath(points, closed),
            ShapeFilled = closed,
            Color = "#FFE8C547",
            OutlineWidth = closed ? 0 : 8,
            OutlineColor = "#FFFFFFFF",
            ShadowOpacity = 30,
        };
        AddShapeClip(content, "Pen shape", CommandDefaults.StillSeconds);
    }

    /// <summary>Places a shape on the first free video track above the picture at the playhead, positioned where it was drawn.</summary>
    internal void AddShapeClip(TitleContent content, string label, double seconds)
    {
        StopPlayback();
        var seq = _session.Project.ActiveSequence;
        var start = _timeline.Playhead;
        var length = Math.Max(2, (long)Math.Round(seconds * seq.FrameRate.ToDouble()));
        var key = $"shape-{Guid.NewGuid():N}";
        EditResult Exec(params EditCommand[] c) => _session.Engine.Execute(new EditRequest { Label = $"Add {label}", Commands = c, MergeKey = key });
        var videoTracks = seq.Tracks.Where(t => t.Kind == TrackKind.Video).ToList();
        var highestUsed = videoTracks.FindLastIndex(t => t.Clips.Any(c => c.Start < start + length && start < c.End));
        var free = videoTracks.Skip(highestUsed + 1).FirstOrDefault(t => !t.Locked && t.Clips.All(c => c.End <= start || c.Start >= start + length));
        var added = false;
        if (free is null)
        {
            if (!Exec(new AddTrack(seq.Id, TrackKind.Video)).Success) { ShowError("Could not add a track for the shape."); return; }
            added = true;
            free = _session.Project.ActiveSequence.Tracks.Last(t => t.Kind == TrackKind.Video);
        }
        (double X, double Y, double W, double H) b;
        try { b = Media.Compose.TitleRenderer.ShapeBounds(content.ShapePath!); }
        catch (Media.Render.RenderException ex) { if (added) _session.Engine.Undo(); ShowError(ex.Message); return; }
        var r = Exec(new AddTitle(seq.Id, free.Id, start, length, content));
        if (!r.Success) { if (added) _session.Engine.Undo(); ShowError($"{label} failed: {r.ErrorSummary}"); return; }
        var id = r.CreatedIds[0];
        // The shape layer is centred like a title; offset it so it sits exactly where it was drawn.
        var dx = Math.Round(b.X + b.W / 2 - seq.Width / 2.0, 2);
        var dy = Math.Round(b.Y + b.H / 2 - seq.Height / 2.0, 2);
        var cmds = new List<EditCommand>();
        if (dx != 0) cmds.Add(new SetParam(id, "transform.positionX", dx));
        if (dy != 0) cmds.Add(new SetParam(id, "transform.positionY", dy));
        if (cmds.Count > 0) Exec([.. cmds]);
        _timeline.Select(id);
        ShowStatus($"{label} added on {free.Name}. Change its colours and line in Effect Controls; move or scale it in the monitor.");
    }

    /// <summary>Adds a ready-made title (style, position, entrance animation) at the playhead, in one undo step.</summary>
    internal void AddTitleTemplate(string templateId)
    {
        StopPlayback();
        if (Core.Effects.TitleTemplates.Find(templateId) is not { } tpl) return;
        var seq = _session.Project.ActiveSequence;
        var start = _timeline.Playhead;
        var length = Math.Max(2, (long)Math.Round(tpl.Seconds * seq.FrameRate.ToDouble()));
        var key = $"title-{Guid.NewGuid():N}";
        EditResult Exec(params EditCommand[] c) => _session.Engine.Execute(new EditRequest { Label = $"Title: {tpl.Label}", Commands = c, MergeKey = key });
        var videoTracks = seq.Tracks.Where(t => t.Kind == TrackKind.Video).ToList();
        var highestUsed = videoTracks.FindLastIndex(t => t.Clips.Any(c => c.Start < start + length && start < c.End));
        var free = videoTracks.Skip(highestUsed + 1).FirstOrDefault(t => !t.Locked && t.Clips.All(c => c.End <= start || c.Start >= start + length));
        var steps = 0;
        if (free is null)
        {
            if (!Exec(new AddTrack(seq.Id, TrackKind.Video)).Success) { ShowError("Could not add a track for the title."); return; }
            steps++;
            free = _session.Project.ActiveSequence.Tracks.Last(t => t.Kind == TrackKind.Video);
        }
        var r = Exec(new AddTitle(seq.Id, free.Id, start, length, tpl.Content));
        if (!r.Success) { if (steps > 0) _session.Engine.Undo(); ShowError($"Title failed: {r.ErrorSummary}"); return; }
        var id = r.CreatedIds[0];
        var cmds = new List<EditCommand>();
        if (tpl.OffsetX != 0) cmds.Add(new SetParam(id, "transform.positionX", Math.Round(tpl.OffsetX * seq.Width)));
        if (tpl.OffsetY != 0) cmds.Add(new SetParam(id, "transform.positionY", Math.Round(tpl.OffsetY * seq.Height)));
        if (cmds.Count > 0) Exec([.. cmds]);
        if (tpl.Animation is { } anim && _session.Project.ActiveSequence.FindClip(id)?.Clip is { } placed)
            Exec([.. Core.Effects.AnimationPresets.Build(placed, anim, seq.Width, seq.Height, seq.FrameRate)]);
        _timeline.Select(id);
        ShowStatus($"{tpl.Label} added. Edit the text in Effect Controls › Text; drag it in the monitor to move it.");
    }

    /// <summary>Cross dissolve (1 s) at the edit point of the selected clip nearest the playhead.</summary>
    internal void AddDefaultTransition()
    {
        var seq = _session.Project.ActiveSequence;
        if (_timeline.SelectedClipId is not { } id || seq.FindClip(id) is not { } hit || hit.Track.Kind != TrackKind.Video)
        {
            ShowError("Select a video clip or title first.");
            return;
        }
        var edge = Math.Abs(_timeline.Playhead - hit.Clip.Start) <= Math.Abs(_timeline.Playhead - hit.Clip.End) ? ClipEdge.Start : ClipEdge.End;
        Run("Add cross dissolve", new AddTransition(id, edge, "cross_dissolve", Math.Max(1, seq.FrameRate.Round())));
    }

    /// <summary>Deletes every selected clip (linked partners included) in one undo step; ripple goes right to left.</summary>
    internal void DeleteSelected(bool ripple)
    {
        var seq = _session.Project.ActiveSequence;
        var ids = _timeline.SelectedClipIds.Where(id => seq.FindClip(id) is not null).ToList();
        if (ids.Count == 0) { ShowError("Select a clip first."); return; }
        // Linked partners are deleted with their clip, so keep one id per link group.
        var seen = new HashSet<string>();
        var roots = ids.Select(id => seq.FindClip(id)!.Value.Clip).Where(c => c.LinkId is null || seen.Add(c.LinkId)).OrderByDescending(c => c.Start).ToList();
        var label = ripple ? "Ripple delete" : roots.Count > 1 ? $"Delete {roots.Count} clips" : "Delete clip";
        Run(label, [.. roots.Select(c => (EditCommand)new DeleteClip(c.Id, ripple))]);
    }

    /// <summary>
    /// Copies snapshots of the selected clips (with link partners, effects and keyframes) to the editor clipboard,
    /// which every project tab shares. Nothing is put on the system clipboard.
    /// </summary>
    internal void CopySelected()
    {
        var copied = EditClipboard.Snapshot(_session.Project, _session.Project.ActiveSequence, _timeline.SelectedClipIds);
        if (copied.Clips.Count == 0) { ShowError("Select clips to copy first."); return; }
        EditClipboard.Clips = copied;
        ShowStatus($"Copied {copied.Clips.Count} clip{(copied.Clips.Count == 1 ? "" : "s")}. Ctrl+V pastes at the playhead, in this or any other project tab.");
    }

    internal void PasteAtPlayhead() => Paste(_timeline.Playhead);

    private void Paste(long at)
    {
        StopPlayback();
        if (EditClipboard.Clips is not { } copied) { ShowError("Nothing copied yet. Select clips and press Ctrl+C."); return; }
        var n = copied.Clips.Count;
        var r = _session.Engine.Execute($"Paste {n} clip{(n == 1 ? "" : "s")}", [.. EditClipboard.PasteCommands(copied, _session.Project, at)]);
        if (!r.Success) { ShowError($"Paste failed: {r.ErrorSummary} Move the playhead to free space."); return; }
        var seq = _session.Project.ActiveSequence;
        var pasted = r.CreatedIds.Where(id => seq.FindClip(id) is not null).ToList();
        ShowStatus($"Pasted {pasted.Count} clip(s) at frame {at}.");
        _timeline.SelectMany(pasted);
    }

    /// <summary>Copies the selection and pastes it straight after its last clip.</summary>
    internal void DuplicateSelected()
    {
        var seq = _session.Project.ActiveSequence;
        var clips = _timeline.SelectedClipIds.Select(id => seq.FindClip(id)?.Clip).OfType<Clip>().ToList();
        if (clips.Count == 0) { ShowError("Select clips to duplicate first."); return; }
        EditClipboard.Clips = EditClipboard.Snapshot(_session.Project, seq, clips.Select(c => c.Id));
        Paste(clips.Max(c => c.End));
    }

    private ScriptWindow? _script;
    internal ScriptWindow? ScriptEditor => _script;

    /// <summary>Opens (or brings forward) this project's script editor.</summary>
    internal Task OpenScriptAsync()
    {
        StopPlayback();
        if (_script is { IsVisible: true }) { _script.Activate(); return Task.CompletedTask; }
        _script = new ScriptWindow(_session);
        _script.Applied += ids =>
        {
            ShowStatus($"Script applied ({ids.Count} new clip(s)). Ctrl+Z undoes the whole script.");
            var seq = _session.Project.ActiveSequence;
            var clips = ids.Where(id => seq.FindClip(id) is not null).ToList();
            if (clips.Count > 0) _timeline.SelectMany(clips);
            if (seq.Duration * _timeline.PixelsPerFrame > _timeline.Bounds.Width) _timeline.ZoomToFit();
        };
        _script.Closed += (_, _) => _script = null;
        _script.Show(Owner);
        return Task.CompletedTask;
    }

    /// <summary>Hovering an effect card: the monitor shows the selected clip with that effect added (example settings).</summary>
    private void PreviewEffect(string? type)
    {
        if (type is null || IsPlaying) { if (_viewer.IsPreviewing) _viewer.PreviewWith(null); return; }
        var seq = _session.Project.ActiveSequence;
        // Preview on the selected clip; with nothing selected, on the top video clip (not a title) under the playhead.
        var id = _timeline.SelectedClipId ?? seq.Tracks.Where(t => t.Kind == TrackKind.Video).Reverse().SelectMany(t => t.Clips).FirstOrDefault(c => !c.IsTitle && _timeline.Playhead >= c.Start && _timeline.Playhead < c.End)?.Id;
        if (id is null || seq.FindClip(id) is not { Track.Kind: TrackKind.Video } hit) return;
        var demo = Controls.EffectPreviews.Demo(type);
        var label = Core.Effects.EffectCatalog.Find(type)?.Label ?? type;
        _viewer.PreviewWith(p =>
        {
            var s = p.ActiveSequence;
            if (s.FindClip(id) is not { } h) return p;
            var t = s.Tracks.First(x => x.Id == h.Track.Id);
            var updated = t with { Clips = t.Clips.Replace(h.Clip, h.Clip with { Effects = h.Clip.Effects.Add(demo) }) };
            return p with { Sequences = p.Sequences.Replace(s, s with { Tracks = s.Tracks.Replace(t, updated) }) };
        }, $"{label} on {(hit.Clip.IsTitle ? "title" : _session.Project.FindMedia(hit.Clip.MediaId)?.Name)}");
    }

    /// <summary>
    /// Freeze frame: the picture at the red playhead is saved as a still image (next to the project, in "Freeze frames")
    /// and inserted there for <paramref name="seconds"/>; everything from the playhead on moves later by that much.
    /// The still gets the clip's effects. One undo step.
    /// </summary>
    internal async Task FreezeFrameAsync(double seconds = 3)
    {
        StopPlayback();
        var seq = _session.Project.ActiveSequence;
        var at = _timeline.Playhead;
        var hit = _timeline.SelectedClipId is { } sel && seq.FindClip(sel) is { Track.Kind: TrackKind.Video } s && at >= s.Clip.Start && at < s.Clip.End ? s
            : seq.Tracks.Where(t => t.Kind == TrackKind.Video && !t.Muted).Reverse().SelectMany(t => t.Clips.Select(c => (Track: t, Clip: c)))
                .Where(x => !x.Clip.IsTitle && at >= x.Clip.Start && at < x.Clip.End).Select(x => ((Track Track, Clip Clip)?)x).FirstOrDefault();
        if (hit is not { } h || h.Clip.IsTitle || _session.Project.FindMedia(h.Clip.MediaId) is not { HasVideo: true } media)
        {
            ShowError("Put the red playhead over a video clip to freeze its frame.");
            return;
        }
        var length = Math.Max(1, (long)Math.Round(seconds * seq.FrameRate.ToDouble()));
        var folder = _session.ProjectPath is { } pp ? Path.Combine(Path.GetDirectoryName(pp)!, "Freeze frames")
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Adenvo Frame", "Freeze frames");
        string still;
        try
        {
            Directory.CreateDirectory(folder);
            var size = Media.Compose.FitSize.For(media, seq.Width, seq.Height);
            var rgba = await Media.Compose.ClipDecoder.FrameAsync(_session.Tools, media, seq, h.Clip, at, size, CancellationToken.None);
            var sourceFrame = h.Clip.SourceFrameAt(at - h.Clip.Start);
            still = Path.Combine(folder, $"{Path.GetFileNameWithoutExtension(media.Name)} - frame {sourceFrame}.png");
            for (var n = 2; File.Exists(still); n++) still = Path.Combine(folder, $"{Path.GetFileNameWithoutExtension(media.Name)} - frame {sourceFrame} ({n}).png");
            await Task.Run(() =>
            {
                var info = new SkiaSharp.SKImageInfo(size.Width, size.Height, SkiaSharp.SKColorType.Rgba8888, SkiaSharp.SKAlphaType.Unpremul);
                var pin = System.Runtime.InteropServices.GCHandle.Alloc(rgba, System.Runtime.InteropServices.GCHandleType.Pinned);
                try
                {
                    using var pixmap = new SkiaSharp.SKPixmap(info, pin.AddrOfPinnedObject(), info.RowBytes);
                    using var data = pixmap.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
                    using var file = File.Create(still);
                    data.SaveTo(file);
                }
                finally { pin.Free(); }
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Media.Render.RenderException or Media.Render.MediaOfflineException)
        {
            ShowError($"Freeze frame failed: {ex.Message}");
            return;
        }
        MediaAsset asset;
        try { asset = await Task.Run(() => _session.Probe.ProbeAsync(still)); }
        catch (MediaRejectedException ex) { ShowError($"Freeze frame failed: {ex.Message}"); return; }
        asset = asset with { Name = Path.GetFileName(still) };

        var key = $"freeze-{Guid.NewGuid():N}";
        var steps = 0;
        bool Step(params EditCommand[] cmds)
        {
            var r = _session.Engine.Execute(new EditRequest { Label = "Freeze frame", Commands = cmds, MergeKey = key });
            if (r.Success) { steps++; return true; }
            if (steps > 0) _session.Engine.Undo();
            ShowError($"Freeze frame failed: {r.ErrorSummary}");
            return false;
        }
        if (!Step(new AddMedia(asset))) return;
        if (at > h.Clip.Start && !Step(new SplitClip(h.Clip.Id, at))) return;
        var later = _session.Project.ActiveSequence.Tracks.Where(t => !t.Locked).SelectMany(t => t.Clips).Where(c => c.Start >= at).Select(c => c.Id).ToList();
        if (later.Count > 0 && !Step(new MoveClips(later, length))) return;
        var place = new PlaceMedia(seq.Id, asset.Id, at, h.Track.Id, null, 0, length);
        var placedResult = _session.Engine.Execute(new EditRequest { Label = "Freeze frame", Commands = [place], MergeKey = key });
        if (!placedResult.Success) { if (steps > 0) _session.Engine.Undo(); ShowError($"Freeze frame failed: {placedResult.ErrorSummary}"); return; }
        var frozen = placedResult.CreatedIds.First(id => _session.Project.ActiveSequence.FindClip(id) is not null);
        // The still looks like the frame did: same effects and the transform as it was at that moment.
        var rel = at - h.Clip.Start;
        var cmds = new List<EditCommand>();
        if (h.Clip.Effects.Count > 0) cmds.Add(new PasteEffects(frozen, h.Clip.Effects));
        foreach (var name in ClipTransform.Names)
        {
            var v = h.Clip.Transform.Get(name).At(rel);
            if (Math.Abs(v - ClipTransform.Identity.Get(name).Value) > 1e-9) cmds.Add(new SetParam(frozen, $"transform.{name}", v));
        }
        if (cmds.Count > 0 && !Step([.. cmds])) return;
        _timeline.Select(frozen);
        ShowStatus($"Freeze frame: {seconds:0.#} s still inserted at the playhead (saved as {Path.GetFileName(still)}). Ctrl+Z undoes it.");
    }

    /// <summary>Adds a transition (1 s, centred) where the clip <paramref name="leftClipId"/> meets the next one.</summary>
    internal void AddTransitionAtCut(string leftClipId, string type)
    {
        StopPlayback();
        var label = Core.Effects.TransitionCatalog.Find(type)?.Label ?? type;
        if (Run($"Add {label}", new AddTransition(leftClipId, ClipEdge.End, type, Math.Max(1, _session.Project.ActiveSequence.FrameRate.Round()))))
            ShowStatus($"{label} added at the cut. Select it in Effect Controls › Transitions to change length or alignment.");
    }

    /// <summary>
    /// Moves the selected video clips one video track up (+1, in front) or down (−1, behind). Upper tracks are drawn on
    /// top, so this is the layer order. A new track is added when there is none above.
    /// </summary>
    internal void Reorder(int direction)
    {
        StopPlayback();
        var seq = _session.Project.ActiveSequence;
        var clips = _timeline.SelectedClipIds.Select(id => seq.FindClip(id)).OfType<(Track Track, Clip Clip)>().Where(h => h.Track.Kind == TrackKind.Video).ToList();
        if (clips.Count == 0) { ShowError("Select a video clip or title to change its layer order."); return; }
        var key = $"order-{Guid.NewGuid():N}";
        var steps = 0;
        foreach (var (track, clip) in clips.OrderByDescending(h => direction > 0 ? IndexOf(h.Track) : -IndexOf(h.Track)))
        {
            var videos = _session.Project.ActiveSequence.Tracks.Where(t => t.Kind == TrackKind.Video).ToList();
            var index = videos.FindIndex(t => t.Id == track.Id) + direction;
            if (index < 0) { ShowError("The clip is already on the lowest video track (V1)."); continue; }
            if (index >= videos.Count)
            {
                var add = _session.Engine.Execute(new EditRequest { Label = direction > 0 ? "Bring forward" : "Send backward", Commands = [new AddTrack(seq.Id, TrackKind.Video)], MergeKey = key });
                if (!add.Success) { ShowError(add.ErrorSummary); return; }
                steps++;
                videos = _session.Project.ActiveSequence.Tracks.Where(t => t.Kind == TrackKind.Video).ToList();
            }
            var current = _session.Project.ActiveSequence.FindClip(clip.Id)!.Value.Clip;
            var r = _session.Engine.Execute(new EditRequest { Label = direction > 0 ? "Bring forward" : "Send backward", Commands = [new MoveClip(clip.Id, current.Start, videos[index].Id)], MergeKey = key });
            if (!r.Success)
            {
                if (steps > 0) _session.Engine.Undo();
                ShowError($"{(direction > 0 ? "Bring forward" : "Send backward")} failed: {r.ErrorSummary} The track {(direction > 0 ? "above" : "below")} is busy at that time.");
                return;
            }
            steps++;
        }
        if (steps > 0) ShowStatus(direction > 0 ? "Brought forward: the clip is now drawn above the clips under it." : "Sent backward: clips on higher tracks now cover it.");
        int IndexOf(Track t) => seq.Tracks.Where(x => x.Kind == TrackKind.Video).ToList().FindIndex(x => x.Id == t.Id);
    }

    /// <summary>Files dropped from Explorer onto the timeline: imported (if new) and placed one after another from the drop point.</summary>
    internal async Task ImportAndPlaceAsync(IReadOnlyList<string> paths, long frame, Track? track)
    {
        StopPlayback();
        var projects = paths.Where(ProjectSchema.IsProjectFile).ToList();
        if (projects.Count > 0) ShowError("Project files open from File › Open (or drop them on the window title area).");
        var media = paths.Except(projects).ToList();
        if (media.Count == 0) return;
        var known = _session.Project.Media.ToDictionary(m => Path.GetFullPath(m.Path), m => m.Id, StringComparer.OrdinalIgnoreCase);
        await ImportPathsAsync(media.Where(p => !known.ContainsKey(Path.GetFullPath(p))).ToList());
        var at = frame;
        foreach (var path in media)
        {
            var asset = _session.Project.Media.FirstOrDefault(m => string.Equals(Path.GetFullPath(m.Path), Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase));
            if (asset is null) continue; // rejected by import (reported there)
            PlaceAt(asset.Id, at, track);
            var placed = _session.Project.ActiveSequence.Tracks.SelectMany(t => t.Clips).Where(c => c.MediaId == asset.Id && c.Start == at).ToList();
            if (placed.Count > 0) at = placed.Max(c => c.End);
        }
    }

    /// <summary>Applies a one-click animation preset to every selected video clip or title, in one undo step.</summary>
    internal void ApplyAnimation(string presetId)
    {
        StopPlayback();
        var preset = Core.Effects.AnimationPresets.Find(presetId);
        var seq = _session.Project.ActiveSequence;
        var clips = _timeline.SelectedClipIds.Select(id => seq.FindClip(id)).Where(h => h is { } x && x.Track.Kind == TrackKind.Video).Select(h => h!.Value.Clip).ToList();
        if (preset is null || clips.Count == 0) { ShowError("Select a video clip or title to animate."); return; }
        var commands = new List<EditCommand>();
        try
        {
            foreach (var c in clips) commands.AddRange(Core.Effects.AnimationPresets.Build(c, presetId, seq.Width, seq.Height, seq.FrameRate));
        }
        catch (ArgumentException ex) { ShowError(ex.Message); return; }
        if (Run($"Animate: {preset.Label}", [.. commands]))
            ShowStatus($"{preset.Label} applied to {clips.Count} clip(s). The keyframes are in Effect Controls › Transform; drag them or change easing there.");
        _inspector.Rebuild();
    }

    /// <summary>Copies the selected clip's effect stack (all effects, values and keyframes).</summary>
    internal void CopyEffects()
    {
        var seq = _session.Project.ActiveSequence;
        if (_timeline.SelectedClipId is not { } id || seq.FindClip(id) is not { } hit || hit.Clip.Effects.Count == 0)
        {
            ShowError("Select a clip that has effects to copy them.");
            return;
        }
        EditClipboard.Effects = hit.Clip.Effects;
        EditClipboard.EffectsSource = hit.Clip.IsTitle ? "title" : _session.Project.FindMedia(hit.Clip.MediaId)?.Name;
        ShowStatus($"Copied {hit.Clip.Effects.Count} effect(s). Select other clips (any tab) and use Paste effects (Ctrl+Alt+V).");
    }

    /// <summary>Appends the copied effects to every selected video clip, in one undo step.</summary>
    internal void PasteEffects()
    {
        if (EditClipboard.Effects is not { Count: > 0 } effects) { ShowError("No effects copied. Select a clip and use Copy effects (Ctrl+Alt+C)."); return; }
        var seq = _session.Project.ActiveSequence;
        var targets = _timeline.SelectedClipIds.Where(id => seq.FindClip(id) is { } h && h.Track.Kind == TrackKind.Video).ToList();
        if (targets.Count == 0) { ShowError("Select the video clips to paste the effects onto."); return; }
        Run($"Paste {effects.Count} effect(s) onto {targets.Count} clip(s)", [.. targets.Select(t => (EditCommand)new PasteEffects(t, effects))]);
    }

    /// <summary>Editor-specific palette entries: effects, transitions, panels and tools.</summary>
    internal IEnumerable<PaletteCommand> PaletteCommands()
    {
        foreach (var def in Core.Effects.EffectCatalog.All)
            yield return new PaletteCommand("Effect", $"Apply {def.Label} to selected clip", null, () => ApplyToSelected(clip => new AddEffect(clip, def.Type), $"Add {def.Label}"));
        foreach (var def in Core.Effects.TransitionCatalog.All)
            yield return new PaletteCommand("Transition", $"Apply {def.Label} at nearest edit", null, () => ApplyToSelected(clip =>
            {
                var c = _session.Project.ActiveSequence.FindClip(clip)!.Value.Clip;
                var edge = Math.Abs(_timeline.Playhead - c.Start) <= Math.Abs(_timeline.Playhead - c.End) ? ClipEdge.Start : ClipEdge.End;
                return new AddTransition(clip, edge, def.Type, Math.Max(1, _session.Project.ActiveSequence.FrameRate.Round()));
            }, $"Add {def.Label}"));
        foreach (var preset in Core.Effects.AnimationPresets.All)
            yield return new PaletteCommand("Animate", $"{preset.Label} (selected clips)", null, () => ApplyAnimation(preset.Id));
        yield return new PaletteCommand("Panel", "Show Color tab", null, () => ShowRightTab("Color"));
        yield return new PaletteCommand("Panel", "Show Effect Controls", null, () => ShowRightTab("Effect Controls"));
        yield return new PaletteCommand("Edit", "Freeze frame at playhead (3 s)", "Shift+F", () => _ = FreezeFrameAsync());
        yield return new PaletteCommand("Order", "Bring clip forward (track above)", "Ctrl+]", () => Reorder(+1));
        yield return new PaletteCommand("Order", "Send clip backward (track below)", "Ctrl+[", () => Reorder(-1));
        yield return new PaletteCommand("Effect", "Copy effects of selected clip", "Ctrl+Alt+C", CopyEffects);
        yield return new PaletteCommand("Effect", "Paste effects onto selected clips", "Ctrl+Alt+V", PasteEffects);
        yield return new PaletteCommand("Script", "Open script editor", "Ctrl+Shift+R", () => _ = OpenScriptAsync());
        foreach (var tab in new[] { "Project", "Effects", "Sounds" })
            yield return new PaletteCommand("Panel", $"Show {tab} panel", null, () => ShowLeftTab(tab));
        yield return new PaletteCommand("Tool", "Selection tool", "V", () => SetTool(TimelineControl.EditTool.Select));
        yield return new PaletteCommand("Tool", "Razor tool", "C", () => SetTool(TimelineControl.EditTool.Razor));
        yield return new PaletteCommand("Playback", "Play / pause", "Space", TogglePlayback);
        yield return new PaletteCommand("Playback", "Go to start", "Home", () => Step(long.MinValue));
        yield return new PaletteCommand("Playback", "Go to end", "End", () => Step(long.MaxValue));
        foreach (var ws in new[] { "Editing", "Effects" })
            yield return new PaletteCommand("Workspace", ws, null, () => SetWorkspace(ws));
    }

    internal ContextMenu? LastContextMenu { get; private set; }

    /// <summary>Right-click menu on the timeline: clip actions on a clip, paste/title on empty space.</summary>
    private void ShowTimelineMenu(string? clipId, long frame, string? cutLeftClipId = null)
    {
        var menu = new ContextMenu();
        MenuItem Item(string header, string? gesture, Action run, bool enabled = true)
        {
            var mi = new MenuItem { Header = header, IsEnabled = enabled };
            if (gesture is not null) mi.InputGesture = KeyGesture.Parse(gesture);
            mi.Click += (_, _) => run();
            menu.Items.Add(mi);
            return mi;
        }
        var seq = _session.Project.ActiveSequence;
        var pasteEnabled = EditClipboard.Clips is not null;
        if (cutLeftClipId is not null)
        {
            // Right-click on an edit point: transitions between the two clips.
            var cut = new MenuItem { Header = "Transition at this cut" };
            foreach (var def in Core.Effects.TransitionCatalog.All)
            {
                var mi = new MenuItem { Header = def.Label };
                ToolTip.SetTip(mi, def.Description);
                mi.Click += (_, _) => AddTransitionAtCut(cutLeftClipId, def.Type);
                cut.Items.Add(mi);
            }
            menu.Items.Add(cut);
            menu.Items.Add(new Separator());
        }
        if (clipId is not null && seq.FindClip(clipId) is { } hit)
        {
            var many = _timeline.SelectedClipIds.Count > 1;
            Item("Split at playhead (red line)", "S", SplitAtPlayhead, _timeline.Playhead > hit.Clip.Start && _timeline.Playhead < hit.Clip.End);
            Item("Split here (where you clicked)", null, () => Run("Split", new SplitClip(hit.Clip.Id, frame)), frame > hit.Clip.Start && frame < hit.Clip.End);
            if (hit.Track.Kind == TrackKind.Video && !hit.Clip.IsTitle) Item("Freeze frame at playhead (3 s)", "Shift+F", () => _ = FreezeFrameAsync());
            menu.Items.Add(new Separator());
            Item(many ? $"Copy {_timeline.SelectedClipIds.Count} clips" : "Copy", "Ctrl+C", CopySelected);
            Item("Paste at playhead", "Ctrl+V", PasteAtPlayhead, pasteEnabled);
            Item("Duplicate", "Ctrl+Shift+D", DuplicateSelected);
            menu.Items.Add(new Separator());
            Item(many ? "Delete clips" : "Delete", "Delete", () => DeleteSelected(false));
            Item("Ripple delete", "Shift+Delete", () => DeleteSelected(true));
            if (!hit.Clip.IsTitle && _session.Project.FindMedia(hit.Clip.MediaId) is { IsStill: false })
            {
                var speed = new MenuItem { Header = $"Speed ({hit.Clip.Speed:0.##}×)" };
                foreach (var pct in new[] { 25, 50, 75, 100, 125, 150, 200, 300, 400 })
                {
                    var mi = new MenuItem { Header = pct == 100 ? "1× (normal)" : pct < 100 ? $"{pct / 100.0:0.##}× (slow motion)" : $"{pct / 100.0:0.##}× (faster)", FontWeight = Math.Abs(hit.Clip.Speed * 100 - pct) < 0.5 ? FontWeight.SemiBold : FontWeight.Normal };
                    mi.Click += (_, _) => Run($"Speed {pct / 100.0:0.##}×", new SetClipSpeed(hit.Clip.Id, pct / 100.0));
                    speed.Items.Add(mi);
                }
                menu.Items.Add(speed);
            }
            menu.Items.Add(new Separator());
            if (hit.Track.Kind == TrackKind.Video)
            {
                Item("Bring forward (to the track above)", "Ctrl+OemCloseBrackets", () => Reorder(+1));
                Item("Send backward (to the track below)", "Ctrl+OemOpenBrackets", () => Reorder(-1));
                Item("Fit to frame", null, () => { _viewer.SetSelection(hit.Clip.Id); _viewer.FitSelected(false); });
                Item("Fill frame", null, () => { _viewer.SetSelection(hit.Clip.Id); _viewer.FitSelected(true); });
                menu.Items.Add(new Separator());
            }
            Item("Group", "Ctrl+G", () => GroupSelected(true), many);
            Item("Ungroup", "Ctrl+Shift+G", () => GroupSelected(false), hit.Clip.LinkId is not null);
            if (hit.Track.Kind == TrackKind.Video)
            {
                menu.Items.Add(new Separator());
                Item("Add cross dissolve at nearest edge", "Ctrl+D", AddDefaultTransition);
                Item("Copy effects", "Ctrl+Alt+C", CopyEffects, hit.Clip.Effects.Count > 0);
                Item("Paste effects", "Ctrl+Alt+V", PasteEffects, EditClipboard.Effects is { Count: > 0 });
                var animate = new MenuItem { Header = "Animate" };
                foreach (var group in Core.Effects.AnimationPresets.All.GroupBy(a => a.Group))
                {
                    if (animate.Items.Count > 0) animate.Items.Add(new Separator());
                    foreach (var preset in group)
                    {
                        var mi = new MenuItem { Header = preset.Label };
                        ToolTip.SetTip(mi, preset.Description);
                        mi.Click += (_, _) => ApplyAnimation(preset.Id);
                        animate.Items.Add(mi);
                    }
                }
                menu.Items.Add(animate);
                var effects = new MenuItem { Header = "Add effect" };
                foreach (var group in Core.Effects.EffectCatalog.All.GroupBy(d => d.Category))
                {
                    var cat = new MenuItem { Header = group.Key };
                    foreach (var def in group)
                    {
                        var mi = new MenuItem { Header = def.Label };
                        mi.Click += (_, _) => Run($"Add {def.Label}", new AddEffect(hit.Clip.Id, def.Type));
                        cat.Items.Add(mi);
                    }
                    effects.Items.Add(cat);
                }
                menu.Items.Add(effects);
            }
        }
        else
        {
            Item("Paste here", "Ctrl+V", () => Paste(frame), pasteEnabled);
            Item("Add title here", "Ctrl+T", () => { _timeline.SetPlayhead(frame); AddTitleAtPlayhead(); });
            menu.Items.Add(new Separator());
            Item("Select all clips", "Ctrl+A", SelectAll);
            Item("Zoom to fit", "Shift+Z", _timeline.ZoomToFit);
        }
        LastContextMenu = menu;
        menu.Open(_timeline);
    }

    internal void SelectAll() => _timeline.SelectMany(_session.Project.ActiveSequence.Tracks.SelectMany(t => t.Clips).Select(c => c.Id));

    internal void GroupSelected(bool group)
    {
        var ids = _timeline.SelectedClipIds.ToList();
        if (group && ids.Count < 2) { ShowError("Select two or more clips to group (Ctrl+Click or drag a box)."); return; }
        if (ids.Count == 0) { ShowError("Select clips first."); return; }
        Run(group ? $"Group {ids.Count} clips" : "Ungroup clips", group ? new LinkClips(ids) : new UnlinkClips(ids));
    }

    private void BuildTools()
    {
        Avalonia.Controls.Primitives.ToggleButton Tool(TimelineControl.EditTool tool, Geometry icon, string tip)
        {
            var b = new Avalonia.Controls.Primitives.ToggleButton { Content = Icons.Of(icon, 15), Width = 32, Height = 26, Padding = new Thickness(0), HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center, IsChecked = tool == _timeline.Tool };
            ToolTip.SetTip(b, tip);
            b.Click += (_, _) => SetTool(tool);
            _toolButtons[tool] = b;
            _tools.Children.Add(b);
            return b;
        }
        Tool(TimelineControl.EditTool.Select, Icons.Pointer, "Selection tool (V): select, move and trim clips");
        Tool(TimelineControl.EditTool.Razor, Icons.Scissors, "Razor tool (C): click a clip to cut it there (snaps to the red playhead)");
        Tool(TimelineControl.EditTool.RateStretch, Icons.RateStretch, "Rate Stretch tool (R): drag a clip to make it longer (slow motion) or shorter (faster)");
        var title = new Button { Content = Icons.Of(Icons.Text, 15), Width = 32, Height = 26, Padding = new Thickness(0), HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center, Background = Brushes.Transparent };
        ToolTip.SetTip(title, "Add a title at the playhead (Ctrl+T)");
        title.Click += (_, _) => AddTitleAtPlayhead();
        _tools.Children.Add(title);
    }

    internal void SetTool(TimelineControl.EditTool tool)
    {
        _timeline.Tool = tool;
        foreach (var (t, b) in _toolButtons) b.IsChecked = t == tool;
        ShowStatus(tool switch
        {
            TimelineControl.EditTool.Razor => "Razor: click a clip to cut it. Press V for the selection tool.",
            TimelineControl.EditTool.RateStretch => "Rate Stretch: drag a clip's end to change its speed (the same footage fills the new length). V returns to selection.",
            _ => "Selection tool.",
        });
    }

    /// <summary>Right-click on a track header: rename, add, delete, solo, hide/mute, lock.</summary>
    private void ShowTrackMenu(Track track)
    {
        var menu = new ContextMenu();
        void Item(string header, Action run, bool enabled = true)
        {
            var mi = new MenuItem { Header = header, IsEnabled = enabled };
            mi.Click += (_, _) => run();
            menu.Items.Add(mi);
        }
        var seq = _session.Project.ActiveSequence;
        Item("Rename track…", async () =>
        {
            var name = await Dialogs.PromptAsync(Owner, "Rename track", "Track name:", track.Name);
            if (name is not null && name.Trim() != track.Name) Run("Rename track", new SetTrackState(track.Id, TrackName: name));
        });
        menu.Items.Add(new Separator());
        Item("Add video track", () => Run("Add video track", new AddTrack(seq.Id, TrackKind.Video)));
        Item("Add audio track", () => Run("Add audio track", new AddTrack(seq.Id, TrackKind.Audio)));
        Item(track.Clips.Count > 0 ? "Delete track (it has clips)" : "Delete track", () => Run("Delete track", new RemoveTrack(track.Id)),
            track.Clips.Count == 0 && seq.Tracks.Count(t => t.Kind == track.Kind) > 1);
        menu.Items.Add(new Separator());
        Item(track.Solo ? "Unsolo" : track.Kind == TrackKind.Audio ? "Solo (hear only solo tracks)" : "Solo (see only solo video tracks)", () => Run(track.Solo ? "Unsolo track" : "Solo track", new SetTrackState(track.Id, Solo: !track.Solo)));
        if (track.Kind == TrackKind.Audio)
        {
            var vol = new MenuItem { Header = $"Track volume ({track.VolumeDb:+0.0;-0.0;0} dB)" };
            foreach (var db in new[] { 6.0, 3, 0, -3, -6, -12, -20 })
            {
                var v = db;
                var sub = new MenuItem { Header = v == 0 ? "0 dB (unchanged)" : $"{v:+0;-0} dB" };
                sub.Click += (_, _) => Run("Track volume", new SetTrackState(track.Id, VolumeDb: v));
                vol.Items.Add(sub);
            }
            menu.Items.Add(vol);
        }
        Item(track.Kind == TrackKind.Video ? (track.Muted ? "Show track" : "Hide track") : (track.Muted ? "Unmute" : "Mute"), () => Run("Toggle track", new SetTrackState(track.Id, Muted: !track.Muted)));
        Item(track.Locked ? "Unlock" : "Lock", () => Run("Toggle track lock", new SetTrackState(track.Id, Locked: !track.Locked)));
        menu.Items.Add(new Separator());
        Item("Select all clips on this track", () => _timeline.SelectMany(track.Clips.Select(c => c.Id)), track.Clips.Count > 0);
        LastContextMenu = menu;
        menu.Open(_timeline);
    }

    private void ApplyToSelected(Func<string, EditCommand> make, string label)
    {
        var seq = _session.Project.ActiveSequence;
        if (_timeline.SelectedClipId is not { } id || seq.FindClip(id) is not { } hit || hit.Track.Kind != TrackKind.Video)
        {
            ShowError("Select a video clip or title on the timeline first (or drag the item onto it).");
            return;
        }
        // Say exactly which clip received it, so an effect never lands on a title (or video) unnoticed.
        var target = hit.Clip.IsTitle ? hit.Clip.Title!.IsShape ? "shape" : $"title \"{hit.Clip.Title!.Text.Split('\n')[0]}\"" : $"\"{_session.Project.FindMedia(hit.Clip.MediaId)?.Name}\"";
        if (Run(label, make(id)))
            ShowStatus($"{label} → {target}." + (hit.Clip.IsTitle ? " (A title was selected. Click a video clip first to change the video.)" : ""));
    }

    internal void PlaceAtPlayhead(string mediaId) => PlaceAt(mediaId, _timeline.Playhead, null);

    /// <summary>Renders (once) a library sound to a WAV, imports it as media if needed and places it.</summary>
    internal async Task PlaceSoundAsync(string soundId, long frame, Track? target)
    {
        if (Adenvo.Frame.Media.Audio.SfxLibrary.Find(soundId) is not { } def) return;
        try
        {
            var path = await Task.Run(() => Adenvo.Frame.Media.Audio.SfxLibrary.EnsureFile(def));
            var existing = _session.Project.Media.FirstOrDefault(m => string.Equals(Path.GetFullPath(m.Path), Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase));
            if (existing is null)
            {
                var asset = await Task.Run(() => _session.Probe.ProbeAsync(path));
                asset = asset with { Name = $"{def.Name} (SFX)" };
                if (!Run($"Import {def.Name}", new AddMedia(asset))) return;
                existing = _session.Project.FindMedia(asset.Id);
            }
            if (existing is not null) PlaceAt(existing.Id, frame, target?.Kind == TrackKind.Audio ? target : null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or MediaRejectedException)
        {
            ShowError($"Could not add {def.Name}: {ex.Message}");
        }
    }

    /// <summary>
    /// Places media at a frame. A target video (or audio) track is used when the media has that kind of stream and the
    /// range is free there; otherwise the first free track of each kind is used, adding tracks when needed.
    /// </summary>
    internal void PlaceAt(string mediaId, long start, Track? target)
    {
        StopPlayback();
        var project = _session.Project;
        var seq = project.ActiveSequence;
        var media = project.FindMedia(mediaId);
        if (media is null) return;
        var length = media.IsStill
            ? (Core.Time.Rational.FromInt(CommandDefaults.StillSeconds) * seq.FrameRate).Round()
            : MediaRules.MaxSourceFrames(media, seq.FrameRate);
        if (length < 1) { ShowError($"'{media.Name}' is shorter than one frame at the sequence rate."); return; }

        string? FreeTrack(TrackKind kind)
        {
            bool Free(Track t) => t.Kind == kind && !t.Locked && t.Clips.All(c => c.End <= start || c.Start >= start + length);
            if (target is not null && seq.FindTrack(target.Id) is { } tt && Free(tt)) return tt.Id;
            return seq.Tracks.FirstOrDefault(Free)?.Id;
        }

        var needVideo = media.HasVideo;
        var needAudio = media.HasAudio;
        var v = needVideo ? FreeTrack(TrackKind.Video) : null;
        var a = needAudio ? FreeTrack(TrackKind.Audio) : null;
        if (needVideo && v is null && !Run("Add video track", new AddTrack(seq.Id, TrackKind.Video))) return;
        if (needAudio && a is null && !Run("Add audio track", new AddTrack(seq.Id, TrackKind.Audio))) return;
        seq = _session.Project.ActiveSequence;
        v = needVideo ? v ?? FreeTrack(TrackKind.Video) : null;
        a = needAudio ? a ?? FreeTrack(TrackKind.Audio) : null;
        if (Run($"Place {media.Name}", new PlaceMedia(seq.Id, media.Id, start, v, a, Length: length)))
        {
            var placed = _session.Project.ActiveSequence.Tracks.SelectMany(t => t.Clips).FirstOrDefault(c => c.MediaId == media.Id && c.Start == start);
            if (placed is not null) _timeline.Select(placed.Id);
            if (_session.Project.ActiveSequence.Duration * _timeline.PixelsPerFrame > _timeline.Bounds.Width) _timeline.ZoomToFit();
        }
    }

    // ---- files ---------------------------------------------------------------------------

    internal async Task ImportAsync()
    {
        var files = await Storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Import media",
            AllowMultiple = true,
            FileTypeFilter = [MediaType, FilePickerFileTypes.All],
        });
        await ImportPathsAsync(files.Select(f => f.TryGetLocalPath()).OfType<string>().ToList());
    }

    /// <summary>Probes and imports files (from the picker or dropped from the system file manager).</summary>
    internal async Task ImportPathsAsync(IReadOnlyList<string> paths)
    {
        if (paths.Count == 0) return;
        ShowStatus($"Reading {paths.Count} file(s)…");
        var existing = _session.Project.Media.Select(m => Path.GetFullPath(m.Path)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var added = new List<MediaAsset>();
        var problems = new List<string>();
        foreach (var path in paths)
        {
            if (existing.Contains(Path.GetFullPath(path))) { problems.Add($"{Path.GetFileName(path)}: already in the project"); continue; }
            try { added.Add(await Task.Run(() => _session.Probe.ProbeAsync(path))); }
            catch (MediaRejectedException ex) { problems.Add(ex.Message); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or TimeoutException) { problems.Add($"{Path.GetFileName(path)}: {ex.Message}"); }
        }
        if (added.Count > 0) Run(added.Count == 1 ? $"Import {added[0].Name}" : $"Import {added.Count} files", [.. added.Select(m => new AddMedia(m))]);
        if (problems.Count > 0)
            await Dialogs.InfoAsync(Owner, "Some files were not imported", string.Join("\n", problems));
    }

    private async Task RelinkAsync(string mediaId)
    {
        var media = _session.Project.FindMedia(mediaId);
        if (media is null) return;
        var files = await Storage.OpenFilePickerAsync(new FilePickerOpenOptions { Title = $"Relink {media.Name}", AllowMultiple = false, FileTypeFilter = [MediaType, FilePickerFileTypes.All] });
        if (files.FirstOrDefault()?.TryGetLocalPath() is not { } path) return;
        try
        {
            var probed = await Task.Run(() => _session.Probe.ProbeAsync(path));
            Run($"Relink {media.Name}", new RelinkMedia(media.Id, probed));
        }
        catch (MediaRejectedException ex) { ShowError(ex.Message); }
    }

    private async Task<bool> ConfirmDiscardAsync()
    {
        if (_session is null || !_session.IsDirty) return true;
        var answer = await Dialogs.AskAsync(Owner, "Unsaved changes", $"Save changes to '{_session.DisplayName}'?", "Save", "Don't save", "Cancel");
        return answer switch
        {
            "Save" => await SaveAsync(false),
            "Don't save" => true,
            _ => false,
        };
    }

    /// <summary>Loads a project file into this (new) tab, offering autosave recovery. False when it could not be opened.</summary>
    internal async Task<bool> OpenPathAsync(string path)
    {
        try
        {
            Project? recovered = null;
            if (ProjectStore.FindRecovery(path) is { } rec)
            {
                var answer = await Dialogs.AskAsync(Owner, "Recover unsaved changes?",
                    $"An autosave from {rec.AutosaveTimeUtc.ToLocalTime():g} is newer than the saved project. Open the autosaved version? (The saved file is not changed until you save.)",
                    "Recover", "Open saved version");
                if (answer == "Recover") recovered = ProjectSchema.Deserialize(await File.ReadAllTextAsync(rec.AutosavePath));
            }
            var loaded = _session.Open(path, recovered);
            ShowStatus(recovered is null ? $"Opened {Path.GetFileName(path)}" : $"Recovered autosave of {Path.GetFileName(path)} (unsaved)");
            if (loaded.RelocatedMediaIds.Count > 0) ShowStatus($"Opened {Path.GetFileName(path)}; {loaded.RelocatedMediaIds.Count} media file(s) found next to the moved project.");
            if (_session.OfflineMedia.Count > 0)
            {
                var names = _session.Project.Media.Where(m => _session.OfflineMedia.Contains(m.Id)).Select(m => $"• {m.Name}  ({m.Path})");
                await Dialogs.InfoAsync(Owner, "Missing media", "These files were not found. Their clips show as OFFLINE until you relink them in the Media panel:\n\n" + string.Join("\n", names));
            }
        }
        catch (Exception ex) when (ex is ProjectFormatException or IOException or UnauthorizedAccessException or EditException)
        {
            await Dialogs.InfoAsync(Owner, "Could not open project", ex.Message);
            return false;
        }
        return true;
    }

    internal Task<bool> SaveAsyncForTest(string path) => SaveAsync(false, path);

    internal async Task<bool> SaveAsync(bool saveAs, string? target = null)
    {
        var path = target ?? _session.ProjectPath;
        if (target is null && (saveAs || path is null))
        {
            var file = await Storage.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Save project",
                SuggestedFileName = _session.DisplayName + ProjectSchema.FileExtension,
                DefaultExtension = ProjectSchema.FileExtension.TrimStart('.'),
                FileTypeChoices = [ProjectType],
                ShowOverwritePrompt = true,
            });
            path = file?.TryGetLocalPath();
            if (path is null) return false;
        }
        try
        {
            _session.Save(path);
            ShowStatus($"Saved {Path.GetFileName(path)}");
            UpdateChrome();
            Saved?.Invoke(_session.ProjectPath!);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            await Dialogs.InfoAsync(Owner, "Save failed", ex.Message + "\n\nThe previous file (if any) is unchanged.");
            return false;
        }
    }

    internal static readonly FilePickerFileType PackageType = new("Adenvo shared package (project + all media)") { Patterns = ["*" + ProjectPackage.FileExtension] };

    /// <summary>
    /// Writes one .adenvo file with the whole project and all its media, for sending to someone else or archiving.
    /// The open project is not changed.
    /// </summary>
    internal async Task SharePackageAsync(string? target = null)
    {
        StopPlayback();
        _session.RefreshOffline();
        if (_session.OfflineMedia.Count > 0) { ShowError("Relink offline media before packaging (the package must contain every file)."); return; }
        if (target is null)
        {
            var file = await Storage.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Share as Adenvo package",
                SuggestedFileName = _session.DisplayName + " (shared)" + ProjectPackage.FileExtension,
                DefaultExtension = ProjectPackage.FileExtension.TrimStart('.'),
                FileTypeChoices = [PackageType],
                ShowOverwritePrompt = true,
            });
            target = file?.TryGetLocalPath();
            if (target is null) return;
        }
        var project = _session.Project;
        var bytes = project.Media.Sum(m => new FileInfo(m.Path).Length);
        try
        {
            var result = await Dialogs.ProgressAsync(Owner, "Packaging project",
                $"Copying the project and {project.Media.Count} media file(s) ({bytes / 1048576.0:0.#} MB) into {Path.GetFileName(target)}…",
                (progress, ct) => ProjectPackage.Pack(project, target, progress, ct));
            ShowStatus($"Packaged {result.MediaCount} media file(s) into {Path.GetFileName(result.Path)} ({result.Bytes / 1048576.0:0.#} MB). Anyone with Adenvo Frame can open it and keep editing.");
            PackageCreated?.Invoke(result.Path);
        }
        catch (OperationCanceledException) { ShowStatus("Packaging cancelled; no file was written."); }
        catch (Exception ex) when (ex is PackageException or IOException or UnauthorizedAccessException)
        {
            await Dialogs.InfoAsync(Owner, "Packaging failed", ex.Message);
        }
    }

    /// <summary>A package was written (path), for tests and the status of the window.</summary>
    public event Action<string>? PackageCreated;

    internal async Task ExportAsync()
    {
        if (_session.Project.ActiveSequence.Duration == 0) { ShowError("The sequence is empty. Place media on the timeline first."); return; }
        if (_session.OfflineMedia.Count > 0) { ShowError("Relink offline media before exporting."); return; }
        await new ExportWindow(_session, _timeline.SelectedClipIds.ToList()).ShowDialog(Owner);
    }

    private void Autosave()
    {
        if (_closed) return;
        _ = Task.Run(() =>
        {
            try { _session.AutosaveIfNeeded(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Dispatcher.UIThread.Post(() => ShowError($"Autosave failed: {ex.Message}"));
            }
        });
    }

    // ---- keyboard ------------------------------------------------------------------------

    /// <summary>Editor shortcuts; the window forwards keys it does not handle itself.</summary>
    internal void HandleKey(KeyEventArgs e)
    {
        if (e.Handled) return;
        var ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta);
        var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        var alt = e.KeyModifiers.HasFlag(KeyModifiers.Alt);
        var typing = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is TextBox or NumericUpDown;
        e.Handled = true;
        if (_viewer.MaskOverlay.MaskPenActive && !typing)
        {
            if (e.Key == Key.Escape) { _viewer.MaskOverlay.CancelMaskPen(); ShowStatus("Mask pen cancelled."); return; }
            if (e.Key is Key.Enter or Key.Return) { _viewer.MaskOverlay.FinishMaskPen(); return; }
        }
        if (_viewer.MaskOverlay.PenMode && !typing)
        {
            if (e.Key == Key.Escape) { _viewer.MaskOverlay.PenMode = false; ShowStatus("Pen cancelled."); return; }
            if (e.Key is Key.Enter or Key.Return) { _viewer.MaskOverlay.FinishPen(false); return; }
        }
        switch (e.Key)
        {
            case Key.P when !ctrl && !typing: StartPen(); break;
            case Key.D0 or Key.NumPad0 when ctrl && !typing: _viewer.SetZoom(null); break;
            case Key.D1 or Key.NumPad1 when ctrl && !typing: _viewer.SetZoom(1); break;
            case Key.Z when ctrl && shift: Redo(); break;
            case Key.Z when ctrl && !typing: Undo(); break;
            case Key.Y when ctrl && !typing: Redo(); break;
            case Key.S when ctrl: _ = SaveAsync(shift); break;
            case Key.I when ctrl: _ = ImportAsync(); break;
            case Key.E when ctrl: _ = ExportAsync(); break;
            case Key.K when ctrl: SplitAtPlayhead(); break;
            case Key.T when ctrl: AddTitleAtPlayhead(); break;
            case Key.A when ctrl && !typing: SelectAll(); break;
            case Key.A when shift && !ctrl && !typing: AutoKey = !AutoKey; break;
            case Key.C when ctrl && alt && !typing: CopyEffects(); break;
            case Key.V when ctrl && alt && !typing: PasteEffects(); break;
            case Key.C when ctrl && !typing: CopySelected(); break;
            case Key.V when ctrl && !typing: PasteAtPlayhead(); break;
            case Key.D when ctrl && shift: DuplicateSelected(); break;
            case Key.R when ctrl && shift: _ = OpenScriptAsync(); break;
            case Key.F when shift && !ctrl && !typing: _ = FreezeFrameAsync(); break;
            case Key.OemCloseBrackets when ctrl && !typing: Reorder(+1); break;
            case Key.OemOpenBrackets when ctrl && !typing: Reorder(-1); break;
            case Key.G when ctrl && shift: GroupSelected(false); break;
            case Key.G when ctrl: GroupSelected(true); break;
            case Key.V when !ctrl && !typing: SetTool(TimelineControl.EditTool.Select); break;
            case Key.C when !ctrl && !typing: SetTool(TimelineControl.EditTool.Razor); break;
            case Key.R when !ctrl && !typing: SetTool(TimelineControl.EditTool.RateStretch); break;
            case Key.D when ctrl: AddDefaultTransition(); break;
            case Key.Space when !typing: TogglePlayback(); break;
            case Key.L when !ctrl && !typing: StartPlayback(); break;
            case Key.K when !ctrl && !typing: StopPlayback(); break;
            case Key.J when !ctrl && !typing: ShowError("Reverse playback (J) is not implemented yet."); break;
            case Key.S when !ctrl && !typing: SplitAtPlayhead(); break;
            case Key.Delete when !typing: DeleteSelected(shift); break;
            case Key.Left when !typing: Step(shift ? -10 : -1); break;
            case Key.Right when !typing: Step(shift ? 10 : 1); break;
            case Key.Home when !typing: Step(long.MinValue); break;
            case Key.End when !typing: Step(long.MaxValue); break;
            case Key.Insert when !typing: if (_bin.SelectedMediaId is { } id) PlaceAtPlayhead(id); break;
            case Key.OemPlus or Key.Add when !typing: ZoomAtPlayhead(1.5); break;
            case Key.OemMinus or Key.Subtract when !typing: ZoomAtPlayhead(1 / 1.5); break;
            case Key.Z when shift && !typing: _timeline.ZoomToFit(); break;
            default: e.Handled = false; break;
        }
    }
}

internal static class CommandDefaults
{
    public const int StillSeconds = 5;
}
