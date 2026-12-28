using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using TarkovAtlas.Models;
using TarkovAtlas.Services;

namespace TarkovAtlas;

public partial class SettingsWindow : Window
{
    private bool _suppress;
    private readonly string _hotkeyError;
    private readonly Action<string>? _onModeReset;

    public SettingsWindow(AppSettings settings, string hotkeyError = "", Action<string>? onModeReset = null)
    {
        InitializeComponent();
        Settings = settings;
        _hotkeyError = hotkeyError;
        _onModeReset = onModeReset;
        LoadValues();
    }

    public AppSettings Settings { get; }

    private void LoadValues()
    {
        _suppress = true;
        try
        {
            LogsPathBox.Text = Settings.LogsPath ?? "";
            ScreenshotsPathBox.Text = Settings.ScreenshotsPath ?? "";
            OverlayHotkeyBox.Text = Settings.OverlayHotkey;
            LockHotkeyBox.Text = Settings.OverlayLockHotkey;
            OpacitySlider.Value = Math.Clamp(Settings.OverlayOpacity, 0.25, 1.0);
            OpacityValueText.Text = $"{OpacitySlider.Value * 100:0}%";
            SizeSlider.Value = Math.Clamp(Settings.OverlaySize, 120, 600);
            SizeValueText.Text = $"{SizeSlider.Value:0}";
            ZoomSlider.Value = Math.Clamp(Settings.OverlayZoom, 0.5, 8);
            ZoomValueText.Text = $"{ZoomSlider.Value:0.0}x";
            AnchorBox.SelectedIndex = Settings.OverlayAnchor switch
            {
                "top" => 0,
                "bottom" => 2,
                _ => 1,
            };
            ShapeBox.SelectedIndex = OverlayShapes.IsCircle(Settings.OverlayShape) ? 1 : 0;
            LockedCheck.IsChecked = Settings.OverlayLocked;
            OverlayVisibleCheck.IsChecked = Settings.OverlayVisibleOnStartup;
            AutoLayerCheck.IsChecked = Settings.AutoLayer;
            QuestFollowMapCheck.IsChecked = Settings.QuestFollowsMap;
            AutoDetectCheck.IsChecked = Settings.AutoDetect;
            AutoSwitchCheck.IsChecked = Settings.AutoSwitchMap;
            ScanScreenshotsCheck.IsChecked = Settings.ScanScreenshots;
            ScanOnStartupCheck.IsChecked = Settings.ScanOnStartup;
            DeleteScreenshotsCheck.IsChecked = Settings.DeleteScreenshotsAfterScan;
            HotkeyErrorText.Text = _hotkeyError;
            HotkeyErrorText.IsVisible = !string.IsNullOrWhiteSpace(_hotkeyError);
            PathStatusText.Text = "日志目录: " + (GameLogService.ResolveLogDirectory(Settings.LogsPath) ?? "未找到");
        }
        finally
        {
            _suppress = false;
        }
    }

    private async void BrowseLogsButton_Click(object? sender, RoutedEventArgs e)
    {
        var dir = await PickFolder("选择塔科夫 logs 目录", LogsPathBox.Text);
        if (dir is not null) LogsPathBox.Text = dir;
    }

    private async void BrowseScreenshotsButton_Click(object? sender, RoutedEventArgs e)
    {
        var dir = await PickFolder("选择截图目录", ScreenshotsPathBox.Text);
        if (dir is not null) ScreenshotsPathBox.Text = dir;
    }

