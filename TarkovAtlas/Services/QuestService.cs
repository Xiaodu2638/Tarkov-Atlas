using System.Collections.ObjectModel;
using System.Text.Json;
using System.Text.RegularExpressions;
using TarkovAtlas.Models;

namespace TarkovAtlas.Services;

public enum QuestState { NotStarted, InProgress, Completed }

public sealed class QuestService
{
    // Keep CJK: most titles are Chinese ("枪弹专家 - 2"), and stripping every
    // non-ASCII letter left queries like "枪弹专家-2" as just "2" - matching
    // dozens of "- 2" tasks or none at all (the raw Contains fallback breaks on
    // the " - " spacing). The search key needs the words intact too.
    private static readonly Regex NonAlnum = new(@"[^0-9a-z\u4e00-\u9fff\u3400-\u4dbf]+", RegexOptions.Compiled);

    private readonly List<Quest> _quests = new();
    private readonly List<StoryChapter> _chapters = new();
    private readonly HashSet<string> _storyDone = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _storyObjectiveDone = new(StringComparer.Ordinal);
    private readonly Dictionary<string, bool> _completed = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _tracked = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _inProgress = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, TraderInfo> _traders = new(StringComparer.OrdinalIgnoreCase);

    private string _search = "";
    private string _storySearch = "";
    private int _filter;
    private string? _mapKey;
    private bool _followMap = true;

    /// <summary>
    /// Raid mode whose tasks and progress are active (pvp / pvps / pve).
    /// Switching it reloads the checklist and re-filters the roster; the task
    /// database itself stays one tagged collection.
    /// </summary>
    public string CurrentMode { get; private set; } = QuestModes.Pvp;

    /// <summary>
    /// Player faction active for <see cref="CurrentMode"/> ("bear" / "usec"),
    /// or "" before the player has picked one. Each mode is a different
    /// character, so this follows the mode through <see cref="SetMode"/>.
    /// </summary>
    public string CurrentFaction { get; private set; } = "";

    /// <summary>Per-mode faction picks, injected from settings.</summary>
    private readonly Dictionary<string, string> _factions = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Install the per-mode faction map. The active faction is re-derived from
    /// it, so the caller does not have to remember SetMode ordering.
    /// </summary>
    public void SetFactions(IReadOnlyDictionary<string, string>? factions)
    {
        _factions.Clear();
        if (factions is not null)
        {
            foreach (var (mode, faction) in factions)
            {
                var value = QuestFactions.Normalize(faction);
                if (value.Length > 0) _factions[QuestModes.Normalize(mode)] = value;
            }
        }
        CurrentFaction = _factions.TryGetValue(CurrentMode, out var current) ? current : "";
    }

    /// <summary>Set (or clear, with "") the faction for one mode.</summary>
    public void SetFaction(string? mode, string? faction)
    {
        var key = QuestModes.Normalize(mode);
        var value = QuestFactions.Normalize(faction);
        if (value.Length == 0) _factions.Remove(key);
        else _factions[key] = value;
        if (key == CurrentMode) CurrentFaction = value;
    }

    public void SetMode(string mode)
    {
        var normalized = QuestModes.Normalize(mode);
        // A pending debounce belongs to the mode being left. Flush it before
        // changing the mode so its timer cannot write the new mode's roster.
        // Only a real pending edit is flushed: SetMode is also called at startup
        // before the first Load, when the in-memory sets are still empty. An
        // unconditional flush there wrote an empty PVP file over saved progress.
        if (!string.Equals(CurrentMode, normalized, StringComparison.Ordinal)) FlushPendingProgress();
        CurrentMode = normalized;
        CurrentFaction = _factions.TryGetValue(CurrentMode, out var faction) ? faction : "";
        LoadProgress();
        BuildStoryRows();
    }

    public ObservableCollection<QuestRow> VisibleQuests { get; } = new();
    public IReadOnlyList<Quest> Quests => _quests;
    public IReadOnlyDictionary<string, TraderInfo> Traders => _traders;

    /// <summary>
    /// Size of the roster the player is browsing: current mode AND current
    /// faction. Both are filters over the same tagged database, so the counts,
    /// the list and the map markers all have to use this one predicate.
    /// </summary>
    public bool MatchesScope(Quest quest) =>
        QuestModes.Matches(quest, CurrentMode) && QuestFactions.Matches(quest, CurrentFaction);

    public int TotalCount => _quests.Count(MatchesScope);

