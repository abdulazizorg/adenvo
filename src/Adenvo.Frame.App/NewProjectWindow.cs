using Adenvo.Frame.App.Controls;
using Adenvo.Frame.Core;
using Adenvo.Frame.Core.Model;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;

namespace Adenvo.Frame.App;

/// <summary>Name, format and location for a new project. The result is the chosen project file path and settings.</summary>
public sealed class NewProjectWindow : Window
{
    private readonly TextBox _name = new() { Text = "Untitled project" };
    private readonly TextBox _folder = new() { Text = AppSettings.Current.DefaultProjectFolder, IsReadOnly = false };
    private readonly ListBox _formats = new() { Height = 300 };
    private readonly Border _preview = new() { Background = Brushes.Black, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, BorderBrush = Ui.B(Ui.Border), BorderThickness = new Thickness(1) };
    private readonly TextBlock _previewText = new() { FontSize = 12, Foreground = Ui.B(Ui.TextDim), HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 8, 0, 0) };
    private readonly TextBlock _error = new() { Foreground = Ui.B(Ui.Error), FontSize = 12, TextWrapping = TextWrapping.Wrap };

    public static string DefaultFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Adenvo Frame");

    public (string Path, SequenceSettings Settings)? Result { get; private set; }

    /// <summary>Opens the dialog preset to a template's format and name.</summary>
    public NewProjectWindow(string presetLabel, string name) : this()
    {
        var i = Array.FindIndex(InspectorPanel.SequencePresets, p => p.Label == presetLabel);
        if (i >= 0) _formats.SelectedIndex = i;
        _name.Text = name;
    }

    public NewProjectWindow()
    {
        Title = "New project";
        Width = 760;
        Height = 560;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = Ui.B(Ui.Panel);

        foreach (var p in InspectorPanel.SequencePresets) _formats.Items.Add($"{p.Label}   ·   {p.W}×{p.H}");
        _formats.SelectedIndex = Array.FindIndex(InspectorPanel.SequencePresets, p => p.Label == "1080p 30");
        _formats.SelectionChanged += (_, _) => UpdatePreview();

        var left = new StackPanel { Spacing = 6, Width = 340 };
        left.Children.Add(Label("Format"));
        left.Children.Add(_formats);
        left.Children.Add(new TextBlock { Text = "Frame rate is fixed once clips are placed; frame size can change later.", FontSize = 11, Foreground = Ui.B(Ui.TextDim), TextWrapping = TextWrapping.Wrap });

        var browse = Ui.ToolButton("Browse…", "Choose the folder that will contain the project folder", async (_, _) =>
        {
            var picked = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Project location", AllowMultiple = false });
            if (picked.FirstOrDefault()?.TryGetLocalPath() is { } p) _folder.Text = p;
        });
        var folderRow = new DockPanel();
        DockPanel.SetDock(browse, Dock.Right);
        folderRow.Children.Add(browse);
        folderRow.Children.Add(_folder);

        var right = new StackPanel { Spacing = 6, Margin = new Thickness(24, 0, 0, 0), Width = 340 };
        right.Children.Add(Label("Name"));
        right.Children.Add(_name);
        right.Children.Add(Label("Location"));
        right.Children.Add(folderRow);
        right.Children.Add(new TextBlock { Text = "A folder with the project name is created here; media stays where it is.", FontSize = 11, Foreground = Ui.B(Ui.TextDim), TextWrapping = TextWrapping.Wrap });
        var previewHost = new Grid { Height = 190, Margin = new Thickness(0, 14, 0, 0) };
        previewHost.Children.Add(_preview);
        right.Children.Add(previewHost);
        right.Children.Add(_previewText);
        right.Children.Add(_error);

        var create = new Button { Content = "Create", MinWidth = 110, HorizontalContentAlignment = HorizontalAlignment.Center, Background = Ui.B(Ui.Accent), Foreground = Brushes.White, IsDefault = true };
        create.Click += (_, _) => Create();
        var cancel = new Button { Content = "Cancel", MinWidth = 96, HorizontalContentAlignment = HorizontalAlignment.Center, IsCancel = true };
        cancel.Click += (_, _) => Close();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
        buttons.Children.Add(cancel);
        buttons.Children.Add(create);

        var body = new StackPanel { Orientation = Orientation.Horizontal };
        body.Children.Add(left);
        body.Children.Add(right);
        var root = new DockPanel { Margin = new Thickness(24) };
        var title = new TextBlock { Text = "New project", FontSize = 18, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 0, 0, 16) };
        DockPanel.SetDock(title, Dock.Top);
        DockPanel.SetDock(buttons, Dock.Bottom);
        root.Children.Add(title);
        root.Children.Add(buttons);
        root.Children.Add(body);
        Content = root;
        Opened += (_, _) => { _name.Focus(); _name.SelectAll(); };
        UpdatePreview();
    }

    private static TextBlock Label(string t) => new() { Text = t, FontSize = 11, Foreground = Ui.B(Ui.TextDim), Margin = new Thickness(0, 6, 0, 0) };

    private (string Label, int W, int H, Core.Time.Rational Fps) Preset => InspectorPanel.SequencePresets[Math.Max(0, _formats.SelectedIndex)];

    private void UpdatePreview()
    {
        var p = Preset;
        var scale = Math.Min(320.0 / p.W, 180.0 / p.H);
        _preview.Width = p.W * scale;
        _preview.Height = p.H * scale;
        _previewText.Text = $"{p.W} × {p.H}  ·  {p.Fps.ToDouble():0.###} fps  ·  48 kHz stereo";
    }

    private void Create()
    {
        var name = (_name.Text ?? "").Trim();
        var invalid = Path.GetInvalidFileNameChars();
        if (name.Length is 0 or > 120 || name.Any(c => invalid.Contains(c)) || name.Trim('.').Length == 0)
        {
            _error.Text = "Use 1–120 characters without \\ / : * ? \" < > |.";
            return;
        }
        var folder = (_folder.Text ?? "").Trim();
        if (!Path.IsPathFullyQualified(folder)) { _error.Text = "Choose a full folder path (for example D:\\Videos)."; return; }
        var path = Path.Combine(folder, name, name + ProjectSchema.FileExtension);
        if (File.Exists(path)) { _error.Text = $"A project already exists at {path}. Pick another name or open it from the home screen."; return; }
        var p = Preset;
        Result = (path, new SequenceSettings(p.W, p.H, p.Fps, 48000));
        Close();
    }
}
