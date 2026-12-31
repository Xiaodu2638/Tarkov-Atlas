using System.Text.Json.Serialization;

namespace TarkovAtlas.Models;

/// <summary>One row of the eftarkov map category tree (already DFS ordered).</summary>
public sealed class SiteCategory
{
    public string Id { get; set; } = "";
    public string? ParentId { get; set; }
    public string Name { get; set; } = "";
    public int Depth { get; set; }
    public int SortOrder { get; set; }
    /// <summary>Real site artwork; parents without own artwork borrow a child's icon.</summary>
    public string Icon { get; set; } = "";
    /// <summary>Whole-map static total (all floors, all descendants).</summary>
    public int Count { get; set; }
    public int OwnCount { get; set; }
    public bool NativeIcon { get; set; }
}

public sealed class SiteAttachedArea
{
    public string Id { get; set; } = "";
    public string Floor { get; set; } = "";
    public string? Color { get; set; }
    public string? Title { get; set; }
    public List<List<double>> Area { get; set; } = new();
}

public sealed class SiteMarker
{
    public string Id { get; set; } = "";
    public string CategoryId { get; set; } = "";
    public string CategoryPath { get; set; } = "";
    public string Floor { get; set; } = "";
    public string Title { get; set; } = "";
    /// <summary>point / area / label.</summary>
    public string Type { get; set; } = "point";
    public string Icon { get; set; } = "";
    public string Color { get; set; } = "";
    public bool ShowTitle { get; set; }
    public double Px { get; set; }
    public double Py { get; set; }
    public List<List<double>>? Area { get; set; }
    public List<SiteAttachedArea>? Attached { get; set; }
    /// <summary>Bundled photos, relative to Assets/sitemedia/.</summary>
    public List<string>? Photos { get; set; }
    /// <summary>Task whose tracker tick controls this site marker.
    /// Empty for category-controlled (non-task) markers, including story markers.</summary>
    public string TaskId { get; set; } = "";
    /// <summary>Story chapter this location belongs to. Story locations are
    /// hidden until that chapter is selected on the story tab.</summary>
    public string StoryChapterId { get; set; } = "";
    /// <summary>Story objectives this location belongs to (empty for chapter
    /// unlock / overview points). Selecting one objective narrows the map to
    /// markers that list that objective.</summary>
    public List<string> StoryObjectiveIds { get; set; } = new();
    /// <summary>Game modes this pin exists in: pvp / pve / season. A pin is
    /// only drawn while the selected mode is listed. Empty means "any mode"
    /// (older bundles), so a missing field never hides the whole map.</summary>
    public List<string> Modes { get; set; } = new();
    /// <summary>Portrait stem under Assets/bosses (BOSS/loot-role site pins only).</summary>
    public string Boss { get; set; } = "";
    /// <summary>Portrait stem under Assets/traders (task-owned site pins only).</summary>
    public string Trader { get; set; } = "";
    /// <summary>Full task name from the bundled quest database (not the
    /// sometimes-abbreviated site title); drawn beside task portrait pins.</summary>
    public string TaskName { get; set; } = "";

    [JsonIgnore] public bool IsLabel => Type == "label";
    [JsonIgnore] public bool IsArea => Type == "area";
    [JsonIgnore] public bool HasPhotos => Photos is { Count: > 0 };
    [JsonIgnore] public bool IsExtractOrTransit =>
        CategoryPath.StartsWith("撤离点", StringComparison.Ordinal);
    [JsonIgnore] public bool IsStoryLocation =>
        CategoryPath.StartsWith("剧情相关", StringComparison.Ordinal);

    /// <summary>The short name drawn next to an extract/transit pin.</summary>
    public string Caption => IsExtractOrTransit ? Title.Trim() : "";

    /// <summary>Caption chip for a tracked task pin: the task's own full name.</summary>
    public string TaskCaption => !string.IsNullOrWhiteSpace(TaskId)
        ? (string.IsNullOrWhiteSpace(TaskName) ? Title.Trim() : TaskName.Trim())
        : "";
}

