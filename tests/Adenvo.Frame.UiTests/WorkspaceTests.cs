using Adenvo.Frame.App;
using Adenvo.Frame.Core.Commands;
using Adenvo.Frame.Core.Model;
using Adenvo.Frame.Media.Ffmpeg;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ScrubNumber = Adenvo.Frame.App.Controls.ScrubNumber;

[assembly: AvaloniaTestApplication(typeof(Adenvo.Frame.UiTests.TestAppBuilder))]

namespace Adenvo.Frame.UiTests;

public static class TestAppBuilder
{
    // Real Skia rendering (not headless drawing) so captured frames show the actual workspace.
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App.App>().UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}

/// <summary>
/// Drives the real MainWindow through the same paths a user takes: keyboard shortcuts, the edit engine,
/// the viewer render and save/reopen. File pickers are replaced by the probe + command they feed.
/// </summary>
public sealed class WorkspaceTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "adenvo-uitests", Guid.NewGuid().ToString("N"));
    private readonly FfmpegTools _tools = FfmpegTools.Locate();

    public WorkspaceTests()
    {
        Directory.CreateDirectory(_dir);
        // Never touch the real user's recent-projects list.
        RecentProjects.Folder = Path.Combine(_dir, "appdata");
        RecentProjects.ThumbFolder = Path.Combine(_dir, "thumbs");
        Adenvo.Frame.Media.Audio.SfxLibrary.CacheFolder = Path.Combine(_dir, "sfx");
        AppSettings.Reset();
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private string MakeClip()
    {
        var path = Path.Combine(_dir, "bars.mp4");
        // FFmpeg has crashed here on a machine with < 1 GB free RAM; one retry keeps the fixture stable
        // and the message keeps the real cause visible if it fails twice.
        ProcessResult? r = null;
        for (var attempt = 0; attempt < 2 && r?.ExitCode != 0; attempt++)
            r = Task.Run(() => ProcessRunner.RunAsync(_tools.FfmpegPath,
            [
                "-hide_banner", "-v", "error", "-y",
                "-f", "lavfi", "-i", "testsrc2=s=640x360:r=30:d=3",
                "-f", "lavfi", "-i", "sine=f=440:r=48000:d=3",
                "-c:v", "libx264", "-threads", "2", "-pix_fmt", "yuv420p", "-c:a", "aac", "-t", "3", path,
            ], timeout: TimeSpan.FromMinutes(1))).GetAwaiter().GetResult();
        Assert.True(r!.ExitCode == 0, $"ffmpeg exit {r.ExitCode}: {r.StdErrTail}");
        return path;
    }

    private static MainWindow ShowWindow()
    {
        var w = new MainWindow(null) { Width = 1440, Height = 900 };
        w.Show();
        Dispatcher.UIThread.RunJobs();
        w.NewUntitledTab();
        Dispatcher.UIThread.RunJobs();
        return w;
    }

    private static void Pump(Func<bool> done, int timeoutMs = 20000)
    {
        var until = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (!done())
        {
            if (DateTime.UtcNow > until) throw new TimeoutException("UI did not settle in time.");
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(20);
        }
        Dispatcher.UIThread.RunJobs();
    }

    private static int ClipCount(MainWindow w) => w.Session!.Project.ActiveSequence.Tracks.Sum(t => t.Clips.Count);

    private void Import(MainWindow w, string path)
    {
        var asset = Task.Run(() => w.Session!.Probe.ProbeAsync(path)).GetAwaiter().GetResult();
        Assert.True(w.Session!.Engine.Execute("Import", [new AddMedia(asset)]).Success);
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public void Place_split_undo_redo_through_keyboard()
    {
        var w = ShowWindow();
        Import(w, MakeClip());
        var media = Assert.Single(w.Session!.Project.Media);

        w.PlaceMediaAtPlayhead(media.Id);
        Assert.Equal(2, ClipCount(w)); // linked video + audio
        Assert.Equal(90, w.Session.Project.ActiveSequence.Duration);

        w.Timeline.SetPlayhead(45);
        w.KeyPressQwerty(PhysicalKey.S, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(4, ClipCount(w));
        Assert.All(w.Session.Project.ActiveSequence.Tracks.SelectMany(t => t.Clips), c => Assert.True(c.End == 45 || c.Start == 45));

        w.KeyPressQwerty(PhysicalKey.Z, RawInputModifiers.Control);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(2, ClipCount(w));

        w.KeyPressQwerty(PhysicalKey.Z, RawInputModifiers.Control | RawInputModifiers.Shift);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(4, ClipCount(w));

        // Arrow keys step the playhead by exact frames.
        w.KeyPressQwerty(PhysicalKey.ArrowRight, RawInputModifiers.None);
        w.KeyPressQwerty(PhysicalKey.ArrowRight, RawInputModifiers.Shift);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(56, w.Timeline.Playhead);
        w.DiscardAndClose();
    }

    [AvaloniaFact]
    public void Viewer_renders_the_frame_at_the_playhead()
    {
        var w = ShowWindow();
        Import(w, MakeClip());
        w.PlaceMediaAtPlayhead(w.Session!.Project.Media[0].Id);
        w.Timeline.SetPlayhead(30);
        Pump(() => !w.Viewer.IsRendering && w.Viewer.StatusText.Contains('×'));
        Assert.Contains("ms", w.Viewer.StatusText);

        var frame = w.CaptureRenderedFrame();
        Assert.NotNull(frame);
        var shots = Environment.GetEnvironmentVariable("ADENVO_SCREENSHOT_DIR");
        if (!string.IsNullOrEmpty(shots))
        {
            Directory.CreateDirectory(shots);
            frame!.Save(Path.Combine(shots, "workspace.png"));
        }
        w.DiscardAndClose();
    }

    [AvaloniaFact]
    public void Inspector_shows_the_effect_stack_and_viewer_renders_effects()
    {
        var w = ShowWindow();
        Import(w, MakeClip());
        w.PlaceMediaAtPlayhead(w.Session!.Project.Media[0].Id);
        var clip = w.Timeline.SelectedClipId!;
        var engine = w.Session.Engine;
        var light = engine.Execute("Light", [new AddEffect(clip, "light")]).CreatedIds[0];
        Assert.True(engine.Execute("Look", [
            new AddEffect(clip, "vignette"),
            new SetParam(clip, $"effect.{light}.intensity", 140),
            new SetKeyframe(clip, "transform.scale", 0, 100),
            new SetKeyframe(clip, "transform.scale", 89, 120, Easing.EaseInOut),
        ]).Success);
        w.Timeline.SetPlayhead(0);
        Dispatcher.UIThread.RunJobs();
        Pump(() => !w.Viewer.IsRendering && w.Viewer.StatusText.Contains('×'));

        var texts = w.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToList();
        Assert.Contains("Point Light", texts);
        Assert.Contains("Vignette", texts);
        Assert.Contains("Scale", texts);
        Assert.Contains(w.GetVisualDescendants().OfType<Button>(), b => b.Content as string == "◆"); // scale key at frame 0

        var frame = w.CaptureRenderedFrame();
        var shots = Environment.GetEnvironmentVariable("ADENVO_SCREENSHOT_DIR");
        if (!string.IsNullOrEmpty(shots)) frame!.Save(Path.Combine(shots, "effects.png"));
        w.DiscardAndClose();
    }

    [AvaloniaFact]
    public void Ctrl_T_adds_an_editable_title_above_the_video()
    {
        var w = ShowWindow();
        Import(w, MakeClip());
        w.PlaceMediaAtPlayhead(w.Session!.Project.Media[0].Id);
        w.Timeline.SetPlayhead(15);
        w.KeyPressQwerty(PhysicalKey.T, RawInputModifiers.Control);
        Dispatcher.UIThread.RunJobs();
        var seq = w.Session.Project.ActiveSequence;
        var title = Assert.Single(seq.Tracks.SelectMany(t => t.Clips), c => c.IsTitle);
        Assert.Equal(15, title.Start);
        Assert.Equal(seq.Tracks.Last(t => t.Kind == TrackKind.Video).Id, seq.FindClip(title.Id)!.Value.Track.Id); // on top
        Assert.Equal(title.Id, w.Timeline.SelectedClipId);

        var engine = w.Session.Engine;
        Assert.True(engine.Execute("Style", [new SetTitle(title.Id, title.Title! with { Text = "Adenvo Frame", FontSize = 120, OutlineWidth = 3, BackgroundOpacity = 45 }),
            new SetParam(title.Id, "transform.positionY", 300)]).Success);
        Dispatcher.UIThread.RunJobs();
        var texts = w.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToList();
        Assert.Contains("Title", texts);
        Assert.Contains("Outline", texts);
        Assert.Contains(w.GetVisualDescendants().OfType<TextBox>(), t => t.Text == "Adenvo Frame");
        w.Timeline.SetPlayhead(20);
        Pump(() => !w.Viewer.IsRendering && w.Viewer.StatusText.Contains('×'));
        var frame = w.CaptureRenderedFrame();
        var shots = Environment.GetEnvironmentVariable("ADENVO_SCREENSHOT_DIR");
        if (!string.IsNullOrEmpty(shots)) frame!.Save(Path.Combine(shots, "title.png"));
        w.DiscardAndClose();
    }

    [AvaloniaFact]
    public void Ctrl_D_adds_a_transition_shown_on_timeline_and_inspector()
    {
        var w = ShowWindow();
        Import(w, MakeClip());
        w.PlaceMediaAtPlayhead(w.Session!.Project.Media[0].Id);
        w.Timeline.SetPlayhead(80); // nearest edge: the end of the clip -> fade out
        w.KeyPressQwerty(PhysicalKey.D, RawInputModifiers.Control);
        Dispatcher.UIThread.RunJobs();
        var t = Assert.Single(w.Session.Project.ActiveSequence.Tracks.SelectMany(x => x.Transitions));
        Assert.Equal("cross_dissolve", t.Type);
        Assert.Null(t.ToClipId);
        Assert.Contains(w.GetVisualDescendants().OfType<ComboBox>(), c => c.SelectedItem as string == "Cross Dissolve");
        Pump(() => !w.Viewer.IsRendering && w.Viewer.StatusText.Contains('×'));
        var frame = w.CaptureRenderedFrame();
        var shots = Environment.GetEnvironmentVariable("ADENVO_SCREENSHOT_DIR");
        if (!string.IsNullOrEmpty(shots)) frame!.Save(Path.Combine(shots, "transition.png"));
        w.DiscardAndClose();
    }

    [AvaloniaFact]
    public async Task Home_lists_saved_projects_and_tabs_hold_several_projects()
    {
        var w = ShowWindow();
        Import(w, MakeClip());
        w.PlaceMediaAtPlayhead(w.Session!.Project.Media[0].Id);
        var path = Path.Combine(_dir, "first.afproj");
        Assert.True(await w.ActiveEditor!.SaveAsyncForTest(path));
        Pump(() => RecentProjects.Load().FirstOrDefault()?.Thumbnail is { } th && File.Exists(th), 20000);
        var recent = Assert.Single(RecentProjects.Load());
        Assert.Equal("first", recent.Name);
        Assert.Equal("1920×1080 · 30 fps", recent.Format);

        var second = w.NewUntitledTab();
        Assert.Equal(2, w.Editors.Count);
        Assert.Same(second, w.ActiveEditor);
        w.KeyPressQwerty(PhysicalKey.Tab, RawInputModifiers.Control); // -> Home
        Dispatcher.UIThread.RunJobs();
        Assert.Null(w.ActiveEditor);
        var texts = w.GetVisualDescendants().OfType<TextBlock>().Select(x => x.Text).ToList();
        Assert.Contains("Recent projects", texts);
        Assert.Contains("first", texts);

        // Opening an already open project switches to its tab instead of loading it twice.
        await w.OpenProjectAsync(path);
        Assert.Equal(2, w.Editors.Count);
        Assert.Equal(Path.GetFullPath(path), w.Session!.ProjectPath);

        // Ctrl+W closes a clean tab without asking.
        w.KeyPressQwerty(PhysicalKey.W, RawInputModifiers.Control);
        Pump(() => w.Editors.Count == 1);
        var shots = Environment.GetEnvironmentVariable("ADENVO_SCREENSHOT_DIR");
        w.KeyPressQwerty(PhysicalKey.Tab, RawInputModifiers.Control);
        Dispatcher.UIThread.RunJobs();
        if (!string.IsNullOrEmpty(shots))
        {
            // The headless renderer only has a frame after it has rendered the new tab; wait for it (screenshot-only path).
            Avalonia.Media.Imaging.WriteableBitmap? frame = null;
            for (var i = 0; i < 50 && (frame = w.CaptureRenderedFrame()) is null; i++) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(30); }
            Assert.NotNull(frame);
            frame!.Save(Path.Combine(shots, "home.png"));
        }
        w.DiscardAndClose();
    }

    [AvaloniaFact]
    public void Razor_tool_cuts_where_clicked_and_V_returns_to_selection()
    {
        var w = ShowWindow();
        Import(w, MakeClip());
        w.PlaceMediaAtPlayhead(w.Session!.Project.Media[0].Id);
        w.KeyPressQwerty(PhysicalKey.C, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        var tl = w.Timeline;
        Assert.Equal(Adenvo.Frame.App.Controls.TimelineControl.EditTool.Razor, tl.Tool);
        var x = Adenvo.Frame.App.Controls.TimelineControl.HeaderWidth + (40 - tl.ScrollFrames) * tl.PixelsPerFrame + tl.PixelsPerFrame / 4;
        var y = Adenvo.Frame.App.Controls.TimelineControl.RulerHeight + tl.TrackHeight / 2;
        var at = tl.TranslatePoint(new Point(x, y), w)!.Value;
        w.MouseDown(at, MouseButton.Left);
        w.MouseUp(at, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        var cuts = w.Session.Project.ActiveSequence.Tracks.SelectMany(t => t.Clips).Select(c => c.Start).Order().ToList();
        Assert.Equal([0L, 0L, 40L, 40L], cuts); // linked video + audio cut together at frame 40
        w.KeyPressQwerty(PhysicalKey.V, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(Adenvo.Frame.App.Controls.TimelineControl.EditTool.Select, tl.Tool);
        w.DiscardAndClose();
    }

    [AvaloniaFact]
    public async Task Sound_library_places_original_effects_on_audio_tracks()
    {
        var w = ShowWindow();
        Import(w, MakeClip());
        w.PlaceMediaAtPlayhead(w.Session!.Project.Media[0].Id);
        w.ActiveEditor!.ShowLeftTab("Sounds");
        Dispatcher.UIThread.RunJobs();
        Assert.Contains(w.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "Cinematic Hit");
        await w.ActiveEditor.PlaceSoundAsync("cinematic_hit", 30, null);
        await w.ActiveEditor.PlaceSoundAsync("cinematic_hit", 60, null); // reuses the imported media
        var seq = w.Session.Project.ActiveSequence;
        Assert.Single(w.Session.Project.Media, m => m.Name == "Cinematic Hit (SFX)");
        var sfxClips = seq.Tracks.Where(t => t.Kind == Adenvo.Frame.Core.Model.TrackKind.Audio).SelectMany(t => t.Clips)
            .Where(c => w.Session.Project.FindMedia(c.MediaId)!.Name.EndsWith("(SFX)")).ToList();
        Assert.Equal([30L, 60L], sfxClips.Select(c => c.Start).Order());
        Pump(() => !w.Viewer.IsRendering);
        var shots = Environment.GetEnvironmentVariable("ADENVO_SCREENSHOT_DIR");
        if (!string.IsNullOrEmpty(shots)) w.CaptureRenderedFrame()!.Save(Path.Combine(shots, "sounds.png"));
        w.DiscardAndClose();
    }

    [AvaloniaFact]
    public void Dragging_a_mask_handle_in_the_monitor_moves_the_mask_as_one_undo_step()
    {
        var w = ShowWindow();
        Import(w, MakeClip());
        w.PlaceMediaAtPlayhead(w.Session!.Project.Media[0].Id);
        var clip = w.Timeline.SelectedClipId!;
        var mask = w.Session.Engine.Execute("Mask", [new AddMask(clip, Adenvo.Frame.Core.Model.MaskShape.Ellipse)]).CreatedIds[0];
        w.Timeline.SetPlayhead(10);
        Dispatcher.UIThread.RunJobs();
        var overlay = w.Viewer.MaskOverlay;
        Assert.True(overlay.IsHitTestVisible);
        var centre = overlay.TranslatePoint(new Point(overlay.Bounds.Width / 2, overlay.Bounds.Height / 2), w)!.Value;
        w.MouseDown(centre, MouseButton.Left);
        for (var i = 1; i <= 4; i++) { w.MouseMove(centre + new Point(10 * i, 0)); Dispatcher.UIThread.RunJobs(); }
        w.MouseUp(centre + new Point(40, 0), MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        var cx = w.Session.Project.ActiveSequence.FindClip(clip)!.Value.Clip.Masks.Single().Params["centerX"].Value;
        // 40 view px over a 640 px-wide clip picture shown at overlay scale.
        var expected = 50 + 40 / (overlay.Bounds.Width / w.Session.Project.ActiveSequence.Width * 1920) * 100;
        Assert.InRange(cx, expected - 0.6, expected + 0.6);
        var shots = Environment.GetEnvironmentVariable("ADENVO_SCREENSHOT_DIR");
        Pump(() => !w.Viewer.IsRendering);
        if (!string.IsNullOrEmpty(shots)) w.CaptureRenderedFrame()!.Save(Path.Combine(shots, "masks.png"));
        w.Session.Engine.Undo(); // the whole drag is one step
        Assert.Equal(50, w.Session.Project.ActiveSequence.FindClip(clip)!.Value.Clip.Masks.Single().Params["centerX"].Value);
        Assert.Equal(mask, w.Session.Project.ActiveSequence.FindClip(clip)!.Value.Clip.Masks.Single().Id);
        w.DiscardAndClose();
    }

    private static Point ClipPoint(MainWindow w, long frame, int trackIndex)
    {
        var tl = w.Timeline;
        var x = Adenvo.Frame.App.Controls.TimelineControl.HeaderWidth + (frame - tl.ScrollFrames) * tl.PixelsPerFrame;
        var y = Adenvo.Frame.App.Controls.TimelineControl.RulerHeight + tl.TrackHeight * (trackIndex + 0.5);
        return tl.TranslatePoint(new Point(x, y), w)!.Value;
    }

    [AvaloniaFact]
    public void Copy_paste_duplicate_and_the_right_click_menu_edit_clips()
    {
        var w = ShowWindow();
        Import(w, MakeClip());
        w.PlaceMediaAtPlayhead(w.Session!.Project.Media[0].Id); // video + linked audio, frames 0..90
        Assert.NotNull(w.Timeline.SelectedClipId);

        w.KeyPressQwerty(PhysicalKey.C, RawInputModifiers.Control);
        w.Timeline.SetPlayhead(150);
        w.KeyPressQwerty(PhysicalKey.V, RawInputModifiers.Control);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(4, ClipCount(w));
        Assert.Contains(w.Session.Project.ActiveSequence.Tracks[0].Clips, c => c.Start == 150);
        Assert.Contains("Pasted", w.StatusText);

        // Paste over existing clips is refused and explained; nothing changes.
        w.Timeline.SetPlayhead(10);
        w.KeyPressQwerty(PhysicalKey.V, RawInputModifiers.Control);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(4, ClipCount(w));
        Assert.Contains("Paste failed", w.StatusText);

        // Ctrl+Shift+D places a copy right after the selection (the pasted clips end at 240).
        w.KeyPressQwerty(PhysicalKey.D, RawInputModifiers.Control | RawInputModifiers.Shift);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(6, ClipCount(w));
        Assert.Contains(w.Session.Project.ActiveSequence.Tracks[0].Clips, c => c.Start == 240);

        // Right-click a clip: a menu with clip actions; its Delete removes the clip and its audio in one undo step.
        w.Timeline.ZoomToFit();
        Dispatcher.UIThread.RunJobs();
        var p = ClipPoint(w, 30, 0);
        w.MouseDown(p, MouseButton.Right); w.MouseUp(p, MouseButton.Right);
        Dispatcher.UIThread.RunJobs();
        var menu = w.ActiveEditor!.LastContextMenu!;
        var items = menu.Items.OfType<MenuItem>().ToList();
        Assert.Contains(items, i => i.Header as string == "Duplicate");
        Assert.Contains(items, i => i.Header as string == "Add effect");
        items.First(i => i.Header as string == "Delete").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
        menu.Close();
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(4, ClipCount(w));
        Assert.DoesNotContain(w.Session.Project.ActiveSequence.Tracks.SelectMany(t => t.Clips), c => c.Start == 0);
        w.DiscardAndClose();
    }

    [AvaloniaFact]
    public async Task Shared_adenvo_package_opens_with_every_edit_after_the_originals_are_gone()
    {
        var w = ShowWindow();
        var source = Path.Combine(_dir, "sender");
        Directory.CreateDirectory(source);
        var clipFile = Path.Combine(source, "shot.mp4");
        File.Move(MakeClip(), clipFile);
        Import(w, clipFile);
        w.PlaceMediaAtPlayhead(w.Session!.Project.Media[0].Id);
        var clip = w.Timeline.SelectedClipId!;
        Assert.True(w.Session.Engine.Execute("Look", [new AddEffect(clip, "curves")]).Success);
        w.AddTitleAtPlayhead();
        var expected = w.Session.Project;

        var package = Path.Combine(_dir, "My edit.adenvo");
        string? created = null;
        w.ActiveEditor!.PackageCreated += p => created = p;
        var share = w.ActiveEditor.SharePackageAsync(package);
        Pump(() => share.IsCompleted, 60000);
        await share;
        Assert.Equal(package, created);
        Assert.Contains("Packaged 1 media file", w.StatusText);
        w.DiscardAndClose();

        // The receiver: the originals are gone, only the .adenvo file exists.
        // Background thumbnail/filmstrip readers may still hold the file for a moment.
        for (var attempt = 0; Directory.Exists(source); attempt++)
        {
            try { Directory.Delete(source, recursive: true); }
            catch (IOException) when (attempt < 100) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(100); }
        }
        MainWindow.AutoConfirmUnpack = true;
        try
        {
            var r = new MainWindow(null) { Width = 1440, Height = 900 };
            r.Show();
            Dispatcher.UIThread.RunJobs();
            var open = r.OpenProjectAsync(package);
            Pump(() => open.IsCompleted, 60000);
            await open;
            Assert.NotNull(r.Session);
            Assert.Empty(r.Session!.OfflineMedia);
            var seq = r.Session.Project.ActiveSequence;
            Assert.Equal(expected.ActiveSequence.Tracks.Sum(t => t.Clips.Count), seq.Tracks.Sum(t => t.Clips.Count));
            Assert.Equal("curves", seq.FindClip(clip)!.Value.Clip.Effects.Single().Type);
            Assert.Contains(seq.Tracks.SelectMany(t => t.Clips), c => c.IsTitle);
            Assert.StartsWith(Path.Combine(_dir, "My edit"), r.Session.ProjectPath);
            // It keeps editing and saving like any project.
            r.Timeline.SetPlayhead(45);
            r.KeyPressQwerty(PhysicalKey.S, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
            Assert.True(r.Session.IsDirty);
            r.DiscardAndClose();
        }
        finally { MainWindow.AutoConfirmUnpack = false; }
    }

    [AvaloniaFact]
    public void Cuts_order_drops_previews_and_auto_color_work_in_the_editor()
    {
        var w = ShowWindow();
        var file = MakeClip();
        Import(w, file);
        var id = w.Session!.Project.Media[0].Id;
        w.PlaceMediaAtPlayhead(id);                 // 0..90
        w.Timeline.SetPlayhead(90);
        w.PlaceMediaAtPlayhead(id);                 // 90..180, touching the first
        w.Timeline.ZoomToFit();
        Dispatcher.UIThread.RunJobs();
        var editor = w.ActiveEditor!;
        var v1 = w.Session.Project.ActiveSequence.Tracks[0];
        var left = v1.Clips[0];

        // Double-click on the cut between the two clips adds a cross dissolve there.
        // (The headless platform does not synthesise double-clicks, so the detected edit point is used directly.)
        var cut = ClipPoint(w, 90, 0);
        var junction = w.Timeline.JunctionAt(w.TranslatePoint(cut, w.Timeline)!.Value);
        Assert.NotNull(junction);
        Assert.Equal(90, junction!.Value.Frame);
        editor.AddTransitionAtCut(junction.Value.Left.Id, "cross_dissolve");
        Dispatcher.UIThread.RunJobs();
        var transition = Assert.Single(w.Session.Project.ActiveSequence.Tracks[0].Transitions);
        Assert.Equal(left.Id, transition.FromClipId);

        // Bring the first clip forward onto a new V2 (layer order), then back.
        w.Timeline.Select(left.Id);
        w.KeyPressQwerty(PhysicalKey.BracketRight, RawInputModifiers.Control);
        Dispatcher.UIThread.RunJobs();
        var videos = w.Session.Project.ActiveSequence.Tracks.Where(t => t.Kind == TrackKind.Video).ToList();
        Assert.Equal(2, videos.Count);
        Assert.Contains(videos[1].Clips, c => c.Id == left.Id);
        w.KeyPressQwerty(PhysicalKey.BracketLeft, RawInputModifiers.Control);
        Dispatcher.UIThread.RunJobs();
        Assert.Contains(w.Session.Project.ActiveSequence.Tracks[0].Clips, c => c.Id == left.Id);

        // Files dropped from Explorer onto the timeline are imported and placed at the drop point.
        var second = Path.Combine(_dir, "second.mp4");
        File.Copy(file, second);
        var drop = editor.ImportAndPlaceAsync([second], 300, null);
        Pump(() => drop.IsCompleted, 30000);
        Assert.Equal(2, w.Session.Project.Media.Count);
        Assert.Contains(w.Session.Project.ActiveSequence.Tracks[0].Clips, c => c.Start == 300);

        // Effects browser shows picture cards; hovering one previews it on the selected clip without changing the project.
        var revision = w.Session.Engine.Revision;
        w.Timeline.Select(left.Id);
        w.Timeline.SetPlayhead(10);
        editor.ShowLeftTab("Effects");
        Dispatcher.UIThread.RunJobs();
        Assert.True(w.GetVisualDescendants().OfType<Image>().Count(i => i.Width is double.NaN or > 0) > 10);
        var card = w.GetVisualDescendants().OfType<TextBlock>().First(t => t.Text == "Black & White").FindAncestorOfType<Border>()!;
        card.BringIntoView();
        for (var i = 0; i < 5; i++) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(20); }
        var cardPoint = card.TranslatePoint(new Point(20, 20), w)!.Value;
        w.MouseMove(cardPoint);
        Dispatcher.UIThread.RunJobs();
        Assert.True(w.Viewer.IsPreviewing);
        Pump(() => w.Viewer.StatusText.StartsWith("PREVIEW"));
        Assert.Equal(revision, w.Session.Engine.Revision);
        w.MouseMove(new Point(5, 5));
        Dispatcher.UIThread.RunJobs();
        Assert.False(w.Viewer.IsPreviewing);

        // Color tab: Auto measures the real frame and sets Color Correction in one undo step.
        editor.ShowRightTab("Color");
        Dispatcher.UIThread.RunJobs();
        var auto = editor.ColorTab.AutoAsync(left.Id);
        Pump(() => auto.IsCompleted, 30000);
        Assert.NotNull(auto.Result);
        Assert.Contains(w.Session.Project.ActiveSequence.FindClip(left.Id)!.Value.Clip.Effects, e => e.Type == "color");
        Assert.Equal("Auto light & color", w.Session.Engine.UndoLabel);
        var shots = Environment.GetEnvironmentVariable("ADENVO_SCREENSHOT_DIR");
        if (!string.IsNullOrEmpty(shots)) { Pump(() => !w.Viewer.IsRendering); w.CaptureRenderedFrame()!.Save(Path.Combine(shots, "color-tab.png")); }
        editor.ShowRightTab("Effect Controls");
        editor.ShowLeftTab("Project");
        w.DiscardAndClose();
    }

    [AvaloniaFact]
    public async Task Export_each_selected_clip_and_as_package_and_grade_with_wheels_and_scopes()
    {
        var w = ShowWindow();
        Import(w, MakeClip());
        var id = w.Session!.Project.Media[0].Id;
        w.PlaceMediaAtPlayhead(id);
        w.Timeline.SetPlayhead(120);
        w.PlaceMediaAtPlayhead(id);
        w.ActiveEditor!.SelectAll();
        var selected = w.Timeline.SelectedClipIds.ToList();

        var export = new ExportWindow(w.Session, selected);
        export.Show(w);
        var status = await export.RunEachForTestAsync(Path.Combine(_dir, "parts.mp4"), sizeIndex: 3); // 25 % keeps memory low on small machines
        Assert.True(status.Contains("2 files exported"), status);
        Assert.Equal(2, export.Outputs.Count);
        Assert.All(export.Outputs, f => Assert.True(new FileInfo(f).Length > 1000, f));
        Assert.Contains(export.Outputs, f => Path.GetFileName(f).StartsWith("parts - 01"));
        var pkg = await export.RunPackageForTestAsync(Path.Combine(_dir, "share.adenvo"));
        Assert.Contains("Done", pkg);
        Assert.True(Adenvo.Frame.Core.Persistence.ProjectPackage.LooksLikePackage(Path.Combine(_dir, "share.adenvo")));
        export.Close();

        // Color tab: scopes read the monitor's frame; a wheel drag is one undo step on a Color Wheels effect.
        var editor = w.ActiveEditor!;
        var clip = w.Session.Project.ActiveSequence.Tracks[0].Clips[0].Id;
        w.Timeline.Select(clip);
        w.Timeline.SetPlayhead(10);
        editor.ShowRightTab("Color");
        Pump(() => !w.Viewer.IsRendering && w.Viewer.StatusText.Contains('×'));
        Dispatcher.UIThread.RunJobs();
        w.Timeline.SetPlayhead(11);
        Pump(() => !w.Viewer.IsRendering && w.Viewer.StatusText.Contains('×'));
        Dispatcher.UIThread.RunJobs();
        Assert.Contains(w.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "No clipping." || (t.Text ?? "").StartsWith("⚠"));
        var wheel = w.GetVisualDescendants().OfType<Adenvo.Frame.App.Controls.ColorWheel>().First();
        var revision = w.Session.Engine.Revision;
        wheel.Set(30, 60, "test-wheel");
        wheel.Set(35, 70, "test-wheel");
        Dispatcher.UIThread.RunJobs();
        var fx = w.Session.Project.ActiveSequence.FindClip(clip)!.Value.Clip.Effects.Single(e => e.Type == "color_wheels");
        Assert.Equal(70, fx.Params["liftAmount"].At(0));
        Assert.True(w.Session.Engine.Revision > revision);
        // The whole drag (adding the effect included) is one undo step.
        w.Session.Engine.Undo();
        Assert.DoesNotContain(w.Session.Project.ActiveSequence.FindClip(clip)!.Value.Clip.Effects, e => e.Type == "color_wheels");
        w.Session.Engine.Redo();
        var shots = Environment.GetEnvironmentVariable("ADENVO_SCREENSHOT_DIR");
        if (!string.IsNullOrEmpty(shots)) { Pump(() => !w.Viewer.IsRendering); w.CaptureRenderedFrame()!.Save(Path.Combine(shots, "color-wheels.png")); }
        editor.ShowRightTab("Effect Controls");
        w.DiscardAndClose();
    }

    [AvaloniaFact]
    public void Keyframe_graph_retimes_keys_visually_and_zoom_slider_keeps_the_playhead()
    {
        var w = ShowWindow();
        Import(w, MakeClip());
        w.PlaceMediaAtPlayhead(w.Session!.Project.Media[0].Id);
        var editor = w.ActiveEditor!;
        var clip = w.Timeline.SelectedClipId!;
        editor.ApplyAnimation("fade_in"); // opacity keys at 0 and ~18
        w.Timeline.SetPlayhead(5);
        Dispatcher.UIThread.RunJobs();
        var inspector = w.GetVisualDescendants().OfType<Adenvo.Frame.App.Controls.InspectorPanel>().Single();
        var graph = Assert.Single(inspector.Graphs);
        Assert.Equal(2, graph.Keys.Count);
        // Drag the second key later and lower in one gesture: one undo step.
        graph.MoveKey(1, 40, 80);
        graph.MoveKey(1, 45, 70);
        Dispatcher.UIThread.RunJobs();
        var opacity = w.Session.Project.ActiveSequence.FindClip(clip)!.Value.Clip.Transform.Opacity;
        Assert.Equal([0L, 45L], opacity.Keys.Select(k => k.Frame));
        Assert.Equal(70, opacity.Keys[1].Value);
        Assert.Equal("Move keyframe", w.Session.Engine.UndoLabel);
        w.Session.Engine.Undo();
        Assert.NotEqual(45L, w.Session.Project.ActiveSequence.FindClip(clip)!.Value.Clip.Transform.Opacity.Keys[1].Frame);

        // Zoom slider: zooming keeps the playhead at the same place on screen.
        w.Timeline.SetPlayhead(45);
        Dispatcher.UIThread.RunJobs();
        double Px() => (w.Timeline.Playhead - w.Timeline.ScrollFrames) * w.Timeline.PixelsPerFrame;
        var before = Px();
        var ppf = w.Timeline.PixelsPerFrame;
        editor.ZoomAtPlayhead(2);
        Assert.Equal(ppf * 2, w.Timeline.PixelsPerFrame, 3);
        Assert.InRange(Px(), before - 2, before + 2);
        var shots = Environment.GetEnvironmentVariable("ADENVO_SCREENSHOT_DIR");
        if (!string.IsNullOrEmpty(shots)) { Pump(() => !w.Viewer.IsRendering); w.CaptureRenderedFrame()!.Save(Path.Combine(shots, "keyframes.png")); }
        w.DiscardAndClose();
    }

    [AvaloniaFact]
    public async Task Bin_drag_freeze_frame_clip_keyframes_title_templates_and_remove_media()
    {
        var w = ShowWindow();
        Import(w, MakeClip());
        var editor = w.ActiveEditor!;
        editor.ShowLeftTab("Project");
        w.Timeline.ZoomToFit();
        Dispatcher.UIThread.RunJobs();

        // Real pointer drag from the Project panel tile onto the timeline (no OS drag-and-drop involved).
        var tile = w.GetVisualDescendants().OfType<Adenvo.Frame.App.Controls.MediaBinPanel>().Single()
            .GetVisualDescendants().OfType<TextBlock>().First(t => t.Text == "bars.mp4").FindAncestorOfType<Border>()!;
        var from = tile.TranslatePoint(new Point(tile.Bounds.Width / 2, 30), w)!.Value;
        var to = ClipPoint(w, 0, 0) + new Point(4, 0);
        w.MouseDown(from, MouseButton.Left);
        Assert.True(w.GetVisualDescendants().OfType<Adenvo.Frame.App.Controls.MediaBinPanel>().Single().SelectedMediaId is not null, $"press reached the tile at {from}, tile bounds {tile.Bounds}");
        w.MouseMove(from + new Point(20, 10));
        w.MouseMove(to);
        w.MouseUp(to, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        Assert.True(ClipCount(w) == 2, $"video + linked audio placed by the drag; status: {w.StatusText}; from {from} to {to}"); // video + linked audio
        var clip = w.Session!.Project.ActiveSequence.Tracks[0].Clips.Single();

        // Freeze frame: 3 s still at the playhead, the rest moves later.
        w.Timeline.SetPlayhead(30);
        var freeze = editor.FreezeFrameAsync();
        Pump(() => freeze.IsCompleted, 30000);
        await freeze;
        var v1 = w.Session.Project.ActiveSequence.Tracks[0].Clips;
        Assert.Equal(3, v1.Count);
        Assert.Contains(v1, c => c.Start == 30 && c.Length == 90 && w.Session.Project.FindMedia(c.MediaId)!.IsStill);
        Assert.Contains(v1, c => c.Start == 120);
        Assert.Equal(180, w.Session.Project.ActiveSequence.Duration);
        Assert.Equal("Freeze frame", w.Session.Engine.UndoLabel);

        // Keyframes show on the clip and can be dragged there.
        w.Timeline.Select(clip.Id);
        editor.ApplyAnimation("fade_in");
        w.Timeline.ZoomToFit();
        Dispatcher.UIThread.RunJobs();
        var keyed = w.Session.Project.ActiveSequence.FindClip(clip.Id)!.Value.Clip;
        var lastKey = keyed.Transform.Opacity.Keys[^1].Frame;
        var tl = w.Timeline;
        double KeyX(long f) => Adenvo.Frame.App.Controls.TimelineControl.HeaderWidth + (keyed.Start + f - tl.ScrollFrames) * tl.PixelsPerFrame;
        var keyY = Adenvo.Frame.App.Controls.TimelineControl.RulerHeight + tl.TrackHeight - 3 - 6;
        var keyPt = tl.TranslatePoint(new Point(KeyX(lastKey), keyY), w)!.Value;
        var keyTo = tl.TranslatePoint(new Point(KeyX(lastKey) - 5 * tl.PixelsPerFrame, keyY), w)!.Value;
        w.MouseDown(keyPt, MouseButton.Left); w.MouseMove(keyTo); w.MouseUp(keyTo, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(lastKey - 5, w.Session.Project.ActiveSequence.FindClip(clip.Id)!.Value.Clip.Transform.Opacity.Keys[^1].Frame);

        // Title template: styled, positioned, animated title in one step.
        w.Timeline.SetPlayhead(0);
        editor.AddTitleTemplate("lower_third");
        var title = w.Session.Project.ActiveSequence.Tracks.SelectMany(t => t.Clips).Single(c => c.IsTitle);
        Assert.Equal(75, title.Title!.BackgroundOpacity);
        Assert.True(title.Transform.PositionX.IsAnimated);
        Assert.Equal("Title: Lower third", w.Session.Engine.UndoLabel);

        // Removing used media removes its clips too (after confirming); one undo brings everything back.
        var before = ClipCount(w);
        EditorView.AutoConfirmRemove = true;
        try { await editor.RemoveMediaAsync(clip.MediaId); }
        finally { EditorView.AutoConfirmRemove = false; }
        Assert.Null(w.Session.Project.FindMedia(clip.MediaId));
        Assert.True(ClipCount(w) < before);
        w.Session.Engine.Undo();
        Assert.Equal(before, ClipCount(w));
        var shots = Environment.GetEnvironmentVariable("ADENVO_SCREENSHOT_DIR");
        if (!string.IsNullOrEmpty(shots)) { editor.ShowLeftTab("Effects"); Pump(() => !w.Viewer.IsRendering); w.CaptureRenderedFrame()!.Save(Path.Combine(shots, "templates.png")); editor.ShowLeftTab("Project"); }
        w.DiscardAndClose();
    }

    [AvaloniaFact]
    public void Rate_stretch_corner_pin_snapping_and_track_solo_work_in_the_editor()
    {
        var w = ShowWindow();
        Import(w, MakeClip());
        w.PlaceMediaAtPlayhead(w.Session!.Project.Media[0].Id); // 0..90 with audio
        var editor = w.ActiveEditor!;
        var clip = w.Timeline.SelectedClipId!;
        w.Timeline.ZoomToFit();
        Dispatcher.UIThread.RunJobs();

        // Rate Stretch (R): drag the clip's end from 90 to 45 frames → 200 % speed.
        w.KeyPressQwerty(PhysicalKey.R, RawInputModifiers.None);
        var tl = w.Timeline;
        var from = ClipPoint(w, 60, 0);
        var to = from - new Point(45 * tl.PixelsPerFrame, 0);
        w.MouseDown(from, MouseButton.Left); w.MouseMove(to); w.MouseUp(to, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        var c = w.Session.Project.ActiveSequence.FindClip(clip)!.Value.Clip;
        Assert.InRange(c.Speed, 1.9, 2.1);
        Assert.InRange(c.Length, 43, 47);
        Assert.Contains(w.Session.Project.ActiveSequence.Tracks.Where(t => t.Kind == TrackKind.Audio).SelectMany(t => t.Clips), a => Math.Abs(a.Speed - c.Speed) < 1e-9); // linked audio too
        w.KeyPressQwerty(PhysicalKey.V, RawInputModifiers.None);

        // Monitor: dragging close to the centre snaps to it exactly; Ctrl + corner drag adds a corner pin.
        w.Timeline.Select(clip);
        w.Timeline.SetPlayhead(5);
        Dispatcher.UIThread.RunJobs();
        var overlay = w.Viewer.MaskOverlay;
        const double pad = Adenvo.Frame.App.Controls.MaskOverlay.Pad;
        var centre = overlay.TranslatePoint(new Point(overlay.Bounds.Width / 2, overlay.Bounds.Height / 2), w)!.Value;
        var grab = centre + new Point(40, 30);
        w.MouseDown(grab, MouseButton.Left); w.MouseMove(grab + new Point(3, -2)); w.MouseUp(grab + new Point(3, -2), MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        var t = w.Session.Project.ActiveSequence.FindClip(clip)!.Value.Clip.Transform;
        Assert.Equal(0, t.PositionX.Value); // 3 px is within the snap distance of the centre
        Assert.Equal(0, t.PositionY.Value);
        var topLeft = overlay.TranslatePoint(new Point(pad, pad), w)!.Value;
        w.MouseDown(topLeft, MouseButton.Left, RawInputModifiers.Control);
        w.MouseMove(topLeft + new Point(40, 25), RawInputModifiers.Control);
        w.MouseUp(topLeft + new Point(40, 25), MouseButton.Left, RawInputModifiers.Control);
        Dispatcher.UIThread.RunJobs();
        var pin = w.Session.Project.ActiveSequence.FindClip(clip)!.Value.Clip.Effects.Single(e => e.Type == "corner_pin");
        Assert.True(pin.Params["tlX"].Value > 3 && pin.Params["tlY"].Value > 3, $"tl {pin.Params["tlX"].Value}, {pin.Params["tlY"].Value}");
        Pump(() => !w.Viewer.IsRendering);

        // Track header: Solo on the audio track, rename and remove an empty track through the engine.
        var audio = w.Session.Project.ActiveSequence.Tracks.First(x => x.Kind == TrackKind.Audio);
        var displayIndex = w.Session.Project.ActiveSequence.Tracks.Count(x => x.Kind == TrackKind.Video);
        var soloPt = tl.TranslatePoint(new Point(Adenvo.Frame.App.Controls.TimelineControl.HeaderWidth - 70, Adenvo.Frame.App.Controls.TimelineControl.RulerHeight + tl.TrackHeight * (displayIndex + 0.5)), w)!.Value;
        w.MouseDown(soloPt, MouseButton.Left); w.MouseUp(soloPt, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        Assert.True(w.Session.Project.ActiveSequence.FindTrack(audio.Id)!.Solo);
        Assert.True(w.Session.Engine.Execute("Rename", [new SetTrackState(audio.Id, TrackName: "Voice")]).Success);
        Assert.True(w.Session.Engine.Execute("Track", [new AddTrack(w.Session.Project.ActiveSequenceId, TrackKind.Audio)]).Success);
        var empty = w.Session.Project.ActiveSequence.Tracks.Last(x => x.Kind == TrackKind.Audio);
        Assert.True(w.Session.Engine.Execute("Remove", [new RemoveTrack(empty.Id)]).Success);
        Assert.False(w.Session.Engine.Execute("Remove used", [new RemoveTrack(audio.Id)]).Success);
        var shots = Environment.GetEnvironmentVariable("ADENVO_SCREENSHOT_DIR");
        if (!string.IsNullOrEmpty(shots)) { editor.ShowLeftTab("Effects"); Pump(() => !w.Viewer.IsRendering); for (var i = 0; i < 20; i++) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(30); } w.CaptureRenderedFrame()!.Save(Path.Combine(shots, "speed-pin.png")); editor.ShowLeftTab("Project"); }
        w.DiscardAndClose();
    }

    [AvaloniaFact]
    public void Wheel_scrolls_effect_controls_without_changing_values()
    {
        var w = ShowWindow();
        Import(w, MakeClip());
        w.PlaceMediaAtPlayhead(w.Session!.Project.Media[0].Id);
        var clip = w.Timeline.SelectedClipId!;
        Assert.True(w.Session.Engine.Execute("Fx", [new AddEffect(clip, "light"), new AddEffect(clip, "glow"), new AddEffect(clip, "vignette")]).Success);
        w.Width = 1366; w.Height = 768;
        Dispatcher.UIThread.RunJobs();
        var inspector = w.GetVisualDescendants().OfType<Adenvo.Frame.App.Controls.InspectorPanel>().Single();
        for (var i = 0; i < 20; i++) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(20); }
        Assert.True(inspector.Extent.Height > inspector.Viewport.Height + 50, $"extent {inspector.Extent} viewport {inspector.Viewport} bounds {inspector.Bounds} texts {inspector.GetVisualDescendants().OfType<TextBlock>().Count()}");
        var revision = w.Session.Engine.Revision;
        // Wheel over a value (the place that used to swallow the wheel).
        // A value that is on screen (the Speed section now sits above Transform).
        var value = inspector.GetVisualDescendants().OfType<TextBlock>().First(t => ((t.Text ?? "").EndsWith(" %") || (t.Text ?? "").EndsWith("×")) && t.TranslatePoint(new Point(5, 5), inspector) is { } q && q.Y > 0 && q.Y < inspector.Viewport.Height - 10);
        var at = value.TranslatePoint(new Point(5, 5), w)!.Value;
        w.MouseWheel(at, new Vector(0, -3));
        Dispatcher.UIThread.RunJobs();
        Assert.True(inspector.Offset.Y > 0, "the panel scrolled");
        Assert.Equal(revision, w.Session.Engine.Revision); // no value changed
        w.DiscardAndClose();
    }

    [AvaloniaFact]
    public void Clips_copied_in_one_tab_paste_into_another_with_their_media_and_scripts_run()
    {
        var w = ShowWindow();
        Import(w, MakeClip());
        w.PlaceMediaAtPlayhead(w.Session!.Project.Media[0].Id);
        var first = w.ActiveEditor!;
        Assert.True(w.Session.Engine.Execute("Fx", [new AddEffect(w.Timeline.SelectedClipId!, "tint")]).Success);
        w.KeyPressQwerty(PhysicalKey.C, RawInputModifiers.Control);
        w.KeyPressQwerty(PhysicalKey.C, RawInputModifiers.Control | RawInputModifiers.Alt); // effects too

        var second = w.NewUntitledTab();
        Dispatcher.UIThread.RunJobs();
        Assert.Empty(w.Session!.Project.Media);
        w.Timeline.SetPlayhead(30);
        w.KeyPressQwerty(PhysicalKey.V, RawInputModifiers.Control);
        Dispatcher.UIThread.RunJobs();
        Assert.Single(w.Session.Project.Media); // the media came along
        Assert.Equal(2, ClipCount(w));
        var pasted = w.Session.Project.ActiveSequence.Tracks[0].Clips.Single();
        Assert.Equal(30, pasted.Start);
        Assert.Equal("tint", pasted.Effects.Single().Type);

        // Paste effects (Ctrl+Alt+V) and a one-click animation on the pasted clip.
        w.Timeline.Select(pasted.Id);
        w.KeyPressQwerty(PhysicalKey.V, RawInputModifiers.Control | RawInputModifiers.Alt);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(2, w.Session.Project.ActiveSequence.FindClip(pasted.Id)!.Value.Clip.Effects.Count);
        second.ApplyAnimation("fade_in");
        Assert.True(w.Session.Project.ActiveSequence.FindClip(pasted.Id)!.Value.Clip.Transform.Opacity.IsAnimated);

        // Script editor: dry run, run as one undo step, errors point at their line.
        second.OpenScriptAsync();
        Dispatcher.UIThread.RunJobs();
        var script = second.ScriptEditor!;
        script.Script = $"title \"Made by script\" at 0s length 1s\nanimate slide_in_left on @last";
        Assert.True(script.RunScript(dryRun: true).Success);
        Assert.Equal(2, ClipCount(w));
        Assert.True(script.RunScript(dryRun: false).Success);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(3, ClipCount(w));
        script.Script = "title \"x\" at 0s length 1s\nsplat @last";
        var bad = script.RunScript(dryRun: false);
        Assert.Equal(2, bad.ErrorLine);
        Assert.Contains("Line 2", script.LogText);
        Assert.Equal(3, ClipCount(w));
        Assert.Equal("Run script", w.Session.Engine.UndoLabel);
        second.Undo(); // the whole script is one step
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(2, ClipCount(w));
        var shots = Environment.GetEnvironmentVariable("ADENVO_SCREENSHOT_DIR");
        if (!string.IsNullOrEmpty(shots)) { script.Script = Adenvo.Frame.Core.Scripting.AdenvoScript.FromTimeline(w.Session.Project); Dispatcher.UIThread.RunJobs(); script.CaptureRenderedFrame()?.Save(Path.Combine(shots, "script.png")); }
        script.Close();
        _ = first;
        w.DiscardAndClose();
    }

    [AvaloniaFact]
    public void Command_palette_finds_and_runs_commands_and_curves_edit_in_the_inspector()
    {
        var w = ShowWindow();
        Import(w, MakeClip());
        w.PlaceMediaAtPlayhead(w.Session!.Project.Media[0].Id);
        var clip = w.Timeline.SelectedClipId!;

        var commands = w.PaletteCommands();
        Assert.Contains(commands, c => c.Title == "Undo" && c.Shortcut == "Ctrl+Z");
        Assert.Contains(commands, c => c.Category == "Transition");
        var palette = new CommandPalette(commands);
        palette.Show(w);
        palette.Query = "curves";
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("Apply Curves to selected clip", palette.Shown[0].Title);
        palette.Query = "zzz no such thing";
        Assert.Empty(palette.Shown);
        palette.Query = "apply curves";
        palette.RunSelected();
        Dispatcher.UIThread.RunJobs();
        palette.Chosen!.Run();
        Dispatcher.UIThread.RunJobs();
        var fx = Assert.Single(w.Session.Project.ActiveSequence.FindClip(clip)!.Value.Clip.Effects);
        Assert.Equal("curves", fx.Type);

        // The Inspector shows a curve editor; a point drag is one parameter edit and one undo step.
        w.Timeline.Select(clip);
        Dispatcher.UIThread.RunJobs();
        var editor = Assert.Single(w.GetVisualDescendants().OfType<Adenvo.Frame.App.Controls.CurvesEditor>());
        var revision = w.Session.Engine.Revision;
        editor.SimulateDrag(50, 70);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(70, w.Session.Project.ActiveSequence.FindClip(clip)!.Value.Clip.Effects[0].Params[$"{editor.Channel}50"].At(0));
        Assert.Equal(revision + 1, w.Session.Engine.Revision);
        Pump(() => !w.Viewer.IsRendering);
        var shots = Environment.GetEnvironmentVariable("ADENVO_SCREENSHOT_DIR");
        if (!string.IsNullOrEmpty(shots)) w.CaptureRenderedFrame()!.Save(Path.Combine(shots, "curves.png"));
        w.KeyPressQwerty(PhysicalKey.Z, RawInputModifiers.Control);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(50, w.Session.Project.ActiveSequence.FindClip(clip)!.Value.Clip.Effects[0].Params[$"{editor.Channel}50"].At(0));
        w.DiscardAndClose();
    }

    [AvaloniaFact]
    public void Ctrl_click_and_box_select_choose_several_clips_that_delete_together()
    {
        var w = ShowWindow();
        Import(w, MakeClip());
        var id = w.Session!.Project.Media[0].Id;
        w.PlaceMediaAtPlayhead(id);
        w.Timeline.SetPlayhead(120);
        w.PlaceMediaAtPlayhead(id);
        w.Timeline.ZoomToFit();
        Dispatcher.UIThread.RunJobs();
        var first = ClipPoint(w, 20, 0);
        var second = ClipPoint(w, 140, 0);
        w.MouseDown(first, MouseButton.Left); w.MouseUp(first, MouseButton.Left);
        w.MouseDown(second, MouseButton.Left, RawInputModifiers.Control); w.MouseUp(second, MouseButton.Left, RawInputModifiers.Control);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(2, w.Timeline.SelectedClipIds.Count);

        // Box selection from empty space below the tracks up across both video clips and their audio.
        var tl = w.Timeline;
        var below = tl.TranslatePoint(new Point(Adenvo.Frame.App.Controls.TimelineControl.HeaderWidth + 5, Adenvo.Frame.App.Controls.TimelineControl.RulerHeight + tl.TrackHeight * 2 + 10), w)!.Value;
        var top = ClipPoint(w, 200, 0) - new Point(0, tl.TrackHeight / 3);
        w.MouseDown(below, MouseButton.Left); w.MouseMove(top); w.MouseUp(top, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(4, w.Timeline.SelectedClipIds.Count);

        w.KeyPressQwerty(PhysicalKey.Delete, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        Assert.Empty(w.Session.Project.ActiveSequence.Tracks.SelectMany(t => t.Clips));
        w.KeyPressQwerty(PhysicalKey.Z, RawInputModifiers.Control); // one undo brings all back
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(4, w.Session.Project.ActiveSequence.Tracks.SelectMany(t => t.Clips).Count());
        w.DiscardAndClose();
    }

    [AvaloniaFact]
    public void Monitor_handles_move_and_scale_the_selected_clip()
    {
        var w = ShowWindow();
        Import(w, MakeClip());
        w.PlaceMediaAtPlayhead(w.Session!.Project.Media[0].Id);
        var clip = w.Timeline.SelectedClipId!;
        w.Timeline.SetPlayhead(10);
        Dispatcher.UIThread.RunJobs();
        var overlay = w.Viewer.MaskOverlay;
        const double pad = Adenvo.Frame.App.Controls.MaskOverlay.Pad;
        var view = (overlay.Bounds.Width - 2 * pad) / 1920.0;
        var centre = overlay.TranslatePoint(new Point(overlay.Bounds.Width / 2, overlay.Bounds.Height / 2), w)!.Value;
        // Grab well away from the centre (the owner reported only the centre worked).
        var grab = centre + new Point(-(overlay.Bounds.Width - 2 * pad) * 0.3, (overlay.Bounds.Height - 2 * pad) * 0.25);
        w.MouseDown(grab, MouseButton.Left); w.MouseMove(grab + new Point(50, 20)); w.MouseUp(grab + new Point(50, 20), MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        var t = w.Session.Project.ActiveSequence.FindClip(clip)!.Value.Clip.Transform;
        Assert.InRange(t.PositionX.Value, 50 / view - 1, 50 / view + 1);
        Assert.InRange(t.PositionY.Value, 20 / view - 1, 20 / view + 1);

        // Bottom-right corner handle: dragging it halfway towards the anchor halves the scale.
        var bottomRight = overlay.TranslatePoint(new Point(overlay.Bounds.Width - pad, overlay.Bounds.Height - pad), w)!.Value + new Point(50, 20);
        var anchor = centre + new Point(50, 20);
        var half = new Point((bottomRight.X + anchor.X) / 2, (bottomRight.Y + anchor.Y) / 2);
        w.MouseDown(bottomRight, MouseButton.Left); w.MouseMove(half); w.MouseUp(half, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        Assert.InRange(w.Session.Project.ActiveSequence.FindClip(clip)!.Value.Clip.Transform.Scale.Value, 48, 52);

        // Right side handle stretches only the width; just outside a corner rotates.
        var tr = w.Session.Project.ActiveSequence.FindClip(clip)!.Value.Clip.Transform;
        var halfW = (overlay.Bounds.Width - 2 * pad) / 2 * 0.5;   // half the box width at 50 %
        var rightMid = anchor + new Point(halfW, 0);
        w.MouseDown(rightMid, MouseButton.Left); w.MouseMove(rightMid + new Point(halfW, 0)); w.MouseUp(rightMid + new Point(halfW, 0), MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        tr = w.Session.Project.ActiveSequence.FindClip(clip)!.Value.Clip.Transform;
        // One-sided: the left edge stays, so the box grows from 2 to 3 half-widths (150 %) and the centre follows.
        Assert.InRange(tr.ScaleWidth.Value, 145, 155);
        Assert.Equal(100, tr.ScaleHeight.Value);
        Assert.InRange(tr.PositionX.Value, (50 + halfW / 2) / view - 3, (50 + halfW / 2) / view + 3);
        var halfH = (overlay.Bounds.Height - 2 * pad) / 2 * 0.5;
        var outside = anchor + new Point(halfW * 2 + 14, halfH + 14);   // beyond the (stretched) bottom-right corner
        w.MouseDown(outside, MouseButton.Left); w.MouseMove(anchor + new Point(-halfW, halfH * 3)); w.MouseUp(anchor + new Point(-halfW, halfH * 3), MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        Assert.NotEqual(0, w.Session.Project.ActiveSequence.FindClip(clip)!.Value.Clip.Transform.Rotation.Value);
        w.DiscardAndClose();
    }

    [AvaloniaFact]
    public void Ctrl_side_drag_stretches_both_sides_snaps_to_100_and_double_click_enters_3d_pin_mode()
    {
        var w = ShowWindow();
        Import(w, MakeClip());
        w.PlaceMediaAtPlayhead(w.Session!.Project.Media[0].Id);
        var clip = w.Timeline.SelectedClipId!;
        w.Timeline.SetPlayhead(10);
        Dispatcher.UIThread.RunJobs();
        var overlay = w.Viewer.MaskOverlay;
        const double pad = Adenvo.Frame.App.Controls.MaskOverlay.Pad;
        var bw = overlay.Bounds.Width - 2 * pad;
        var bh = overlay.Bounds.Height - 2 * pad;
        var centre = overlay.TranslatePoint(new Point(overlay.Bounds.Width / 2, overlay.Bounds.Height / 2), w)!.Value;
        Adenvo.Frame.Core.Model.ClipTransform T() => w.Session.Project.ActiveSequence.FindClip(clip)!.Value.Clip.Transform;

        // Ctrl + bottom side: both top and bottom move, the centre stays.
        var bottom = centre + new Point(0, bh / 2);
        w.MouseDown(bottom, MouseButton.Left, RawInputModifiers.Control);
        w.MouseMove(bottom + new Point(0, bh / 4), RawInputModifiers.Control);
        w.MouseUp(bottom + new Point(0, bh / 4), MouseButton.Left, RawInputModifiers.Control);
        Dispatcher.UIThread.RunJobs();
        Assert.InRange(T().ScaleHeight.Value, 145, 155);
        Assert.InRange(T().PositionY.Value, -1, 1);

        // A plain left-side drag that lands near 100 % snaps to exactly 100 and leaves the position alone.
        var left = centre - new Point(bw / 2, 0);
        w.MouseDown(left, MouseButton.Left); w.MouseMove(left - new Point(bw * 0.012, 0)); w.MouseUp(left - new Point(bw * 0.012, 0), MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(100, T().ScaleWidth.Value);
        Assert.InRange(T().PositionX.Value, -1, 1);
        Assert.Equal(100, Adenvo.Frame.App.Controls.MaskOverlay.SnapHundred(102.5));
        Assert.Equal(110, Adenvo.Frame.App.Controls.MaskOverlay.SnapHundred(110));

        // Double-click inside the picture toggles 3D mode; a corner then pins (perspective) instead of scaling.
        var inside = centre + new Point(bw * 0.2, 0);
        w.MouseDown(inside, MouseButton.Left); w.MouseUp(inside, MouseButton.Left);
        w.MouseDown(inside, MouseButton.Left); w.MouseUp(inside, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        Assert.True(overlay.DistortMode);
        Assert.True(w.Session.Engine.Execute("Reset", new SetParam(clip, "transform.scaleHeight", 100)).Success);
        Dispatcher.UIThread.RunJobs();
        var topLeft = centre - new Point(bw / 2, bh / 2);
        w.MouseDown(topLeft, MouseButton.Left); w.MouseMove(topLeft + new Point(40, 30)); w.MouseUp(topLeft + new Point(40, 30), MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        var c = w.Session.Project.ActiveSequence.FindClip(clip)!.Value.Clip;
        Assert.Contains(c.Effects, x => x.Type == "corner_pin");
        Assert.Equal(100, c.Transform.Scale.Value);
        w.DiscardAndClose();
    }

    [AvaloniaFact]
    public void Auto_key_turns_monitor_moves_into_keyframes_at_the_playhead()
    {
        var w = ShowWindow();
        Import(w, MakeClip());
        w.PlaceMediaAtPlayhead(w.Session!.Project.Media[0].Id);
        var clip = w.Timeline.SelectedClipId!;
        w.KeyPressQwerty(PhysicalKey.A, RawInputModifiers.Shift);
        Dispatcher.UIThread.RunJobs();
        Assert.True(w.Session.AutoKey);
        var overlay = w.Viewer.MaskOverlay;
        const double pad = Adenvo.Frame.App.Controls.MaskOverlay.Pad;
        var centre = overlay.TranslatePoint(new Point(overlay.Bounds.Width / 2, overlay.Bounds.Height / 2), w)!.Value;
        var grab = centre + new Point((overlay.Bounds.Width - 2 * pad) * 0.2, 0);
        void Drag(long frame, double dx)
        {
            w.Timeline.SetPlayhead(frame);
            Dispatcher.UIThread.RunJobs();
            w.MouseDown(grab, MouseButton.Left); w.MouseMove(grab + new Point(dx, 0)); w.MouseUp(grab + new Point(dx, 0), MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
        }
        Drag(2, 0.01);   // a key where it is now
        Drag(20, 40);    // and a moved one later
        var x = w.Session.Project.ActiveSequence.FindClip(clip)!.Value.Clip.Transform.PositionX;
        Assert.True(x.IsAnimated);
        Assert.Equal([2L, 20L], x.Keys.Select(k => k.Frame).ToArray());
        Assert.True(x.At(20) > x.At(2) + 10);
        Assert.InRange(x.At(11), x.At(2) + 1, x.At(20) - 1); // in between it moves

        w.KeyPressQwerty(PhysicalKey.A, RawInputModifiers.Shift);
        Dispatcher.UIThread.RunJobs();
        Assert.False(w.Session.AutoKey);
        w.DiscardAndClose();
    }

    [AvaloniaFact]
    public void Pen_draws_a_shape_where_clicked_and_titles_tab_adds_frames()
    {
        var w = ShowWindow();
        Import(w, MakeClip());
        w.PlaceMediaAtPlayhead(w.Session!.Project.Media[0].Id);
        w.Timeline.SetPlayhead(5);
        Dispatcher.UIThread.RunJobs();
        w.ActiveEditor!.ShowLeftTab("Transitions");
        w.ActiveEditor!.ShowLeftTab("Titles");

        var overlay = w.Viewer.MaskOverlay;
        const double pad = Adenvo.Frame.App.Controls.MaskOverlay.Pad;
        var view = (overlay.Bounds.Width - 2 * pad) / 1920.0;
        Point At(double x, double y) => overlay.TranslatePoint(new Point(pad + x * view, pad + y * view), w)!.Value;
        w.KeyPressQwerty(PhysicalKey.P, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        Assert.True(overlay.PenMode);
        foreach (var (x, y) in new[] { (400.0, 300.0), (1000.0, 300.0), (700.0, 800.0) })
        {
            w.MouseDown(At(x, y), MouseButton.Left); w.MouseUp(At(x, y), MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
            System.Threading.Thread.Sleep(600); // separate clicks, not a double-click
        }
        Assert.Equal(3, overlay.PenPointCount);
        w.MouseDown(At(400, 300), MouseButton.Left); w.MouseUp(At(400, 300), MouseButton.Left); // back on the first point closes it
        Dispatcher.UIThread.RunJobs();
        Assert.False(overlay.PenMode);
        var shape = w.Session.Project.ActiveSequence.Tracks.SelectMany(t => t.Clips).Single(c => c.Title is { IsShape: true });
        Assert.True(shape.Title!.ShapeFilled);
        Assert.Equal(5, shape.Start);
        // Bounds 400..1000 x 300..800 → centre (700, 550) → offset from the frame centre (960, 540).
        Assert.InRange(shape.Transform.PositionX.Value, -262, -258);
        Assert.InRange(shape.Transform.PositionY.Value, 8, 12);
        var undoTo = w.Session.Engine.Revision;

        w.ActiveEditor!.AddFrame("frame_cinema");
        Dispatcher.UIThread.RunJobs();
        var shots = Environment.GetEnvironmentVariable("ADENVO_SCREENSHOT_DIR");
        if (!string.IsNullOrEmpty(shots))
        {
            w.Timeline.SetPlayhead(10);
            Pump(() => !w.Viewer.IsRendering);
            for (var i = 0; i < 20; i++) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(30); }
            w.CaptureRenderedFrame()!.Save(Path.Combine(shots, "titles-frames-pen.png"));
        }
        Assert.Equal(2, w.Session.Project.ActiveSequence.Tracks.SelectMany(t => t.Clips).Count(c => c.Title is { IsShape: true }));
        w.KeyPressQwerty(PhysicalKey.Z, RawInputModifiers.Control); // one undo removes the frame
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(1, w.Session.Project.ActiveSequence.Tracks.SelectMany(t => t.Clips).Count(c => c.Title is { IsShape: true }));

        // Esc cancels a pen drawing without adding anything.
        w.KeyPressQwerty(PhysicalKey.P, RawInputModifiers.None);
        w.MouseDown(At(100, 100), MouseButton.Left); w.MouseUp(At(100, 100), MouseButton.Left);
        w.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        Assert.False(overlay.PenMode);
        Assert.Equal(1, w.Session.Project.ActiveSequence.Tracks.SelectMany(t => t.Clips).Count(c => c.Title is { IsShape: true }));
        _ = undoTo;
        w.DiscardAndClose();
    }

    [AvaloniaFact]
    public void Deleting_a_project_removes_its_own_files_but_never_media()
    {
        var folder = Path.Combine(_dir, "proj");
        Directory.CreateDirectory(folder);
        var project = Path.Combine(folder, "trip.adenvo");
        var media = Path.Combine(folder, "clip.mp4");
        foreach (var f in new[] { project, project + ".bak", project + ".autosave", media }) File.WriteAllText(f, "x");
        RecentProjects.Touch(project, "trip", "1080p");
        Assert.Contains(RecentProjects.Load(), r => r.Path == Path.GetFullPath(project));
        Assert.Equal(3, RecentProjects.FilesOf(project).Count);

        var removed = RecentProjects.DeleteProject(project, recycle: false); // tests do not fill the real Recycle Bin
        Assert.Equal(3, removed.Count);
        Assert.False(File.Exists(project));
        Assert.False(File.Exists(project + ".bak"));
        Assert.False(File.Exists(project + ".autosave"));
        Assert.True(File.Exists(media), "media next to the project is kept");
        Assert.DoesNotContain(RecentProjects.Load(), r => r.Path == Path.GetFullPath(project));
    }

    [AvaloniaFact]
    public void Monitor_zoom_pan_fit_fill_and_transparency_keep_handles_correct()
    {
        var w = ShowWindow();
        Import(w, MakeClip());
        w.PlaceMediaAtPlayhead(w.Session!.Project.Media[0].Id);
        var clip = w.Timeline.SelectedClipId!;
        w.Timeline.SetPlayhead(10);
        Dispatcher.UIThread.RunJobs();
        var viewer = w.Viewer;
        var overlay = viewer.MaskOverlay;
        const double pad = Adenvo.Frame.App.Controls.MaskOverlay.Pad;
        Adenvo.Frame.Core.Model.Clip C() => w.Session.Project.ActiveSequence.FindClip(clip)!.Value.Clip;
        double View() => (overlay.Bounds.Width - 2 * pad) / 1920.0; // DIPs per sequence pixel

        // Ctrl+1: 100 % = one sequence pixel per physical pixel (headless scaling is 1).
        w.KeyPressQwerty(PhysicalKey.Digit1, RawInputModifiers.Control);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(1, viewer.Zoom);
        Assert.Equal(1, View(), 3);

        // A monitor drag at 100 % moves the clip by exactly the drag distance in sequence pixels.
        var stageCentre = overlay.TranslatePoint(new Point(overlay.Bounds.Width / 2, overlay.Bounds.Height / 2), w)!.Value;
        w.MouseDown(stageCentre, MouseButton.Left); w.MouseMove(stageCentre + new Point(30, 12)); w.MouseUp(stageCentre + new Point(30, 12), MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        Assert.InRange(C().Transform.PositionX.Value, 29, 31);
        Assert.InRange(C().Transform.PositionY.Value, 11, 13);
        Assert.True(w.Session.Engine.Execute("Back", [new SetParam(clip, "transform.positionX", 0), new SetParam(clip, "transform.positionY", 0)]).Success);
        Dispatcher.UIThread.RunJobs();

        // Middle-button drag pans the view (not the clip).
        var panBefore = viewer.Pan;
        var at = stageCentre + new Point(-40, 0);
        w.MouseDown(at, MouseButton.Middle); w.MouseMove(at + new Point(25, 10)); w.MouseUp(at + new Point(25, 10), MouseButton.Middle);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(panBefore + new Vector(25, 10), viewer.Pan);
        Assert.Equal(0, C().Transform.PositionX.Value);

        // Ctrl+wheel zooms at the pointer: the sequence pixel under the pointer stays under it.
        var pointer = stageCentre + new Point(60, -20);
        Point SeqAt(Point p) { var q = w.TranslatePoint(p, overlay)!.Value; return new Point((q.X - pad) / View(), (q.Y - pad) / View()); }
        var before = SeqAt(pointer);
        w.MouseWheel(pointer, new Vector(0, 1), RawInputModifiers.Control);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(1.25, viewer.Zoom!.Value, 3);
        var after = SeqAt(pointer);
        Assert.InRange(after.X, before.X - 1, before.X + 1);
        Assert.InRange(after.Y, before.Y - 1, before.Y + 1);

        // Ctrl+0 fits again (pan reset).
        w.KeyPressQwerty(PhysicalKey.Digit0, RawInputModifiers.Control);
        Dispatcher.UIThread.RunJobs();
        Assert.Null(viewer.Zoom);
        Assert.Equal(default, viewer.Pan);

        // Fit / Fill on a rotated clip: one undo step each, rotation kept.
        Assert.True(w.Session.Engine.Execute("Rotate", [new SetParam(clip, "transform.rotation", 90)]).Success);
        viewer.SetSelection(clip);
        var fit = viewer.FitSelected(fill: false)!;
        Assert.True(fit.Success, fit.ErrorSummary);
        Assert.Equal(56.25, C().Transform.Scale.Value, 2);
        Assert.Equal(90, C().Transform.Rotation.Value);
        Assert.True(viewer.FitSelected(fill: true)!.Success);
        Assert.Equal(177.78, C().Transform.Scale.Value, 2);
        Assert.True(w.Session.Engine.Undo().Success);
        Assert.Equal(56.25, C().Transform.Scale.Value, 2);

        // Transparency grid: viewer-only; the shown frame has alpha, the project is not dirtied by it.
        Assert.True(w.Session.Engine.Execute("Small", [new SetParam(clip, "transform.scale", 40)]).Success);
        var revision = w.Session.Engine.Revision;
        viewer.ShowTransparency = true;
        Pump(() => !viewer.IsRendering);
        Dispatcher.UIThread.RunJobs();
        var bmp = Assert.IsType<Avalonia.Media.Imaging.WriteableBitmap>(viewer.DisplayedImage);
        Assert.Equal(Avalonia.Platform.AlphaFormat.Unpremul, bmp.AlphaFormat);
        Assert.Equal(revision, w.Session.Engine.Revision);
        var shotDir = Environment.GetEnvironmentVariable("ADENVO_SCREENSHOT_DIR");
        if (!string.IsNullOrEmpty(shotDir)) { for (var i = 0; i < 20; i++) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(30); } w.CaptureRenderedFrame()!.Save(Path.Combine(shotDir, "monitor-checker-fit.png")); }
        viewer.SetZoom(2);
        Pump(() => !viewer.IsRendering);
        var shots = Environment.GetEnvironmentVariable("ADENVO_SCREENSHOT_DIR");
        if (!string.IsNullOrEmpty(shots)) { for (var i = 0; i < 20; i++) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(30); } w.CaptureRenderedFrame()!.Save(Path.Combine(shots, "monitor-zoom-checker.png")); }
        viewer.ShowTransparency = false;
        Pump(() => !viewer.IsRendering);
        Assert.Equal(Avalonia.Platform.AlphaFormat.Opaque, Assert.IsType<Avalonia.Media.Imaging.WriteableBitmap>(viewer.DisplayedImage).AlphaFormat);
        w.DiscardAndClose();
    }

    [AvaloniaFact]
    public void Color_panel_sections_edit_in_place_reset_bypass_and_looks_keep_keyframes_and_order()
    {
        var w = ShowWindow();
        Import(w, MakeClip());
        w.PlaceMediaAtPlayhead(w.Session!.Project.Media[0].Id);
        var clip = w.Timeline.SelectedClipId!;
        var editor = w.ActiveEditor!;
        var e = w.Session.Engine;
        Adenvo.Frame.Core.Model.Clip C() => w.Session.Project.ActiveSequence.FindClip(clip)!.Value.Clip;
        // Existing stack: blur, Color Correction (animated exposure, constant contrast), Curves.
        Assert.True(e.Execute("Stack", [new AddEffect(clip, "gaussian_blur"), new AddEffect(clip, "color"), new AddEffect(clip, "curves")]).Success);
        var colorId = C().Effects.Single(x => x.Type == "color").Id;
        Assert.True(e.Execute("Grade", [new SetKeyframe(clip, $"effect.{colorId}.exposure", 0, 0.5), new SetKeyframe(clip, $"effect.{colorId}.exposure", 40, -0.5), new SetParam(clip, $"effect.{colorId}.contrast", 25)]).Success);
        var order = C().Effects.Select(x => x.Id).ToList();
        w.Timeline.Select(clip);
        w.Timeline.SetPlayhead(10);
        editor.ShowRightTab("Color");
        Dispatcher.UIThread.RunJobs();
        var panel = editor.ColorTab;
        panel.Rebuild();
        Dispatcher.UIThread.RunJobs();

        // Sections are there; Sky Replace is not part of the Color tab any more.
        var texts = panel.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text ?? "").ToList();
        foreach (var section in new[] { "SCOPES", "BASIC CORRECTION", "CURVES", "COLOR WHEELS", "HSL SECONDARY", "CREATIVE LOOKS", "VIGNETTE" })
            Assert.Contains(texts, t => t.StartsWith(section));
        Assert.DoesNotContain(texts, t => t.Contains("SKY", StringComparison.OrdinalIgnoreCase) && t.StartsWith("SKY"));

        // A slider drag edits the existing instance in place: one undo step, no new effect, order kept.
        ScrubNumber Scrub(string label) => panel.GetVisualDescendants().OfType<ScrubNumber>().First(x => x.Label == label);
        var before = e.Revision;
        Scrub("Saturation").SetForTest(130, newGesture: true);
        Scrub("Saturation").SetForTest(140);
        Assert.Equal(140, C().Effects.Single(x => x.Type == "color").Params["saturation"].Value);
        Assert.Equal(order, C().Effects.Select(x => x.Id).ToList());
        Assert.True(e.Undo().Success);
        Assert.Equal(100, C().Effects.Single(x => x.Type == "color").Params.GetValueOrDefault("saturation")?.Value ?? 100);

        // First touch of Shadows adds Shadows / Highlights at the end, in the same undo step as the change.
        panel.Rebuild(); Dispatcher.UIThread.RunJobs();
        Scrub("Shadows").SetForTest(30, newGesture: true);
        Assert.Equal("shadows_highlights", C().Effects.Last().Type);
        Assert.Equal(order, C().Effects.Take(3).Select(x => x.Id).ToList());
        Assert.True(e.Undo().Success);
        Assert.DoesNotContain(C().Effects, x => x.Type == "shadows_highlights");

        // A look sets values in place: stack order and ids kept, animated exposure kept, contrast set, curves set.
        panel.ApplyLookForTest(clip, "punchy");
        Assert.Equal(order, C().Effects.Select(x => x.Id).ToList());
        var color = C().Effects.Single(x => x.Type == "color");
        Assert.True(color.Params["exposure"].IsAnimated);
        Assert.Equal(2, color.Params["exposure"].Keys.Count);
        Assert.Equal(30, color.Params["contrast"].Value);
        Assert.Equal(135, color.Params["saturation"].Value);
        Assert.Equal(21, C().Effects.Single(x => x.Type == "curves").Params["rgb25"].Value);
        Assert.Equal("Look: Punchy", e.UndoLabel);

        // Section reset: non-animated values to defaults, animated exposure keeps its keys, effects stay.
        panel.ResetForTest(clip, ["color"]);
        color = C().Effects.Single(x => x.Type == "color");
        Assert.Equal(0, color.Params["contrast"].Value);
        Assert.Equal(100, color.Params["saturation"].Value);
        Assert.Equal(2, color.Params["exposure"].Keys.Count);
        Assert.Equal(order, C().Effects.Select(x => x.Id).ToList());

        // Bypass via the section header toggle: the effect turns off, values and keys stay.
        panel.Rebuild(); Dispatcher.UIThread.RunJobs();
        var bypass = panel.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.ToggleButton>().First(b => (b.Content as string) == "Bypass");
        bypass.IsChecked = true;
        Dispatcher.UIThread.RunJobs();
        Assert.False(C().Effects.Single(x => x.Type == "color").Enabled);
        Assert.Equal(2, C().Effects.Single(x => x.Type == "color").Params["exposure"].Keys.Count);
        Assert.True(e.Undo().Success);
        Assert.True(C().Effects.Single(x => x.Type == "color").Enabled);

        // Keyframe button on a non-animated control starts animating at the playhead (previously it did nothing).
        panel.Rebuild(); Dispatcher.UIThread.RunJobs();
        var tint = Scrub("Tint");
        var keyButton = tint.GetVisualDescendants().OfType<Button>().First();
        keyButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Assert.True(C().Effects.Single(x => x.Type == "color").Params["tint"].IsAnimated);
        Assert.Equal(10, C().Effects.Single(x => x.Type == "color").Params["tint"].Keys.Single().Frame);

        // Two Color Correction effects: the selector names the edited one; edits go only to that instance.
        Assert.True(e.Execute("Second", [new AddEffect(clip, "color")]).Success);
        panel.Rebuild(); Dispatcher.UIThread.RunJobs();
        var chooser = panel.GetVisualDescendants().OfType<ComboBox>().First(b => b.Items.OfType<string>().Any(t => t.StartsWith("Editing Color Correction")));
        chooser.SelectedIndex = 1;
        Dispatcher.UIThread.RunJobs();
        panel.Rebuild(); Dispatcher.UIThread.RunJobs();
        Scrub("Brightness").SetForTest(20, newGesture: true);
        var colors = C().Effects.Where(x => x.Type == "color").ToList();
        Assert.Equal(0, colors[0].Params.GetValueOrDefault("brightness")?.Value ?? 0);
        Assert.Equal(20, colors[1].Params["brightness"].Value);

        var shots = Environment.GetEnvironmentVariable("ADENVO_SCREENSHOT_DIR");
        if (!string.IsNullOrEmpty(shots))
            foreach (var (sw, sh) in new[] { (1366, 768), (1920, 1080) })
            {
                w.Width = sw; w.Height = sh;
                Pump(() => !w.Viewer.IsRendering);
                for (var i = 0; i < 20; i++) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(30); }
                w.CaptureRenderedFrame()!.Save(Path.Combine(shots, $"color-panel-{sw}x{sh}.png"));
            }
        editor.ShowRightTab("Effect Controls");
        w.DiscardAndClose();
    }

    [AvaloniaFact]
    public void Anchor_drag_keeps_the_picture_and_crop_mode_edits_the_crop_effect()
    {
        var w = ShowWindow();
        Import(w, MakeClip());
        w.PlaceMediaAtPlayhead(w.Session!.Project.Media[0].Id);
        var clip = w.Timeline.SelectedClipId!;
        w.Timeline.SetPlayhead(10);
        Dispatcher.UIThread.RunJobs();
        var overlay = w.Viewer.MaskOverlay;
        const double pad = Adenvo.Frame.App.Controls.MaskOverlay.Pad;
        Adenvo.Frame.Core.Model.Clip C() => w.Session.Project.ActiveSequence.FindClip(clip)!.Value.Clip;
        var view = (overlay.Bounds.Width - 2 * pad) / 1920.0;
        Point V(double seqX, double seqY) => overlay.TranslatePoint(new Point(pad + seqX * view, pad + seqY * view), w)!.Value;

        // Anchor: at 50 % scale (picture centred) Ctrl + drag the anchor cross onto the picture's top-left corner. It snaps
        // there, and the position compensates by (I - S)(a - a2) = 0.5 x (960, 540), so the picture does not move.
        Assert.True(w.Session.Engine.Execute("Half", [new SetParam(clip, "transform.scale", 50)]).Success);
        Dispatcher.UIThread.RunJobs();
        var anchorAt = V(960, 540);
        var corner = V(480 + 3, 270 + 2);
        var ctrl = RawInputModifiers.Control;
        w.MouseDown(anchorAt, MouseButton.Left, ctrl); w.MouseMove(anchorAt + new Point(-20, -10), ctrl); w.MouseMove(corner, ctrl); w.MouseUp(corner, MouseButton.Left, ctrl);
        Dispatcher.UIThread.RunJobs();
        var t = C().Transform;
        Assert.Equal(0, t.AnchorX.Value, 2);
        Assert.Equal(0, t.AnchorY.Value, 2);
        Assert.Equal(480, t.PositionX.Value, 1);
        Assert.Equal(270, t.PositionY.Value, 1);
        Assert.True(w.Session.Engine.Undo().Success);
        Assert.Equal(50, C().Transform.AnchorX.Value);
        Assert.Equal(0, C().Transform.PositionX.Value);
        Assert.True(w.Session.Engine.Execute("Full", [new SetParam(clip, "transform.scale", 100)]).Success);
        Dispatcher.UIThread.RunJobs();
        System.Threading.Thread.Sleep(600); // the next press must not count as a double-click

        // Crop mode: drag the left crop handle a quarter of the way in: Crop effect added with left about 25 %.
        w.Viewer.SetSelection(clip);
        overlay.CropMode = true;
        Dispatcher.UIThread.RunJobs();
        var left = V(0, 540);
        var to = V(480, 540);
        w.MouseDown(left, MouseButton.Left); w.MouseMove(left + new Point(10, 0)); w.MouseMove(to); w.MouseUp(to, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        var crop = C().Effects.Single(x => x.Type == "crop");
        Assert.InRange(crop.Params["left"].Value, 24, 26);
        Assert.Equal(100, C().Transform.Scale.Value); // the transform was not touched
        System.Threading.Thread.Sleep(600);
        // A corner handle crops two edges at once.
        var br = V(1920, 1080);
        var brTo = V(1920 * 0.9, 1080 * 0.8);
        w.MouseDown(br, MouseButton.Left); w.MouseMove(br - new Point(5, 5)); w.MouseMove(brTo); w.MouseUp(brTo, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        crop = C().Effects.Single(x => x.Type == "crop");
        Assert.InRange(crop.Params["right"].Value, 9, 11);
        Assert.InRange(crop.Params["bottom"].Value, 19, 21);
        Assert.True(w.Session.Engine.Undo().Success);
        Assert.True(w.Session.Engine.Undo().Success);
        Assert.DoesNotContain(C().Effects, x => x.Type == "crop");
        var shots = Environment.GetEnvironmentVariable("ADENVO_SCREENSHOT_DIR");
        if (!string.IsNullOrEmpty(shots))
        {
            Assert.True(w.Session.Engine.Execute("Crop", [new AddEffect(clip, "crop")]).Success);
            var id = C().Effects.Single(x => x.Type == "crop").Id;
            Assert.True(w.Session.Engine.Execute("Crop", [new SetParam(clip, $"effect.{id}.left", 15), new SetParam(clip, $"effect.{id}.top", 10)]).Success);
            Pump(() => !w.Viewer.IsRendering);
            for (var i = 0; i < 20; i++) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(30); }
            w.CaptureRenderedFrame()!.Save(Path.Combine(shots, "monitor-crop.png"));
        }

        // Crop handles are refused when Corner Pin runs before the crop (the handle mapping would be wrong).
        Assert.True(w.Session.Engine.Execute("Pin", [new AddEffect(clip, "corner_pin", 0)]).Success);
        w.Viewer.SetSelection(clip);
        Assert.False(overlay.CropMode);
        Assert.NotNull(overlay.CropUnavailableReason(C()));
        w.DiscardAndClose();
    }

    [AvaloniaFact]
    public void Mask_pen_draws_a_curved_path_mask_and_its_vertices_and_centre_drag_in_the_monitor()
    {
        var w = ShowWindow();
        Import(w, MakeClip());
        w.PlaceMediaAtPlayhead(w.Session!.Project.Media[0].Id);
        var clip = w.Timeline.SelectedClipId!;
        w.Timeline.SetPlayhead(10);
        Dispatcher.UIThread.RunJobs();
        var editor = w.ActiveEditor!;
        editor.ShowRightTab("Effect Controls");
        Dispatcher.UIThread.RunJobs();
        var overlay = w.Viewer.MaskOverlay;
        const double pad = Adenvo.Frame.App.Controls.MaskOverlay.Pad;
        var view = (overlay.Bounds.Width - 2 * pad) / 1920.0;
        Point V(double xPct, double yPct) => overlay.TranslatePoint(new Point(pad + xPct / 100 * 1920 * view, pad + yPct / 100 * 1080 * view), w)!.Value;
        Adenvo.Frame.Core.Model.Clip C() => w.Session.Project.ActiveSequence.FindClip(clip)!.Value.Clip;
        void Click(Point at) { w.MouseDown(at, MouseButton.Left); w.MouseUp(at, MouseButton.Left); Dispatcher.UIThread.RunJobs(); System.Threading.Thread.Sleep(600); }

        // The Effect Controls button starts the pen on the selected clip.
        var penButton = w.GetVisualDescendants().OfType<Button>().First(b => (b.Content as string) == "+ Path (pen)");
        penButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        Assert.True(overlay.MaskPenActive);

        Click(V(20, 20));
        // Click-drag: a smooth point with symmetric handles.
        w.MouseDown(V(80, 20), MouseButton.Left); w.MouseMove(V(85, 30)); w.MouseMove(V(90, 40)); w.MouseUp(V(90, 40), MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        System.Threading.Thread.Sleep(600);
        Click(V(50, 90));
        Assert.Equal(3, overlay.MaskPenPointCount);
        var revision = w.Session.Engine.Revision;
        Click(V(20, 20)); // back on the first point closes the path
        Assert.False(overlay.MaskPenActive);
        var mask = Assert.Single(C().Masks);
        Assert.Equal(MaskShape.Path, mask.Shape);
        Assert.Equal(3, mask.Points!.Count);
        Assert.InRange(mask.Points[0].X, 19, 21);
        Assert.InRange(mask.Points[1].OutX, 9, 11);
        Assert.InRange(mask.Points[1].InY, -21, -19);
        Assert.Equal("Add path mask", w.Session.Engine.UndoLabel);
        Assert.Equal(revision + 1, w.Session.Engine.Revision);

        // Drag the third vertex: only it moves, one undo step.
        w.MouseDown(V(50, 90), MouseButton.Left); w.MouseMove(V(52, 88)); w.MouseMove(V(55, 80)); w.MouseUp(V(55, 80), MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        var pts = C().Masks[0].Points!;
        Assert.InRange(pts[2].X, 54, 56);
        Assert.InRange(pts[2].Y, 79, 81);
        Assert.InRange(pts[0].X, 19, 21);
        Assert.True(w.Session.Engine.Undo().Success);
        Assert.InRange(C().Masks[0].Points![2].Y, 89, 91);
        System.Threading.Thread.Sleep(600);

        // Drag the centre dot: the whole outline moves.
        var cx = C().Masks[0].Points!.Average(k => k.X);
        var cy = C().Masks[0].Points!.Average(k => k.Y);
        w.MouseDown(V(cx, cy), MouseButton.Left); w.MouseMove(V(cx + 2, cy)); w.MouseMove(V(cx + 10, cy - 5)); w.MouseUp(V(cx + 10, cy - 5), MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        pts = C().Masks[0].Points!;
        Assert.InRange(pts[0].X, 29, 31);
        Assert.InRange(pts[0].Y, 14, 16);
        Assert.InRange(pts[1].OutX, 9, 11); // handles move with their vertices (relative)

        // Effect Controls shows only the parameters that apply to a path mask.
        editor.ShowRightTab("Effect Controls");
        Dispatcher.UIThread.RunJobs();
        var labels = w.GetVisualDescendants().OfType<Adenvo.Frame.App.Controls.ScrubNumber>().Select(x => x.Label).ToList();
        Assert.Contains("Feather", labels);
        Assert.DoesNotContain("Width", labels);

        var shots = Environment.GetEnvironmentVariable("ADENVO_SCREENSHOT_DIR");
        if (!string.IsNullOrEmpty(shots))
        {
            Pump(() => !w.Viewer.IsRendering);
            for (var i = 0; i < 20; i++) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(30); }
            w.CaptureRenderedFrame()!.Save(Path.Combine(shots, "path-mask.png"));
        }

        // Esc cancels a pen drawing without adding a mask.
        Assert.True(overlay.StartMaskPen(clip));
        Click(V(10, 10));
        w.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        Assert.False(overlay.MaskPenActive);
        Assert.Single(C().Masks);
        w.DiscardAndClose();
    }

    [AvaloniaFact]
    public void Wheel_scrolls_tracks_shift_wheel_scrolls_time_and_ctrl_wheel_zooms()
    {
        var w = ShowWindow();
        Import(w, MakeClip());
        w.PlaceMediaAtPlayhead(w.Session!.Project.Media[0].Id);
        var tl = w.Timeline;
        tl.Zoom(8, Adenvo.Frame.App.Controls.TimelineControl.HeaderWidth);
        Dispatcher.UIThread.RunJobs();
        var p = ClipPoint(w, 2, 0);
        var before = tl.ScrollFrames;
        w.MouseWheel(p, new Vector(0, -1), RawInputModifiers.None);
        Assert.Equal(before, tl.ScrollFrames); // plain wheel is vertical
        w.MouseWheel(p, new Vector(0, -1), RawInputModifiers.Shift);
        Assert.True(tl.ScrollFrames > before, "Shift+wheel scrolls forward in time");
        var ppf = tl.PixelsPerFrame;
        w.MouseWheel(p, new Vector(0, 1), RawInputModifiers.Control);
        Assert.True(tl.PixelsPerFrame > ppf, "Ctrl+wheel zooms in");
        w.DiscardAndClose();
    }

    [AvaloniaFact]
    public void Home_has_no_editing_tools_and_offers_templates_and_settings()
    {
        var w = new MainWindow(null) { Width = 1440, Height = 900 };
        w.Show();
        Dispatcher.UIThread.RunJobs();
        var visibleMenus = w.GetVisualDescendants().OfType<MenuItem>().Where(m => m.IsEffectivelyVisible).Select(m => m.Header as string).ToList();
        Assert.Contains("_File", visibleMenus);
        Assert.DoesNotContain("_Edit", visibleMenus);
        Assert.DoesNotContain("_Sequence", visibleMenus);
        Assert.DoesNotContain(w.GetVisualDescendants().OfType<Button>(), b => b.IsEffectivelyVisible && b.Content as string == "Export");
        var texts = w.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToList();
        Assert.Contains("Shorts · Reels · TikTok", texts);
        Assert.Contains("Settings", w.GetVisualDescendants().OfType<Button>().Select(b => b.Content as string));
        var shots = Environment.GetEnvironmentVariable("ADENVO_SCREENSHOT_DIR");
        if (!string.IsNullOrEmpty(shots)) w.CaptureRenderedFrame()!.Save(Path.Combine(shots, "home.png"));
        w.NewUntitledTab();
        Dispatcher.UIThread.RunJobs();
        Assert.Contains("_Edit", w.GetVisualDescendants().OfType<MenuItem>().Where(m => m.IsEffectivelyVisible).Select(m => m.Header as string));
        w.DiscardAndClose();
    }

    [AvaloniaFact]
    public void Saved_layout_and_settings_are_restored_in_the_next_editor()
    {
        AppSettings.Reset();
        AppSettings.Update(s => s with { TrackHeight = 96, LeftTab = "Sounds", AutosaveSeconds = 45 });
        var w = ShowWindow();
        Assert.Equal(96, w.Timeline.TrackHeight);
        Assert.Contains(w.GetVisualDescendants().OfType<TabItem>(), t => t.IsSelected && t.Header as string == "Sounds");
        w.Timeline.SetTrackHeight(72);
        w.DiscardAndClose(); // saves the layout
        Assert.Equal(72, AppSettings.Current.TrackHeight);
        AppSettings.Update(_ => new AppSettings());
    }

    [AvaloniaFact]
    public async Task Export_window_renders_the_chosen_size_and_reports_progress()
    {
        var w = ShowWindow();
        Import(w, MakeClip());
        w.PlaceMediaAtPlayhead(w.Session!.Project.Media[0].Id);
        w.AddTitleAtPlayhead();
        var export = new ExportWindow(w.Session);
        export.Show(w);
        var output = Path.Combine(_dir, "out.mp4");
        var status = await export.RunForTestAsync(output, sizeIndex: 2); // 50 %
        Assert.StartsWith("Done and verified", status);
        Assert.Contains("960×540", status);
        Assert.True(File.Exists(output));
        var shots = Environment.GetEnvironmentVariable("ADENVO_SCREENSHOT_DIR");
        if (!string.IsNullOrEmpty(shots)) export.CaptureRenderedFrame()!.Save(Path.Combine(shots, "export.png"));
        export.Close();
        w.DiscardAndClose();
    }

    [AvaloniaFact]
    public void Sound_preview_pause_holds_the_position_and_stop_rewinds()
    {
        using var player = new Adenvo.Frame.App.Controls.SoundPlayer { Volume = 0.05 };
        string? failure = null;
        player.Stopped += m => failure = m;
        player.Load(Adenvo.Frame.Media.Audio.SfxLibrary.Find("ocean")!);
        player.Play();
        if (failure is not null) return; // no audio device on this machine: nothing to measure
        var until = DateTime.UtcNow.AddMilliseconds(700);
        while (DateTime.UtcNow < until) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(20); }
        Assert.True(player.IsPlaying);
        player.Pause();
        var paused = player.PositionSeconds;
        Assert.InRange(paused, 0.01, 1.2); // device start-up latency varies; what matters is that it advanced and then holds
        Thread.Sleep(300);
        Assert.Equal(paused, player.PositionSeconds); // really paused
        player.Seek(5);
        Assert.Equal(5, player.PositionSeconds, 2);
        player.Stop();
        Assert.Equal(0, player.PositionSeconds);
        Assert.Equal(10, player.DurationSeconds, 2);
    }

    [AvaloniaTheory]
    [InlineData(1366, 768)]
    [InlineData(1920, 1080)]
    [InlineData(2560, 1600)]
    public void Workspace_lays_out_at_common_desktop_sizes(int width, int height)
    {
        var w = ShowWindow();
        w.Width = width;
        w.Height = height;
        Import(w, MakeClip());
        w.PlaceMediaAtPlayhead(w.Session!.Project.Media[0].Id);
        w.AddTitleAtPlayhead();
        w.Timeline.SetPlayhead(30);
        Dispatcher.UIThread.RunJobs();
        Pump(() => !w.Viewer.IsRendering && w.Viewer.StatusText.Contains('×') && !w.Viewer.StatusText.StartsWith("Rendering"));
        // Nothing essential may collapse: monitor, timeline and inspector keep usable sizes.
        Assert.True(w.Viewer.Bounds.Width > 300 && w.Viewer.Bounds.Height > 200, $"viewer {w.Viewer.Bounds}");
        Assert.True(w.Timeline.Bounds.Width > 500, $"timeline {w.Timeline.Bounds}");
        w.CaptureRenderedFrame(); // first render requests filmstrips and thumbnails
        var until = DateTime.UtcNow.AddSeconds(4);
        while (DateTime.UtcNow < until) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(50); }
        var shots = Environment.GetEnvironmentVariable("ADENVO_SCREENSHOT_DIR");
        if (!string.IsNullOrEmpty(shots)) w.CaptureRenderedFrame()!.Save(Path.Combine(shots, $"layout-{width}x{height}.png"));
        w.DiscardAndClose();
    }

    [AvaloniaFact]
    public async Task Save_and_reopen_keeps_the_edit()
    {
        var w = ShowWindow();
        Import(w, MakeClip());
        w.PlaceMediaAtPlayhead(w.Session!.Project.Media[0].Id);
        w.Timeline.SetPlayhead(20);
        w.KeyPressQwerty(PhysicalKey.S, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        var before = w.Session.Project.ActiveSequence;
        var path = Path.Combine(_dir, "edit.afproj");
        w.Session.Save(path);
        Assert.False(w.Session.IsDirty);
        Assert.Equal(20, w.Timeline.Playhead); // saving must not reset the view
        w.Close();

        var w2 = ShowWindow();
        await w2.OpenProjectAsync(path);
        var after = w2.Session!.Project.ActiveSequence;
        Assert.Equal(
            before.Tracks.SelectMany(t => t.Clips).Select(c => (c.Id, c.Start, c.Length, c.SourceIn, c.LinkId)),
            after.Tracks.SelectMany(t => t.Clips).Select(c => (c.Id, c.Start, c.Length, c.SourceIn, c.LinkId)));
        Assert.False(w2.Session.IsDirty);
        Assert.Empty(w2.Session.OfflineMedia);
        w2.Close();
    }

    [AvaloniaFact]
    public void Space_plays_to_the_end_and_edits_stop_playback()
    {
        MainWindow.SilentPlayback = true;
        var w = ShowWindow();
        Import(w, MakeClip());
        w.PlaceMediaAtPlayhead(w.Session!.Project.Media[0].Id);
        w.Timeline.SetPlayhead(60);
        w.KeyPressQwerty(PhysicalKey.Space, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        Assert.True(w.IsPlaying);
        Pump(() => !w.IsPlaying, 15000);
        Assert.Equal(89, w.Timeline.Playhead);
        Assert.Contains("Stopped at frame 89", w.StatusText);

        // Playing again from the last frame restarts at 0; an edit stops it.
        w.KeyPressQwerty(PhysicalKey.Space, RawInputModifiers.None);
        Pump(() => w.Timeline.Playhead > 3, 15000);
        w.Timeline.SetPlayhead(w.Timeline.Playhead);
        w.KeyPressQwerty(PhysicalKey.Z, RawInputModifiers.Control); // undo the placement
        Dispatcher.UIThread.RunJobs();
        Assert.False(w.IsPlaying);
        w.DiscardAndClose();
    }

    [AvaloniaFact]
    public void Locked_track_rejects_split_and_reports_it()
    {
        var w = ShowWindow();
        Import(w, MakeClip());
        w.PlaceMediaAtPlayhead(w.Session!.Project.Media[0].Id);
        foreach (var t in w.Session.Project.ActiveSequence.Tracks.ToList())
            Assert.True(w.Session.Engine.Execute("Lock", [new SetTrackState(t.Id, Locked: true)]).Success);
        w.Timeline.SetPlayhead(45);
        w.KeyPressQwerty(PhysicalKey.S, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(2, ClipCount(w));
        Assert.Contains("track_locked", w.StatusText);
        w.DiscardAndClose();
    }
}
