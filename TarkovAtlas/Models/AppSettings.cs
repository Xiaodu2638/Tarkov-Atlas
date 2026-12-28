namespace TarkovAtlas.Models;

/// <summary>
/// Read-only overlay state that settings may persist. Kept as an interface so
/// headless check projects can compile <see cref="AppSettings"/> without the
/// Avalonia window.
/// </summary>
public interface IOverlayState
{
    double OverlayZoomValue { get; }
    double OverlayOpacityValue { get; }
    bool IsLocked { get; }
}

public sealed class AppSettings
{
    public string? LogsPath { get; set; }
    public string? ScreenshotsPath { get; set; }
    public string SelectedMap { get; set; } = "customs";

    public string OverlayHotkey { get; set; } = "Ctrl+Alt+M";
    public string OverlayLockHotkey { get; set; } = "Ctrl+Alt+L";
    public double OverlayOpacity { get; set; } = 0.9;
    /// <summary>Overlay size in DIPs; the window itself is borderless and follows the player.</summary>
    public double OverlaySize { get; set; } = 260;
    public double OverlayZoom { get; set; } = 2.4;
    /// <summary>Where the overlay sits vertically: top / middle / bottom of the work area.</summary>
    public string OverlayAnchor { get; set; } = "middle";
    public double OverlayOffsetX { get; set; } = 16;
    public double OverlayOffsetY { get; set; }
    public bool OverlayLocked { get; set; }
    /// <summary>
    /// Last overlay position in screen pixels. Kept so the mini-map can live on a
    /// second monitor; null means "derive it from OverlayAnchor on the primary".
    /// </summary>
    public int? OverlayScreenX { get; set; }
    public int? OverlayScreenY { get; set; }
    /// <summary>
    /// Silhouette of the floating mini-map: "square" (default) or "circle".
    /// The window stays a square box either way - a circle is the map drawing
    /// clipped to its inscribed circle, with everything outside it transparent.
    /// </summary>
    public string OverlayShape { get; set; } = OverlayShapes.Square;

    public bool ShowLabels { get; set; } = true;
    public bool ShowExtracts { get; set; } = true;
    /// <summary>Independent per-faction extract switches (eftarkov-style rows).</summary>
    public bool ShowPmcExtracts { get; set; } = true;
    public bool ShowScavExtracts { get; set; } = true;
    public bool ShowSharedExtracts { get; set; } = true;
    /// <summary>Whether the marker category panel is visible on the map's left.</summary>
    public bool ShowMarkerPanel { get; set; } = true;
    /// <summary>Whether the task / story panel is visible on the map's right.</summary>
    public bool ShowQuestPanel { get; set; }
    public bool ShowBosses { get; set; } = true;
    public bool ShowSpawns { get; set; }
    /// <summary>Master switch for in-progress task markers (trader avatars).
    /// The user's saved file can still override this to false.</summary>
    public bool ShowQuestMarkers { get; set; } = true;
    public bool ShowTransits { get; set; }
    /// <summary>Draw buried stash / cache spots (物资埋藏点).</summary>
    public bool ShowCaches { get; set; } = true;
    /// <summary>Master switch for loot container markers (物资点).</summary>
    public bool ShowLoot { get; set; } = true;
    /// <summary>Draw minefield / sniper danger polygons.</summary>
    public bool ShowHazards { get; set; } = true;
    public bool ShowBtrs { get; set; } = true;
    /// <summary>Master switch for puzzle-item markers (解谜道具).</summary>
    public bool ShowPois { get; set; } = true;
    /// <summary>Selected building level per map key ("" = automatic by player Y).</summary>
    public Dictionary<string, string> SelectedLayer { get; set; } = new();
    /// <summary>Switch the level automatically from the player's Y coordinate.</summary>
    public bool AutoLayer { get; set; } = true;

    public bool AutoDetect { get; set; } = true;
    public bool AutoSwitchMap { get; set; } = true;
    public bool ScanScreenshots { get; set; } = true;
    public bool ScanOnStartup { get; set; } = true;
    /// <summary>
    /// Permanently delete imported screenshots (no Recycle Bin — the coordinate
    /// pin is already stored by us). Off by default: the folder holds the
    /// player's own pictures, so deleting is opt-in.
    /// </summary>
    public bool DeleteScreenshotsAfterScan { get; set; }

    public bool OverlayVisibleOnStartup { get; set; }
    public bool OverlayShowsWholeMap { get; set; }

