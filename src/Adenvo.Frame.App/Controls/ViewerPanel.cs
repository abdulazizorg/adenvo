using System.Runtime.InteropServices;
using Adenvo.Frame.Core.Model;
using Adenvo.Frame.Core.Time;
using Adenvo.Frame.Media;
using Adenvo.Frame.Media.Render;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;

namespace Adenvo.Frame.App.Controls;

/// <summary>
/// Shows the exact sequence frame at the playhead, rendered off the UI thread through the same
/// render graph as export. Requests are coalesced: only the latest frame is rendered.
/// Real-time playback with audio is not implemented yet (see docs/STATUS.md).
/// </summary>
public sealed class ViewerPanel : DockPanel
{
    private const int MaxPreviewWidth = 1280;
    private readonly EditorSession _session;
    private readonly Image _image = new() { Stretch = Stretch.Uniform };
    private readonly SafeGuides _guides = new() { IsVisible = false };
    private readonly TextBlock _status = new() { Foreground = Ui.B(Ui.TextDim), FontSize = 11, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _timecode = new() { FontSize = 15, FontWeight = FontWeight.SemiBold, Foreground = Ui.B(Ui.Playhead), VerticalAlignment = VerticalAlignment.Center, FontFamily = new FontFamily("Consolas, Menlo, monospace") };
    private readonly TextBlock _error = new() { Foreground = Ui.B(Ui.Error), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(16), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly Border _frameBox;
    private CancellationTokenSource? _cts;
    private int _pending;
    private long _frame;

    private readonly Button _play;
    private readonly ComboBox _quality = new() { FontSize = 12, Margin = new Thickness(8, 0, 0, 0), MinWidth = 96 };
    private static readonly (string Label, double Factor)[] Qualities = [("Full", 1), ("Half", 0.5), ("Quarter", 0.25)];

    private readonly ScrubBar _scrub = new();
    private readonly TextBlock _duration = new() { FontSize = 12, Foreground = Ui.B(Ui.TextDim), VerticalAlignment = VerticalAlignment.Center, FontFamily = new FontFamily("Consolas, Menlo, monospace"), Margin = new Thickness(6, 0, 0, 0) };

    private readonly MaskOverlay _masks;

    // ---- Monitor zoom / pan / checkerboard (viewer-only; nothing here changes the project or the export). ----
    /// <summary>Zoom levels in physical screen pixels per sequence pixel (1 = 100 %); null = fit the panel.</summary>
    internal static readonly (string Label, double? Zoom)[] ZoomLevels = [("Fit", null), ("25%", 0.25), ("50%", 0.5), ("100%", 1), ("200%", 2), ("400%", 4)];
    private const double MinZoom = 0.1, MaxZoom = 8;
    /// <summary>Always keep this much of the frame inside the monitor when panning (DIPs).</summary>
    private const double KeepVisible = 48;
    private readonly Canvas _stage = new() { Background = Brushes.Transparent };
    private readonly ComboBox _zoomBox = new() { FontSize = 12, MinWidth = 64 };
    private readonly ToggleButton _checker;
    private double? _zoom;
    private Vector _pan;
    private Point? _panStart;
    private Vector _panFrom;
    private bool _syncingZoom;
    private static readonly IBrush Checkerboard = MakeCheckerboard();

    /// <summary>Fit / Fill, zoom and transparency controls, shown in the Program panel header.</summary>
    internal StackPanel HeaderTools { get; }
    /// <summary>Current zoom (physical pixels per sequence pixel), or null when fitting the panel.</summary>
    internal double? Zoom => _zoom;
    /// <summary>Offset of the frame from the centred position, in DIPs.</summary>
    internal Vector Pan => _pan;
    /// <summary>Viewer-only transparency grid: frames are composited on transparent and shown over a checkerboard.</summary>
    internal bool ShowTransparency
    {
        get => _checker.IsChecked == true;
        set => _checker.IsChecked = value;
    }
    /// <summary>The image the monitor shows (tests read its pixel format).</summary>
    internal Avalonia.Media.IImage? DisplayedImage => _image.Source;

    private static IBrush MakeCheckerboard()
    {
        var group = new DrawingGroup();
        group.Children.Add(new GeometryDrawing { Brush = new SolidColorBrush(Color.Parse("#3A3F47")), Geometry = new RectangleGeometry(new Rect(0, 0, 16, 16)) });
        group.Children.Add(new GeometryDrawing { Brush = new SolidColorBrush(Color.Parse("#272B31")), Geometry = Geometry.Parse("M0,0 H8 V8 H0 Z M8,8 H16 V16 H8 Z") });
        return new DrawingBrush(group) { TileMode = TileMode.Tile, Stretch = Stretch.None, DestinationRect = new RelativeRect(0, 0, 16, 16, RelativeUnit.Absolute) };
    }

    private double RenderScaling => TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;

    /// <summary>
    /// Sets the zoom (null = fit). <paramref name="at"/> is a point in monitor-stage coordinates that stays over the same
    /// sequence pixel (zoom at the pointer); without it the frame centre stays put.
    /// </summary>
    internal void SetZoom(double? zoom, Point? at = null)
    {
        var seq = _session.Project.ActiveSequence;
        var oldW = _frameBox.Width is double.NaN ? 0 : _frameBox.Width;
        var oldH = _frameBox.Height is double.NaN ? 0 : _frameBox.Height;
        var oldLeft = Canvas.GetLeft(_frameBox);
        var oldTop = Canvas.GetTop(_frameBox);
        _zoom = zoom is { } z ? Math.Clamp(z, MinZoom, MaxZoom) : null;
        if (_zoom is null) _pan = default;
        else if (oldW > 0 && oldH > 0)
        {
            var stage = StageSize();
            var newW = seq.Width * _zoom.Value / RenderScaling;
            var newH = newW * seq.Height / seq.Width;
            var anchor = at ?? new Point(oldLeft + oldW / 2, oldTop + oldH / 2);
            // Keep the sequence point under the anchor fixed.
            var u = (anchor.X - oldLeft) / oldW;
            var v = (anchor.Y - oldTop) / oldH;
            var left = anchor.X - u * newW;
            var top = anchor.Y - v * newH;
            _pan = new Vector(left - (stage.Width - newW) / 2, top - (stage.Height - newH) / 2);
        }
        SyncZoomBox();
        LayoutFrameBox();
        Request(_frame);
    }

    /// <summary>Moves the frame by a DIP offset (when zoomed in). Fit mode does not pan.</summary>
    internal void PanBy(Vector delta)
    {
        if (_zoom is null) return;
        _pan += delta;
        LayoutFrameBox();
    }

    private void SyncZoomBox()
    {
        _syncingZoom = true;
        var index = Array.FindIndex(ZoomLevels, l => l.Zoom is { } z && _zoom is { } c ? Math.Abs(z - c) < 1e-6 : l.Zoom is null && _zoom is null);
        _zoomBox.SelectedIndex = index;
        if (index < 0) _zoomBox.PlaceholderText = $"{_zoom * 100:0}%";
        _syncingZoom = false;
    }

    private Size StageSize() => _stage.Bounds.Width > 1 ? _stage.Bounds.Size : new Size(Math.Max(10, Bounds.Width), Math.Max(10, Bounds.Height - 64));
    internal MaskOverlay MaskOverlay => _masks;
    private string? _selectedClip;

    internal void SetQuality(int index) => _quality.SelectedIndex = Math.Clamp(index, 0, Qualities.Length - 1);

    public event Action<long>? StepRequested;
    public event Action<string>? MaskError;

    /// <summary>Shows mask outlines and handles for the selected clip.</summary>
    public void SetSelection(string? clipId)
    {
        _selectedClip = clipId;
        _masks.Show(clipId, _frame);
        var video = clipId is not null && _session.Project.ActiveSequence.FindClip(clipId) is { Track.Kind: TrackKind.Video };
        _fit.IsEnabled = _fill.IsEnabled = video;
        var reason = video && _session.Project.ActiveSequence.FindClip(clipId!) is { } hit ? _masks.CropUnavailableReason(hit.Clip) : null;
        _cropToggle.IsEnabled = video && reason is null;
        ToolTip.SetTip(_cropToggle, reason ?? "Crop mode: the green handles crop the selected clip's edges (its Crop effect; added on the first drag). Click again to go back to the transform handles.");
        if (!_cropToggle.IsEnabled) _masks.CropMode = false;
    }

    private readonly ToggleButton _cropToggle = new() { Content = "Crop", FontSize = 12, Height = 26, Padding = new Thickness(6, 0), IsEnabled = false, VerticalContentAlignment = VerticalAlignment.Center };

    /// <summary>Fit (fill = false) or Fill the selected clip in the frame; see TransformFit for the exact rule.</summary>
    internal Core.Commands.EditResult? FitSelected(bool fill) => _selectedClip is { } id ? _masks.FitClip(id, _frame, fill) : null;
    private readonly Button _fit = new() { Content = "Fit clip", FontSize = 12, Height = 26, Padding = new Thickness(6, 0), IsEnabled = false, VerticalContentAlignment = VerticalAlignment.Center };
    private readonly Button _fill = new() { Content = "Fill clip", FontSize = 12, Height = 26, Padding = new Thickness(6, 0), IsEnabled = false, VerticalContentAlignment = VerticalAlignment.Center };
    /// <summary>The scrub bar asks to move the playhead.</summary>
    public event Action<long>? SeekRequested;
    public event Action? PlayToggleRequested;
    internal bool IsRendering => Volatile.Read(ref _pending) > 0;
    public bool IsPlaying { get; private set; }
    internal string StatusText => _status.Text ?? "";

    public ViewerPanel(EditorSession session)
    {
        _session = session;
        var canvas = new Grid();
        canvas.Children.Add(_image);
        canvas.Children.Add(_guides);
        _masks = new MaskOverlay(session);
        _masks.ErrorRaised += m => MaskError?.Invoke(m);
        canvas.Children.Add(_masks);
        _frameBox = new Border { Background = Brushes.Black, Child = canvas };
        _stage.Children.Add(_frameBox);
        _stage.PointerWheelChanged += OnStageWheel;
        _stage.PointerPressed += OnStagePressed;
        _stage.PointerMoved += OnStageMoved;
        _stage.PointerReleased += OnStageReleased;
        // Middle-button panning must work over the clip too, so listen before the overlay sees the press.
        _stage.AddHandler(PointerPressedEvent, (_, e) => { if (e.GetCurrentPoint(_stage).Properties.IsMiddleButtonPressed) OnStagePressed(_stage, e); }, Avalonia.Interactivity.RoutingStrategies.Tunnel);

        // Transport: frame-accurate controls with icons, play in the accent colour.
        var transport = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Spacing = 2 };
        transport.Children.Add(Icons.Button(Icons.ToStart, "Go to start (Home)", (_, _) => StepRequested?.Invoke(long.MinValue)));
        transport.Children.Add(Icons.Button(Icons.StepBack, "Step back one frame (Left · Shift+Left = 10)", (_, _) => StepRequested?.Invoke(-1)));
        _play = Icons.Button(Icons.Play, "Play / pause with audio (Space · L play · K stop)", (_, _) => PlayToggleRequested?.Invoke(), 16, accent: true);
        _play.Width = 40;
        _play.Margin = new Thickness(4, 0);
        transport.Children.Add(_play);
        transport.Children.Add(Icons.Button(Icons.StepForward, "Step forward one frame (Right · Shift+Right = 10)", (_, _) => StepRequested?.Invoke(1)));
        transport.Children.Add(Icons.Button(Icons.ToEnd, "Go to end (End)", (_, _) => StepRequested?.Invoke(long.MaxValue)));

        var guides = new ToggleButton { Content = Icons.Of(Icons.Guides, 15), Width = 30, Height = 26, Padding = new Thickness(0), Background = Brushes.Transparent, HorizontalContentAlignment = HorizontalAlignment.Center };
        ToolTip.SetTip(guides, "Safe margins: 90 % action-safe and 80 % title-safe (view only, never exported)");
        guides.IsCheckedChanged += (_, _) => _guides.IsVisible = guides.IsChecked == true;
        _quality.ItemsSource = Qualities.Select(q => q.Label).ToList();
        _quality.SelectedIndex = 0;
        _quality.MinWidth = 72;
        _quality.Margin = new Thickness(4, 0, 0, 0);
        ToolTip.SetTip(_quality, "Playback resolution. Lower is faster on slow machines; export always renders at full sequence resolution.");
        _quality.SelectionChanged += (_, _) => Request(_frame);
        _checker = new ToggleButton { Content = Icons.Of(Icons.Checker, 15), Width = 30, Height = 26, Padding = new Thickness(0), Background = Brushes.Transparent, HorizontalContentAlignment = HorizontalAlignment.Center };
        ToolTip.SetTip(_checker, "Transparency grid: show empty (transparent) areas as a checkerboard instead of black. View only: export still renders on black.");
        _checker.IsCheckedChanged += (_, _) => { _frameBox.Background = _checker.IsChecked == true ? Checkerboard : Brushes.Black; Request(_frame); };
        _zoomBox.ItemsSource = ZoomLevels.Select(l => l.Label).ToList();
        _zoomBox.SelectedIndex = 0;
        ToolTip.SetTip(_zoomBox, "Monitor zoom (view only): display geometry, not render resolution. 100 % = one sequence pixel per screen pixel. The preview image is rendered at most 1920 px wide (less at Half / Quarter quality), so on larger sequences 100 % shows an enlarged preview, not full-resolution pixels; the status line under the picture shows the rendered size. Fit = Ctrl+0, 100 % = Ctrl+1, Ctrl + wheel zooms at the pointer, drag empty space or the middle button to pan.");
        _zoomBox.SelectionChanged += (_, _) => { if (!_syncingZoom && _zoomBox.SelectedIndex >= 0) SetZoom(ZoomLevels[_zoomBox.SelectedIndex].Zoom); };
        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        ToolTip.SetTip(_fit, "Fit the selected clip: whole picture visible, centred, stretch reset; rotation and anchor kept (one undo step)");
        ToolTip.SetTip(_fill, "Fill the frame with the selected clip: no empty edges (may crop), centred, stretch reset; rotation and anchor kept");
        _fit.Click += (_, _) => FitSelected(false);
        _fill.Click += (_, _) => FitSelected(true);
        // Monitor view tools live in the panel header (next to "Program"), so the transport row never overflows.
        HeaderTools = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        _cropToggle.IsCheckedChanged += (_, _) => _masks.CropMode = _cropToggle.IsChecked == true;
        _masks.CropModeChanged += () => _cropToggle.IsChecked = _masks.CropMode;
        HeaderTools.Children.Add(_cropToggle);
        HeaderTools.Children.Add(_fit);
        HeaderTools.Children.Add(_fill);
        HeaderTools.Children.Add(new Border { Width = 1, Height = 18, Background = Ui.B(Ui.Divider), Margin = new Thickness(4, 0) });
        HeaderTools.Children.Add(_zoomBox);
        HeaderTools.Children.Add(_checker);
        right.Children.Add(guides);
        right.Children.Add(_quality);
        right.Children.Add(_duration);

        _timecode.FontSize = 13;
        _timecode.Foreground = Ui.B(Ui.Accent);
        var tcBox = new Border { Child = _timecode, Background = Ui.B(Ui.Background), BorderBrush = Ui.B(Ui.Border), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), Padding = new Thickness(8, 3), VerticalAlignment = VerticalAlignment.Center };
        ToolTip.SetTip(tcBox, "Playhead timecode (HH:MM:SS:FF) and frame number");

        // Left (timecode + status) gets the remaining space and trims; transport and tools keep their size.
        var bar = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), Margin = new Thickness(10, 2, 10, 8) };
        var leftSide = new DockPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        DockPanel.SetDock(tcBox, Dock.Left);
        leftSide.Children.Add(tcBox);
        _status.Margin = new Thickness(8, 0, 0, 0);
        leftSide.Children.Add(_status);
        bar.Children.Add(leftSide);
        Grid.SetColumn(transport, 1);
        bar.Children.Add(transport);
        right.HorizontalAlignment = HorizontalAlignment.Right;
        right.Margin = new Thickness(12, 0, 0, 0);
        Grid.SetColumn(right, 2);
        bar.Children.Add(right);
        _scrub.Seek += f => SeekRequested?.Invoke(f);
        _scrub.Margin = new Thickness(6, 2, 6, 0);
        var bottom = new StackPanel();
        bottom.Children.Add(_scrub);
        bottom.Children.Add(bar);
        DockPanel.SetDock(bottom, Dock.Bottom);
        Children.Add(bottom);
        var host = new Grid { Margin = new Thickness(8, 4, 8, 4) };
        host.Children.Add(_stage);
        host.Children.Add(_error);
        Children.Add(host);
        SizeChanged += (_, _) => { LayoutFrameBox(); Request(_frame); };
        _stage.SizeChanged += (_, _) => LayoutFrameBox();
    }

    private void LayoutFrameBox()
    {
        var seq = _session.Project.ActiveSequence;
        var stage = StageSize();
        var aspect = (double)seq.Width / seq.Height;
        var w = _zoom is { } z ? seq.Width * z / RenderScaling : Math.Min(stage.Width - 8, (stage.Height - 8) * aspect);
        w = Math.Max(16, w);
        var h = w / aspect;
        if (_zoom is null) _pan = default;
        else
        {
            // Keep part of the frame on screen whatever the pan.
            var minX = KeepVisible - w - (stage.Width - w) / 2;
            var maxX = stage.Width - KeepVisible - (stage.Width - w) / 2;
            var minY = KeepVisible - h - (stage.Height - h) / 2;
            var maxY = stage.Height - KeepVisible - (stage.Height - h) / 2;
            _pan = new Vector(Math.Clamp(_pan.X, Math.Min(minX, maxX), Math.Max(minX, maxX)), Math.Clamp(_pan.Y, Math.Min(minY, maxY), Math.Max(minY, maxY)));
        }
        // Fit: no clipping, so handles and the rotate zone just outside the frame stay grabbable (as before zoom existed).
        // Zoomed: the frame is larger than the monitor and must not paint over neighbouring panels.
        _stage.ClipToBounds = _zoom is not null;
        Canvas.SetLeft(_frameBox, (stage.Width - w) / 2 + _pan.X);
        Canvas.SetTop(_frameBox, (stage.Height - h) / 2 + _pan.Y);
        _frameBox.Width = w;
        _frameBox.Height = w / aspect;
        _guides.Width = w;
        _guides.Height = w / aspect;
        _masks.Width = w + 2 * MaskOverlay.Pad;
        _masks.Height = w / aspect + 2 * MaskOverlay.Pad;
        _masks.Margin = new Thickness(-MaskOverlay.Pad);
    }

    /// <summary>Output size for previews and playback: the on-screen frame box times the quality factor.</summary>
    public (int Width, int Height) RenderSize()
    {
        var seq = _session.Project.ActiveSequence;
        var scale = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
        var factor = Qualities[Math.Max(0, _quality.SelectedIndex)].Factor;
        var box = _frameBox.Width is double.NaN ? 640 : _frameBox.Width;
        // Fit: bounded by MaxPreviewWidth for speed. Zoomed: up to the sequence width (capped at 1920 to bound memory),
        // so 100 % shows sequence pixels 1:1 on HD sequences.
        var cap = _zoom is null ? MaxPreviewWidth : Math.Max(MaxPreviewWidth, Math.Min(seq.Width, 1920));
        var width = (int)Math.Clamp(Math.Min(box * scale, seq.Width) * factor, 64, cap);
        var height = (int)Math.Round(width * (double)seq.Height / seq.Width);
        return (width & ~1, Math.Max(2, height & ~1));
    }

    private void UpdateTime(long frame)
    {
        _masks.Show(_selectedClip, frame);
        var seq = _session.Project.ActiveSequence;
        _timecode.Text = $"{Timebase.ToTimecode(frame, seq.FrameRate)}  ·  {frame}";
        _duration.Text = Timebase.ToTimecode(seq.Duration, seq.FrameRate);
        ToolTip.SetTip(_duration, $"Sequence duration: {seq.Duration} frames");
        _scrub.Update(frame, seq.Duration);
    }

    public void BeginPlayback()
    {
        IsPlaying = true;
        _cts?.Cancel();
        _play.Content = Icons.Of(Icons.Pause, 16, Brushes.White);
        _status.Text = "Playing…";
    }

    public void ShowPlaybackFrame(RenderedFrame frame)
    {
        _frame = frame.Frame;
        UpdateTime(frame.Frame);
        if (_image.Source is WriteableBitmap wb && wb.PixelSize == new PixelSize(frame.Width, frame.Height) && wb.AlphaFormat == (frame.Transparent ? AlphaFormat.Unpremul : AlphaFormat.Opaque))
        {
            Copy(frame, wb);
            _image.InvalidateVisual();
        }
        else Show(frame, "Playing…");
    }

    public void EndPlayback(string status)
    {
        IsPlaying = false;
        _play.Content = Icons.Of(Icons.Play, 16, Brushes.White);
        Request(_frame);
        _status.Text = status;
    }

    private Func<Core.Model.Project, Core.Model.Project>? _preview;
    private string? _previewLabel;

    /// <summary>
    /// Shows the frame as it would look with a not-yet-applied change (hovering an effect), or the real project again
    /// when <paramref name="transform"/> is null. Nothing in the project changes.
    /// </summary>
    public void PreviewWith(Func<Core.Model.Project, Core.Model.Project>? transform, string? label = null)
    {
        _preview = transform;
        _previewLabel = label;
        Request(_frame);
    }

    internal bool IsPreviewing => _preview is not null;

    public void Request(long frame)
    {
        _frame = frame;
        var seq = _session.Project.ActiveSequence;
        UpdateTime(frame);
        if (IsPlaying) return;
        LayoutFrameBox();
        _cts?.Cancel();
        var cts = _cts = new CancellationTokenSource();
        var project = _preview is { } transform ? transform(_session.Project) : _session.Project;
        var previewLabel = _preview is null ? null : _previewLabel;
        var (width, height) = RenderSize();
        var transparent = ShowTransparency;
        Interlocked.Increment(ref _pending);
        _status.Text = "Rendering…";
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(30, cts.Token); // coalesce rapid scrubbing
                if (frame >= seq.Duration)
                {
                    await Dispatcher.UIThread.InvokeAsync(() => Show(null, frame >= seq.Duration && seq.Duration > 0 ? "End of sequence" : "Empty sequence"));
                    return;
                }
                var sw = System.Diagnostics.Stopwatch.StartNew();
                var rendered = await _session.Renderer.RenderAsync(project, seq, frame, width, height, cts.Token, transparent);
                var ms = sw.ElapsedMilliseconds;
                if (cts.IsCancellationRequested) return;
                await Dispatcher.UIThread.InvokeAsync(() => Show(rendered, previewLabel is null ? $"{rendered.Width}×{rendered.Height} · {ms} ms" : $"PREVIEW · {previewLabel} (not applied)"));
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) when (ex is MediaOfflineException or RenderException or Media.Ffmpeg.ToolNotFoundException or TimeoutException or InvalidOperationException)
            {
                if (!cts.IsCancellationRequested) await Dispatcher.UIThread.InvokeAsync(() => ShowError(ex.Message));
            }
            finally
            {
                Interlocked.Decrement(ref _pending);
            }
        });
    }

    /// <summary>A still frame was rendered (not during playback); scopes read it.</summary>
    public event Action<RenderedFrame?>? FrameShown;

    private void Show(RenderedFrame? frame, string status)
    {
        FrameShown?.Invoke(frame?.OverBlack()); // scopes measure what export produces (the picture over black)
        _error.Text = "";
        _status.Text = status;
        if (frame is null)
        {
            _image.Source = null;
            return;
        }
        var bmp = new WriteableBitmap(new PixelSize(frame.Width, frame.Height), new Vector(96, 96), PixelFormat.Rgba8888, frame.Transparent ? AlphaFormat.Unpremul : AlphaFormat.Opaque);
        Copy(frame, bmp);
        var old = _image.Source as IDisposable;
        _image.Source = bmp;
        old?.Dispose();
    }

    private static void Copy(RenderedFrame frame, WriteableBitmap bmp)
    {
        using var fb = bmp.Lock();
        var rowBytes = frame.Width * 4;
        for (var y = 0; y < frame.Height; y++)
            Marshal.Copy(frame.Rgba, y * rowBytes, fb.Address + y * fb.RowBytes, rowBytes);
    }

    private void ShowError(string message)
    {
        _image.Source = null;
        _status.Text = "Render failed";
        _error.Text = message;
    }

    private void OnStageWheel(object? sender, Avalonia.Input.PointerWheelEventArgs e)
    {
        var ctrl = e.KeyModifiers.HasFlag(Avalonia.Input.KeyModifiers.Control);
        if (ctrl)
        {
            // Zoom at the pointer, starting from the current on-screen scale when fitting.
            var seq = _session.Project.ActiveSequence;
            var current = _zoom ?? (_frameBox.Width is double.NaN ? 1 : _frameBox.Width * RenderScaling / seq.Width);
            SetZoom(current * Math.Pow(1.25, Math.Sign(e.Delta.Y)), e.GetPosition(_stage));
            e.Handled = true;
        }
        else if (_zoom is not null)
        {
            var shift = e.KeyModifiers.HasFlag(Avalonia.Input.KeyModifiers.Shift);
            PanBy(shift ? new Vector(e.Delta.Y * 40, 0) : new Vector(e.Delta.X * 40, e.Delta.Y * 40));
            e.Handled = true;
        }
    }

    private void OnStagePressed(object? sender, Avalonia.Input.PointerPressedEventArgs e)
    {
        if (e.Handled) return;
        var props = e.GetCurrentPoint(_stage).Properties;
        // Middle button anywhere, or left button on empty space while zoomed, pans the view.
        if (_zoom is null || !(props.IsMiddleButtonPressed || props.IsLeftButtonPressed)) return;
        _panStart = e.GetPosition(_stage);
        _panFrom = _pan;
        e.Pointer.Capture(_stage);
        _stage.Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.SizeAll);
        e.Handled = true;
    }

    private void OnStageMoved(object? sender, Avalonia.Input.PointerEventArgs e)
    {
        if (_panStart is not { } start) return;
        var p = e.GetPosition(_stage);
        _pan = _panFrom + (p - start);
        LayoutFrameBox();
        e.Handled = true;
    }

    private void OnStageReleased(object? sender, Avalonia.Input.PointerReleasedEventArgs e)
    {
        if (_panStart is null) return;
        _panStart = null;
        e.Pointer.Capture(null);
        _stage.Cursor = Avalonia.Input.Cursor.Default;
        e.Handled = true;
    }

    /// <summary>Action-safe (90%) and title-safe (80%) rectangles.</summary>
    private sealed class SafeGuides : Control
    {
        public override void Render(DrawingContext ctx)
        {
            var b = new Rect(Bounds.Size);
            var pen = new Pen(new SolidColorBrush(Colors.White, 0.45), 1, DashStyle.Dash);
            ctx.DrawRectangle(null, pen, b.Deflate(new Thickness(b.Width * 0.05, b.Height * 0.05)));
            ctx.DrawRectangle(null, pen, b.Deflate(new Thickness(b.Width * 0.10, b.Height * 0.10)));
            ctx.DrawLine(pen, new Point(b.Center.X - 10, b.Center.Y), new Point(b.Center.X + 10, b.Center.Y));
            ctx.DrawLine(pen, new Point(b.Center.X, b.Center.Y - 10), new Point(b.Center.X, b.Center.Y + 10));
        }
    }
}
