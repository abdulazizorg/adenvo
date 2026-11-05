using Adenvo.Frame.Core.Effects;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace Adenvo.Frame.App.Controls;

/// <summary>
/// Browser of everything that can be applied: video effects by category, video transitions and titles.
/// Search filters by name and description. Drag an item onto a clip on the timeline (transitions go to the
/// nearer edge), or double-click to apply it to the selected clip.
/// </summary>
public sealed class EffectsPanel : DockPanel
{
    /// <summary>Which browser this is: the Effects, Transitions and Titles tabs are separate panels.</summary>
    public enum Kind { Effects, Transitions, Titles }
    public Kind Mode { get; }
    private readonly TextBox _search = new() { Margin = new Thickness(6, 0, 6, 6), FontSize = 12 };
    private readonly StackPanel _list = new() { Margin = new Thickness(6, 0, 6, 6), Spacing = 1 };

    public event Action<string>? EffectApplied;
    public event Action<string>? TransitionApplied;
    public event Action? TitleRequested;
    /// <summary>A title template was chosen (double-click): its id.</summary>
    public event Action<string>? TitleTemplateRequested;
    /// <summary>A decorative frame was chosen (double-click): its id.</summary>
    public event Action<string>? FrameRequested;
    /// <summary>The pen tool button was pressed.</summary>
    public event Action? PenRequested;
    /// <summary>The pointer is over an effect (its type) or left it (null): the monitor previews it on the selected clip.</summary>
    public event Action<string?>? EffectHovered;
    private readonly TextBlock _target = new() { FontSize = 11.5, Margin = new Thickness(8, 0, 8, 6), TextTrimming = TextTrimming.CharacterEllipsis, Text = "Select a clip; double-click applies to it, or drag onto any clip." };

    /// <summary>Shows which clip a double-click will apply to.</summary>
    public void SetTarget(string? description)
    {
        _target.Text = description is null ? "No clip selected: drag an effect onto a clip on the timeline." : $"Double-click applies to: {description}";
        _target.Foreground = Ui.B(description is null ? Ui.TextDim : Ui.Accent);
    }

    private string _sourceKey = "";

    /// <summary>Effect cards show <paramref name="rgba"/> (the selected clip's frame); null = the built-in scene.</summary>
    public void UseFrame(byte[]? rgba, int w, int h, string key)
    {
        if (key == _sourceKey) return;
        _sourceKey = key;
        EffectPreviews.SetSource(rgba, w, h, key);
        Refresh();
    }
    /// <summary>A card is being dragged (kind, effect/transition type, pointer, released).</summary>
    public event Action<string, string, PointerEventArgs, bool>? ItemDragging;

    public EffectsPanel(Kind mode = Kind.Effects)
    {
        Mode = mode;
        _search.Watermark = mode switch { Kind.Transitions => "Search transitions", Kind.Titles => "Search titles and frames", _ => "Search effects" };
        _search.TextChanged += (_, _) => Refresh();
        SetDock(_search, Dock.Top);
        Children.Add(_search);
        SetDock(_target, Dock.Top);
        if (mode != Kind.Titles) Children.Add(_target); // titles and frames are added at the playhead, not to a clip
        Children.Add(new ScrollViewer { Content = _list });
        Refresh();
    }

    private void Refresh()
    {
        _list.Children.Clear();
        var q = _search.Text?.Trim() ?? "";
        bool Match(string label, string description) => q.Length == 0 || label.Contains(q, StringComparison.OrdinalIgnoreCase) || description.Contains(q, StringComparison.OrdinalIgnoreCase);

        if (Mode == Kind.Effects)
        foreach (var group in EffectCatalog.All.Where(d => Match(d.Label, d.Description)).GroupBy(d => d.Category))
        {
            Group($"Video Effects · {group.Key}");
            var grid = new WrapPanel();
            foreach (var d in group)
                grid.Children.Add(Card(d.Label, d.Description + (d.Note is null ? "" : "\n" + d.Note) + "\n\nHover: preview on the selected clip in the monitor (example settings).",
                    () => EffectPreviews.Effect(d.Type), TimelineControl.EffectFormat, d.Type, () => EffectApplied?.Invoke(d.Type), d.Type));
            _list.Children.Add(grid);
        }
        var transitions = Mode != Kind.Transitions ? [] : TransitionCatalog.All.Where(d => Match(d.Label, d.Description)).ToList();
        if (transitions.Count > 0)
        {
            Group("Video Transitions");
            var grid = new WrapPanel();
            foreach (var d in transitions)
                grid.Children.Add(Card(d.Label, d.Description + "\nDrop it on the cut between two clips (or near a clip's start or end).",
                    () => EffectPreviews.Transition(d.Type), TimelineControl.TransitionFormat, d.Type, () => TransitionApplied?.Invoke(d.Type), null));
            _list.Children.Add(grid);
        }
        if (Mode == Kind.Titles && Match("Basic Title", "text"))
        {
            Group("Titles");
            _list.Children.Add(Item("Basic Title", "Adds a title at the playhead (Ctrl+T).", "T", null, null, () => TitleRequested?.Invoke()));
        }
        if (Mode == Kind.Titles && Match("Pen tool", "draw shape vector svg"))
            _list.Children.Add(Item("Pen tool · draw a shape", "Click points in the monitor to draw a vector shape. Click the first point to close it (filled), or press Enter for an open line. Esc cancels.", "✎", null, null, () => PenRequested?.Invoke(), singleClick: true));
        var templates = Mode != Kind.Titles ? [] : TitleTemplates.All.Where(t => Match(t.Label, t.Description + " title text")).ToList();
        if (templates.Count > 0)
        {
            Group("Title templates");
            var grid = new WrapPanel();
            foreach (var t in templates)
                grid.Children.Add(Card(t.Label, t.Description + "\nThe text, style and animation stay editable.", () => EffectPreviews.TitleTemplate(t.Id),
                    TimelineControl.TitleTemplateFormat, t.Id, () => TitleTemplateRequested?.Invoke(t.Id), null));
            _list.Children.Add(grid);
        }
        var frames = Mode != Kind.Titles ? [] : ShapeFrames.All.Where(f => Match(f.Label, f.Description + " frame border")).ToList();
        if (frames.Count > 0)
        {
            Group("Frames");
            var grid = new WrapPanel();
            foreach (var f in frames)
                grid.Children.Add(Card(f.Label, f.Description + "\nAdded as a vector shape above your video; colour, line width and shadow stay editable.", () => EffectPreviews.Frame(f.Id),
                    TimelineControl.FrameFormat, f.Id, () => FrameRequested?.Invoke(f.Id), null));
            _list.Children.Add(grid);
        }
        if (_list.Children.Count == 0)
            _list.Children.Add(new TextBlock { Text = $"Nothing matches \"{q}\".", Foreground = Ui.B(Ui.TextDim), FontSize = 12, Margin = new Thickness(4, 8) });
    }

