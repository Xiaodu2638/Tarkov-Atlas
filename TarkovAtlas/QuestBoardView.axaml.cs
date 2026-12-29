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
using Avalonia.VisualTree;
using TarkovAtlas.Controls;
using TarkovAtlas.Models;
using TarkovAtlas.Services;

namespace TarkovAtlas;

/// <summary>Trader selector entry. Avatars come from the bundled trader PNGs.</summary>
public sealed class TraderFilterOption
{
    public string Key { get; init; } = "";
    public string DisplayName { get; init; } = "";
    public int Count { get; init; }
    public Bitmap? Avatar { get; init; }
    public string CountText => $"{Count} 项";
}

/// <summary>
/// Trader-grouped three-state task board: trader strip on top, a portrait tree
/// branching into five loyalty columns, and a slide-over detail panel. It is
/// shared by the in-window task drawer and the standalone tracker window. It
/// shares the live QuestService with the host; its own search and trader
/// selection only affect the board. task-tracker.json contributes tier,
/// faction and prerequisite groups; display copy and objective text come from
/// quests.json.
/// </summary>
public partial class QuestBoardView : UserControl
{
    private QuestService _quests = null!;
    private Func<AppSettings> _getSettings = null!;
    private Action _persist = null!;
    private Action<string> _switchMode = null!;
    private Action<string> _switchFaction = null!;
    private Action<string>? _jumpToMap;
    private Action<string>? _openWiki;
    private readonly LocalGuideService _localGuides = new();
    private readonly Dictionary<string, Bitmap?> _avatars = new(StringComparer.OrdinalIgnoreCase);
    private QuestTrackerDatabase? _tracker;
    private readonly Dictionary<string, QuestTrackerEntry> _entries = new(StringComparer.OrdinalIgnoreCase);
    private readonly DispatcherTimer _toastTimer;
    private string _traderKey = "";
    private string? _selectedId;
    private bool _closed;
    private bool _embedded;
    private bool _initialized;
    private string _defaultStatus = "按商人查看任务链；点击卡片查看目标并设置三态，进行中的任务会显示在地图上。";
    private List<TraderFilterOption> _options = new();
    private TaskHudWindow? _hud;
    private bool _hudAdjust;
    private int _refreshDepth;
    private bool _hudSuspended;
    /// <summary>Top-level window whose pointer presses dismiss the detail panel.</summary>
    private TopLevel? _pointerHost;

    private sealed record OptionSnapshot(string Key, List<TraderFilterOption> Items, List<Quest> Scope);