    public int QuestFilter { get; set; }
    /// <summary>Only show tasks that can be progressed on the selected map.</summary>
    public bool QuestFollowsMap { get; set; } = true;
    /// <summary>
    /// Active raid mode for the task system (pvp / pvps / pve). Task progress is
    /// stored per mode; every other setting stays global.
    /// </summary>
    public string QuestMode { get; set; } = QuestModes.Pvp;
    /// <summary>Board option: when a task is marked complete, fill complete-gated prerequisites.</summary>
    public bool AutoCompletePrerequisites { get; set; } = true;
    public bool ShowTaskHud { get; set; }
    /// <summary>Last floating task-HUD geometry; null lets the HUD choose its default place.</summary>
    public double? TaskHudX { get; set; }
    public double? TaskHudY { get; set; }
    public double? TaskHudWidth { get; set; }
    public double? TaskHudHeight { get; set; }
    /// <summary>
    /// Player faction per raid mode: mode key -> "bear" / "usec". Each mode is a
    /// different character, so the same player is routinely BEAR in PVP and USEC
    /// in PVE. A mode missing from this map has not been asked about yet, which
    /// is what makes the one-time picker fire exactly once per mode.
    /// </summary>
    public Dictionary<string, string> QuestFaction { get; set; } = new();
    /// <summary>Hide completed chapters in the main-story tab (display only; the
    /// ticks themselves live in the progress file).</summary>
    public bool StoryHideDone { get; set; }
    /// <summary>Story chapter whose locations are shown on the map. Empty keeps
    /// every story location hidden until the user picks a chapter.</summary>
    public string StorySelectedChapter { get; set; } = "";
    /// <summary>Optional story objective that narrows the map to its locations.</summary>
    public string StorySelectedObjective { get; set; } = "";
    /// <summary>
    /// Per-map list of leaf site-category ids the user switched off. Empty means
    /// everything is visible; legacy Show* flags no longer drive the site layer.
    /// </summary>
    public Dictionary<string, List<string>> HiddenSiteCategories { get; set; } = new();

    /// <summary>
    /// Legacy settings file had a single ExtractFilter string (all/pmc/scav/shared).
    /// Kept write-only so old settings migrate into the three per-faction booleans
    /// on load; it is never written back.
    /// </summary>
    [System.Text.Json.Serialization.JsonPropertyName("ExtractFilter")]
    public string? LegacyExtractFilter
    {
        set
        {
            switch (value)
            {
                case "pmc":
                    ShowPmcExtracts = true;
                    ShowScavExtracts = false;
                    ShowSharedExtracts = true;
                    break;
                case "scav":
                    ShowPmcExtracts = false;
                    ShowScavExtracts = true;
                    ShowSharedExtracts = true;
                    break;
                case "shared":
                    ShowPmcExtracts = false;
                    ShowScavExtracts = false;
                    ShowSharedExtracts = true;
                    break;
                default:
                    ShowPmcExtracts = true;
                    ShowScavExtracts = true;
                    ShowSharedExtracts = true;
                    break;
            }
        }
    }

    public AppSettings Clone()
    {
        var copy = (AppSettings)MemberwiseClone();
        // MemberwiseClone shares every reference, so editing a cloned lookup
        // table (the settings dialog works on a clone and is cancelled with it)
        // mutated the live settings too. Copy the mutable containers explicitly.
        copy.SelectedLayer = new Dictionary<string, string>(
            SelectedLayer ?? new Dictionary<string, string>(), StringComparer.OrdinalIgnoreCase);
        copy.QuestFaction = new Dictionary<string, string>(
            QuestFaction ?? new Dictionary<string, string>(), StringComparer.OrdinalIgnoreCase);
        copy.HiddenSiteCategories = new Dictionary<string, List<string>>(
            HiddenSiteCategories ?? new Dictionary<string, List<string>>(), StringComparer.OrdinalIgnoreCase);
        foreach (var key in copy.HiddenSiteCategories.Keys.ToList())
            copy.HiddenSiteCategories[key] = new List<string>(copy.HiddenSiteCategories[key] ?? new List<string>());
        return copy;
    }

    /// <summary>
    /// Player faction recorded for one raid mode, or "" when that mode has not
    /// been asked about yet.
    /// </summary>
    public string FactionFor(string? mode) =>
        QuestFaction is not null && QuestFaction.TryGetValue(QuestModes.Normalize(mode), out var value)
            ? QuestFactions.Normalize(value)
            : "";

    public void SetFactionFor(string? mode, string? faction)
    {
        QuestFaction ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var key = QuestModes.Normalize(mode);
        var value = QuestFactions.Normalize(faction);
        if (value.Length == 0) QuestFaction.Remove(key);
        else QuestFaction[key] = value;
    }

    /// <summary>Copy the overlay's live geometry back into the settings object.</summary>
    public void OverlayWidthFrom(object overlay)
    {
        if (overlay is not Avalonia.Controls.Window window) return;
        OverlaySize = Math.Clamp(window.Width, 120, 900);
        if (overlay is IOverlayState mini)
        {
            OverlayZoom = Math.Clamp(mini.OverlayZoomValue, 0.5, 12);
            OverlayOpacity = Math.Clamp(mini.OverlayOpacityValue, 0.25, 1.0);
            OverlayLocked = mini.IsLocked;
        }
        if (window.IsVisible)
        {
            OverlayScreenX = window.Position.X;
            OverlayScreenY = window.Position.Y;
        }
    }

