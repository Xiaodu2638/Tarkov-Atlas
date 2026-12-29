using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;

namespace TarkovAtlas.Models;

/// <summary>
/// Assets/guides/index.json: content-addressed guide pictures. Keys are
/// "&lt;questId&gt;/&lt;page&gt;", values are file names under guides/_blobs/. A package
/// built before the content store has neither, and readers fall back to the
/// per-task folders.
/// </summary>
public sealed class GuideIndex
{
    public Dictionary<string, string> Pages { get; set; } = new();
}

public sealed class QuestDatabase
{
    public string GeneratedAt { get; set; } = "";
    public string Source { get; set; } = "";
    public List<Quest> Quests { get; set; } = new();
}

/// <summary>Story chapters file (story.json); separate from the side tasks.</summary>
public sealed class StoryDatabase
{
    public string GeneratedAt { get; set; } = "";
    public string Source { get; set; } = "";
    public List<StoryChapter> Chapters { get; set; } = new();
}

/// <summary>
/// One main-story chapter. Story progress is tracked on its own, apart from the
/// side task list, but behaves the same way (ticked off, persisted).
/// </summary>
public sealed class StoryChapter
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string NameZh { get; set; } = "";
    public int Order { get; set; }
    /// <summary>Map keys this chapter sends you to.</summary>
    public List<string> Maps { get; set; } = new();
    public List<string> MapNames { get; set; } = new();
    /// <summary>Localized (Chinese) objectives, each with an optional map location.</summary>
    public List<StoryObjective> Objectives { get; set; } = new();
    public int ObjectiveCount { get; set; }

    /// <summary>
    /// This chapter's own decision ("选择你要做的结局"). Null for a linear
    /// chapter. The chosen value is persisted per raid mode.
    /// </summary>
    public StoryChoice? Choice { get; set; }

    /// <summary>
    /// A previous chapter's decision this chapter's route depends on. The Ticket
    /// is 23 steps after 留箱 and 35 after 交箱, so its list cannot be shown
    /// without knowing that earlier pick.
    /// </summary>
    public StoryPrelude? Prelude { get; set; }

    /// <summary>
    /// Alternative objective lists, one per reachable route. Present only when a
    /// branch actually changes the steps; a chapter with one list keeps using
    /// <see cref="Objectives"/>.
    /// </summary>
    public List<StoryRoute> Routes { get; set; } = new();

    [JsonIgnore] public string Title => string.IsNullOrWhiteSpace(NameZh) ? Name : NameZh;
    [JsonIgnore] public string MapsText => MapNames.Count == 0 ? "任意地图" : string.Join(" / ", MapNames);
    [JsonIgnore] public string ObjectiveText =>
        Objectives.Count == 0 ? "无目标" : $"{Objectives.Count} 个目标";
    [JsonIgnore] public bool HasBranch => Choice is not null || Routes.Count > 0;
}

/// <summary>A branch decision offered by one chapter.</summary>
public sealed class StoryChoice
{
    public string Key { get; set; } = "";
    public string Title { get; set; } = "";
    public string Desc { get; set; } = "";
    public List<StoryChoiceOption> Options { get; set; } = new();
}

public sealed class StoryChoiceOption : INotifyPropertyChanged
{
    private bool _isSelected;

    public string Value { get; set; } = "";
    public string Title { get; set; } = "";
    public string Text { get; set; } = "";

    /// <summary>
    /// The row that owns this option. Set when rows are (re)built: a RadioButton
    /// inside the option ItemsControl has the OPTION as its DataContext, so the
    /// click handler needs this back-reference to reach the chapter row.
    /// </summary>
    [JsonIgnore]
    public StoryRow? Owner { get; set; }

    /// <summary>
    /// Bound two-way to the row's RadioButton so the saved pick is restored on
    /// load without the UI having to walk the option list.
    /// </summary>
    [JsonIgnore]
    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected == value) return;
            _isSelected = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected)));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}

/// <summary>Reference to the earlier chapter whose choice this route follows.</summary>
public sealed class StoryPrelude
{
    /// <summary>Local chapter id owning the decision.</summary>
    public string Chapter { get; set; } = "";
    /// <summary>That chapter's choice key (matches its StoryChoice.Key).</summary>
    public string Key { get; set; } = "";
}

