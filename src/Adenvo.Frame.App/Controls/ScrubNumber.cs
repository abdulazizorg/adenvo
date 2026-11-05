using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace Adenvo.Frame.App.Controls;

/// <summary>
/// Precision numeric property: drag the value horizontally (Shift ×10, Ctrl ×0.1), Alt + mouse wheel, Up/Down keys,
/// click to type an exact value (Enter commits, Esc cancels), reset button and keyframe toggle.
/// <see cref="Changing"/> fires continuously during a gesture with a stable gesture id (so the engine can merge
/// the gesture into one undo step); <see cref="Committed"/> marks the end of the gesture.
/// </summary>
public sealed class ScrubNumber : Grid
{
    private readonly TextBlock _label;
    private readonly TextBlock _value;
    private readonly TextBox _edit;
    private readonly Button _reset;
    private readonly Button _key;
    private readonly double _min, _max, _step, _default;
    private readonly string _unit;
    private double _current;
    private Point? _dragStart;
    private double _dragBase;
    private bool _dragged;
    private string _gesture = Guid.NewGuid().ToString("N");

    /// <summary>(new value, gesture id). Called during drags, wheel, keys and typed entry.</summary>
    public event Action<double, string>? Changing;
    public event Action? KeyToggled;
    public event Action<int>? KeyStep;
    public event Action? KeyCleared;
    public event Action? GestureEnded;
    public bool IsInteracting => _dragStart is not null || _edit.IsVisible;