    /// <summary>
    /// Completed tasks inside the browsable roster. Counting every tick in the
    /// progress file would make "已完成 20/545" compare two different
    /// denominators once a faction hides the other side's chains.
    /// </summary>
    public int CompletedCount => _quests.Count(q => MatchesScope(q) && IsCompleted(q.Id));
    public int InProgressCount => _quests.Count(q => MatchesScope(q) && IsInProgress(q.Id));
    public int TrackedCount => _tracked.Count;
    public string DatabaseDate { get; private set; } = "";
    public bool Searching => _search.Trim().Length > 0;

    public event EventHandler? ProgressChanged;

    public void Load()
    {
        // A queued debounce must not fire between clearing these collections
        // and reloading from disk, or it would overwrite the saved progress
        // with a half-populated snapshot.
        lock (_saveGate)
        {
            _savePending = false;
            _saveVersion++;
        }
        _quests.Clear();
        _completed.Clear();
        _tracked.Clear();
        _inProgress.Clear();
        _storyChoices.Clear();
        _storyDone.Clear();
        _storyObjectiveDone.Clear();
        _traders.Clear();

        var questPath = Path.Combine(AppPaths.AssetsDir, AppPaths.QuestDataFile);
        if (File.Exists(questPath))
        {
            var db = JsonSerializer.Deserialize(File.ReadAllText(questPath), AppJsonContext.Default.QuestDatabase);
            if (db is not null)
            {
                _quests.AddRange(db.Quests);
                DatabaseDate = db.GeneratedAt;
            }
        }

        var mapDataPath = AppPaths.MapDataPath;
        if (File.Exists(mapDataPath))
        {
            var data = JsonSerializer.Deserialize(File.ReadAllText(mapDataPath), AppJsonContext.Default.MapManifest);
            if (data is not null)
            {
                foreach (var t in data.Traders) _traders[t.Id] = t;
                foreach (var m in data.Maps) _mapNames[m.Key] = m.DisplayName;
            }
        }

        LoadStory();
        ResolveTraderNames();
        LoadProgress();
        // Saved branch picks must be applied BEFORE rows are built, otherwise a
        // restart would show the crawled default route until the user re-picks.
        ApplyStoryRoutes();
        BuildStoryRows();
    }

    /// <summary>
    /// Map each task's trader id onto a readable name. The API only exposes
    /// object ids; without this the sidebar printed raw hex ids.
    /// </summary>
    private void ResolveTraderNames()
    {
        foreach (var quest in _quests)
        {
            // The task list keeps the trader's original (English) nickname; the
            // Chinese translation is only used for display elsewhere.
            var display = "";
            var slug = "";
            if (_traders.TryGetValue(quest.Trader, out var trader))
            {
                display = trader.Name;
                slug = trader.Slug;
            }
            if (string.IsNullOrWhiteSpace(slug))
                slug = display.Replace(".", "").Replace(" ", "-").ToLowerInvariant();
            if (string.IsNullOrWhiteSpace(display) && !TraderInfo.IsRawId(quest.Trader))
                display = quest.Trader;

            // Never let a raw hex object id reach the UI.
            quest.TraderDisplay = string.IsNullOrWhiteSpace(display) || TraderInfo.IsRawId(display)
                ? "未知商人"
                : display;
            quest.TraderSlug = string.IsNullOrWhiteSpace(slug) ? "unknown" : slug;
            // Built once here; the search box used to re-normalise every name on
            // every keystroke.
            quest.SearchKey = Normalize(quest.Name) + "\n" + Normalize(quest.NameEn);
        }
    }

    /// <summary>Set when the progress file could not be read, so the UI can warn.</summary>
    public string? LoadWarning { get; private set; }