/// <summary>One reachable objective list for a branching chapter.</summary>
public sealed class StoryRoute
{
    /// <summary>Values picked in upstream chapters; empty when the route only
    /// depends on this chapter's own choice.</summary>
    public Dictionary<string, string> Pick { get; set; } = new();
    /// <summary>Values of THIS chapter's choice that land on this list. The
    /// Ticket's four endings share two lists, so this holds all four.</summary>
    public List<string> Values { get; set; } = new();
    public List<StoryObjective> Objectives { get; set; } = new();
}

/// <summary>
/// One step of a main-story chapter. <see cref="Map"/> is the map the step
/// happens on; <see cref="X"/>/<see cref="Z"/> are only filled when the
/// upstream marker position could be calibrated against this app's artwork.
/// </summary>
public sealed class StoryObjective : INotifyPropertyChanged
{
    private bool _isDone;
    private bool _isVisible = true;
    private bool _isSelected;

    /// <summary>eftarkov objective id — the stable progress key (unique per objective).</summary>
    public string Id { get; set; } = "";
    public string Text { get; set; } = "";
    public string Map { get; set; } = "";
    public string MapName { get; set; } = "";
    public double X { get; set; }
    public double Z { get; set; }
    public bool HasCoordinates { get; set; }

    /// <summary>
    /// Tick state, mirrored from the progress file by QuestService. Lives on the
    /// model so the row's TwoWay checkbox has something to write to.
    /// </summary>
    [JsonIgnore]
    public bool IsDone
    {
        get => _isDone;
        set
        {
            if (_isDone == value) return;
            _isDone = value;
            OnPropertyChanged();
        }
    }

    /// <summary>Cleared when 「隐藏已完成」 hides this row (display only).</summary>
    [JsonIgnore]
    public bool IsVisible
    {
        get => _isVisible;
        set
        {
            if (_isVisible == value) return;
            _isVisible = value;
            OnPropertyChanged();
        }
    }

    /// <summary>The user narrowed the story map layer to this objective.</summary>
    [JsonIgnore]
    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected == value) return;
            _isSelected = value;
            OnPropertyChanged();
        }
    }

    [JsonIgnore] public bool HasLocation => !string.IsNullOrWhiteSpace(Map);
    [JsonIgnore] public string LocationText => HasLocation ? MapName : "任意地图";
    [JsonIgnore]
    public string Tooltip => HasCoordinates
        ? $"{Text}\n跳转到 {MapName} 的目标位置"
        : $"跳转到 {MapName}";

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>
/// Bindable wrapper for one story chapter in the 剧情任务 tab. The check state
/// lives on the row so the TwoWay binding has something to write to.
/// </summary>
public sealed class StoryRow : INotifyPropertyChanged
{
    private bool _isDone;
    private bool _isExpanded;
    private bool _isSelected;
    private string _selectedChoice = "";
    private string _choiceHint = "";

    public StoryRow(StoryChapter chapter, int index, bool isDone)
    {
        Chapter = chapter;
        Index = index;
        _isDone = isDone;
    }

    public StoryChapter Chapter { get; }
    public int Index { get; }
    public string Id => Chapter.Id;
    public string Title => Chapter.Title;
    public string MapsText => Chapter.MapsText;
    public string ObjectiveText => Chapter.ObjectiveText;
    public IReadOnlyList<StoryObjective> Objectives => Chapter.Objectives;
    public bool HasObjectives => Chapter.Objectives.Count > 0;

    // ---- branch selection -------------------------------------------------

    /// <summary>Whether this chapter offers a decision of its own.</summary>
    public bool HasChoice => Chapter.Choice is { Options.Count: > 0 };

    public string ChoiceTitle => Chapter.Choice?.Title ?? "";
    public string ChoiceDesc => Chapter.Choice?.Desc ?? "";
    public bool HasChoiceDesc => !string.IsNullOrWhiteSpace(ChoiceDesc);
    public bool HasChoiceSummary => !string.IsNullOrEmpty(_selectedChoice);
    public IReadOnlyList<StoryChoiceOption> ChoiceOptions =>
        Chapter.Choice?.Options ?? (IReadOnlyList<StoryChoiceOption>)Array.Empty<StoryChoiceOption>();