    private void Group(string text) => _list.Children.Add(new TextBlock
    {
        Text = text.ToUpperInvariant(), FontSize = 10.5, FontWeight = FontWeight.SemiBold, LetterSpacing = 1, Foreground = Ui.B(Ui.TextDim), Margin = new Thickness(4, 12, 0, 4),
    });

    /// <summary>A picture card: what the effect looks like, its name under it; drag, double-click or hover.</summary>
    private Control Card(string label, string tip, Func<Avalonia.Media.Imaging.Bitmap> picture, string format, string payload, Action apply, string? hoverType)
    {
        Avalonia.Media.Imaging.Bitmap? bmp = null;
        try { bmp = picture(); } catch (Exception) { /* preview is optional */ }
        var stack = new StackPanel { Width = EffectPreviews.W + 4 };
        stack.Children.Add(new Border
        {
            Width = EffectPreviews.W, Height = EffectPreviews.H, CornerRadius = new CornerRadius(4), ClipToBounds = true, Background = Ui.B(Ui.PanelRaised),
            Child = bmp is null ? null : new Image { Source = bmp, Stretch = Stretch.UniformToFill },
        });
        stack.Children.Add(new TextBlock { Text = label, FontSize = 11, Foreground = Ui.B(Ui.Text), TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(1, 4, 0, 0), HorizontalAlignment = HorizontalAlignment.Left });
        var box = new Border { Child = stack, Padding = new Thickness(3), Margin = new Thickness(0, 0, 4, 6), CornerRadius = new CornerRadius(5), Background = Brushes.Transparent, BorderThickness = new Thickness(1), BorderBrush = Brushes.Transparent, Cursor = new Cursor(StandardCursorType.Hand) };
        ToolTip.SetTip(box, tip + "\nDrag onto a clip, or double-click to apply to the selected clip.");
        box.PointerEntered += (_, _) => { box.Background = Ui.B(Ui.PanelRaised); box.BorderBrush = Ui.B(Ui.Accent); if (hoverType is not null) EffectHovered?.Invoke(hoverType); };
        box.PointerExited += (_, _) => { box.Background = Brushes.Transparent; box.BorderBrush = Brushes.Transparent; if (hoverType is not null) EffectHovered?.Invoke(null); };
        ItemDrag.Wire(box, format, payload, (k, p, e, released) => { EffectHovered?.Invoke(null); ItemDragging?.Invoke(k, p, e, released); },
            doubleClick: () => { EffectHovered?.Invoke(null); apply(); });
        return box;
    }

    private Control Item(string label, string tip, string glyph, string? format, string? payload, Action apply, bool singleClick = false)
    {
        var row = new DockPanel();
        var icon = new Border
        {
            Width = 26, Height = 20, CornerRadius = new CornerRadius(3), Background = Ui.B(Ui.PanelRaised), Margin = new Thickness(0, 0, 8, 0),
            Child = new TextBlock { Text = glyph, FontSize = 10, FontWeight = FontWeight.Bold, Foreground = Ui.B(Ui.Accent), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        };
        SetDock(icon, Dock.Left);
        row.Children.Add(icon);
        row.Children.Add(new TextBlock { Text = label, FontSize = 12.5, Foreground = Ui.B(Ui.Text), VerticalAlignment = VerticalAlignment.Center });
        var box = new Border { Child = row, Padding = new Thickness(6, 5), CornerRadius = new CornerRadius(4), Background = Brushes.Transparent, Cursor = new Cursor(StandardCursorType.Hand) };
        ToolTip.SetTip(box, tip + (format is null ? "" : "\nDrag onto a clip, or double-click to apply to the selected clip."));
        box.PointerEntered += (_, _) => box.Background = Ui.B(Ui.PanelRaised);
        box.PointerExited += (_, _) => box.Background = Brushes.Transparent;
        Point? pressed = null;
        box.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(box).Properties.IsLeftButtonPressed) return;
            if (e.ClickCount >= 2 || singleClick) { apply(); return; }
            pressed = e.GetPosition(this);
        };
        box.PointerMoved += async (_, e) =>
        {
            if (format is null || pressed is not { } start || !e.GetCurrentPoint(box).Properties.IsLeftButtonPressed) return;
            var d = e.GetPosition(this) - start;
            if (Math.Abs(d.X) + Math.Abs(d.Y) < 6) return;
            pressed = null;
            var data = new DataObject();
            data.Set(format, payload!);
            await DragDrop.DoDragDrop(e, data, DragDropEffects.Copy);
        };
        box.PointerReleased += (_, _) => pressed = null;
        return box;
    }
}