    private void LoadProgress()
    {
        // Reloading from disk (reset/import) supersedes any queued snapshot.
        lock (_saveGate)
        {
            _savePending = false;
            _saveVersion++;
        }
        _completed.Clear();
        _tracked.Clear();
        _inProgress.Clear();
        _storyChoices.Clear();
        _storyDone.Clear();
        _storyObjectiveDone.Clear();
        LoadWarning = null;

        var path = AppPaths.QuestProgressFile(CurrentMode);
        try
        {
            // First run in this mode: seed the PVP checklist from the pre-mode
            // file (all progress made before modes existed was PVP), and let
            // PVPS/PVE start empty - they are separate checklists by design.
            if (!File.Exists(path))
            {
                var legacy = AppPaths.QuestProgressFile();
                if (CurrentMode == QuestModes.Pvp && File.Exists(legacy))
                {
                    try
                    {
                        File.Copy(legacy, path, overwrite: false);
                    }
                    catch (Exception ex) { AppPaths.LogCrash(ex); }
                }
            }

            if (!File.Exists(path)) return;
            var file = JsonSerializer.Deserialize(File.ReadAllText(path),
                AppJsonContext.Default.QuestProgressFile);
            if (file is null) return;
            foreach (var (id, done) in file.Completed) _completed[id] = done;
            foreach (var id in file.Tracked) _tracked.Add(id);
            foreach (var id in file.InProgress ?? new List<string>()) _inProgress.Add(id);
            foreach (var id in file.StoryDone) _storyDone.Add(id);
            foreach (var id in file.StoryObjectiveDone) _storyObjectiveDone.Add(id);
            foreach (var (key, value) in file.StoryChoices)
                if (!string.IsNullOrWhiteSpace(value)) _storyChoices[key] = value;

            // Files written before objective-level ticks existed only carry
            // chapter ids. Seed their objectives so the older ticks keep their
            // meaning instead of showing 0/26.
            if (_storyObjectiveDone.Count == 0)
            {
                foreach (var chapter in _chapters)
                {
                    if (!_storyDone.Contains(chapter.Id)) continue;
                    foreach (var objective in chapter.Objectives)
                        if (!string.IsNullOrEmpty(objective.Id)) _storyObjectiveDone.Add(objective.Id);
                }
            }
        }
        catch (Exception ex)
        {
            // Keep the damaged file instead of overwriting it on the next save.
            try { File.Copy(path, path + ".bad", overwrite: true); }
            catch { }
            LoadWarning = "任务进度文件损坏，已备份为 " + Path.GetFileName(path) + ".bad，进度从零开始。";
            AppPaths.LogCrash(ex);
        }
    }

    private readonly object _saveGate = new();
    private bool _savePending;
    private long _saveVersion;

    /// <summary>
    /// Schedule a debounced write. Toggling a checkbox used to serialise the
    /// whole progress file synchronously on the UI thread, which stuttered when
    /// several tasks were updated in a row.
    /// </summary>
    public void SaveProgress()
    {
        long version;
        lock (_saveGate)
        {
            if (_savePending) return;
            _savePending = true;
            version = ++_saveVersion;
        }

        _ = Task.Run(async () =>
        {
            await Task.Delay(600).ConfigureAwait(false);
            lock (_saveGate)
            {
                _savePending = false;
                // A flush, reset reload or newer save superseded this timer.
                // Never let a delayed snapshot resurrect progress after a reset.
                if (version != _saveVersion) return;
                WriteProgressNowCore();
            }
        });
    }

    /// <summary>
    /// Flush pending progress to disk now and retire the debounced writer.
    /// Called before dialogs that may reset or import progress, and on shutdown.
    /// </summary>
    public void FlushProgress()
    {
        lock (_saveGate)
        {
            _savePending = false;
            _saveVersion++;
            WriteProgressNowCore();
        }
    }

    private void FlushPendingProgress()
    {
        lock (_saveGate)
        {
            if (!_savePending) return;
            _savePending = false;
            _saveVersion++;
            WriteProgressNowCore();
        }
    }

    private void WriteProgressNowCore()
    {
        try
        {
            var data = new QuestProgressFile
            {
                Completed = new Dictionary<string, bool>(_completed),
                Tracked = _tracked.ToList(),
                InProgress = _inProgress.ToList(),
                StoryDone = _storyDone.ToList(),
                StoryObjectiveDone = _storyObjectiveDone.ToList(),
                StoryChoices = new Dictionary<string, string>(_storyChoices),
            };
            AppPaths.WriteAllTextAtomic(AppPaths.QuestProgressFile(CurrentMode),
                JsonSerializer.Serialize(data, AppJsonContext.Default.QuestProgressFile));
        }
        catch (Exception ex)
        {
            AppPaths.LogCrash(ex);
        }
    }

    public bool IsCompleted(string id) => _completed.TryGetValue(id, out var done) && done;
    public bool IsTracked(string id) => _tracked.Contains(id);
    public bool IsInProgress(string id) => _inProgress.Contains(id);

    /// <summary>
    /// Tick boxes that may contribute map pins in the active raid-mode and
    /// faction scope. Saving a tracker tick in another mode must not leak its
    /// task points onto the current map.
    /// </summary>
    public HashSet<string> TrackedIdsInScope() =>
        new(_quests.Where(q => IsTracked(q.Id) && MatchesScope(q)).Select(q => q.Id),
            StringComparer.OrdinalIgnoreCase);