    /// <summary>
    /// Which option is picked. Writing it raises <see cref="ChoiceChanged"/> so
    /// the service can persist it and re-resolve every dependent chapter.
    /// </summary>
    public string SelectedChoice
    {
        get => _selectedChoice;
        set
        {
            if (_selectedChoice == value) return;
            _selectedChoice = value ?? "";
            // Mirror onto the options so the radio group shows the pick.
            foreach (var opt in ChoiceOptions)
                opt.IsSelected = opt.Value == _selectedChoice;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ChoiceSummary));
            OnPropertyChanged(nameof(HasChoiceSummary));
            ChoiceChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>
    /// Set by the service when it re-resolves routes; does NOT raise
    /// <see cref="ChoiceChanged"/> (otherwise loading a saved pick would loop).
    /// </summary>
    public void SetSelectedChoiceQuiet(string value)
    {
        var next = value ?? "";
        if (_selectedChoice != next)
        {
            _selectedChoice = next;
            OnPropertyChanged(nameof(SelectedChoice));
            OnPropertyChanged(nameof(ChoiceSummary));
            OnPropertyChanged(nameof(HasChoiceSummary));
        }
        // Always mirror onto the options, even when the value is unchanged:
        // rows are rebuilt from scratch after a route switch, and the fresh
        // option objects start unselected.
        foreach (var opt in ChoiceOptions)
        {
            var shouldSelect = opt.Value == _selectedChoice;
            if (opt.IsSelected != shouldSelect) opt.IsSelected = shouldSelect;
        }
    }

    /// <summary>Short "已选：救星" line; empty when nothing is picked yet.</summary>
    public string ChoiceSummary
    {
        get
        {
            if (string.IsNullOrEmpty(_selectedChoice)) return "";
            var opt = ChoiceOptions.FirstOrDefault(o => o.Value == _selectedChoice);
            return opt is null ? "" : $"已选：{opt.Title}";
        }
    }

