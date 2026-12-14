using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Portglass.Adb;

namespace Portglass.App;

/// <summary>
/// Pulls a file (a screen recording, a photo) off the phone.
///
/// Android will not hand a copied file to the clipboard sync: the clip holds a
/// <c>content://</c> URI, the scrcpy protocol only carries text, and <c>cmd clipboard</c> has no
/// implementation to ask. So this window is the way a file gets from the phone to the PC, and the
/// pulled file is put on the Windows clipboard afterwards so Ctrl+V pastes it like any other file.
/// </summary>
internal sealed class PullFilesWindow : Window
{
    private readonly AdbClient _adb;
    private readonly string _serial;
    private readonly ListBox _list = new();
    private readonly TextBlock _hint = new()
    {
        Text = "正在读取手机文件…",
        FontSize = 12,
        TextWrapping = TextWrapping.Wrap,
        Foreground = new SolidColorBrush(Color.Parse("#9aa0a6")),
    };

    private readonly Button _pull = new()
    {
        Content = "拉到电脑",
        IsEnabled = false,
        Padding = new Thickness(14, 4),
        FontSize = 12,
    };

    private readonly Button _reveal = new()
    {
        Content = "打开文件夹",
        IsEnabled = false,
        Padding = new Thickness(14, 4),
        FontSize = 12,
    };

    private IReadOnlyList<RecentFile> _files = Array.Empty<RecentFile>();
    private string? _lastPulled;

    public PullFilesWindow(AdbClient adb, string serial)
    {
        _adb = adb;
        _serial = serial;

        Title = "从手机取文件";
        Width = 520;
        Height = 480;
        MinWidth = 420;
        MinHeight = 320;
        Background = new SolidColorBrush(Color.Parse("#17171a"));
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        _list.SelectionChanged += (_, _) => _pull.IsEnabled = _list.SelectedIndex >= 0;
        _list.MinHeight = 180;
        _pull.Click += async (_, _) => await PullSelectedAsync();
        _reveal.Click += (_, _) => RevealLastPulled();

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8,
            Margin = new Thickness(0, 10, 0, 0),
        };
        buttons.Children.Add(_reveal);
        buttons.Children.Add(_pull);

        var grid = new Grid
        {
            Margin = new Thickness(14),
        };

        // Rows are added explicitly: the string overload has not produced a constrained star
        // row here, and without it the ScrollViewer measures at full content height and pushes
        // the buttons outside the window.
        grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        grid.RowDefinitions.Add(new RowDefinition(new GridLength(1, GridUnitType.Star)));
        grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));

        // The row has to be set on the child actually added to the grid. Setting it on the
        // ListBox inside the ScrollViewer leaves the ScrollViewer in row 0 (Auto).
        var scroll = new ScrollViewer
        {
            Content = _list,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
        };

        _hint.Margin = new Thickness(0, 0, 0, 8);
        Grid.SetRow(_hint, 0);
        Grid.SetRow(scroll, 1);
        Grid.SetRow(buttons, 2);
        grid.Children.Add(_hint);
        grid.Children.Add(scroll);
        grid.Children.Add(buttons);
        Content = grid;
    }

    protected override async void OnOpened(EventArgs e)
    {
        base.OnOpened(e);

        try
        {
            _files = await _adb.ListRecentFilesAsync(_serial);
            _list.ItemsSource = _files.Select(Describe).ToList();
            _hint.Text = _files.Count == 0
                ? "手机里没有找到可拉取的文件"
                : "选择要拉到电脑的文件（最近的在前）";

            if (_files.Count > 0)
            {
                _list.SelectedIndex = 0;
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("pull: list", ex);
            _hint.Text = $"读取失败：{ex.Message}";
        }
    }

    private async Task PullSelectedAsync()
    {
        int index = _list.SelectedIndex;
        if (index < 0 || index >= _files.Count)
        {
            return;
        }

        RecentFile file = _files[index];

        _pull.IsEnabled = false;
        _reveal.IsEnabled = false;
        _hint.Text = $"正在拉取 {file.Name} …";

        try
        {
            string target = UniqueDownloadPath(file.Name);
            if (!await _adb.PullFileAsync(_serial, file.Path, target))
            {
                AppLog.Warn($"pull failed: {file.Path}");
                _hint.Text = "拉取失败，没有拿到文件";
                return;
            }

            _lastPulled = target;
            _reveal.IsEnabled = true;

            bool onClipboard = WindowsFileClipboard.SetFile(target);
            _hint.Text = onClipboard
                ? $"已保存到 {target}\n已经放进剪贴板，Ctrl+V 就能粘贴这个文件。"
                : $"已保存到 {target}";
        }
        catch (Exception ex)
        {
            AppLog.Error("pull: file", ex);
            _hint.Text = $"拉取失败：{ex.Message}";
        }
        finally
        {
            _pull.IsEnabled = _list.SelectedIndex >= 0;
        }
    }

    private void RevealLastPulled()
    {
        if (_lastPulled is null)
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{_lastPulled}\"")
            {
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            AppLog.Error("pull: reveal", ex);
        }
    }

    private static string Describe(RecentFile file)
        => $"{file.Name}   ·   {FormatSize(file.SizeBytes)}   ·   {file.Modified:MM-dd HH:mm}";

    private static string FormatSize(long bytes)
        => bytes >= 1L << 30 ? $"{bytes / (double)(1L << 30):0.0} GB"
            : bytes >= 1L << 20 ? $"{bytes / (double)(1L << 20):0.#} MB"
            : $"{Math.Max(1, bytes / 1024)} KB";

    /// <summary>Downloads\name.mp4, or "name (2).mp4" when it is already there.</summary>
    private static string UniqueDownloadPath(string name)
    {
        string directory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            "Downloads");
        Directory.CreateDirectory(directory);

        string candidate = Path.Combine(directory, name);
        string stem = Path.GetFileNameWithoutExtension(name);
        string extension = Path.GetExtension(name);
        for (int copy = 2; File.Exists(candidate) && copy < 1000; copy++)
        {
            candidate = Path.Combine(directory, $"{stem} ({copy}){extension}");
        }

        return candidate;
    }
}
