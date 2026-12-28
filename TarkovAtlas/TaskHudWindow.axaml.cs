using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;
using TarkovAtlas.Models;

namespace TarkovAtlas;

/// <summary>
/// Borderless topmost task reminder. It shows the selected task's text
/// objectives (the data has no per-objective progress), can be moved by its
/// body and, in adjust mode, resized from the lower-right grip.
/// </summary>
public partial class TaskHudWindow : Window
{
    private readonly Func<AppSettings> _getSettings;
    private readonly Action _persist;
    private readonly Action _userClosed;
    private readonly SolidColorBrush _titleBrush = new(Color.Parse("#ECEAE4"));
    private readonly SolidColorBrush _bodyBrush = new(Color.Parse("#D2D0C8"));
    private readonly SolidColorBrush _mutedBrush = new(Color.Parse("#86847C"));
    private bool _adjustMode;
    private bool _resizing;
    private bool _closing;
    private double _resizeStartW;
    private double _resizeStartH;
    private Point _resizeStartPointer;

    public TaskHudWindow(Func<AppSettings> getSettings, Action persist, Action userClosed)
    {
        InitializeComponent();
        _getSettings = getSettings;
        _persist = persist;
        _userClosed = userClosed;
        Opened += (_, _) => PlaceFromSettings();
        Closing += (_, e) =>
        {
            if (_closing) return;
            // The board also owns the HUD's lifetime. When the app or its
            // owner closes, the OS closes this window as a consequence; that
            // must not clear the player's "keep HUD" preference. Only a direct
            // user close (title-bar ✕ button, Alt+F4) does.
            if (e.CloseReason is WindowCloseReason.OwnerWindowClosing or WindowCloseReason.ApplicationShutdown or WindowCloseReason.OSShutdown)
            {
                _closing = true;
                _resizing = false;
                return;
            }
            // Alt+F4 or a platform close is a user close too: persist the
            // bounds and let the board clear its now-dead window handle.
            _closing = true;
            _resizing = false;
            SaveBounds();
            _persist();
            _userClosed();
        };
    }

    public bool IsOpen => !_closing;
    public bool AdjustMode => _adjustMode;

    public void ShowForBoard(Window owner, Quest quest)
    {
        if (_closing) return;
        UpdateContent(quest);
        if (IsVisible) return;
        var s = _getSettings();
        Width = s.TaskHudWidth ?? 320;
        Height = s.TaskHudHeight ?? 220;
        Show(owner);
    }

    public void UpdateContent(Quest quest)
    {
        if (_closing) return;
        HudTitleText.Text = quest.Title;
        HudSubtitleText.Text = $"{quest.TraderDisplay} · {quest.LevelText}";
        ObjectivesHost.Children.Clear();
        var objectives = quest.Objectives ?? new();
        var shown = 0;
        foreach (var objective in objectives)
        {
            var text = (objective.Text ?? "").Trim();
            if (text.Length == 0) continue;
            if (shown >= 6) break;
            ObjectivesHost.Children.Add(new TextBlock
            {
                Text = "• " + text,
                FontSize = 12,
                Foreground = _bodyBrush,
                TextWrapping = TextWrapping.Wrap,
                LineHeight = 18,
            });
            shown++;
        }
        if (shown == 0)
        {
            ObjectivesHost.Children.Add(new TextBlock
            {
                Text = "该任务没有可显示的目标文本。",
                FontSize = 12,
                Foreground = _mutedBrush,
                TextWrapping = TextWrapping.Wrap,
            });
        }
        else if (objectives.Count > shown)
        {
            ObjectivesHost.Children.Add(new TextBlock
            {
                Text = $"… 另有 {objectives.Count - shown} 项目标，完整内容请看主窗或攻略图。",
                FontSize = 10.5,
                Foreground = _mutedBrush,
                TextWrapping = TextWrapping.Wrap,
            });
        }
    }

    public void HideForBoard()
    {
        if (_closing) return;
        SetAdjustMode(false);
        if (IsVisible) Hide();
    }