    /// <summary>
    /// Explains why a downstream chapter shows a shorter/longer route, e.g.
    /// "路线取决于『陨落星辰』：留箱". Empty when nothing upstream matters.
    /// </summary>
    public string RouteNote
    {
        get => _choiceHint;
        set
        {
            if (_choiceHint == value) return;
            _choiceHint = value ?? "";
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasRouteNote));
        }
    }

    public bool HasRouteNote => !string.IsNullOrEmpty(_choiceHint);

    public event EventHandler? ChoiceChanged;

    public bool IsDone
    {
        get => _isDone;
        set
        {
            if (_isDone == value) return;
            _isDone = value;
            // Ticking a chapter off folds its objective list away: the row is
            // done, so the per-objective 前往 buttons stop being interesting.
            if (value) IsExpanded = false;
            OnPropertyChanged();
            OnPropertyChanged(nameof(StatusText));
        }
    }

    /// <summary>Whether the chapter's 目标列表 expander is open.</summary>
    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (_isExpanded == value) return;
            _isExpanded = value;
            OnPropertyChanged();
        }
    }

    public string StatusText => _isDone ? "已完成" : "未完成";

    /// <summary>This chapter is the active story map selection.</summary>
    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected == value) return;
            _isSelected = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(SelectionText));
        }
    }

    public string SelectionText => _isSelected ? "✓ 地图地点已显示" : "在图上显示地点";

    /// <summary>Ticked objectives of this chapter, e.g. "12/26 目标".</summary>
    public string ObjectiveProgressText => Chapter.Objectives.Count == 0
        ? "无目标"
        : $"{Chapter.Objectives.Count(o => o.IsDone)}/{Chapter.Objectives.Count} 目标";

    /// <summary>Re-read the chapter's objective ticks after one of them changed.</summary>
    public void NotifyObjectivesChanged() => OnPropertyChanged(nameof(ObjectiveProgressText));

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public sealed class Quest
{
    /// <summary>Task id from tarkov.dev (hex object id); used for progress storage.</summary>
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string NameEn { get; set; } = "";
    /// <summary>Trader object id (hex) as delivered by the API.</summary>
    public string Trader { get; set; } = "";
    /// <summary>Human readable trader name resolved at load time (never an id).</summary>
    [JsonIgnore] public string TraderDisplay { get; set; } = "";
    /// <summary>Avatar file stem for the giver (never an id).</summary>
    [JsonIgnore] public string TraderSlug { get; set; } = "";
    /// <summary>Lowercase alphanumeric search key for Name + NameEn, built once at load.</summary>
    [JsonIgnore] public string SearchKey { get; set; } = "";
    public int Level { get; set; }
    public string Wiki { get; set; } = "";
    public List<string> Prerequisites { get; set; } = new();
    /// <summary>Map keys this task can be progressed on (objectives' maps first).</summary>
    public List<string> Maps { get; set; } = new();
    /// <summary>
    /// Raid modes whose task list contains this task: "pvp", "pve", "season".
    /// These are three lists published by the site; most tasks belong to
    /// several (PVP and PVE share ~485), but a few dozen exist in only one of
    /// PVP or PVE and the season list has its own variants plus ~30 PVP-zone
    /// tasks missing from it. Empty means an old snapshot - treat as PVP so
    /// nothing disappears.
    /// </summary>
    public List<string> Modes { get; set; } = new();
    /// <summary>
    /// PMC faction this task is exclusive to: "bear", "usec", or "" (neutral,
    /// offered to both). BEAR and USEC each own ~17 tasks that the other side
    /// never sees (枪匠-AKM vs 枪匠-M4A1, 纺织业, 人靠衣装, 猎人之路-管理者 …),
    /// and they frequently share a name, so the tag is the only way to tell the
    /// two chains apart. Empty means an old snapshot or an untagged upstream
    /// record - shown to everyone, which is the pre-faction behaviour.
    /// </summary>
    public string Faction { get; set; } = "";
    public List<QuestObjective> Objectives { get; set; } = new();

    [JsonIgnore] public string Title => Name;
    [JsonIgnore] public string LevelText => Level > 0 ? $"Lv.{Level}" : "无等级要求";
    [JsonIgnore]
    public string MapsText => Maps.Count == 0
        ? "任意地图"
        : string.Join(" / ", Maps.Select(MapNames.Display));
    /// <summary>True when the task has objectives on more than one raid map.</summary>
    [JsonIgnore] public bool IsMultiMap => Maps.Count > 1;

    /// <summary>
    /// True for tasks that carry no map at all ("kill 20 PMCs anywhere", pure
    /// hand-ins). These still show up on every map, just sorted to the bottom.
    /// </summary>
    [JsonIgnore] public bool IsAnyLocation => Maps.Count == 0;

    public IEnumerable<QuestObjective> ObjectivesFor(string mapKey) =>
        Objectives.Where(o => o.Zones.Any(z => string.Equals(z.Map, mapKey, StringComparison.OrdinalIgnoreCase)));

    /// <summary>
    /// Zones on a map that pinpoint a real place. Kill-area objectives keep
    /// their polygon anchor in Zones (for the map list / map jump), but that
    /// anchor is not a destination and must not be drawn or jumped to as a pin.
    /// </summary>
    public IEnumerable<ObjectiveZone> PointZonesFor(string mapKey) =>
        Objectives.Where(o => !o.IsKillArea)
            .SelectMany(o => o.Zones)
            .Where(z => string.Equals(z.Map, mapKey, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// True when this task can be progressed on the given map. Tasks with no map
    /// data at all (e.g. "kill 20 PMCs anywhere" or pure hand-in tasks) are NOT
    /// shown in a single map's list, mirroring how the game groups tasks; they
    /// stay reachable through search and the "all maps" toggle.
    /// </summary>
    public bool AppliesTo(string mapKey) =>
        Maps.Any(m => string.Equals(m, mapKey, StringComparison.OrdinalIgnoreCase));

    /// <summary>True when the objective list carries at least one coordinate.</summary>
    [JsonIgnore] public bool HasAnyZones => Objectives.Any(o => o.Zones.Count > 0);

    /// <summary>The jump button is useful whenever the task names a map.</summary>
    [JsonIgnore] public bool CanJump => Maps.Count > 0 || HasAnyZones;

    [JsonIgnore] public IEnumerable<string> ZoneMaps =>
        Objectives.SelectMany(o => o.Zones).Select(z => z.Map)
            .Where(m => !string.IsNullOrWhiteSpace(m)).Distinct();
}

public sealed class QuestObjective
{
    public string Text { get; set; } = "";
    /// <summary>kill | visit | find | pickup | mark | ...</summary>
    public string Type { get; set; } = "";
    public List<ObjectiveZone> Zones { get; set; } = new();

    /// <summary>
    /// True for a "kill N inside this area" objective. Its zone is a polygon
    /// (tarkov.dev gives the four corners plus one arbitrary anchor point), so
    /// drawing the anchor as a pin would claim a single-map-point precision the
    /// data does not have: 长路漫漫 would put pins in the middle of a 1.5 km
    /// stretch of road. Such objectives contribute no point markers at all.
    /// </summary>
    [JsonIgnore]
    public bool IsKillArea =>
        string.Equals(Type?.Trim(), "shoot", StringComparison.OrdinalIgnoreCase);
}

public sealed class ObjectiveZone
{
    public string Map { get; set; } = "";
    public double X { get; set; }
    public double Z { get; set; }

    /// <summary>
    /// Guide-image page numbers that belong to this exact spot (0-based indexes
    /// into the quest's local Assets/guides folder). Empty means the build could
    /// not associate a card, so callers fall back to the quest's whole gallery.
    /// </summary>
    public List<int> GuidePages { get; set; } = new();
}

/// <summary>
/// The three raid modes the app exposes for the task system. They are a
/// *filter* over one tagged task database, not three databases:
///
    ///   pvp   - the site's PVP list (~515 tasks)
    ///   pvps  - the site's 赛季 list (~500 tasks), shown as "PVP S"
    ///   pve   - the site's PVE list (~515, ~30 tasks exclusive to PVE)
    ///
    /// The three lists overlap heavily but are *not* nested. In particular the
    /// season list is not "PVP plus the season batch": it carries its own
    /// variants (e.g. a 圣诞晚餐 that only exists there) and drops ~30
    /// PVP-zone variants. Deriving PVP S as PVP ∪ season would put two
    /// same-titled variants (one PVP, one season) in the same roster.
///
/// Progress is stored per mode, so ticking a task in PVPS never touches the
/// PVP checklist. Map/loot/overlay settings stay global - only the task
/// system is isolated.
/// </summary>
public static class QuestModes
{
    public const string Pvp = "pvp";
    public const string Pvps = "pvps";
    public const string Pve = "pve";

    public static readonly string[] All = { Pvp, Pvps, Pve };

    public static string Normalize(string? mode) =>
        mode is Pvp or Pvps or Pve ? mode : Pvp;

    /// <summary>Short label for the mode switcher.</summary>
    public static string Label(string mode) => Normalize(mode) switch
    {
        Pvps => "PVP S",
        Pve => "PVE",
        _ => "PVP",
    };

    /// <summary>
    /// True when the task belongs to this mode's roster. A task with no mode
    /// tags (older quests.json) is treated as PVP so nothing silently vanishes.
    /// </summary>
    public static bool Matches(Quest quest, string mode)
    {
        var tags = quest.Modes;
        if (tags is null || tags.Count == 0)
            return Normalize(mode) != Pve;

        return Normalize(mode) switch
        {
            // PVP S is the season servers' own roster (the site's 赛季 list),
            // not a union with PVP.
            Pvps => tags.Contains("season"),
            Pve => tags.Contains("pve"),
            _ => tags.Contains("pvp"),
        };
    }
}

/// <summary>
/// The two PMC factions the task roster is split by. Like <see cref="QuestModes"/>
/// this is a *filter* over one tagged database, and the two dimensions are
/// independent: every mode (PVP / PVP S / PVE) carries its own player faction,
/// because a player rolls a different character per game mode.
///
/// Neutral tasks (empty <see cref="Quest.Faction"/>) are offered to both sides -
/// only the ~17 BEAR-exclusive and ~17 USEC-exclusive chains are hidden from the
/// other faction.
/// </summary>
public static class QuestFactions
{
    public const string Bear = "bear";
    public const string Usec = "usec";

    public static readonly string[] All = { Bear, Usec };

    /// <summary>Canonical faction key, or "" when the value is not a faction.</summary>
    public static string Normalize(string? faction) =>
        faction is Bear or Usec ? faction : "";

    /// <summary>Label for the two-way switch; empty input means "no filter".</summary>
    public static string Label(string? faction) => Normalize(faction) switch
    {
        Bear => "BEAR",
        Usec => "USEC",
        _ => "中立",
    };

    /// <summary>
    /// True when this task should be listed for the given player faction.
    ///
    /// An empty <paramref name="faction"/> means "no filter yet" (a fresh
    /// install before the player picked a side, or a headless caller that never
    /// set one) and lets everything through, mirroring how an empty
    /// <see cref="Quest.Modes"/> falls back to the old behaviour. An
    /// untagged task is neutral and always passes.
    /// </summary>
    public static bool Matches(Quest quest, string? faction)
    {
        var side = Normalize(faction);
        if (side.Length == 0) return true;
        var tag = Normalize(quest.Faction);
        return tag.Length == 0 || tag == side;
    }
}

public sealed class QuestRow : INotifyPropertyChanged
{
    private bool _isCompleted;
    private bool _isTracked;
    private readonly Action<QuestRow, bool>? _onCompletedChanged;

    public QuestRow(Quest quest, bool isCompleted, bool isTracked,
        Action<QuestRow, bool>? onCompletedChanged = null)
    {
        Quest = quest;
        _isCompleted = isCompleted;
        _isTracked = isTracked;
        _onCompletedChanged = onCompletedChanged;
    }

    /// <summary>
    /// Re-sync the check states from the service without raising the change
    /// callbacks. Used when the list must not re-sort (jump keeps scroll).
    /// </summary>
    public void RefreshState(bool isCompleted, bool isTracked)
    {
        if (_isCompleted != isCompleted)
        {
            _isCompleted = isCompleted;
            OnPropertyChanged(nameof(IsCompleted));
            OnPropertyChanged(nameof(StatusText));
        }
        if (_isTracked != isTracked)
        {
            _isTracked = isTracked;
            OnPropertyChanged(nameof(IsTracked));
        }
    }

    public Quest Quest { get; }
    public string Id => Quest.Id;
    public string Title => Quest.Title;
    public string Giver => string.IsNullOrWhiteSpace(Quest.TraderDisplay) ? Quest.Trader : Quest.TraderDisplay;
    public string LevelText => Quest.LevelText;
    public string MapsText => Quest.MapsText;
    public bool IsMultiMap => Quest.IsMultiMap;

    /// <summary>
    /// "BEAR" / "USEC" badge for the rows list, or empty for a neutral task.
    /// BEAR and USEC variants often share a title (枪匠 - AKM / 枪匠 - M4A1,
    /// 人靠衣装 - 1), so the row has to say which side it belongs to.
    /// </summary>
    public string FactionText =>
        HasFaction ? QuestFactions.Label(Quest.Faction) : "";
    public bool HasFaction => QuestFactions.Normalize(Quest.Faction).Length > 0;

    public bool IsCompleted
    {
        get => _isCompleted;
        set
        {
            if (_isCompleted == value) return;
            _isCompleted = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(StatusText));
            _onCompletedChanged?.Invoke(this, value);
        }
    }

    /// <summary>
    /// Shown on the map: derived from in-progress (completed and not-started
    /// tasks are never drawn). The property is get-only so no caller can put
    /// the map and the three-state progress back into disagreement.
    /// </summary>
    public bool IsTracked => _isTracked;

    public string StatusText => _isCompleted ? "已完成" : "未完成";

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>A quest objective marker to draw on the map, with the giver avatar.</summary>
public sealed class QuestMarker
{
    public string QuestId { get; init; } = "";
    public string QuestName { get; init; } = "";
    public string TraderSlug { get; init; } = "";
    public string TraderName { get; init; } = "";
    public double X { get; init; }
    public double Z { get; init; }
    public string ObjectiveText { get; init; } = "";

    /// <summary>Coordinate-scoped guide pages; empty opens the whole gallery.</summary>
    public IReadOnlyList<int> GuidePages { get; init; } = Array.Empty<int>();

    public string Tooltip => $"{QuestName}\n{TraderName}\n{ObjectiveText}";
}
