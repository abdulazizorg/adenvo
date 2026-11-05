using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace Adenvo.Frame.App;

/// <summary>One searchable command: a menu item, an effect, a transition or a panel.</summary>
public sealed record PaletteCommand(string Category, string Title, string? Shortcut, Action Run)
{
    public string Text => $"{Category}: {Title}";
}

/// <summary>
/// Searchable list of every command (Ctrl+Shift+P). Type words in any order, arrows to move, Enter to run,
/// Escape to close. The commands run exactly what the menus and shortcuts run.
/// </summary>
public sealed class CommandPalette : Window
{
    private readonly IReadOnlyList<PaletteCommand> _all;
    private readonly TextBox _query = new() { Watermark = "Type a command — e.g. \"blur\", \"export\", \"dissolve\"", FontSize = 14, Margin = new Thickness(10, 10, 10, 6) };
    private readonly ListBox _list = new() { Background = Brushes.Transparent, Margin = new Thickness(6, 0, 6, 8) };
    private List<PaletteCommand> _shown = [];

    /// <summary>The command chosen (it runs after the palette closes).</summary>
    public PaletteCommand? Chosen { get; private set; }

    public CommandPalette(IReadOnlyList<PaletteCommand> commands)
    {
        _all = commands;
        Title = "Command palette";
        Width = 560;
        Height = 420;
        CanResize = false;
        ShowInTaskbar = false;
        SystemDecorations = SystemDecorations.BorderOnly;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = Ui.B(Ui.Panel);
        var root = new DockPanel();
        DockPanel.SetDock(_query, Dock.Top);
        root.Children.Add(_query);
        var hint = new TextBlock { Text = "↑ ↓ choose · Enter run · Esc close", FontSize = 11, Foreground = Ui.B(Ui.TextDim), Margin = new Thickness(12, 0, 12, 8) };
        DockPanel.SetDock(hint, Dock.Bottom);
        root.Children.Add(hint);
        root.Children.Add(_list);
        Content = new Border { Child = root, BorderBrush = Ui.B(Ui.Border), BorderThickness = new Thickness(1) };
        _query.TextChanged += (_, _) => Refresh();
        _query.KeyDown += OnQueryKey;
        _list.DoubleTapped += (_, _) => RunSelected();
        _list.KeyDown += (_, e) => { if (e.Key == Key.Enter) { RunSelected(); e.Handled = true; } };
        Deactivated += (_, _) => { if (IsVisible) Close(); };
        Opened += (_, _) => _query.Focus();
        Refresh();
    }

    internal string Query { get => _query.Text ?? ""; set { _query.Text = value; Refresh(); } }
    internal IReadOnlyList<PaletteCommand> Shown => _shown;

    /// <summary>Every word must appear in "Category: Title"; titles starting with the query rank first.</summary>
    public static List<PaletteCommand> Filter(IEnumerable<PaletteCommand> commands, string query)
    {
        var words = query.ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return commands
            .Where(c => words.All(w => c.Text.Contains(w, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(c => words.Length > 0 && c.Title.StartsWith(words[0], StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ToList();
    }

    private void Refresh()
    {
        _shown = Filter(_all, Query);
        _list.ItemsSource = _shown.Count == 0
            ? [new TextBlock { Text = "No matching commands", Foreground = Ui.B(Ui.TextDim), Margin = new Thickness(6, 4) }]
            : _shown.Select(Row).ToList();
        _list.SelectedIndex = _shown.Count > 0 ? 0 : -1;
    }

    private static Control Row(PaletteCommand c)
    {
        var row = new DockPanel { Margin = new Thickness(2, 1) };
        if (c.Shortcut is { } s)
        {
            var key = new Border
            {
                Background = Ui.B(Ui.PanelRaised), CornerRadius = new CornerRadius(3), Padding = new Thickness(6, 1),
                Child = new TextBlock { Text = s, FontSize = 11, Foreground = Ui.B(Ui.TextDim) },
            };
            DockPanel.SetDock(key, Dock.Right);
            row.Children.Add(key);
        }
        var text = new TextBlock { FontSize = 13, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        text.Inlines!.Add(new Avalonia.Controls.Documents.Run(c.Category + "  ") { Foreground = Ui.B(Ui.TextDim), FontSize = 11.5 });
        text.Inlines.Add(new Avalonia.Controls.Documents.Run(c.Title) { Foreground = Ui.B(Ui.Text) });
        row.Children.Add(text);
        return row;
    }

    private void OnQueryKey(object? sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Escape: Close(); break;
            case Key.Down: _list.SelectedIndex = Math.Min(_shown.Count - 1, _list.SelectedIndex + 1); break;
            case Key.Up: _list.SelectedIndex = Math.Max(0, _list.SelectedIndex - 1); break;
            case Key.Enter: RunSelected(); break;
            default: return;
        }
        e.Handled = true;
    }

    internal void RunSelected()
    {
        if (_list.SelectedIndex < 0 || _list.SelectedIndex >= _shown.Count) return;
        Chosen = _shown[_list.SelectedIndex];
        Close();
    }
}
