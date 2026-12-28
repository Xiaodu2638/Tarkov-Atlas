using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using TarkovAtlas.Models;
using TarkovAtlas.Services;

namespace TarkovAtlas;

/// <summary>
/// Standalone host for the trader task board. The board itself is a reusable
/// <see cref="QuestBoardView"/> shared with the main window's task drawer, so
/// both entry points show identical state, trader selection and HUD behaviour.
/// Kept for multi-monitor use: "任务看板" in the main window can detach here.
/// </summary>
public partial class QuestTrackerWindow : Window
{
    private readonly QuestBoardView _view;
    private readonly Action _onClosed;
    private readonly DispatcherTimer _toastTimer;
    private bool _closed;

    public QuestTrackerWindow(QuestService quests, Func<AppSettings> getSettings, Action persist,
        Action<string> switchMode, Action<string> switchFaction, Action onClosed,
        Action<string>? jumpToMap = null, Action<string>? openWiki = null)
    {
        _onClosed = onClosed;
        InitializeComponent();
        _view = View;
        _view.Initialize(quests, getSettings, persist, switchMode, switchFaction, embedded: false,
            jumpToMap, openWiki);
        _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        Closing += (_, _) => CleanupOnClose();
        Closed += (_, _) => { _toastTimer.Stop(); _onClosed(); };
    }

    private void Header_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) BeginMoveDrag(e);
    }

    private void Close_Click(object? sender, RoutedEventArgs e) => Close();

    /// <summary>Called by the host when mode/faction/settings/progress changed.</summary>
    public void RefreshFromHost()
    {
        if (_closed) return;
        _view.RefreshFromHost();
    }

    private void CleanupOnClose()
    {
        if (_closed) return;
        _closed = true;
        _toastTimer.Stop();
        _view.Cleanup();
    }
}