    public void SetAdjustMode(bool on)
    {
        if (_closing) return;
        _adjustMode = on;
        ResizeGrip.IsVisible = on;
        HudHintText.Text = on ? "调整模式：拖右下角改大小，拖其余区域移动" : "任务目标仅为文字提示，不记录进度";
        RootBorder.BorderBrush = new SolidColorBrush(Color.Parse(on ? "#F0C96B" : "#D6A84B"));
        RootBorder.BorderThickness = new Thickness(on ? 2 : 1);
    }

    public void CloseByBoard()
    {
        if (_closing) return;
        _closing = true;
        _resizing = false;
        SaveBounds();
        Close();
    }

    private void PlaceFromSettings()
    {
        var s = _getSettings();
        var screen = (s.TaskHudX is double sx && s.TaskHudY is double sy
            ? Screens.ScreenFromPoint(new PixelPoint((int)Math.Round(sx), (int)Math.Round(sy)))
            : null) ?? Screens.Primary;
        if (screen is null) return;
        var area = screen.WorkingArea;
        var scaling = screen.Scaling > 0 ? screen.Scaling : 1;
        var w = (int)Math.Round(Width * scaling);
        var h = (int)Math.Round(Height * scaling);
        int x, y;
        if (s.TaskHudX is double savedX && s.TaskHudY is double savedY && savedX < int.MaxValue && savedY < int.MaxValue)
        {
            x = (int)Math.Round(savedX);
            y = (int)Math.Round(savedY);
        }
        else
        {
            x = area.Right - w - (int)Math.Round(24 * scaling);
            y = area.Bottom - h - (int)Math.Round(24 * scaling);
        }
        x = Math.Clamp(x, area.X, Math.Max(area.X, area.Right - w));
        y = Math.Clamp(y, area.Y, Math.Max(area.Y, area.Bottom - h));
        Position = new PixelPoint(x, y);
    }

    private void SaveBounds(bool includeSize = true)
    {
        if (!IsVisible) return;
        var s = _getSettings();
        s.TaskHudX = Position.X;
        s.TaskHudY = Position.Y;
        if (includeSize)
        {
            s.TaskHudWidth = Math.Round(Math.Clamp(Width, 240, 900));
            s.TaskHudHeight = Math.Round(Math.Clamp(Height, 140, 800));
        }
    }

    private void Close_Click(object? sender, RoutedEventArgs e)
    {
        if (_closing) return;
        SaveBounds();
        Close();
    }

    private static bool InsideButton(object? source)
    {
        if (source is not Visual v) return false;
        return v is Button || v.GetVisualAncestors().OfType<Button>().Any();
    }

    private void Root_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_closing || _resizing || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || InsideButton(e.Source)) return;
        // Body drag works in both modes; the grip handles resizing separately.
        BeginMoveDrag(e);
        SaveBounds(false);
        _persist();
    }

    private void Grip_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!_adjustMode || _closing || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        _resizing = true;
        _resizeStartW = Width;
        _resizeStartH = Height;
        _resizeStartPointer = e.GetPosition(this);
        e.Pointer.Capture(ResizeGrip);
        e.Handled = true;
    }

    private void Grip_PointerMoved(object? sender, PointerEventArgs e)
    {
        if (!_resizing || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        var pos = e.GetPosition(this);
        var area = Screens.ScreenFromPoint(Position)?.WorkingArea ?? Screens.Primary?.WorkingArea;
        var scaling = Screens.ScreenFromPoint(Position)?.Scaling ?? 1;
        var maxW = 900.0;
        var maxH = 800.0;
        if (area is { } a && scaling > 0)
        {
            maxW = Math.Min(maxW, Math.Max(240, a.Width / scaling - 8));
            maxH = Math.Min(maxH, Math.Max(140, a.Height / scaling - 8));
        }
        Width = Math.Round(Math.Clamp(_resizeStartW + pos.X - _resizeStartPointer.X, 240, maxW));
        Height = Math.Round(Math.Clamp(_resizeStartH + pos.Y - _resizeStartPointer.Y, 140, maxH));
        e.Handled = true;
    }

    private void Grip_PointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!_resizing) return;
        _resizing = false;
        e.Pointer.Capture(null);
        SaveBounds();
        _persist();
        e.Handled = true;
    }
}