    private async Task<string?> PickFolder(string title, string? current)
    {
        var start = current is not null && Directory.Exists(current)
            ? await StorageProvider.TryGetFolderFromPathAsync(current)
            : null;
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = title,
            AllowMultiple = false,
            SuggestedStartLocation = start,
        });
        return folders.Count > 0 ? folders[0].TryGetLocalPath() : null;
    }

    private void AutoDetectPathsButton_Click(object? sender, RoutedEventArgs e)
    {
        var logs = GameLogService.ResolveLogDirectory(null);
        var screens = AppPaths.DefaultScreenshotsDir;
        if (logs is not null) LogsPathBox.Text = logs;
        if (Directory.Exists(screens)) ScreenshotsPathBox.Text = screens;
        PathStatusText.Text = logs is null
            ? "未自动找到日志目录；请手动选择游戏安装目录下的 logs。"
            : "已自动填写检测到的路径。";
    }

    private void HotkeyBox_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt
            or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin)
        {
            e.Handled = true;
            return;
        }

        if (e.KeyModifiers == KeyModifiers.None)
        {
            if (sender is TextBox box) box.Text = "";
            e.Handled = true;
            return;
        }

        var text = HotkeyFormatter.Format(e.Key, e.KeyModifiers);
        if (!HotkeyFormatter.IsValid(text))
        {
            if (sender is TextBox invalidBox) invalidBox.Text = "无效组合，请重试";
            e.Handled = true;
            return;
        }

        if (sender is TextBox textBox)
        {
            textBox.Text = text;
            textBox.CaretIndex = text.Length;
        }
        e.Handled = true;
    }

    private void OpacitySlider_ValueChanged(object? sender, Avalonia.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        if (_suppress) return;
        OpacityValueText.Text = $"{e.NewValue * 100:0}%";
    }

    private void SizeSlider_ValueChanged(object? sender, Avalonia.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        if (_suppress) return;
        SizeValueText.Text = $"{e.NewValue:0}";
    }

    private void ZoomSlider_ValueChanged(object? sender, Avalonia.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        if (_suppress) return;
        ZoomValueText.Text = $"{e.NewValue:0.0}x";
    }

    private void SaveButton_Click(object? sender, RoutedEventArgs e)
    {
        var overlay = (OverlayHotkeyBox.Text ?? "").Trim();
        var lockKey = (LockHotkeyBox.Text ?? "").Trim();
        if (!HotkeyFormatter.IsValid(overlay) || !HotkeyFormatter.IsValid(lockKey))
        {
            HotkeyErrorText.Text = "快捷键无效：需要至少一个修饰键（Ctrl / Alt / Shift / Win）和一个主键。";
            HotkeyErrorText.IsVisible = true;
            return;
        }
        if (string.Equals(overlay, lockKey, StringComparison.OrdinalIgnoreCase))
        {
            HotkeyErrorText.Text = "显示悬浮和锁定悬浮不能使用同一个快捷键。";
            HotkeyErrorText.IsVisible = true;
            return;
        }

        var logs = (LogsPathBox.Text ?? "").Trim();
        var shots = (ScreenshotsPathBox.Text ?? "").Trim();
        if (logs.Length > 0 && !Directory.Exists(logs))
        {
            HotkeyErrorText.Text = "日志目录不存在：" + logs;
            HotkeyErrorText.IsVisible = true;
            return;
        }
        if (shots.Length > 0 && !Directory.Exists(shots))
        {
            HotkeyErrorText.Text = "截图目录不存在：" + shots;
            HotkeyErrorText.IsVisible = true;
            return;
        }

        Settings.LogsPath = logs.Length == 0 ? null : logs;
        Settings.ScreenshotsPath = shots.Length == 0 ? null : shots;
        Settings.OverlayHotkey = overlay;
        Settings.OverlayLockHotkey = lockKey;
        Settings.OverlayOpacity = Math.Clamp(OpacitySlider.Value, 0.25, 1.0);
        Settings.OverlaySize = Math.Clamp(SizeSlider.Value, 120, 600);
        Settings.OverlayZoom = Math.Clamp(ZoomSlider.Value, 0.5, 8);
        var anchor = AnchorBox.SelectedIndex switch
        {
            0 => "top",
            2 => "bottom",
            _ => "middle",
        };
        if (anchor != Settings.OverlayAnchor)
        {
            // A new anchor only takes effect if the pinned position is dropped.
            Settings.OverlayScreenX = null;
            Settings.OverlayScreenY = null;
        }
        Settings.OverlayAnchor = anchor;
        Settings.OverlayShape = ShapeBox.SelectedIndex == 1
            ? OverlayShapes.Circle
            : OverlayShapes.Square;
        Settings.OverlayLocked = LockedCheck.IsChecked == true;
        Settings.OverlayVisibleOnStartup = OverlayVisibleCheck.IsChecked == true;
        Settings.AutoLayer = AutoLayerCheck.IsChecked == true;
        Settings.QuestFollowsMap = QuestFollowMapCheck.IsChecked == true;
        Settings.AutoDetect = AutoDetectCheck.IsChecked == true;
        Settings.AutoSwitchMap = AutoSwitchCheck.IsChecked == true;
        Settings.ScanScreenshots = ScanScreenshotsCheck.IsChecked == true;
        Settings.ScanOnStartup = ScanOnStartupCheck.IsChecked == true;
        Settings.DeleteScreenshotsAfterScan = DeleteScreenshotsCheck.IsChecked == true;
        Close(true);
    }

    private void CancelButton_Click(object? sender, RoutedEventArgs e) => Close(false);

    // ------------------------------------------------------------------
    // task progress export / import

    private async void ExportProgress_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            var bundle = ProgressBundleService.Export();
            var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "导出任务进度",
                SuggestedFileName = $"tarkov-atlas-progress-{DateTime.Now:yyyyMMdd}.json",
                DefaultExtension = "json",
                FileTypeChoices = new[]
                {
                    new FilePickerFileType("Tarkov Atlas 进度") { Patterns = new[] { "*.json" } },
                },
            });
            if (file is null) return;
            var path = file.TryGetLocalPath();
            if (string.IsNullOrWhiteSpace(path)) return;
            File.WriteAllText(path, ProgressBundleService.Serialize(bundle));
            SetProgressStatus($"已导出到 {Path.GetFileName(path)}（{ProgressBundleService.Describe(bundle)}）");
        }
        catch (Exception ex)
        {
            AppPaths.LogCrash(ex);
            SetProgressStatus("导出失败：" + ex.Message, error: true);
        }
    }

    private async void ImportProgress_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "导入任务进度",
                AllowMultiple = false,
                FileTypeFilter = new[]
                {
                    new FilePickerFileType("Tarkov Atlas 进度") { Patterns = new[] { "*.json" } },
                },
            });
            var path = files.Count > 0 ? files[0].TryGetLocalPath() : null;
            if (string.IsNullOrWhiteSpace(path)) return;

            ProgressBundle bundle;
            try
            {
                bundle = ProgressBundleService.Parse(File.ReadAllText(path));
            }
            catch (Exception ex)
            {
                SetProgressStatus(ex.Message, error: true);
                return;
            }

            // Import is destructive and cannot be undone from inside the app:
            // ask first, then keep a copy of what it replaced.
            var confirm = new Window
            {
                Title = "导入进度",
                Width = 460,
                SizeToContent = SizeToContent.Height,
                CanResize = false,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Background = Palette.Brush(Palette.AppBg),
                SystemDecorations = SystemDecorations.BorderOnly,
            };
            var answer = false;
            var yes = new Button { Content = "覆盖导入", Classes = { "accent" }, Padding = new Thickness(16, 7) };
            var no = new Button { Content = "取消", Padding = new Thickness(16, 7) };
            yes.Click += (_, _) => { answer = true; confirm.Close(); };
            no.Click += (_, _) => confirm.Close();
            confirm.Content = new StackPanel
            {
                Margin = new Thickness(24, 20),
                Spacing = 12,
                Children =
                {
                    new TextBlock
                    {
                        Text = "将覆盖当前三种模式的任务进度",
                        FontSize = 16.5, FontWeight = FontWeight.SemiBold,
                        Foreground = Palette.Brush(Palette.TextPrimary),
                    },
                    new TextBlock
                    {
                        Text = ProgressBundleService.Describe(bundle),
                        FontSize = 12.5, LineHeight = 19, TextWrapping = TextWrapping.Wrap,
                        Foreground = Palette.Brush(Palette.TextSecondary),
                    },
                    new TextBlock
                    {
                        Text = "当前进度会先备份到 %APPDATA%\\TarkovAtlas\\progress-backup-*。",
                        FontSize = 11.5, LineHeight = 17, TextWrapping = TextWrapping.Wrap,
                        Foreground = Palette.Brush(Palette.TextMuted),
                    },
                    new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        HorizontalAlignment = HorizontalAlignment.Right,
                        Spacing = 10,
                        Margin = new Thickness(0, 4, 0, 0),
                        Children = { no, yes },
                    },
                },
            };
            await confirm.ShowDialog(this);
            if (!answer) return;

            var backup = ProgressBundleService.Backup();
            ProgressBundleService.Import(bundle);
            _progressImported = true;
            SetProgressStatus(
                $"已导入 {ProgressBundleService.Describe(bundle)}；原进度备份在 {Path.GetFileName(backup)}。点「保存设置」后生效。");
        }
        catch (Exception ex)
        {
            AppPaths.LogCrash(ex);
            SetProgressStatus("导入失败：" + ex.Message, error: true);
        }
    }

    /// <summary>True when the main window must reload the checklists after closing.</summary>
    public bool ProgressImported => _progressImported;

    private async void ResetProgress_Click(object? sender, RoutedEventArgs e)
    {
        var mode = (sender as Button)?.Tag as string ?? "";
        if (!QuestModes.All.Contains(mode)) return;
        try
        {
            var label = QuestModes.Label(mode);
            var confirm = new Window
            {
                Title = $"重置 {label} 进度",
                Width = 460,
                SizeToContent = SizeToContent.Height,
                CanResize = false,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Background = Palette.Brush(Palette.AppBg),
                SystemDecorations = SystemDecorations.BorderOnly,
            };
            var answer = false;
            var yes = new Button { Content = "确认重置", Classes = { "accent" }, Padding = new Thickness(16, 7) };
            yes.SetValue(AutomationProperties.AutomationIdProperty, "ConfirmResetButton");
            var no = new Button { Content = "取消", Padding = new Thickness(16, 7) };
            no.SetValue(AutomationProperties.AutomationIdProperty, "CancelResetButton");
            yes.Click += (_, _) => { answer = true; confirm.Close(); };
            no.Click += (_, _) => confirm.Close();
            confirm.Content = new StackPanel
            {
                Margin = new Thickness(24, 20),
                Spacing = 12,
                Children =
                {
                    new TextBlock
                    {
                        Text = $"重置 {label} 的任务进度",
                        FontSize = 16.5, FontWeight = FontWeight.SemiBold,
                        Foreground = Palette.Brush(Palette.TextPrimary),
                    },
                    new TextBlock
                    {
                        Text = ProgressBundleService.DescribeMode(mode),
                        FontSize = 12.5, LineHeight = 19, TextWrapping = TextWrapping.Wrap,
                        Foreground = Palette.Brush(Palette.TextSecondary),
                    },
                    new TextBlock
                    {
                        Text = $"只影响 {label}，其它模式不动。原数据会先备份到 progress-backup-*；重置后此模式变为未接取 0，立即生效且不能从设置窗口撤销。",
                        FontSize = 11.5, LineHeight = 17, TextWrapping = TextWrapping.Wrap,
                        Foreground = Palette.Brush(Palette.TextMuted),
                    },
                    new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        HorizontalAlignment = HorizontalAlignment.Right,
                        Spacing = 10,
                        Margin = new Thickness(0, 4, 0, 0),
                        Children = { no, yes },
                    },
                },
            };
            await confirm.ShowDialog(this);
            if (!answer) return;
            var (backupDir, summary) = ProgressBundleService.ResetMode(mode);
            // The host callback shows where the old progress was saved.
            _onModeReset?.Invoke(backupDir);
            var backupName = string.IsNullOrEmpty(backupDir) ? "无旧进度文件" : Path.GetFileName(backupDir);
            SetProgressStatus($"已重置 {label} 进度（{summary}）；原数据备份在 {backupName}。");
        }
        catch (Exception ex)
        {
            AppPaths.LogCrash(ex);
            SetProgressStatus("重置失败：" + ex.Message, error: true);
        }
    }

    private bool _progressImported;

    private void SetProgressStatus(string text, bool error = false)
    {
        ProgressStatusText.Text = text;
        ProgressStatusText.Foreground = Palette.Brush(error ? Palette.DangerText : Palette.TextMuted);
    }

    private void Header_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.Source is Avalonia.Visual v && v.FindAncestorOfType<Button>() is not null) return;
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        BeginMoveDrag(e);
    }
}
