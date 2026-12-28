using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using TarkovAtlas.Controls;
using TarkovAtlas.Models;
using TarkovAtlas.Services;

namespace TarkovAtlas;

/// <summary>Filter entry for the trader selector. Avatars come from the bundled trader PNGs.</summary>
public sealed class TraderFilterOption
{
    public string Key { get; init; } = "";
    public string DisplayName { get; init; } = "";
    public int Count { get; init; }
    public Bitmap? Avatar { get; init; }
    public string CountText => Key == "*" ? $"{Count} 项 · 全部" : $"{Count} 项";
}

/// <summary>
/// Non-modal prerequisite / three-state work board. It shares the live
/// QuestService with the main window, while its own search and trader filter
/// only affect this board. The tracker JSON contributes tier, faction and
/// prerequisite groups; all display copy and objective text come from quests.
/// </summary>
public partial class QuestTrackerWindow : Window
{
    private readonly QuestService _quests;
    private readonly Func<AppSettings> _getSettings;
    private readonly Action _persist;
    private readonly Action<string> _switchMode;
    private readonly Action<string> _switchFaction;
    private readonly Action _onClosed;
    private readonly LocalGuideService _localGuides = new();
    private readonly Dictionary<string, Bitmap?> _avatars = new(StringComparer.OrdinalIgnoreCase);
    private QuestTrackerDatabase? _tracker;
    private readonly Dictionary<string, QuestTrackerEntry> _entries = new(StringComparer.OrdinalIgnoreCase);
    private readonly DispatcherTimer _toastTimer;
    private string _traderKey = "";
    private string? _selectedId;
    private bool _updatingCombo;
    private bool _closed;
    private string _defaultStatus = "点击卡片查看详情；按住 Ctrl 滚轮缩放，拖动空白平移。";
    private List<TraderFilterOption> _options = new();
    private TaskHudWindow? _hud;
    private bool _hudAdjust;
    private int _refreshDepth;

    private sealed record OptionSnapshot(string Key, List<TraderFilterOption> Items, List<Quest> Scope);