    public ScrubNumber(string label, double value, double min, double max, double step, double defaultValue, string unit, bool animated, bool hasKeyHere, bool enabled)
    {
        _min = min; _max = max; _step = step; _default = defaultValue; _unit = unit; _current = value;
        ColumnDefinitions = new ColumnDefinitions("22,104,*,22,22,22");
        Height = 26;
        IsEnabled = enabled;

        _key = SmallButton(hasKeyHere ? "◆" : animated ? "◇" : "○", animated
            ? "Animated. Click to add/replace a keyframe here (or remove the one here). Right-click: turn animation off."
            : "Not animated. Click to start animating: adds a keyframe at the playhead.");
        _key.Foreground = Ui.B(animated ? Ui.Accent : Ui.TextDim);
        _key.Click += (_, _) => KeyToggled?.Invoke();
        _key.PointerReleased += (_, e) => { if (e.InitialPressMouseButton == MouseButton.Right && animated) { KeyCleared?.Invoke(); e.Handled = true; } };
        Place(_key, 0);

        _label = new TextBlock { Text = label, FontSize = 12, Foreground = Ui.B(Ui.TextDim), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        ToolTip.SetTip(_label, $"{label}: {min.ToString("0.##", CultureInfo.InvariantCulture)} to {max.ToString("0.##", CultureInfo.InvariantCulture)} {unit}. Drag the value (Shift ×10, Ctrl fine), Alt + wheel, or click to type.");
        Place(_label, 1);

        _value = new TextBlock
        {
            FontSize = 12, Foreground = Ui.B(Ui.Accent), VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Left, MinWidth = 60,
            Cursor = new Cursor(StandardCursorType.SizeWestEast), Padding = new Thickness(4, 0), Background = Brushes.Transparent,
        };
        _edit = new TextBox { IsVisible = false, FontSize = 12, Padding = new Thickness(4, 1), MinHeight = 22, VerticalContentAlignment = VerticalAlignment.Center };
        Place(_value, 2);
        Place(_edit, 2);

        var prev = SmallButton("‹", "Previous keyframe");
        prev.Click += (_, _) => KeyStep?.Invoke(-1);
        prev.IsVisible = animated;
        Place(prev, 3);
        var next = SmallButton("›", "Next keyframe");
        next.Click += (_, _) => KeyStep?.Invoke(1);
        next.IsVisible = animated;
        Place(next, 4);

        _reset = SmallButton("↺", $"Reset to {defaultValue.ToString("0.##", CultureInfo.InvariantCulture)} {unit}");
        _reset.Click += (_, _) => { NewGesture(); Set(_default); };
        Place(_reset, 5);

        Show();
        _value.PointerPressed += OnPressed;
        _value.PointerMoved += OnMoved;
        _value.PointerReleased += OnReleased;
        // The plain wheel scrolls the panel; only Alt + wheel nudges the value (a stray scroll must never edit).
        _value.PointerWheelChanged += (_, e) =>
        {
            if (!e.KeyModifiers.HasFlag(KeyModifiers.Alt)) return;
            Set(_current + Math.Sign(e.Delta.Y) * Factor(e.KeyModifiers) * _step);
            e.Handled = true;
        };
        _value.Focusable = true;
        _value.KeyDown += (_, e) =>
        {
            if (e.Key is Key.Up or Key.Down) { Set(_current + (e.Key == Key.Up ? 1 : -1) * Factor(e.KeyModifiers) * _step); e.Handled = true; }
            if (e.Key == Key.Enter) { BeginEdit(); e.Handled = true; }
        };
        _edit.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { EndEdit(commit: true); e.Handled = true; }
            if (e.Key == Key.Escape) { EndEdit(commit: false); e.Handled = true; }
        };
        _edit.LostFocus += (_, _) => { if (_edit.IsVisible) EndEdit(commit: true); };
    }

    private void Place(Control c, int col)
    {
        SetColumn(c, col);
        Children.Add(c);
    }

    private static Button SmallButton(string text, string tip)
    {
        var b = new Button { Content = text, FontSize = 11, Padding = new Thickness(0), Width = 20, Height = 20, HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center, Background = Brushes.Transparent, BorderThickness = new Thickness(0) };
        ToolTip.SetTip(b, tip);
        return b;
    }

    private static double Factor(KeyModifiers m) => m.HasFlag(KeyModifiers.Shift) ? 10 : m.HasFlag(KeyModifiers.Control) ? 0.1 : 1;

    private void Show()
    {
        var decimals = _step >= 1 ? "0.#" : _step >= 0.1 ? "0.##" : "0.###";
        _value.Text = _current.ToString(decimals, CultureInfo.InvariantCulture) + (_unit.Length > 0 && _unit.Length <= 6 ? " " + _unit : "");
        _reset.Opacity = Math.Abs(_current - _default) < 1e-9 ? 0.35 : 1;
    }

    private void NewGesture() => _gesture = Guid.NewGuid().ToString("N");

    /// <summary>Test hook: the value a drag would produce; <paramref name="newGesture"/> starts a new undo step.</summary>
    internal void SetForTest(double v, bool newGesture = false) { if (newGesture) NewGesture(); Set(v); }
    internal void ResetForTest() { NewGesture(); Set(_default); }
    internal string Label => _label.Text ?? "";

    private void Set(double v)
    {
        v = Math.Clamp(Math.Round(v / (_step * 0.1)) * (_step * 0.1), _min, _max);
        if (Math.Abs(v - _current) < 1e-12) return;
        _current = v;
        Show();
        Changing?.Invoke(v, _gesture);
    }

    private void OnPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(_value).Properties.IsLeftButtonPressed) return;
        _dragStart = e.GetPosition(this);
        _dragBase = _current;
        _dragged = false;
        NewGesture();
        e.Pointer.Capture(_value);
        e.Handled = true;
    }

    private void OnMoved(object? sender, PointerEventArgs e)
    {
        if (_dragStart is not { } start) return;
        var dx = e.GetPosition(this).X - start.X;
        if (!_dragged && Math.Abs(dx) < 3) return;
        _dragged = true;
        Set(_dragBase + dx * _step * Factor(e.KeyModifiers));
    }

    private void OnReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_dragStart is null) return;
        _dragStart = null;
        e.Pointer.Capture(null);
        if (!_dragged) BeginEdit();
        NewGesture();
        if (_dragged) GestureEnded?.Invoke();
    }

    private void BeginEdit()
    {
        _edit.Text = _current.ToString("0.####", CultureInfo.InvariantCulture);
        _edit.IsVisible = true;
        _value.IsVisible = false;
        _edit.Focus();
        _edit.SelectAll();
    }

    private void EndEdit(bool commit)
    {
        _edit.IsVisible = false;
        _value.IsVisible = true;
        if (commit && double.TryParse(_edit.Text?.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var v))
        {
            NewGesture();
            Set(v);
        }
        GestureEnded?.Invoke();
    }
}