    public void SetCompleted(string id, bool done)
    {
        if (done)
        {
            _completed[id] = true;
            _tracked.Remove(id);
            _inProgress.Remove(id);
        }
        else
        {
            // Un-ticking a completed task means "not started", never a
            // half-state left over from an older file containing both marks.
            _completed.Remove(id);
            _inProgress.Remove(id);
        }
        SaveProgress();
        ProgressChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Mark a task as being worked on. Completed and in-progress are exclusive.</summary>
    public void SetInProgress(string id, bool active)
    {
        if (active)
        {
            _completed.Remove(id);
            _inProgress.Add(id);
        }
        else _inProgress.Remove(id);
        SaveProgress();
        ProgressChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Pure three-state transition for the tracker board. Unlike the legacy
    /// SetCompleted path this does not change map tracking, so the board can
    /// honour "sync map markers" off (including automatic prerequisite fills).
    /// </summary>
    public void SetState(string id, QuestState state)
    {
        switch (state)
        {
            case QuestState.Completed:
                _completed[id] = true;
                _inProgress.Remove(id);
                break;
            case QuestState.InProgress:
                _completed.Remove(id);
                _inProgress.Add(id);
                break;
            default:
                _completed.Remove(id);
                _inProgress.Remove(id);
                break;
        }
        SaveProgress();
        ProgressChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Tracker board transition: set the three-state value and, when map
    /// synchronisation is on, make map tracking follow "in progress" in the
    /// same save/event. With it off the existing tracked mark is untouched.
    /// </summary>
    public void SetTrackerState(string id, QuestState state, bool syncTracking)
    {
        SetStateCore(id, state);
        if (syncTracking)
        {
            if (state == QuestState.InProgress) _tracked.Add(id);
            else _tracked.Remove(id);
        }
        SaveProgress();
        ProgressChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Apply all prerequisite tasks chosen by one auto-completion in a single
    /// persistence event. They are completed, never in progress; tracked marks
    /// are cleared only when map synchronisation is enabled.
    /// </summary>
    public void ApplyTrackerCompleted(IEnumerable<string> ids, bool syncTracking)
    {
        var changed = false;
        foreach (var id in ids.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            _completed[id] = true;
            _inProgress.Remove(id);
            if (syncTracking) _tracked.Remove(id);
            changed = true;
        }
        if (!changed) return;
        SaveProgress();
        ProgressChanged?.Invoke(this, EventArgs.Empty);
    }

    private void SetStateCore(string id, QuestState state)
    {
        switch (state)
        {
            case QuestState.Completed:
                _completed[id] = true;
                _inProgress.Remove(id);
                break;
            case QuestState.InProgress:
                _completed.Remove(id);
                _inProgress.Add(id);
                break;
            default:
                _completed.Remove(id);
                _inProgress.Remove(id);
                break;
        }
    }

    public void SetTracked(string id, bool tracked)
    {
        if (tracked) _tracked.Add(id);
        else _tracked.Remove(id);
        SaveProgress();
        ProgressChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Current map constraint (null = every map) plus whether it applies.</summary>
    public void SetMap(string? mapKey, bool followMap)
    {
        _mapKey = mapKey;
        _followMap = followMap;
    }

    public void SetQuery(string query) => _search = query ?? "";
    public void SetStoryQuery(string query) => _storySearch = query ?? "";

    public void SetFilter(int filter) => _filter = filter;

    public void Apply()
    {
        var query = _search.Trim();
        var normalized = Normalize(query);
        var rows = new List<QuestRow>();

        foreach (var quest in _quests)
        {
            // Mode first: a PVE checklist must not show PVP-only tasks (and the
            // season batch belongs to PVPS alone). Then the faction: BEAR and
            // USEC each own a batch the other side never receives, and the two
            // variants often share a title, so mode alone would list both.
            if (!MatchesScope(quest)) continue;

            var done = IsCompleted(quest.Id);
            if (_filter == 1 && done) continue;
            if (_filter == 2 && !done) continue;

            // Search spans every task; the map constraint only applies when the
            // user is not actively searching (so global search still works).
            // The explicit 「已完成」 view is a progress log and must not hide a
            // finished task just because it lives on another map.
            var browsing = normalized.Length == 0;
            if (_filter != 2 && browsing && _followMap && _mapKey is not null && !quest.AppliesTo(_mapKey))
            {
                // Tasks without map coordinates ("anywhere" tasks) are still
                // actionable on every map, so keep them - only pushed last so
                // the map-specific ones stay on top.
                if (!quest.IsAnyLocation) continue;
            }

            if (!browsing && !Matches(quest, query, normalized))
                continue;

            rows.Add(new QuestRow(quest, done, IsTracked(quest.Id), OnCompletedChanged, OnTrackedChanged));
        }

        rows.Sort((a, b) =>
        {
            var c = a.IsCompleted.CompareTo(b.IsCompleted);
            if (c != 0) return c;
            // "Anywhere" tasks sort after the tasks tied to the current map.
            c = a.Quest.IsAnyLocation.CompareTo(b.Quest.IsAnyLocation);
            if (c != 0) return c;
            c = b.IsTracked.CompareTo(a.IsTracked);
            if (c != 0) return c;
            c = a.Quest.Level.CompareTo(b.Quest.Level);
            if (c != 0) return c;
            return string.Compare(a.Title, b.Title, StringComparison.OrdinalIgnoreCase);
        });

        VisibleQuests.Clear();
        foreach (var row in rows) VisibleQuests.Add(row);
    }

    private static bool Matches(Quest quest, string raw, string normalized)
    {
        if (quest.Name.Contains(raw, StringComparison.OrdinalIgnoreCase)) return true;
        if (quest.NameEn.Contains(raw, StringComparison.OrdinalIgnoreCase)) return true;
        if (TraderDisplay(quest).Contains(raw, StringComparison.OrdinalIgnoreCase)) return true;
        if (normalized.Length == 0) return false;
        return quest.SearchKey.Contains(normalized, StringComparison.Ordinal);
    }

    private static string TraderDisplay(Quest quest) => quest.TraderDisplay;

    private void OnCompletedChanged(QuestRow row, bool done)
    {
        _completed[row.Id] = done;
        if (done) _tracked.Remove(row.Id);
        SaveProgress();
        ProgressChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OnTrackedChanged(QuestRow row, bool tracked)
    {
        if (tracked) _tracked.Add(row.Id);
        else _tracked.Remove(row.Id);
        SaveProgress();
        ProgressChanged?.Invoke(this, EventArgs.Empty);
    }


    /// <summary>Localized names supplied by the bundled manifest, keyed by map key.</summary>
    private readonly Dictionary<string, string> _mapNames = new(StringComparer.OrdinalIgnoreCase);

    public TraderInfo? FindTrader(string id) => _traders.TryGetValue(id, out var t) ? t : null;

    /// <summary>
    /// Markers for the tasks that can be progressed on the given map. Only
    /// tracked tasks contribute, and only objectives that carry coordinates.
    /// </summary>
    public IReadOnlyList<QuestMarker> BuildMarkers(string? mapKey)
    {
        var markers = new List<QuestMarker>();
        if (string.IsNullOrWhiteSpace(mapKey)) return markers;

        foreach (var quest in _quests)
        {
            if (!IsTracked(quest.Id)) continue;
            // Same roster filter as the list: a marker for the other faction's
            // exclusive task would point the player at a chain they cannot do.
            if (!MatchesScope(quest)) continue;

            foreach (var objective in quest.Objectives)
            {
                // Kill-count objectives target a whole zone polygon, not a
                // spot. Their anchor coordinate is not a place to go, so they
                // never become map pins (it read as "kill task has a marker
                // pointing at nothing in particular").
                if (objective.IsKillArea) continue;
                foreach (var zone in objective.Zones)
                {
                    if (!string.Equals(zone.Map, mapKey, StringComparison.OrdinalIgnoreCase))
                        continue;

                    markers.Add(new QuestMarker
                    {
                        QuestId = quest.Id,
                        QuestName = quest.Title,
                        TraderSlug = quest.TraderSlug,
                        TraderName = TraderDisplay(quest),
                        X = zone.X,
                        Z = zone.Z,
                        ObjectiveText = objective.Text,
                        GuidePages = zone.GuidePages,
                    });
                }
            }
        }

        return markers;
    }

    /// <summary>Story chapters for the main-quest panel (story.json).</summary>
    public IReadOnlyList<StoryChapter> Chapters => _chapters;

    public bool IsStoryDone(string id) => _storyDone.Contains(id);

    /// <summary>
    /// Picked branch values: "chapterId|choiceKey" -> option value. Persisted
    /// with the story progress so a reopened app shows the same route.
    /// </summary>
    private readonly Dictionary<string, string> _storyChoices = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Current pick for one chapter's decision, or "" when unpicked.</summary>
    public string GetStoryChoice(string chapterId, string choiceKey = "")
    {
        if (string.IsNullOrWhiteSpace(chapterId)) return "";
        foreach (var kv in _storyChoices)
        {
            var parts = kv.Key.Split('|');
            if (parts.Length == 2
                && string.Equals(parts[0], chapterId, StringComparison.OrdinalIgnoreCase)
                && (choiceKey.Length == 0 || string.Equals(parts[1], choiceKey, StringComparison.OrdinalIgnoreCase)))
            {
                return kv.Value;
            }
        }
        return "";
    }

    /// <summary>
    /// Record a decision, persist it, and re-resolve every chapter that depends
    /// on it (the Ticket's list length changes with 陨落星辰's pick).
    /// </summary>
    public void SetStoryChoice(string chapterId, string choiceKey, string value)
    {
        if (string.IsNullOrWhiteSpace(chapterId) || string.IsNullOrWhiteSpace(choiceKey)) return;
        var key = chapterId + "|" + choiceKey;
        if (!_storyChoices.TryGetValue(key, out var existing) || existing != value)
        {
            if (string.IsNullOrWhiteSpace(value)) _storyChoices.Remove(key);
            else _storyChoices[key] = value;
            SaveProgress();
        }
        ApplyStoryRoutes();
        ProgressChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Point every branching chapter at the objective list its picks select.
    /// A chapter with no pick yet keeps its crawled default list, so an
    /// untouched database still renders something sensible.
    /// </summary>
    public void ApplyStoryRoutes()
    {
        foreach (var chapter in _chapters)
        {
            if (chapter.Routes.Count == 0) continue;

            var own = chapter.Choice;
            var ownPick = own is null ? "" : GetStoryChoice(chapter.Id, own.Key);
            var preludePick = chapter.Prelude is null
                ? ""
                : GetStoryChoice(chapter.Prelude.Chapter, chapter.Prelude.Key);

            StoryRoute? match = null;
            foreach (var route in chapter.Routes)
            {
                // Own choice: the route may serve several endings (all four of
                // the Ticket's endings share one list), so check membership.
                if (own is not null)
                {
                    if (ownPick.Length > 0 && !route.Values.Contains(ownPick, StringComparer.OrdinalIgnoreCase))
                        continue;
                }
                var ok = true;
                foreach (var (key, val) in route.Pick)
                {
                    // Keys are "<localChapterId>|<choiceKey>" (build_story
                    // normalises them), so the pick is looked up exactly the
                    // way SetStoryChoice stores it.
                    var parts = key.Split('|');
                    var owner = parts[0];
                    var choiceKey = parts.Length > 1 ? parts[1] : "";
                    var chosen = GetStoryChoice(owner, choiceKey);
                    if (chosen.Length > 0 && !string.Equals(chosen, val, StringComparison.OrdinalIgnoreCase))
                    {
                        ok = false;
                        break;
                    }
                }
                if (!ok) continue;
                match = route;
                break;
            }

            if (match is not null && match.Objectives.Count > 0)
            {
                chapter.Objectives = match.Objectives;
                chapter.ObjectiveCount = match.Objectives.Count;
            }
        }
        RebuildStoryRows();
    }

    private void RebuildStoryRows()
    {
        // Preserve expand/tick UI state across a route switch.
        var expanded = StoryRows.Where(r => r.IsExpanded).Select(r => r.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        StoryRows.Clear();
        for (var i = 0; i < _chapters.Count; i++)
        {
            var chapter = _chapters[i];
            var row = new StoryRow(chapter, i, IsStoryDone(chapter.Id))
            {
                IsExpanded = expanded.Contains(chapter.Id),
            };
            if (chapter.Choice is not null)
            {
                // The radio buttons bind to the OPTIONS, so each one needs a
                // way back to the row that owns it (see StoryChoice_Click).
                foreach (var option in chapter.Choice.Options) option.Owner = row;
                row.SetSelectedChoiceQuiet(GetStoryChoice(chapter.Id, chapter.Choice.Key));
                row.ChoiceChanged += (s, _) =>
                {
                    if (s is not StoryRow src) return;
                    SetStoryChoice(src.Id, chapter.Choice.Key, src.SelectedChoice);
                };
            }
            row.RouteNote = RouteNoteFor(chapter);
            StoryRows.Add(row);
        }
        ValidateStorySelection();
        foreach (var row in StoryRows) row.IsSelected = row.Id == SelectedStoryChapter;
        foreach (var chapter in _chapters)
            foreach (var objective in chapter.Objectives)
                objective.IsSelected = objective.Id.Length > 0
                    && objective.Id == SelectedStoryObjective && chapter.Id == SelectedStoryChapter;
        // StoryView is the collection the ListBox binds to once; it is rebuilt
        // in place, so no re-bind (and no change event) is needed here.
        RefreshStoryView();
    }

    /// <summary>
    /// One line telling the user why this chapter's list differs from the
    /// default, e.g. "路线取决于『陨落星辰』：把加固手提箱交给Prapor".
    /// </summary>
    private void ValidateStorySelection()
    {
        if (string.IsNullOrEmpty(SelectedStoryChapter))
        {
            SelectedStoryObjective = "";
            SelectedStoryObjectiveText = "";
            return;
        }
        var chapter = _chapters.FirstOrDefault(c => c.Id == SelectedStoryChapter);
        if (chapter is null)
        {
            SelectedStoryChapter = "";
            SelectedStoryObjective = "";
            SelectedStoryObjectiveText = "";
            return;
        }
        SelectedStoryObjectiveText = "";
        if (SelectedStoryObjective.Length == 0) return;
        var objective = chapter.Objectives.FirstOrDefault(o => o.Id == SelectedStoryObjective);
        if (objective is null) SelectedStoryObjective = "";
        else SelectedStoryObjectiveText = objective.Text;
    }

    private string RouteNoteFor(StoryChapter chapter)
    {
        if (chapter.Prelude is null) return "";
        var owner = _chapters.FirstOrDefault(c =>
            string.Equals(c.Id, chapter.Prelude.Chapter, StringComparison.OrdinalIgnoreCase));
        if (owner is null) return "";
        var picked = GetStoryChoice(owner.Id, owner.Choice?.Key ?? "");
        if (picked.Length == 0) return $"路线取决于『{owner.Title}』的选择（尚未选择）";
        var option = owner.Choice?.Options.FirstOrDefault(o =>
            string.Equals(o.Value, picked, StringComparison.OrdinalIgnoreCase));
        return $"路线取决于『{owner.Title}』：{option?.Title ?? picked}";
    }

    /// <summary>Chapters flattened for the story tab, with their tick state.</summary>
    public ObservableCollection<StoryRow> StoryRows { get; } = new();

    /// <summary>
    /// What the story ListBox is bound to: <see cref="StoryRows"/> minus the
    /// ticked chapters when 「隐藏已完成」 is on. Kept separate so the full list
    /// (and the progress count) never depends on a display toggle.
    /// </summary>
    public ObservableCollection<StoryRow> StoryView { get; } = new();

    /// <summary>Hide ticked chapters/objectives from the story list. Display only.</summary>
    public bool HideDoneStories { get; set; }

    /// <summary>Currently selected story chapter ("" = none). The map shows a
    /// chapter's locations only while it is selected.</summary>
    public string SelectedStoryChapter { get; private set; } = "";
    /// <summary>Optional objective narrowing within the selected chapter.</summary>
    public string SelectedStoryObjective { get; private set; } = "";
    public string SelectedStoryObjectiveText { get; private set; } = "";

    /// <summary>Restore the persisted story map selection; invalid ids clear.</summary>
    public void SetStorySelection(string chapterId, string objectiveId)
    {
        var chapter = _chapters.FirstOrDefault(c =>
            string.Equals(c.Id, chapterId, StringComparison.OrdinalIgnoreCase));
        SelectedStoryChapter = chapter?.Id ?? "";
        SelectedStoryObjective = "";
        SelectedStoryObjectiveText = "";
        if (chapter is not null && !string.IsNullOrWhiteSpace(objectiveId))
        {
            var objective = chapter.Objectives.FirstOrDefault(o =>
                string.Equals(o.Id, objectiveId, StringComparison.Ordinal));
            if (objective is not null)
            {
                SelectedStoryObjective = objective.Id;
                SelectedStoryObjectiveText = objective.Text;
            }
        }
        foreach (var row in StoryRows) row.IsSelected = row.Id == SelectedStoryChapter;
        foreach (var chapterRow in _chapters)
            foreach (var objective in chapterRow.Objectives)
                objective.IsSelected = objective.Id.Length > 0
                    && objective.Id == SelectedStoryObjective
                    && chapterRow.Id == SelectedStoryChapter;
    }

    /// <summary>Chapter that currently owns the objective (used by map jumps).</summary>
    public StoryChapter? FindStoryChapterForObjective(string objectiveId) =>
        _chapters.FirstOrDefault(c => c.Objectives.Any(o => o.Id == objectiveId));

    /// <summary>Rebuild <see cref="StoryView"/> and re-apply the objective flags.</summary>
    public void RefreshStoryView()
    {
        ApplyStoryObjectiveFlags();
        StoryView.Clear();
        foreach (var row in StoryRows)
        {
            if (HideDoneStories && row.IsDone) continue;
            var query = _storySearch.Trim();
            if (query.Length > 0
                && !row.Title.Contains(query, StringComparison.OrdinalIgnoreCase)
                && !row.MapsText.Contains(query, StringComparison.OrdinalIgnoreCase)
                && !row.Objectives.Any(o => o.Text.Contains(query, StringComparison.OrdinalIgnoreCase)))
                continue;
            StoryView.Add(row);
        }
    }

    /// <summary>
    /// Mirror the persisted ticks onto the objective models: the TwoWay
    /// checkboxes read <see cref="StoryObjective.IsDone"/>, and 「隐藏已完成」
    /// folds finished objectives away via <see cref="StoryObjective.IsVisible"/>.
    /// </summary>
    private void ApplyStoryObjectiveFlags()
    {
        foreach (var chapter in _chapters)
        {
            foreach (var objective in chapter.Objectives)
            {
                var done = objective.Id.Length > 0 && _storyObjectiveDone.Contains(objective.Id);
                objective.IsDone = done;
                objective.IsVisible = !(HideDoneStories && done);
            }
        }
    }

    /// <summary>
    /// Chapter checkbox. Ticking it ticks every objective in the chapter (the
    /// user asked for 全选); clearing it clears them. Any individual objective
    /// change re-derives the chapter flag, so the two levels cannot disagree.
    /// </summary>
    public void SetStoryDone(string id, bool done)
    {
        if (string.IsNullOrWhiteSpace(id)) return;
        var chapter = _chapters.FirstOrDefault(c => string.Equals(c.Id, id, StringComparison.OrdinalIgnoreCase));
        if (chapter is not null)
        {
            foreach (var objective in chapter.Objectives)
            {
                if (objective.Id.Length == 0) continue;
                if (done) _storyObjectiveDone.Add(objective.Id);
                else _storyObjectiveDone.Remove(objective.Id);
            }
        }

        SetChapterFlag(chapter, id, done);

        SaveProgress();
        ProgressChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>One objective checkbox.</summary>
    public void SetStoryObjectiveDone(string objectiveId, bool done)
    {
        if (string.IsNullOrWhiteSpace(objectiveId)) return;
        var chapter = _chapters.FirstOrDefault(c => c.Objectives.Any(o => o.Id == objectiveId));
        if (chapter is null) return;

        if (done) _storyObjectiveDone.Add(objectiveId);
        else _storyObjectiveDone.Remove(objectiveId);

        // A chapter counts as done only when every one of its objectives is.
        var all = chapter.Objectives.Count > 0
                  && chapter.Objectives.All(o => o.Id.Length > 0 && _storyObjectiveDone.Contains(o.Id));
        SetChapterFlag(chapter, chapter.Id, all);

        SaveProgress();
        ProgressChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Write the chapter-level flag and mirror it onto the bound row.</summary>
    private void SetChapterFlag(StoryChapter? chapter, string id, bool done)
    {
        if (done) _storyDone.Add(id);
        else _storyDone.Remove(id);

        var row = StoryRows.FirstOrDefault(r => string.Equals(r.Id, id, StringComparison.OrdinalIgnoreCase));
        if (row is null) return;

        row.IsDone = done;
        ApplyStoryObjectiveFlags();
        row.NotifyObjectivesChanged();
    }

    public bool IsStoryObjectiveDone(string id) => _storyObjectiveDone.Contains(id);

    public int StoryObjectiveDoneCount => _storyObjectiveDone.Count;

    private void BuildStoryRows() => RebuildStoryRows();

    public void SetStoryDoneByIndex(int index, bool done)
    {
        if (index < 0 || index >= _chapters.Count) return;
        SetStoryDone(_chapters[index].Id, done);
    }

    public int StoryDoneCount => _chapters.Count(c => IsStoryDone(c.Id));

    private void LoadStory()
    {
        _chapters.Clear();
        try
        {
            var path = Path.Combine(AppPaths.AssetsDir, AppPaths.StoryDataFile);
            if (!File.Exists(path)) return;
            var db = JsonSerializer.Deserialize(File.ReadAllText(path), AppJsonContext.Default.StoryDatabase);
            if (db?.Chapters is null) return;
            _chapters.AddRange(db.Chapters.OrderBy(c => c.Order));
        }
        catch (Exception ex)
        {
            AppPaths.LogCrash(ex);
        }
    }

    public Quest? FindById(string id) => _quests.FirstOrDefault(q => q.Id == id);

    private static string Normalize(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return "";
        var lower = s.ToLowerInvariant()
            .Replace('’', '\'')
            .Replace('–', '-')
            .Replace('—', '-');
        return NonAlnum.Replace(lower, " ").Trim();
    }
}