    public void Normalize()
    {
        if (string.IsNullOrWhiteSpace(SelectedMap)) SelectedMap = "customs";
        if (string.IsNullOrWhiteSpace(OverlayHotkey)) OverlayHotkey = "Ctrl+Alt+M";
        if (string.IsNullOrWhiteSpace(OverlayLockHotkey)) OverlayLockHotkey = "Ctrl+Alt+L";
        OverlayOpacity = Math.Clamp(OverlayOpacity, 0.25, 1.0);
        OverlaySize = Math.Clamp(OverlaySize, 120, 900);
        OverlayZoom = Math.Clamp(OverlayZoom, 0.5, 12);
        if (OverlayAnchor is not ("top" or "middle" or "bottom")) OverlayAnchor = "middle";
        if (OverlayShape is not (OverlayShapes.Square or OverlayShapes.Circle)) OverlayShape = OverlayShapes.Square;
        QuestMode = QuestModes.Normalize(QuestMode);
        TaskHudWidth = Math.Clamp(TaskHudWidth ?? 320, 240, 900);
        TaskHudHeight = Math.Clamp(TaskHudHeight ?? 220, 140, 800);
        if (TaskHudX is double hx) TaskHudX = Math.Clamp(hx, -20000, 20000);
        if (TaskHudY is double hy) TaskHudY = Math.Clamp(hy, -20000, 20000);
        StorySelectedChapter = (StorySelectedChapter ?? "").Trim();
        StorySelectedObjective = (StorySelectedObjective ?? "").Trim();
        if (StorySelectedChapter.Length == 0) StorySelectedObjective = "";
        // Drop junk entries but keep absent modes absent: the missing key is how
        // the first-run faction picker knows it still has to ask about a mode.
        // JSON `"questFaction": null` deserialises to a null dictionary, so
        // re-seed before touching it.
        QuestFaction = (QuestFaction ?? new Dictionary<string, string>())
            .Where(kv => QuestModes.All.Contains(kv.Key) && QuestFactions.Normalize(kv.Value).Length > 0)
            .ToDictionary(kv => kv.Key, kv => QuestFactions.Normalize(kv.Value),
                StringComparer.OrdinalIgnoreCase);
        SelectedLayer ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        HiddenSiteCategories = (HiddenSiteCategories ?? new Dictionary<string, List<string>>())
            .Where(kv => !string.IsNullOrWhiteSpace(kv.Key) && kv.Value is { Count: > 0 })
            .ToDictionary(kv => kv.Key,
                kv => kv.Value.Where(id => !string.IsNullOrWhiteSpace(id)).Distinct(StringComparer.Ordinal).ToList(),
                StringComparer.OrdinalIgnoreCase);
        foreach (var key in HiddenSiteCategories.Keys.ToList())
            if (HiddenSiteCategories[key].Count == 0) HiddenSiteCategories.Remove(key);
    }
}

/// <summary>
/// Silhouette options for the floating mini-map. Lives here (not next to the
/// window) because <see cref="AppSettings"/> and the headless check projects
/// reference this file, and the overlay window is not linked into them.
/// </summary>
public static class OverlayShapes
{
    public const string Square = "square";
    public const string Circle = "circle";

    public static bool IsCircle(string? shape) =>
        string.Equals(shape, Circle, StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// One portable file carrying the checklists of all three raid modes.
/// Lives in Models (not next to its service) because AppJsonContext is compiled
/// into the headless check projects, which only link Models.
/// </summary>
public sealed class ProgressBundle
{
    /// <summary>File format tag; bumped when the shape changes incompatibly.</summary>
    public string Format { get; set; } = "tarkov-atlas-progress/1";
    public DateTime ExportedAt { get; set; }
    /// <summary>App build that wrote the file (diagnostic only).</summary>
    public string AppVersion { get; set; } = "";
    /// <summary>Raid mode -> progress file contents.</summary>
    public Dictionary<string, QuestProgressFile> Modes { get; set; } = new();
}

public sealed class QuestProgressFile
{
    /// <summary>Task id -> completed.</summary>
    public Dictionary<string, bool> Completed { get; set; } = new();
    /// <summary>
    /// Legacy "在地图上标记追踪" list from older versions. It is only read to
    /// migrate old progress (a tracked, not-completed task becomes in-progress,
    /// since showing a task on the map is now the same thing as working on it)
    /// and is never written again.
    /// </summary>
    [System.Text.Json.Serialization.JsonPropertyName("tracked")]
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? Tracked { get; set; }
    /// <summary>Story chapter ids that were ticked off in the main-story tab.</summary>
    public List<string> StoryDone { get; set; } = new();
    /// <summary>Story objective ids ticked off inside those chapters.</summary>
    public List<string> StoryObjectiveDone { get; set; } = new();
    /// <summary>
    /// Branch picks, keyed "chapterId|choiceKey" -> option value. Branching
    /// chapters render different objective lists per pick, so this has to be
    /// persisted with the rest of the story progress.
    /// </summary>
    public Dictionary<string, string> StoryChoices { get; set; } = new();
    /// <summary>Task ids currently being worked on (blue). In-progress is the single source of truth for map markers.</summary>
    public List<string> InProgress { get; set; } = new();
}
