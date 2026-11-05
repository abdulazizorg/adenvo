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
    private readonly TextBlock _status = new() { Foreground = Ui.B(Ui.TextDim), FontSize = 11, VerticalAlignment = VerticalAlignment.Center };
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
    }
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
        _frameBox = new Border { Background = Brushes.Black, Child = canvas, Margin = new Thickness(12, 4, 12, 4) };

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
        _quality.MinWidth = 84;
        _quality.Margin = new Thickness(4, 0, 0, 0);
        ToolTip.SetTip(_quality, "Playback resolution. Lower is faster on slow machines; export always renders at full sequence resolution.");
        _quality.SelectionChanged += (_, _) => Request(_frame);
        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        right.Children.Add(guides);
        right.Children.Add(_quality);
        right.Children.Add(_duration);

        _timecode.FontSize = 13;
        _timecode.Foreground = Ui.B(Ui.Accent);
        var tcBox = new Border { Child = _timecode, Background = Ui.B(Ui.Background), BorderBrush = Ui.B(Ui.Border), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), Padding = new Thickness(8, 3), VerticalAlignment = VerticalAlignment.Center };
        ToolTip.SetTip(tcBox, "Playhead timecode (HH:MM:SS:FF) and frame number");

        var bar = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,*"), Margin = new Thickness(10, 2, 10, 8) };
        var leftSide = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        leftSide.Children.Add(tcBox);
        leftSide.Children.Add(_status);
        bar.Children.Add(leftSide);
        Grid.SetColumn(transport, 1);
        bar.Children.Add(transport);
        right.HorizontalAlignment = HorizontalAlignment.Right;
        Grid.SetColumn(right, 2);
        bar.Children.Add(right);
        _scrub.Seek += f => SeekRequested?.Invoke(f);
        _scrub.Margin = new Thickness(6, 2, 6, 0);
        var bottom = new StackPanel();
        bottom.Children.Add(_scrub);
        bottom.Children.Add(bar);
        DockPanel.SetDock(bottom, Dock.Bottom);
        Children.Add(bottom);
        var host = new Grid();
        host.Children.Add(_frameBox);
        host.Children.Add(_error);
        Children.Add(host);
        SizeChanged += (_, _) => { LayoutFrameBox(); Request(_frame); };
    }

    private void LayoutFrameBox()
    {
        var seq = _session.Project.ActiveSequence;
        var avail = new Size(Math.Max(10, Bounds.Width - 24), Math.Max(10, Bounds.Height - 72));
        var aspect = (double)seq.Width / seq.Height;
        var w = Math.Min(avail.Width, avail.Height * aspect);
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
        var width = (int)Math.Clamp(Math.Min(box * scale, seq.Width) * factor, 64, MaxPreviewWidth);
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
        if (_image.Source is WriteableBitmap wb && wb.PixelSize == new PixelSize(frame.Width, frame.Height))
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
                var rendered = await _session.Renderer.RenderAsync(project, seq, frame, width, height, cts.Token);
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
        FrameShown?.Invoke(frame);
        _error.Text = "";
        _status.Text = status;
        if (frame is null)
        {
            _image.Source = null;
            return;
        }
        var bmp = new WriteableBitmap(new PixelSize(frame.Width, frame.Height), new Vector(96, 96), PixelFormat.Rgba8888, AlphaFormat.Opaque);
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
