using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;

namespace Adenvo.Frame.App;

/// <summary>Preferences that exist and take effect today. Saved to settings.json; open editors apply them at once.</summary>
public sealed class SettingsWindow : Window
{
    private readonly TextBox _folder = new();
    private readonly NumericUpDown _autosave = new() { Minimum = 5, Maximum = 600, Increment = 5, FormatString = "0", Width = 120, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly ComboBox _quality = new() { ItemsSource = new[] { "Full", "Half", "Quarter" }, Width = 160 };
    private readonly NumericUpDown _trackHeight = new() { Minimum = 36, Maximum = 160, Increment = 4, FormatString = "0", Width = 120, HorizontalAlignment = HorizontalAlignment.Left };

    public bool Saved { get; private set; }

    public SettingsWindow()
    {
        Title = "Settings";
        Width = 560;
        Height = 470;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = Ui.B(Ui.Panel);
        Load(AppSettings.Current);

        var browse = Ui.ToolButton("Browse…", "Choose the default folder for new projects", async (_, _) =>
        {
            var picked = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Default project folder" });
            if (picked.FirstOrDefault()?.TryGetLocalPath() is { } p) _folder.Text = p;
        });
        var folderRow = new DockPanel();
        DockPanel.SetDock(browse, Dock.Right);
        folderRow.Children.Add(browse);
        folderRow.Children.Add(_folder);

        var form = new StackPanel { Spacing = 4 };
        void Section(string t) => form.Children.Add(new TextBlock { Text = t, FontSize = 11, FontWeight = FontWeight.SemiBold, LetterSpacing = 1, Foreground = Ui.B(Ui.Accent), Margin = new Thickness(0, 12, 0, 2) });
        void Row(string label, string help, Control c)
        {
            form.Children.Add(new TextBlock { Text = label, FontSize = 12.5, Foreground = Ui.B(Ui.Text), Margin = new Thickness(0, 6, 0, 2) });
            form.Children.Add(c);
            form.Children.Add(new TextBlock { Text = help, FontSize = 11, Foreground = Ui.B(Ui.TextDim), TextWrapping = TextWrapping.Wrap });
        }
        Section("GENERAL");
        Row("Default project folder", "Where the New Project dialog creates project folders.", folderRow);
        Row("Autosave every (seconds)", "Unsaved changes are written to a recovery file at this interval.", _autosave);
        if (FileAssociation.IsSupported)
        {
            var assoc = new Button { Content = FileAssociation.IsRegistered() ? "✓ Files open with Adenvo Frame" : "Open .adenvo files with Adenvo Frame", HorizontalAlignment = HorizontalAlignment.Left };
            assoc.Click += (_, _) =>
            {
                try
                {
                    FileAssociation.Register();
                    assoc.Content = "✓ Files open with Adenvo Frame";
                }
                catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException or InvalidOperationException)
                {
                    assoc.Content = "Could not set it up: " + ex.Message;
                }
            };
            Row("File types", "Double-clicking a project or a shared .adenvo package in Explorer opens it here. Only your user account is changed.", assoc);
        }
        Section("PLAYBACK");
        Row("Preview resolution", "Starting resolution of the Program monitor. Lower is faster; export is always full resolution.", _quality);
        Section("TIMELINE");
        Row("Track height (px)", "Starting height of timeline tracks (Alt + wheel changes it while editing).", _trackHeight);
        var resetLayout = Ui.ToolButton("Reset panel layout", "Restore the default panel sizes and tabs", (_, _) =>
        {
            AppSettings.Update(s => s with { LeftPanelWidth = 300, RightPanelWidth = 340, TimelineFraction = 0.43, LeftTab = "Project" });
            Saved = true;
            Close();
        });
        resetLayout.HorizontalAlignment = HorizontalAlignment.Left;
        resetLayout.Margin = new Thickness(0, 8, 0, 0);
        form.Children.Add(resetLayout);

        var defaults = new Button { Content = "Restore defaults", MinWidth = 120 };
        ToolTip.SetTip(defaults, "Put every setting on this page back to its default (applied when you press Save)");
        defaults.Click += (_, _) => Load(new AppSettings());
        var save = new Button { Content = "Save", MinWidth = 100, Background = Ui.B(Ui.Accent), Foreground = Brushes.White, IsDefault = true, HorizontalContentAlignment = HorizontalAlignment.Center };
        save.Click += (_, _) =>
        {
            AppSettings.Update(s => s with
            {
                DefaultProjectFolder = (_folder.Text ?? "").Trim(),
                AutosaveSeconds = (int)(_autosave.Value ?? 20),
                PreviewQuality = Math.Max(0, _quality.SelectedIndex),
                TrackHeight = (double)(_trackHeight.Value ?? 60),
            });
            Saved = true;
            Close();
        };
        var cancel = new Button { Content = "Cancel", MinWidth = 90, IsCancel = true, HorizontalContentAlignment = HorizontalAlignment.Center };
        cancel.Click += (_, _) => Close();
        var buttons = new DockPanel { Margin = new Thickness(0, 14, 0, 0) };
        DockPanel.SetDock(defaults, Dock.Left);
        buttons.Children.Add(defaults);
        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        right.Children.Add(cancel);
        right.Children.Add(save);
        buttons.Children.Add(right);

        var root = new DockPanel { Margin = new Thickness(22) };
        var title = new TextBlock { Text = "Settings", FontSize = 17, FontWeight = FontWeight.SemiBold };
        DockPanel.SetDock(title, Dock.Top);
        DockPanel.SetDock(buttons, Dock.Bottom);
        root.Children.Add(title);
        root.Children.Add(buttons);
        root.Children.Add(new ScrollViewer { Content = form });
        Content = root;
    }

    private void Load(AppSettings s)
    {
        _folder.Text = s.DefaultProjectFolder;
        _autosave.Value = s.AutosaveSeconds;
        _quality.SelectedIndex = s.PreviewQuality;
        _trackHeight.Value = (decimal)s.TrackHeight;
    }
}