    public QuestTrackerWindow(QuestService quests, Func<AppSettings> getSettings, Action persist,
        Action<string> switchMode, Action<string> switchFaction, Action onClosed)
    {
        _quests = quests;
        _getSettings = getSettings;
        _persist = persist;
        _switchMode = switchMode;
        _switchFaction = switchFaction;
        _onClosed = onClosed;
        InitializeComponent();
        // LoadTracker writes to the XAML-named DataDateText, so the controls
        // must exist first. (Loading before InitializeComponent threw a
        // NullReferenceException before the board could ever appear.)
        LoadTracker();
        _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(7) };
        _toastTimer.Tick += (_, _) => { _toastTimer.Stop(); StatusText.Text = _defaultStatus; };
        Closing += (_, _) => CleanupOnClose();
        Closed += (_, _) => { _toastTimer.Stop(); _onClosed(); };
        BoardCanvas.TaskSelected += OnBoardTaskSelected;
        BoardCanvas.ZoomChanged += () =>
        {
            if (!_closed) ZoomText.Text = BoardCanvas.ZoomPercent + "%";
        };
        RefreshFromHost();
    }

    private void LoadTracker()
    {
        try
        {
            var path = Path.Combine(AppPaths.AssetsDir, "task-tracker.json");
            if (File.Exists(path))
            {
                _tracker = JsonSerializer.Deserialize(File.ReadAllText(path), AppJsonContext.Default.QuestTrackerDatabase);
                if (_tracker?.Tasks is not null)
                    foreach (var kv in _tracker.Tasks) _entries[kv.Key] = kv.Value;
            }
        }
        catch (Exception ex)
        {
            AppPaths.LogCrash(ex);
            _tracker = null;
            _entries.Clear();
        }
        if (_tracker?.Tasks is null || _entries.Count == 0)
        {
            _defaultStatus = "未找到任务依赖数据（task-tracker.json），仍可查看任务并切换三态；前置关系暂不可用。";
            DataDateText.Text = "依赖数据不可用";
        }
        else
        {
            DataDateText.Text = $"依赖数据 {_tracker.GeneratedAt} · 任务 {_quests.Quests.Count} 条";
        }
    }

    private QuestTrackerEntry? EntryFor(string id) => _entries.TryGetValue(id, out var e) ? e : null;

    /// <summary>Refresh from a host-side mode/faction/progress/settings change.</summary>
    public void RefreshFromHost()
    {
        if (_closed) return;
        // Host callbacks may reenter through QuestService events; one refresh is enough.
        if (_refreshDepth > 2) return;
        _refreshDepth++;
        try
        {
            var s = _getSettings();
            var mode = QuestModes.Normalize(s.QuestMode);
            ModeBadge.Text = QuestModes.Label(mode);
            var faction = QuestFactions.Normalize(s.QuestFaction.TryGetValue(mode, out var f) ? f : "");
            FactionBadge.Text = faction.Length == 0 ? "阵营未选定" : faction.ToUpperInvariant();
            TintOption(ModePvpButton, mode == QuestModes.Pvp);
            TintOption(ModePvpsButton, mode == QuestModes.Pvps);
            TintOption(ModePveButton, mode == QuestModes.Pve);
            TintOption(FactionBearButton, faction == QuestFactions.Bear);
            TintOption(FactionUsecButton, faction == QuestFactions.Usec);
            SyncMapCheck.IsChecked = s.TrackerSyncMap;
            AutoCompleteCheck.IsChecked = s.AutoCompletePrerequisites;
            if (!s.ShowTaskHud && _hud is not null)
                HideHudKeepPreference();
            BuildOptionsAndRefresh();
        }
        finally { _refreshDepth--; }
    }

    private static void TintOption(Button button, bool active)
    {
        button.Background = new SolidColorBrush(Color.Parse(active ? "#3A2F19" : "#1E2022"));
        button.BorderBrush = new SolidColorBrush(Color.Parse(active ? "#D6A84B" : "#3E4145"));
        button.Foreground = new SolidColorBrush(Color.Parse(active ? "#F1D48C" : "#B4B1A9"));
    }

    private OptionSnapshot BuildOptionsAndRefresh()
    {
        var s = _getSettings();
        var scope = _quests.Quests.Where(_quests.MatchesScope).ToList();
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var q in scope)
        {
            var key = q.Trader ?? "";
            counts[key] = counts.TryGetValue(key, out var n) ? n + 1 : 1;
        }
        var options = new List<TraderFilterOption>();
        AddOption(options, "*", "全部商人", scope.Count, null);
        foreach (var trader in _quests.Traders.Values)
        {
            if (!counts.TryGetValue(trader.Id, out var count) || count <= 0) continue;
            AddOption(options, trader.Id, trader.DisplayName, count, LoadAvatar(trader.Slug));
        }
        // Unknown trader ids in old snapshots still get a bucket rather than disappearing.
        foreach (var kv in counts.Where(kv => !options.Any(o => string.Equals(o.Key, kv.Key, StringComparison.OrdinalIgnoreCase))))
            AddOption(options, kv.Key, _quests.FindTrader(kv.Key)?.DisplayName ?? "未知商人", kv.Value, null);

        var selected = options.FirstOrDefault(o => string.Equals(o.Key, _traderKey, StringComparison.OrdinalIgnoreCase));
        if (selected is null)
        {
            // Initial choice and fallback after a scope change: the first trader that
            // actually has work, never silently "all". Explicit "all" is remembered.
            selected = options.FirstOrDefault(o => o.Key != "*" && o.Count > 0) ?? options[0];
            _traderKey = selected.Key;
        }
        _options = options;
        _updatingCombo = true;
        try
        {
            TraderCombo.ItemsSource = options;
            TraderCombo.SelectedItem = selected;
        }
        finally { _updatingCombo = false; }
        ScopeCountText.Text = $"进行中 {_quests.InProgressCount} · 已完成 {_quests.CompletedCount} / {_quests.TotalCount}";
        var snapshot = new OptionSnapshot(_traderKey, options, scope);
        RefreshBoard(snapshot.Scope);
        return snapshot;
    }

    private static void AddOption(List<TraderFilterOption> list, string key, string name, int count, Bitmap? avatar) =>
        list.Add(new TraderFilterOption { Key = key, DisplayName = name, Count = count, Avatar = avatar });

    private Bitmap? LoadAvatar(string? slug)
    {
        var clean = (slug ?? "").Trim();
        if (clean.Length == 0 || clean.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return null;
        if (_avatars.TryGetValue(clean, out var existing)) return existing;
        Bitmap? bmp = null;
        try
        {
            var path = Path.Combine(AppPaths.AssetsDir, "traders", clean + ".png");
            if (File.Exists(path)) bmp = new Bitmap(path);
        }
        catch (Exception ex) { AppPaths.LogCrash(ex); }
        _avatars[clean] = bmp;
        return bmp;
    }

    private void RefreshBoard(List<Quest> scope)
    {
        var selectedOption = _options.FirstOrDefault(o => string.Equals(o.Key, _traderKey, StringComparison.OrdinalIgnoreCase)) ?? _options.FirstOrDefault();
        var traderScoped = selectedOption is null || selectedOption.Key == "*"
            ? scope
            : scope.Where(q => string.Equals(q.Trader, selectedOption.Key, StringComparison.OrdinalIgnoreCase)).ToList();
        var search = (SearchBox.Text ?? "").Trim();
        var visible = search.Length == 0 ? traderScoped : traderScoped.Where(q => MatchesSearch(q, search)).ToList();
        var visibleIds = new HashSet<string>(visible.Select(q => q.Id), StringComparer.OrdinalIgnoreCase);
        if (_selectedId is not null && !visibleIds.Contains(_selectedId))
        {
            _selectedId = null;
            HideHudKeepPreference();
        }
        else if (_selectedId is null)
        {
            HideHudKeepPreference();
        }

        var cards = visible.Select(q =>
        {
            var e = EntryFor(q.Id);
            var trader = TraderNameZh(q);
            return new BoardTaskCard(q.Id, q.Title, $"{trader} · {q.MapsText}", e?.Tier ?? "unknown", CurrentState(q.Id));
        }).ToList();

        var edges = new List<BoardEdge>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var q in visible)
        {
            var entry = EntryFor(q.Id);
            if (entry?.Prerequisites is null) continue;
            foreach (var group in entry.Prerequisites)
            {
                if (group?.Tasks is null) continue;
                foreach (var prereq in group.Tasks)
                {
                    if (string.IsNullOrEmpty(prereq) || !visibleIds.Contains(prereq) ||
                        string.Equals(prereq, q.Id, StringComparison.OrdinalIgnoreCase)) continue;
                    // One visible curve per ordered pair, even if two groups mention it.
                    if (seen.Add(prereq + "->" + q.Id)) edges.Add(new BoardEdge(prereq, q.Id));
                }
            }
        }
        BoardCanvas.SetTasks(cards, edges, _selectedId);
        ZoomText.Text = BoardCanvas.ZoomPercent + "%";
        UpdateDetail();
        SyncHudWithSelection();
    }

    private bool MatchesSearch(Quest q, string needle)
    {
        var traderZh = TraderNameZh(q);
        var text = string.Join("\n", q.Id, q.Title, q.NameEn, q.TraderDisplay, q.TraderSlug, traderZh,
            QuestBoardCanvas.TrackerTierLabel(EntryFor(q.Id)?.Tier), "bear", "usec");
        return text.Contains(needle, StringComparison.OrdinalIgnoreCase) || TraderNameZh(q).Contains(needle, StringComparison.OrdinalIgnoreCase);
    }

    private string TraderNameZh(Quest q)
    {
        var t = _quests.FindTrader(q.Trader);
        if (t is not null && !TraderInfo.IsRawId(t.DisplayName)) return t.DisplayName;
        return string.IsNullOrWhiteSpace(q.TraderDisplay) ? "未知商人" : q.TraderDisplay;
    }

    private QuestState CurrentState(string id) => _quests.IsCompleted(id) ? QuestState.Completed :
        _quests.IsInProgress(id) ? QuestState.InProgress : QuestState.NotStarted;

    private Quest? SelectedQuest => _selectedId is null ? null : _quests.FindById(_selectedId);

    private void UpdateDetail()
    {
        var q = SelectedQuest;
        if (q is null)
        {
            SelectionEmptyPanel.IsVisible = true;
            SelectionPanel.IsVisible = false;
            return;
        }
        SelectionEmptyPanel.IsVisible = false;
        SelectionPanel.IsVisible = true;
        var entry = EntryFor(q.Id);
        var state = CurrentState(q.Id);
        var sync = _getSettings().TrackerSyncMap;
        TitleText.Text = q.Title;
        StatePillText.Text = StateLabel(state);
        var pillColor = state == QuestState.Completed ? "#173020" : state == QuestState.InProgress ? "#152B3E" : "#202326";
        var pillBorder = state == QuestState.Completed ? "#438360" : state == QuestState.InProgress ? "#4B9BCF" : "#3E4145";
        var pillText = state == QuestState.Completed ? "#9AD8B0" : state == QuestState.InProgress ? "#92D2FF" : "#B4B1A9";
        StatePill.Background = new SolidColorBrush(Color.Parse(pillColor));
        StatePill.BorderBrush = new SolidColorBrush(Color.Parse(pillBorder));
        StatePill.BorderThickness = new Thickness(1);
        StatePillText.Foreground = new SolidColorBrush(Color.Parse(pillText));
        var tier = QuestBoardCanvas.TrackerTierLabel(entry?.Tier);
        MetaText.Text = $"{TraderNameZh(q)} · {tier} · {q.MapsText} · {q.LevelText}";
        var qf = QuestFactions.Normalize(q.Faction);
        FactionText.Text = qf.Length == 0 ? "阵营：通用或未标注" : $"阵营：仅 {qf.ToUpperInvariant()}";
        PrereqText.Text = DescribePrerequisites(entry);
        ObjectivesHost.Children.Clear();
        var objectives = q.Objectives ?? new();
        if (objectives.Count == 0)
            ObjectivesHost.Children.Add(ObjectiveText("该任务没有结构化的目标文本。", true));
        else
            foreach (var objective in objectives)
                ObjectivesHost.Children.Add(ObjectiveText("• " + (string.IsNullOrWhiteSpace(objective.Text) ? "（无描述）" : objective.Text), false));

        StyleStateButton(StateNotStartedButton, state == QuestState.NotStarted);
        StyleStateButton(StateInProgressButton, state == QuestState.InProgress);
        StyleStateButton(StateCompletedButton, state == QuestState.Completed);
        var trackEnabled = !(state == QuestState.Completed && sync);
        TrackButton.IsEnabled = trackEnabled;
        TrackButton.IsChecked = trackEnabled && _quests.IsTracked(q.Id);
        SyncHintText.Text = sync
            ? (state == QuestState.Completed ? "同步已开启：已完成任务自动从地图追踪中移除。" : "同步已开启：进行中会加入地图追踪，未接取或已完成会取消追踪。")
            : "同步已关闭：三态只改变进度，不改动地图追踪标记。";
        GuideButton.IsEnabled = true;
    }

    private void StyleStateButton(Button button, bool active)
    {
        var state = (string?)button.Tag;
        var fill = active ? state switch { "completed" => "#245537", "inprogress" => "#214F72", _ => "#41464C" } : "#1B1E21";
        var border = active ? state switch { "completed" => "#6BC18D", "inprogress" => "#66B6ED", _ => "#D6A84B" } : "#3A3E43";
        button.Background = new SolidColorBrush(Color.Parse(fill));
        button.BorderBrush = new SolidColorBrush(Color.Parse(border));
        button.BorderThickness = new Thickness(active ? 1.5 : 1);
        button.Foreground = new SolidColorBrush(Color.Parse(active ? "#F5F3EC" : "#B4B1A9"));
        button.FontWeight = active ? FontWeight.SemiBold : FontWeight.Normal;
    }

    private static TextBlock ObjectiveText(string text, bool muted) => new()
    {
        Text = "• " + text.TrimStart('•', ' '),
        FontSize = 11.5,
        Foreground = new SolidColorBrush(Color.Parse(muted ? "#86847C" : "#D0CEC7")),
        TextWrapping = TextWrapping.Wrap,
        LineHeight = 18,
    };

    private string DescribePrerequisites(QuestTrackerEntry? entry)
    {
        if (entry?.Prerequisites is null || entry.Prerequisites.Count == 0) return "无已解析的前置任务。";
        var lines = new List<string>();
        foreach (var group in entry.Prerequisites)
        {
            var ids = group.Tasks ?? new();
            if (ids.Count == 0) continue;
            var need = Math.Clamp(group.Need, 1, ids.Count);
            var names = ids.Select(id => _quests.FindById(id)?.Title ?? id);
            var head = group.Kind == "accept"
                ? (need >= ids.Count ? "接取全部：" : $"接取任意 {need} 项：")
                : (need >= ids.Count ? "完成全部：" : $"完成以下任意 {need} 项：");
            lines.Add("• " + head + string.Join("；", names));
        }
        return lines.Count == 0 ? "无已解析的前置任务。" : string.Join("\n", lines);
    }

    private static string StateLabel(QuestState state) => state == QuestState.Completed ? "已完成" : state == QuestState.InProgress ? "进行中" : "未接取";

    private void Header_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) BeginMoveDrag(e);
    }

    private void Close_Click(object? sender, RoutedEventArgs e) => Close();

    private void Mode_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string raw }) return;
        var mode = QuestModes.Normalize(raw);
        if (!QuestModes.All.Contains(mode)) return;
        if (QuestModes.Normalize(_getSettings().QuestMode) == mode) return;
        _switchMode(mode);
        RefreshFromHost();
    }

    private void Faction_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string raw }) return;
        var faction = QuestFactions.Normalize(raw);
        if (faction.Length == 0) return;
        var s = _getSettings();
        var mode = QuestModes.Normalize(s.QuestMode);
        if (QuestFactions.Normalize(s.QuestFaction.TryGetValue(mode, out var current) ? current : "") == faction) return;
        _switchFaction(faction);
        RefreshFromHost();
    }

    private void SearchBox_TextChanged(object? sender, TextChangedEventArgs e)
    {
        if (_closed || _quests is null || BoardCanvas is null) return;
        // The item snapshots are rebuilt from the same scope; selection is kept
        // only when the search still includes it.
        var s = _getSettings();
        RefreshBoard(_quests.Quests.Where(_quests.MatchesScope).ToList());
    }

    private void AutoComplete_Click(object? sender, RoutedEventArgs e)
    {
        // Read directly from the checkbox at the moment a task is completed.
        var wanted = AutoCompleteCheck.IsChecked == true;
        var s = _getSettings();
        s.AutoCompletePrerequisites = wanted;
        _persist();
        ShowToast(wanted ? "自动补全已开启：手动标记完成后补全可确定的前置任务。" : "自动补全已关闭：切换三态不会改动其它任务。");
    }

    private void TraderCombo_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_updatingCombo || _closed || TraderCombo.SelectedItem is not TraderFilterOption option) return;
        _traderKey = option.Key;
        var scope = _quests.Quests.Where(_quests.MatchesScope).ToList();
        _refreshDepth++;
        try { RefreshBoard(scope); }
        finally { _refreshDepth--; }
    }

    private void SyncMap_Click(object? sender, RoutedEventArgs e)
    {
        var s = _getSettings();
        s.TrackerSyncMap = SyncMapCheck.IsChecked == true;
        _persist();
        UpdateDetail();
        ShowToast(s.TrackerSyncMap ? "已开启地图标记同步；现有标记保持不变，之后的看板进度将同步。" : "已关闭地图标记同步；三态改动不再影响地图追踪。");
    }

    private void State_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string tag }) return;
        var q = SelectedQuest;
        if (q is null) return;
        var next = tag switch { "completed" => QuestState.Completed, "inprogress" => QuestState.InProgress, _ => QuestState.NotStarted };
        var before = CurrentState(q.Id);
        if (before == next) return;
        var s = _getSettings();
        var sync = s.TrackerSyncMap;
        _quests.SetTrackerState(q.Id, next, sync);
        if (next == QuestState.Completed && AutoCompleteCheck.IsChecked == true) AutoFill(q.Id, sync);
        UpdateDetail();
        SyncHudContent();
        BoardCanvas.SetSelection(_selectedId);
        RefreshFromHost();
        if (next != QuestState.Completed || AutoCompleteCheck.IsChecked != true)
            ShowToast($"「{q.Title}」已设为{StateLabel(next)}。");
    }

    private void AutoFill(string targetId, bool sync)
    {
        if (_tracker?.Tasks is null) return;
        var scopeIds = _quests.Quests.Where(_quests.MatchesScope).Select(q => q.Id).ToList();
        var completed = _quests.Quests.Where(q => _quests.IsCompleted(q.Id)).Select(q => q.Id).ToList();
        var inProgress = _quests.Quests.Where(q => _quests.IsInProgress(q.Id)).Select(q => q.Id).ToList();
        var result = QuestTrackerService.AutoComplete(targetId, scopeIds, completed, inProgress, _entries);
        if (result.Fill.Count > 0) _quests.ApplyTrackerCompleted(result.Fill, sync);
        var text = result.Fill.Count > 0 ? $"已自动补全 {result.Fill.Count} 条前置任务" : "没有可自动补全的前置任务";
        if (result.Unmet > 0) text += $"；另有 {result.Unmet} 个前置条件无法自动补全，可手动调整。";
        ShowToast(text);
    }

    private void Track_Click(object? sender, RoutedEventArgs e)
    {
        var q = SelectedQuest;
        if (q is null) return;
        var wanted = TrackButton.IsChecked == true;
        _quests.SetTracked(q.Id, wanted);
        UpdateDetail();
        ShowToast(wanted ? "已加入地图追踪；仅当前模式与阵营的任务会出现在地图上。" : "已取消地图追踪。");
    }

    private void Guide_Click(object? sender, RoutedEventArgs e)
    {
        var q = SelectedQuest;
        if (q is null) return;
        try
        {
            var local = _localGuides.GetLocalImages(q.Id);
            if (local.Count == 0)
            {
                ShowToast("该任务暂未收录本地攻略图。");
                return;
            }
            var viewer = new ImageViewerWindow("任务地点图 · " + q.Title, local);
            viewer.Show(this);
        }
        catch (Exception ex)
        {
            AppPaths.LogCrash(ex);
            ShowToast("打开本地攻略图失败，详情已写入崩溃日志。");
        }
    }

    private void ZoomIn_Click(object? sender, RoutedEventArgs e) { BoardCanvas.ZoomIn(); ZoomText.Text = BoardCanvas.ZoomPercent + "%"; }
    private void ZoomOut_Click(object? sender, RoutedEventArgs e) { BoardCanvas.ZoomOut(); ZoomText.Text = BoardCanvas.ZoomPercent + "%"; }
    private void ZoomReset_Click(object? sender, RoutedEventArgs e) { BoardCanvas.ResetView(); ZoomText.Text = BoardCanvas.ZoomPercent + "%"; }

    private void OnBoardTaskSelected(string id)
    {
        if (_closed) return;
        _selectedId = id;
        BoardCanvas.SetSelection(id);
        UpdateDetail();
        SyncHudWithSelection();
        _defaultStatus = "点击卡片查看详情；按住 Ctrl 滚轮缩放，拖动空白平移。";
        if (_toastTimer.IsEnabled) { _toastTimer.Stop(); StatusText.Text = _defaultStatus; }
    }

    private void ShowToast(string text)
    {
        if (_closed) return;
        StatusText.Text = text;
        _toastTimer.Stop();
        _toastTimer.Start();
    }

    private void HudCheck_Click(object? sender, RoutedEventArgs e)
    {
        var wanted = HudCheck.IsChecked == true;
        var s = _getSettings();
        var q = SelectedQuest;
        if (wanted && q is null)
        {
            HudCheck.IsChecked = false;
            ShowToast("请先选择一张任务卡片，再打开任务悬浮窗。");
            return;
        }
        if (wanted && q is not null)
        {
            s.ShowTaskHud = true;
            _persist();
            EnsureHudVisible(q);
            HudAdjustButton.IsEnabled = _hud is not null && _hud.IsVisible;
            ShowToast("任务悬浮窗已开启：可拖动窗体重定位；需要改大小时点「调整框体」。");
        }
        else
        {
            s.ShowTaskHud = false;
            _hudAdjust = false;
            _hud?.SetAdjustMode(false);
            _hud?.HideForBoard();
            _persist();
            HudAdjustButton.IsEnabled = false;
            HudAdjustButton.Content = "调整框体";
            ShowToast("任务悬浮窗已关闭。");
        }
    }

    private void HudAdjust_Click(object? sender, RoutedEventArgs e)
    {
        var q = SelectedQuest;
        if (_hud is null || !_hud.IsVisible || q is null) return;
        _hudAdjust = !_hudAdjust;
        _hud.SetAdjustMode(_hudAdjust);
        HudAdjustButton.Content = _hudAdjust ? "完成调整" : "调整框体";
        ShowToast(_hudAdjust ? "调整模式：拖动悬浮窗右下角改变大小，拖其余区域移动；完成后点「完成调整」。" : "已退出悬浮窗调整模式。");
    }

    private void HudUserClosed()
    {
        if (_closed) return;
        var s = _getSettings();
        s.ShowTaskHud = false;
        _hudAdjust = false;
        HudAdjustButton.Content = "调整框体";
        HudAdjustButton.IsEnabled = false;
        HudCheck.IsChecked = false;
        _hud?.SetAdjustMode(false);
        _hud?.HideForBoard();
        // The window's own ✕ really closes it; the next tick must create a
        // fresh window because the old instance can no longer be shown.
        _hud = null;
        _persist();
        ShowToast("任务悬浮窗已关闭。");
    }

    private void EnsureHudVisible(Quest q)
    {
        if (_closed || !_getSettings().ShowTaskHud) return;
        if (_hud is null || !_hud.IsOpen)
            _hud = new TaskHudWindow(_getSettings, _persist, HudUserClosed);
        if (_hud.IsOpen)
        {
            _hud.ShowForBoard(this, q);
            HudCheck.IsChecked = true;
        }
        HudAdjustButton.IsEnabled = _hud is not null && _hud.IsVisible;
    }

    private void SyncHudWithSelection()
    {
        var s = _getSettings();
        var q = SelectedQuest;
        if (q is null || !s.ShowTaskHud)
        {
            HideHudKeepPreference();
            return;
        }
        EnsureHudVisible(q);
        HudCheck.IsChecked = _hud is not null && _hud.IsVisible;
    }

    private void SyncHudContent()
    {
        var q = SelectedQuest;
        if (q is not null && _hud is not null && _hud.IsVisible) _hud.UpdateContent(q);
    }

    private void HideHudKeepPreference()
    {
        _hudAdjust = false;
        HudAdjustButton.Content = "调整框体";
        HudAdjustButton.IsEnabled = false;
        _hud?.SetAdjustMode(false);
        _hud?.HideForBoard();
        HudCheck.IsChecked = false;
    }

    private void CleanupOnClose()
    {
        if (_closed) return;
        _closed = true;
        _toastTimer.Stop();
        if (_hud is not null)
        {
            if (_hud.IsOpen) _hud.CloseByBoard();
            _hud = null;
            // CloseByBoard saves the last geometry into the live settings;
            // persist it now so closing the board alone keeps the HUD bounds.
            _persist();
        }
        // Closing the board closes its HUD window (it is driven by the board's
        // selection), but keeps the user's ShowTaskHud preference and saved
        // geometry. The app's normal exit closes this board too, so clearing
        // the preference here would make the HUD impossible to restore.
    }
}