/// <summary>Visibility rules shared by the map canvas and its headless checks.</summary>
public static class SiteMarkerRules
{
    /// <summary>Opacity of a marker belonging to a different deck than the baked floor on screen.</summary>
    public const double OtherFloorOpacity = 0.35;

    /// <summary>True only when both the marker and the selected layer name a deck and they differ.
    /// Missing layer metadata keeps the marker fully visible.</summary>
    public static bool IsOtherFloor(string markerFloor, string? activeFloorKey) =>
        !string.IsNullOrWhiteSpace(markerFloor) && !string.IsNullOrWhiteSpace(activeFloorKey)
        && !string.Equals(markerFloor, activeFloorKey, StringComparison.OrdinalIgnoreCase);

    public static bool IsVisible(SiteMarker marker, IReadOnlySet<string>? hiddenCategories,
        IReadOnlySet<string>? trackedTasks, bool showTaskMarkers,
        string? selectedStoryChapter = null, string? selectedStoryObjective = null,
        string mode = "")
    {
        if (hiddenCategories is not null && hiddenCategories.Contains(marker.CategoryId)) return false;
        if (!MatchesMode(marker, mode)) return false;
        if (!string.IsNullOrWhiteSpace(marker.TaskId))
        {
            // Real site task points follow the task tracker, not an always-on switch.
            return showTaskMarkers && trackedTasks is not null && trackedTasks.Contains(marker.TaskId);
        }
        if (!marker.IsStoryLocation) return true;
        // Story points are opt-in as well: a chapter has to be picked before
        // its locations appear, and a picked objective narrows them further.
        if (string.IsNullOrWhiteSpace(marker.StoryChapterId)) return false;
        if (string.IsNullOrWhiteSpace(selectedStoryChapter)
            || !string.Equals(marker.StoryChapterId, selectedStoryChapter, StringComparison.OrdinalIgnoreCase))
            return false;
        if (!string.IsNullOrWhiteSpace(selectedStoryObjective)
            && !marker.StoryObjectiveIds.Contains(selectedStoryObjective, StringComparer.Ordinal))
            return false;
        return true;
    }

    /// <summary>Site marker visibility for the app's task mode (pvp / pvps / pve).
    /// The site's own key for the season servers is "season"; empty mode keeps
    /// every pin so older callers keep working.</summary>
    public static bool MatchesMode(SiteMarker marker, string? mode)
    {
        if (string.IsNullOrWhiteSpace(mode) || marker.Modes is not { Count: > 0 }) return true;
        var wanted = QuestModes.Normalize(mode) == QuestModes.Pvps ? "season" : QuestModes.Normalize(mode);
        return marker.Modes.Contains(wanted, StringComparer.OrdinalIgnoreCase);
    }
}

/// <summary>
/// Caption policy for the floating mini-map (MapCanvas.Compact). The main map
/// keeps full names at every zoom; the tiny overlay gets zoom gates, a width
/// cap (for ellipsis truncation) and only keeps captions that fit without
/// colliding. Values are in canvas zoom units, where 1.0 fits the whole map in
/// the overlay window and the default overlay zoom is 2.4.
/// </summary>
public static class CompactLabelRules
{
    /// <summary>Tracked task names appear from this overlay zoom on.</summary>
    public const double TaskNameMinZoom = 1.4;
    /// <summary>Extract and transit names appear from this overlay zoom on.</summary>
    public const double ExitNameMinZoom = 1.6;
    /// <summary>Geographic site captions appear from this overlay zoom on.</summary>
    public const double MapCaptionMinZoom = 2.2;
    /// <summary>Smaller than the main map's caption type so 260 DIP stays readable.</summary>
    public const double MapCaptionFontSize = 8.5;
    public const double TaskCaptionFontSize = 9.0;
    public const double ExitCaptionFontSize = 9.0;
    /// <summary>Caption text fits inside this fraction of the overlay width.</summary>
    public const double MaxCaptionWidthFraction = 0.42;
    /// <summary>Floor for the cap so even a 120 DIP window shows a few characters.</summary>
    public const double MinCaptionWidth = 52.0;

