using Adenvo.Frame.Core.Scripting;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace Adenvo.Frame.App;

/// <summary>
/// Editing with text: write Adenvo Script lines, check them with Dry run, then Run them as one undo step.
/// "From timeline" writes the current edit as a script to learn from or reuse.
/// </summary>
public sealed class ScriptWindow : Window
{
    private readonly EditorSession _session;
    private readonly TextBox _editor = new()
    {
        AcceptsReturn = true, AcceptsTab = true, TextWrapping = TextWrapping.NoWrap,
        FontFamily = new FontFamily("Cascadia Mono, Consolas, Menlo, monospace"), FontSize = 13,
        Background = Ui.B(Ui.Background), VerticalContentAlignment = VerticalAlignment.Top, Padding = new Thickness(10),
    };
    private readonly SelectableTextBlock _log = new() { FontFamily = new FontFamily("Cascadia Mono, Consolas, Menlo, monospace"), FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(10, 6) };
    private static string _lastScript =
        """
        # Write editing commands here, then press Dry run to check and Run to apply.
        # Examples (change the names to media in your project):
        # place "clip.mp4" at 0s
        # animate fade_in on @last
        # title "My video" at 0s length 3s
        # animate pop_in on @last
        """;

    /// <summary>Raised after a successful Run (with the created clip ids) so the editor can select them.</summary>
    public event Action<IReadOnlyList<string>>? Applied;

    public ScriptWindow(EditorSession session)
    {
        _session = session;
        Title = $"Script — {session.DisplayName}";
        Width = 1040;
        Height = 680;
        MinWidth = 700;
        MinHeight = 420;
        Background = Ui.B(Ui.Panel);
        _editor.Text = _lastScript;
        _editor.TextChanged += (_, _) => _lastScript = _editor.Text ?? "";

        var bar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(10, 8) };
        var dry = new Button { Content = "Dry run (check)", Padding = new Thickness(12, 4) };
        ToolTip.SetTip(dry, "Checks every line against the project without changing anything (F5)");
        dry.Click += (_, _) => RunScript(dryRun: true);
        var run = new Button { Content = "▶  Run", Padding = new Thickness(14, 4), Background = Ui.B(Ui.Accent), Foreground = Brushes.White, FontWeight = FontWeight.SemiBold };
        ToolTip.SetTip(run, "Applies the script as one undo step; if any line fails nothing changes (Ctrl+Enter)");
        run.Click += (_, _) => RunScript(dryRun: false);
        var fromTimeline = new Button { Content = "From timeline", Padding = new Thickness(12, 4) };
        ToolTip.SetTip(fromTimeline, "Replace the text with a script that rebuilds the current edit");
        fromTimeline.Click += (_, _) => _editor.Text = AdenvoScript.FromTimeline(_session.Project);
        var clear = new Button { Content = "Clear", Padding = new Thickness(12, 4) };
        clear.Click += (_, _) => _editor.Text = "";
        bar.Children.Add(run);
        bar.Children.Add(dry);
        bar.Children.Add(new Border { Width = 12 });
        bar.Children.Add(fromTimeline);
        bar.Children.Add(clear);
        var barBox = new Border { Child = bar, Background = Ui.B(Ui.PanelRaised), BorderBrush = Ui.B(Ui.Divider), BorderThickness = new Thickness(0, 0, 0, 1) };

        var reference = new SelectableTextBlock
        {
            Text = AdenvoScript.Reference + "\n\n# Media in this project:\n" + string.Join("\n", _session.Project.Media.Select(m => $"#   \"{m.Name}\"")),
            FontFamily = new FontFamily("Cascadia Mono, Consolas, Menlo, monospace"), FontSize = 11.5, Foreground = Ui.B(Ui.TextDim), Margin = new Thickness(10),
        };
        var refBox = new Border
        {
            Child = new ScrollViewer { Content = reference, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto },
            BorderBrush = Ui.B(Ui.Divider), BorderThickness = new Thickness(1, 0, 0, 0),
        };
        var logBox = new Border
        {
            Child = new ScrollViewer { Content = _log }, Height = 140, Background = Ui.B(Ui.Background),
            BorderBrush = Ui.B(Ui.Divider), BorderThickness = new Thickness(0, 1, 0, 0),
        };

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,4,420") };
        grid.Children.Add(_editor);
        var split = new GridSplitter { Background = Ui.B(Ui.Divider) };
        Grid.SetColumn(split, 1);
        grid.Children.Add(split);
        Grid.SetColumn(refBox, 2);
        grid.Children.Add(refBox);

        var root = new DockPanel();
        DockPanel.SetDock(barBox, Dock.Top);
        root.Children.Add(barBox);
        DockPanel.SetDock(logBox, Dock.Bottom);
        root.Children.Add(logBox);
        root.Children.Add(grid);
        Content = root;
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.F5) { RunScript(dryRun: true); e.Handled = true; }
            else if (e.Key == Key.Enter && e.KeyModifiers.HasFlag(KeyModifiers.Control)) { RunScript(dryRun: false); e.Handled = true; }
        };
        Opened += (_, _) => _editor.Focus();
    }

    internal string Script { get => _editor.Text ?? ""; set => _editor.Text = value; }
    internal string LogText => _log.Text ?? "";

    internal ScriptResult RunScript(bool dryRun)
    {
        var result = AdenvoScript.Run(_session.Engine, Script, dryRun);
        var lines = result.Log.ToList();
        if (!result.Success) lines.Add($"✕ Line {result.ErrorLine}: {result.Error}" + (dryRun ? "" : "  — nothing was changed."));
        _log.Text = string.Join("\n", lines);
        _log.Foreground = Ui.B(result.Success ? Ui.Text : Ui.Error);
        if (!result.Success && result.ErrorLine is { } line) SelectLine(line);
        if (result.Success && !dryRun) Applied?.Invoke(result.CreatedClipIds ?? []);
        return result;
    }

    private void SelectLine(int line)
    {
        var text = _editor.Text ?? "";
        var start = 0;
        for (var i = 1; i < line && start >= 0; i++) start = text.IndexOf('\n', start) is var n && n >= 0 ? n + 1 : -1;
        if (start < 0) return;
        var end = text.IndexOf('\n', start);
        _editor.SelectionStart = start;
        _editor.SelectionEnd = end < 0 ? text.Length : end;
    }
}
