using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace Adenvo.Frame.App;

/// <summary>Small modal message/confirmation dialog. Returns the label of the pressed button, or null if closed.</summary>
public static class Dialogs
{
    public static async Task<string?> AskAsync(Window owner, string title, string message, params string[] buttons)
    {
        string? result = null;
        var win = new Window
        {
            Title = title,
            Width = 460,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = Ui.B(Ui.Panel),
            ShowInTaskbar = false,
        };
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8, Margin = new Thickness(0, 16, 0, 0) };
        for (var i = 0; i < buttons.Length; i++)
        {
            var label = buttons[i];
            var b = new Button { Content = label, MinWidth = 88, HorizontalContentAlignment = HorizontalAlignment.Center };
            if (i == 0) b.Classes.Add("accent");
            b.IsDefault = i == 0;
            b.IsCancel = i == buttons.Length - 1 && buttons.Length > 1;
            b.Click += (_, _) => { result = label; win.Close(); };
            row.Children.Add(b);
        }
        var stack = new StackPanel { Margin = new Thickness(20) };
        stack.Children.Add(new TextBlock { Text = title, FontSize = 16, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 0, 0, 8) });
        stack.Children.Add(new SelectableTextBlock { Text = message, TextWrapping = TextWrapping.Wrap, Foreground = Ui.B(Ui.Text) });
        stack.Children.Add(row);
        win.Content = stack;
        await win.ShowDialog(owner);
        return result;
    }

    public static Task InfoAsync(Window owner, string title, string message) => AskAsync(owner, title, message, "OK");

    /// <summary>Asks for one line of text. Returns null when cancelled.</summary>
    public static async Task<string?> PromptAsync(Window owner, string title, string label, string initial)
    {
        string? result = null;
        var box = new TextBox { Text = initial, Margin = new Thickness(0, 8, 0, 0) };
        var win = new Window
        {
            Title = title, Width = 400, SizeToContent = SizeToContent.Height, CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, Background = Ui.B(Ui.Panel), ShowInTaskbar = false,
        };
        var ok = new Button { Content = "OK", MinWidth = 88, IsDefault = true, HorizontalContentAlignment = HorizontalAlignment.Center };
        var cancel = new Button { Content = "Cancel", MinWidth = 88, IsCancel = true, HorizontalContentAlignment = HorizontalAlignment.Center };
        ok.Click += (_, _) => { result = box.Text; win.Close(); };
        cancel.Click += (_, _) => win.Close();
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8, Margin = new Thickness(0, 14, 0, 0) };
        row.Children.Add(cancel);
        row.Children.Add(ok);
        var stack = new StackPanel { Margin = new Thickness(20) };
        stack.Children.Add(new TextBlock { Text = label, Foreground = Ui.B(Ui.Text) });
        stack.Children.Add(box);
        stack.Children.Add(row);
        win.Content = stack;
        win.Opened += (_, _) => { box.Focus(); box.SelectAll(); };
        await win.ShowDialog(owner);
        return result;
    }

    /// <summary>
    /// Runs <paramref name="work"/> off the UI thread behind a modal progress window with a Cancel button.
    /// Returns the result, or rethrows the work's exception (cancellation as <see cref="OperationCanceledException"/>).
    /// </summary>
    public static async Task<T> ProgressAsync<T>(Window owner, string title, string message, Func<IProgress<double>, CancellationToken, T> work)
    {
        using var cts = new CancellationTokenSource();
        var bar = new ProgressBar { Minimum = 0, Maximum = 100, Height = 8, Margin = new Thickness(0, 12, 0, 0) };
        var percent = new TextBlock { Text = "0 %", FontSize = 12, Foreground = Ui.B(Ui.TextDim), Margin = new Thickness(0, 6, 0, 0) };
        var cancel = new Button { Content = "Cancel", MinWidth = 88, HorizontalAlignment = HorizontalAlignment.Right, HorizontalContentAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 14, 0, 0) };
        var win = new Window
        {
            Title = title, Width = 460, SizeToContent = SizeToContent.Height, CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, Background = Ui.B(Ui.Panel), ShowInTaskbar = false,
        };
        var stack = new StackPanel { Margin = new Thickness(20) };
        stack.Children.Add(new TextBlock { Text = title, FontSize = 16, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 0, 0, 8) });
        stack.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, Foreground = Ui.B(Ui.Text) });
        stack.Children.Add(bar);
        stack.Children.Add(percent);
        stack.Children.Add(cancel);
        win.Content = stack;
        var finished = false;
        cancel.Click += (_, _) => { cts.Cancel(); cancel.IsEnabled = false; cancel.Content = "Cancelling…"; };
        win.Closing += (_, e) => { if (!finished) { e.Cancel = true; cts.Cancel(); } };
        var progress = new Progress<double>(v => { bar.Value = v * 100; percent.Text = $"{v * 100:0} %"; });
        var task = Task.Run(() => work(progress, cts.Token));
        _ = task.ContinueWith(_ => Avalonia.Threading.Dispatcher.UIThread.Post(() => { finished = true; win.Close(); }));
        await win.ShowDialog(owner);
        return await task;
    }
}