    public static bool ShowsTaskNames(bool compact, double zoom) =>
        !compact || zoom >= TaskNameMinZoom;
    public static bool ShowsExitNames(bool compact, double zoom) =>
        !compact || zoom >= ExitNameMinZoom;
    public static bool ShowsMapCaptions(bool compact, double zoom) =>
        !compact || zoom >= MapCaptionMinZoom;

    /// <summary>Whether a caption pass for the other floors should run. The
    /// mini-map keeps only the active floor's task names and geographic
    /// captions (two decks of those would stack in a tiny window), but extract
    /// and transit names are navigation captions: their off-floor pins are
    /// still drawn dimmed, and a pin without its name cannot be identified.
    /// Woods is the common case: ZB-014/ZB-016 are ground-floor bunker
    /// entrances whose markers live on the underground (-1) deck.</summary>
    public static bool ShowsFloorPass(bool compact, bool otherFloor, bool navigationCaption) =>
        !compact || !otherFloor || navigationCaption;

    /// <summary>Width budget for a caption before the caller adds chip padding.
    /// Infinite on the main map, where captions are never truncated.</summary>
    public static double MaxCaptionWidth(bool compact, double controlWidth) =>
        compact ? Math.Max(MinCaptionWidth, controlWidth * MaxCaptionWidthFraction)
                : double.PositiveInfinity;

    // Compact pins are only ~10-14 DIP tall, while the player arrow reserves
    // a 32 DIP square. When the player stands on an extract, the four slots
    // hugging the pin all touch that square, so keep looking in the same four
    // directions at increasing clearance instead of dropping the name.
    private static readonly double[] CaptionEscapeGaps = { 8.0, 16.0, 24.0 };

    /// <summary>Caption origins for an extract/transit pin, in screen space.
    /// The first four entries are the preferred below/above/right/left slots;
    /// the rest push outward in the same directions in small, predictable steps.
    /// Callers still collision-test every entry before using it.</summary>
    public static (double X, double Y)[] ExitCaptionCandidates(
        double pinX, double pinY, double width, double textHeight, double iconHeight, double radius)
    {
        var result = new (double X, double Y)[4 + 4 * CaptionEscapeGaps.Length];
        result[0] = (pinX - width / 2, pinY + 3);
        result[1] = (pinX - width / 2, pinY - iconHeight - textHeight - 1);
        result[2] = (pinX + radius + 4, pinY - textHeight / 2);
        result[3] = (pinX - radius - 4 - width, pinY - textHeight / 2);
        var index = 4;
        // Keep the same below/above/right/left preference at every clearance:
        // a farther below slot beats a nearer above one, so the fallback never
        // jumps to the opposite side of the pin while a near side clears.
        for (var direction = 0; direction < 4; direction++)
        {
            foreach (var gap in CaptionEscapeGaps)
            {
                result[index++] = direction switch
                {
                    0 => (result[0].X, result[0].Y + gap),
                    1 => (result[1].X, result[1].Y - gap),
                    2 => (result[2].X + gap, result[2].Y),
                    _ => (result[3].X - gap, result[3].Y),
                };
            }
        }
        return result;
    }
}

public sealed class SiteMapData
{
    public string MapId { get; set; } = "";
    public int Width { get; set; }
    public int Height { get; set; }
    public List<SiteCategory> Categories { get; set; } = new();
    public List<SiteMarker> Markers { get; set; } = new();
}

public sealed class SiteMarkersManifest
{
    public int Version { get; set; } = 2;
    public Dictionary<string, SiteMapData> Maps { get; set; } = new();
}
