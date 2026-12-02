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

    public bool ShowLabels { get; set; } = true;
    public bool ShowExtracts { get; set; } = true;
    /// <summary>POI kinds to hide, as a JSON array (per-kind legend toggles).</summary>
    public List<string> HiddenPoiKinds { get; set; } = new();
    /// <summary>Whether the docked legend panel is visible on the map's left.</summary>
    public bool ShowLegend { get; set; } = true;
    /// <summary>pmc | scav | shared | all</summary>
    public string ExtractFilter { get; set; } = "all";
    public bool ShowBosses { get; set; } = true;
    public bool ShowSpawns { get; set; }
    /// <summary>Master switch for tracked-task markers (trader avatars). The
    /// user's saved file can still override this to false.</summary>
    public bool ShowQuestMarkers { get; set; } = true;
    public bool ShowTransits { get; set; }
    /// <summary>Draw buried stash / cache spots (物资埋藏点).</summary>
    public bool ShowCaches { get; set; } = true;
    /// <summary>Loot container sub-kinds the user has switched off in the legend.</summary>
    public List<string> HiddenLootKinds { get; set; } = new();
    /// <summary>Master switch for loot container markers (物资点).</summary>
    public bool ShowLoot { get; set; } = true;
    /// <summary>Draw minefield / sniper danger polygons.</summary>
    public bool ShowHazards { get; set; } = true;
    public bool ShowBtrs { get; set; } = true;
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
    /// <summary>Hide completed chapters in the main-story tab (display only; the
    /// ticks themselves live in the progress file).</summary>
    public bool StoryHideDone { get; set; }

    public AppSettings Clone() => (AppSettings)MemberwiseClone();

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
        if (ExtractFilter is not ("all" or "pmc" or "scav" or "shared")) ExtractFilter = "all";
        QuestMode = QuestModes.Normalize(QuestMode);
    HiddenPoiKinds = HiddenPoiKinds.Distinct().ToList();
    }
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
    /// <summary>Task ids currently tracked (markers drawn on the map).</summary>
    public List<string> Tracked { get; set; } = new();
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
}