    public QuestBoardView()
    {
        InitializeComponent();
        // LoadTracker writes to the XAML-named DataDateText, so the controls
        // must exist first.
        LoadTracker();
        _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(7) };
        _toastTimer.Tick += (_, _) => { _toastTimer.Stop(); StatusText.Text = _defaultStatus; };
        BoardCanvas.TaskSelected += OnBoardTaskSelected;
        BoardCanvas.CompleteRequested += OnCardCompleteRequested;
        BoardCanvas.ZoomChanged += () =>
        {
            if (!_closed) ZoomText.Text = BoardCanvas.ZoomPercent + "%";
        };
    }

    /// <summary>
    /// Wires the view to its host. <paramref name="embedded"/> hides the
    /// standalone title/drag/close chrome because the drawer already provides
    /// the surrounding tab strip.
    /// </summary>
    public void Initialize(QuestService quests, Func<AppSettings> getSettings, Action persist,
        Action<string> switchMode, Action<string> switchFaction, bool embedded,
        Action<string>? jumpToMap = null, Action<string>? openWiki = null)
    {
        _quests = quests;
        _getSettings = getSettings;
        _persist = persist;
        _switchMode = switchMode;
        _switchFaction = switchFaction;
        _embedded = embedded;
        _jumpToMap = jumpToMap;
        _openWiki = openWiki;
        JumpMapButton.IsVisible = jumpToMap is not null;
        WikiButton.IsVisible = openWiki is not null;
        if (_tracker?.Tasks is { Count: > 0 } && _quests is not null)
            DataDateText.Text = $"依赖数据 {_tracker.GeneratedAt} · 任务 {_quests.Quests.Count} 条";
        _initialized = true;
        RefreshFromHost();
    }

    /// <summary>Release the HUD owned by this view (host window closing).</summary>
    public void Cleanup() => CleanupOnClose();

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (_pointerHost == TopLevel.GetTopLevel(this)) return;
        DetachPointerHost();
        _pointerHost = TopLevel.GetTopLevel(this);
        _pointerHost?.AddHandler(PointerPressedEvent, OnHostPointerPressed,
            RoutingStrategies.Tunnel, handledEventsToo: true);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        DetachPointerHost();
        base.OnDetachedFromVisualTree(e);
    }

    private void DetachPointerHost()
    {
        _pointerHost?.RemoveHandler(PointerPressedEvent, OnHostPointerPressed);
        _pointerHost = null;
    }

    /// <summary>
    /// Clicking anywhere outside the open detail panel dismisses it. The
    /// handler sits on the top-level window in the tunnel phase, so it also
    /// catches clicks on the board, the trader strip, the toolbar and (in the
    /// main window) the map around the drawer. Presses inside the panel —
    /// its buttons, links, scrollbar — are left alone. A click on another
    /// task card still selects that card: this runs first, then the board's
    /// own release handler raises TaskSelected and the detail opens again for
    /// the card that was clicked.
    /// </summary>
    private void OnHostPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_closed || !DetailHost.IsVisible || _selectedId is null) return;
        if (e.Source is Visual source
            && (ReferenceEquals(source, DetailHost) || DetailHost.IsVisualAncestorOf(source)))
            return;
        // The HUD controls in the toolbar act on the selected task and were
        // the only way to turn the task HUD on while reading its detail
        // panel. Dismissing the panel on press would clear the selection
        // before their Click handler ran, leaving the checkbox inert.
        if (e.Source is Visual hudSource
            && (ReferenceEquals(hudSource, HudCheck) || HudCheck.IsVisualAncestorOf(hudSource)
                || ReferenceEquals(hudSource, HudAdjustButton) || HudAdjustButton.IsVisualAncestorOf(hudSource)))
            return;
        CloseDetail();
    }

    /// <summary>Focus and select the board's own search box (Ctrl+F in the host).</summary>
    public void FocusSearch()
    {
        if (_closed || !_initialized) return;
        SearchBox.Focus();
        SearchBox.SelectAll();
    }

    /// <summary>
    /// Temporarily stop this view from showing its HUD. When the board is
    /// detached into a second window both views share the same settings, so
    /// only the detached window may own the HUD while it is open.
    /// </summary>
    public void SuspendHud(bool suspend)
    {
        if (_hudSuspended == suspend) return;
        _hudSuspended = suspend;
        if (suspend) HideHudKeepPreference();
        else RefreshFromHost();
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
            StatusText.Text = _defaultStatus;
            DataDateText.Text = "依赖数据不可用";
        }
        else
        {
            DataDateText.Text = $"依赖数据 {_tracker.GeneratedAt}";
        }
    }

    private QuestTrackerEntry? EntryFor(string id) => _entries.TryGetValue(id, out var e) ? e : null;

    /// <summary>Refresh from a host-side mode/faction/progress/settings change.</summary>
    public void RefreshFromHost()
    {
        if (_closed || !_initialized) return;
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
        var scope = _quests.Quests.Where(_quests.MatchesScope).ToList();
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var q in scope)
        {
            var key = q.Trader ?? "";
            counts[key] = counts.TryGetValue(key, out var n) ? n + 1 : 1;
        }
        var options = new List<TraderFilterOption>();
        foreach (var trader in _quests.Traders.Values)
        {
            if (!counts.TryGetValue(trader.Id, out var count) || count <= 0) continue;
            AddOption(options, trader.Id, TraderName(trader), count, LoadAvatar(trader.Slug));
        }
        // Unknown trader ids in old snapshots still get a bucket rather than disappearing.
        foreach (var kv in counts.Where(kv => !options.Any(o => string.Equals(o.Key, kv.Key, StringComparison.OrdinalIgnoreCase))))
            AddOption(options, kv.Key, _quests.FindTrader(kv.Key) is { } unknownTrader ? TraderName(unknownTrader) : "未知商人", kv.Value, null);

        var selected = options.FirstOrDefault(o => string.Equals(o.Key, _traderKey, StringComparison.OrdinalIgnoreCase));
        if (selected is null)
        {
            // Initial choice and fallback after a scope change: the first trader
            // that actually has work. (The "all traders" view is gone: a board
            // always belongs to exactly one trader.)
            selected = options.FirstOrDefault(o => o.Count > 0);
            _traderKey = selected?.Key ?? "";
        }
        _options = options;
        RebuildTraderStrip(options);
        var snapshot = new OptionSnapshot(_traderKey, options, scope);
        RefreshBoard(snapshot.Scope, selected);
        return snapshot;
    }

    private void RebuildTraderStrip(List<TraderFilterOption> options)
    {
        TraderStrip.Children.Clear();
        foreach (var o in options)
        {
            var active = string.Equals(o.Key, _traderKey, StringComparison.OrdinalIgnoreCase);
            var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
            if (o.Avatar is not null)
            {
                content.Children.Add(new Border
                {
                    Width = 24, Height = 24, CornerRadius = new CornerRadius(12), ClipToBounds = true,
                    Background = new SolidColorBrush(Color.Parse("#26323D")),
                    Child = new Image { Source = o.Avatar, Width = 24, Height = 24, Stretch = Stretch.UniformToFill },
                });
            }
            content.Children.Add(new TextBlock
            {
                Text = o.DisplayName, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center,
                FontWeight = active ? FontWeight.SemiBold : FontWeight.Normal,
                Foreground = new SolidColorBrush(Color.Parse(active ? "#F1D48C" : "#C3C0B8")),
            });
            content.Children.Add(new TextBlock
            {
                Text = o.Count.ToString(), FontSize = 10.5, VerticalAlignment = VerticalAlignment.Center,
                Foreground = new SolidColorBrush(Color.Parse(active ? "#D6A84B" : "#8B9298")),
            });
            var btn = new Button
            {
                Content = content, Tag = o.Key, Padding = new Thickness(9, 5),
                Background = new SolidColorBrush(Color.Parse(active ? "#3A2F19" : "#1E2022")),
                BorderBrush = new SolidColorBrush(Color.Parse(active ? "#D6A84B" : "#3E4145")),
                BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(5),
            };
            btn.Click += TraderTab_Click;
            AutomationProperties.SetAutomationId(btn, "TraderTab_" + o.Key);
            ToolTip.SetTip(btn, $"{o.DisplayName} · {o.Count} 项任务（当前模式与阵营）");
            TraderStrip.Children.Add(btn);
        }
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

    private void TraderTab_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string key }) return;
        if (string.Equals(key, _traderKey, StringComparison.OrdinalIgnoreCase)) return;
        _traderKey = key;
        var scope = _quests.Quests.Where(_quests.MatchesScope).ToList();
        _refreshDepth++;
        try
        {
            var selected = _options.FirstOrDefault(o => string.Equals(o.Key, key, StringComparison.OrdinalIgnoreCase));
            RebuildTraderStrip(_options);
            // Changing trader clears the selection only if it is not this trader's task.
            RefreshBoard(scope, selected);
        }
        finally { _refreshDepth--; }
    }

    private void RefreshBoard(List<Quest> scope, TraderFilterOption? selectedOption = null)
    {
        // Keep the scope-wide counters current on every board refresh (progress,
        // mode, faction or settings can change while this view stays open).
        if (_quests is not null)
            ScopeCountText.Text = $"进行中 {_quests.InProgressCount} · 已完成 {_quests.CompletedCount} / {_quests.TotalCount}";
        selectedOption ??= _options.FirstOrDefault(o => string.Equals(o.Key, _traderKey, StringComparison.OrdinalIgnoreCase)) ?? _options.FirstOrDefault();
        var traderScoped = selectedOption is null || selectedOption.Key == "*"
            ? scope
            : scope.Where(q => string.Equals(q.Trader, selectedOption.Key, StringComparison.OrdinalIgnoreCase)).ToList();
        var search = (SearchBox.Text ?? "").Trim();
        var visible = search.Length == 0 ? traderScoped : traderScoped.Where(q => MatchesSearch(q, search)).ToList();
        var visibleIds = new HashSet<string>(visible.Select(q => q.Id), StringComparer.OrdinalIgnoreCase);
        // A selected task of another trader cannot stay selected; within the same
        // trader a search that excludes it clears the detail panel.
        if (_selectedId is not null && (!traderScoped.Any(q => string.Equals(q.Id, _selectedId, StringComparison.OrdinalIgnoreCase)) || !visibleIds.Contains(_selectedId)))
        {
            _selectedId = null;
            HideHudKeepPreference();
        }

        var cards = visible.Select(q =>
        {
            var e = EntryFor(q.Id);
            var objectives = (q.Objectives ?? new()).Select(o => (o.Text ?? "").Trim())
                .Where(t => t.Length > 0).ToList();
            return new BoardTaskCard(q.Id, q.Title, q.MapsText, e?.Tier ?? "unknown", CurrentState(q.Id), objectives, q.LevelText);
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
        if (selectedOption is not null)
        {
            var slug = _quests.FindTrader(selectedOption.Key)?.Slug ?? "";
            BoardCanvas.SetTrader(new BoardTraderHeader(selectedOption.Key, selectedOption.DisplayName, slug, selectedOption.Count));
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

    /// <summary>
    /// Traders are shown by their original names (Prapor, Mechanic, Jaeger,
    /// ...), never translated. The Chinese nameZh in mapdata is kept only as
    /// data for other surfaces that opt into it.
    /// </summary>
    private static string TraderName(TraderInfo? trader)
    {
        if (trader is null) return "未知商人";
        if (!string.IsNullOrWhiteSpace(trader.Name) && !TraderInfo.IsRawId(trader.Name)) return trader.Name.Trim();
        if (!string.IsNullOrWhiteSpace(trader.NameZh) && !TraderInfo.IsRawId(trader.NameZh)) return trader.NameZh.Trim();
        if (!string.IsNullOrWhiteSpace(trader.NameZh) || !string.IsNullOrWhiteSpace(trader.Slug)) return trader.Slug;
        return "未知商人";
    }

    private string TraderNameZh(Quest q)
    {
        var t = _quests.FindTrader(q.Trader);
        if (t is not null) return TraderName(t);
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
            DetailHost.IsVisible = false;
            return;
        }
        DetailHost.IsVisible = true;
        var entry = EntryFor(q.Id);
        var state = CurrentState(q.Id);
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
        // "在地图上显示" is not a separate choice: in-progress is the only
        // map-visible state, so the hint reflects the current state directly.
        SyncHintText.Text = state == QuestState.InProgress
            ? "进行中：已显示在地图上。改回未接取或标记完成后会从地图移除。"
            : state == QuestState.Completed
                ? "已完成：不会显示在地图上。"
                : "未接取：未显示在地图上。设为进行中后会显示。";
        GuideButton.IsEnabled = true;
    }

    private void StyleStateButton(Button button, bool active)
    {
        var state = (string?)button.Tag;
        var fill = active ? state switch { "completed" => "#245537", "inprogress" => "#214F72", _ => "#41464C" } : "#1B1E21";
        var border = active ? state switch { "completed" => "#6BC18D", "inprogress" => "#66B6ED", _ => "#D6A84B" } : "#3A3E43";
        button.Background = new SolidColorBrush(Color.Parse(fill));
        button.BorderBrush = new SolidColorBrush(Color.Parse(border));
        button.BorderThickness = new Thickness(1);
        button.Foreground = new SolidColorBrush(Color.Parse(active ? "#F2F0E9" : "#B9BDBF"));
        button.FontWeight = active ? FontWeight.SemiBold : FontWeight.Normal;
    }

    private static TextBlock ObjectiveText(string text, bool muted) => new()
    {
        Text = text.StartsWith("•") ? text : "• " + text.TrimStart('•', ' '),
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

    private Window? OwnerWindow => TopLevel.GetTopLevel(this) as Window;

    private void CloseDetail_Click(object? sender, RoutedEventArgs e)
        => CloseDetail();

    private void CloseDetail()
    {
        if (_selectedId is null && !DetailHost.IsVisible) return;
        _selectedId = null;
        BoardCanvas.SetSelection(null);
        HideHudKeepPreference();
        UpdateDetail();
    }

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
        if (_closed || !_initialized || BoardCanvas is null) return;
        var scope = _quests.Quests.Where(_quests.MatchesScope).ToList();
        RefreshBoard(scope);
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

    private void State_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string tag }) return;
        var q = SelectedQuest;
        if (q is null) return;
        var next = tag switch { "completed" => QuestState.Completed, "inprogress" => QuestState.InProgress, _ => QuestState.NotStarted };
        var before = CurrentState(q.Id);
        if (before == next) return;
        _quests.SetTrackerState(q.Id, next);
        if (next == QuestState.Completed && AutoCompleteCheck.IsChecked == true) AutoFill(q.Id);
        UpdateDetail();
        SyncHudContent();
        BoardCanvas.SetSelection(_selectedId);
        RefreshFromHost();
        if (next != QuestState.Completed || AutoCompleteCheck.IsChecked != true)
            ShowToast($"「{q.Title}」已设为{StateLabel(next)}。");
    }

    /// <summary>
    /// "标记完成" in a card footer: the same completion path as the detail
    /// buttons, including the automatic prerequisite fill and toast.
    /// </summary>
    private void OnCardCompleteRequested(string id)
    {
        if (_closed) return;
        var q = _quests.FindById(id);
        if (q is null) return;
        var before = CurrentState(id);
        _selectedId = id;
        BoardCanvas.SetSelection(id);
        UpdateDetail();
        if (before == QuestState.Completed)
        {
            ShowToast($"「{q.Title}」已经是已完成；在详情里可改回进行中或未接取。");
            return;
        }
        _quests.SetTrackerState(id, QuestState.Completed);
        if (AutoCompleteCheck.IsChecked == true) AutoFill(id);
        UpdateDetail();
        SyncHudContent();
        BoardCanvas.SetSelection(_selectedId);
        RefreshFromHost();
        if (AutoCompleteCheck.IsChecked != true)
            ShowToast($"「{q.Title}」已设为已完成。");
    }

    private void AutoFill(string targetId)
    {
        if (_tracker?.Tasks is null) return;
        var scopeIds = _quests.Quests.Where(_quests.MatchesScope).Select(q => q.Id).ToList();
        var completed = _quests.Quests.Where(q => _quests.IsCompleted(q.Id)).Select(q => q.Id).ToList();
        var inProgress = _quests.Quests.Where(q => _quests.IsInProgress(q.Id)).Select(q => q.Id).ToList();
        var result = QuestTrackerService.AutoComplete(targetId, scopeIds, completed, inProgress, _entries);
        if (result.Fill.Count > 0) _quests.ApplyTrackerCompleted(result.Fill);
        var text = result.Fill.Count > 0 ? $"已自动补全 {result.Fill.Count} 条前置任务" : "没有可自动补全的前置任务";
        if (result.Unmet > 0) text += $"；另有 {result.Unmet} 个前置条件无法自动补全，可手动调整。";
        ShowToast(text);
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
            var owner = OwnerWindow;
            if (owner is null) return;
            var viewer = new ImageViewerWindow("任务地点图 · " + q.Title, local);
            viewer.Show(owner);
        }
        catch (Exception ex)
        {
            AppPaths.LogCrash(ex);
            ShowToast("打开本地攻略图失败，详情已写入崩溃日志。");
        }
    }

    private void JumpMap_Click(object? sender, RoutedEventArgs e)
    {
        var q = SelectedQuest;
        if (q is null || _jumpToMap is null) return;
        _jumpToMap(q.Id);
    }

    private void Wiki_Click(object? sender, RoutedEventArgs e)
    {
        var q = SelectedQuest;
        if (q is null || _openWiki is null) return;
        _openWiki(q.Id);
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
        _defaultStatus = "按商人查看任务链；点击卡片查看目标并设置三态，进行中的任务会显示在地图上。";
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
        if (_hudSuspended)
        {
            HudCheck.IsChecked = false;
            ShowToast("独立看板窗口已打开：请在独立窗口里使用任务悬浮窗。");
            return;
        }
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
        var owner = OwnerWindow;
        if (owner is null) return;
        if (_hud is null || !_hud.IsOpen)
            _hud = new TaskHudWindow(_getSettings, _persist, HudUserClosed);
        if (_hud.IsOpen)
        {
            _hud.ShowForBoard(owner, q);
            HudCheck.IsChecked = true;
        }
        HudAdjustButton.IsEnabled = _hud is not null && _hud.IsVisible;
    }

    private void SyncHudWithSelection()
    {
        if (!_initialized) return;
        if (_hudSuspended)
        {
            HideHudKeepPreference();
            return;
        }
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
            // persist it now so closing the host keeps the HUD bounds.
            if (_initialized) _persist();
        }
        // Closing the board closes its HUD window (it is driven by the board's
        // selection), but keeps the user's ShowTaskHud preference and saved
        // geometry. The app's normal exit closes this board too, so clearing
        // the preference here would make the HUD impossible to restore.
    }
}
