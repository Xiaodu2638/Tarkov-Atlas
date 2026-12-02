using System.IO;
using System.Text.Json;
using Avalonia.Media.Imaging;
using TarkovAtlas.Models;

namespace TarkovAtlas.Services;

/// <summary>
/// Local task-guide images bundled under Assets/guides. Two layouts are
/// supported:
///
///   content store   guides/_blobs/&lt;sha1&gt;.webp + guides/index.json
///                   ("&lt;questId&gt;/&lt;page&gt;" -> blob). Duplicate pictures that
///                   several tasks share are stored once, which is what keeps
///                   the release zip from carrying 18 MB of the same bytes.
///   legacy folders  guides/&lt;questId&gt;/&lt;n&gt;.webp — still read when no index
///                   ships, so an older package keeps working.
///
/// Page numbering is unchanged in both layouts: a quest's pages stay ordered by
/// their 0-based number, and a location card can still pick out its own pages.
/// </summary>
public sealed class LocalGuideService
{
    private static string Root => Path.Combine(AppPaths.AssetsDir, "guides");
    private static string BlobsDir => Path.Combine(Root, "_blobs");
    private static string IndexPath => Path.Combine(Root, "index.json");

    /// <summary>questId -> page index -> absolute image path. Null until loaded.</summary>
    private Dictionary<string, Dictionary<int, string>>? _store;

    private Dictionary<string, Dictionary<int, string>> Store
    {
        get
        {
            if (_store is not null) return _store;
            _store = LoadStore() ?? new Dictionary<string, Dictionary<int, string>>(StringComparer.OrdinalIgnoreCase);
            return _store;
        }
    }

    /// <summary>
    /// Read guides/index.json. Returns null when the package predates the content
    /// store, in which case callers fall back to the per-task folders.
    /// </summary>
    private static Dictionary<string, Dictionary<int, string>>? LoadStore()
    {
        try
        {
            if (!File.Exists(IndexPath)) return null;
            var index = JsonSerializer.Deserialize(File.ReadAllText(IndexPath),
                AppJsonContext.Default.GuideIndex);
            if (index?.Pages is null || index.Pages.Count == 0) return null;

            var store = new Dictionary<string, Dictionary<int, string>>(StringComparer.OrdinalIgnoreCase);
            foreach (var (key, blob) in index.Pages)
            {
                var slash = key.LastIndexOf('/');
                if (slash <= 0 || slash == key.Length - 1) continue;
                var questId = key[..slash];
                if (!int.TryParse(key[(slash + 1)..], out var page)) continue;
                var path = Path.Combine(BlobsDir, blob);
                if (!File.Exists(path)) continue;
                if (!store.TryGetValue(questId, out var pages))
                    store[questId] = pages = new Dictionary<int, string>();
                pages[page] = path;
            }
            return store;
        }
        catch (Exception ex)
        {
            // Unreadable index = fall back to folders; never disable guides over it.
            AppPaths.LogCrash(ex);
            return null;
        }
    }

    private HashSet<string>? _questIdsWithGuides;

    /// <summary>One-time scan of the guide tree; O(1) lookups afterwards.</summary>
    private HashSet<string> QuestIdsWithGuides
    {
        get
        {
            if (_questIdsWithGuides is not null) return _questIdsWithGuides;
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                if (_store is not null || File.Exists(IndexPath))
                {
                    foreach (var key in Store.Keys) set.Add(key);
                }
                else if (Directory.Exists(Root))
                {
                    foreach (var dir in Directory.EnumerateDirectories(Root))
                    {
                        // a folder only counts when it actually ships pages
                        if (Directory.EnumerateFiles(dir, "*.webp").Any())
                            set.Add(Path.GetFileName(dir));
                    }
                }
            }
            catch
            {
                // unreadable tree = no guides; the button then disables
            }
            _questIdsWithGuides = set;
            return set;
        }
    }

    /// <summary>Whether the quest ships with local guide pages (no I/O).</summary>
    public bool HasLocalImages(string questId) =>
        !string.IsNullOrWhiteSpace(questId) && QuestIdsWithGuides.Contains(questId);

    /// <summary>Bundled guide pages for a quest, absolute paths in page order.</summary>
    public IReadOnlyList<string> GetLocalImages(string questId)
        => GetLocalImages(questId, null);

    /// <summary>
    /// Bundled guide pages for a quest, optionally limited to the given page
    /// numbers. A null/empty filter returns every page, which is the fallback
    /// for old data and for locations the build could not map.
    /// </summary>
    public IReadOnlyList<string> GetLocalImages(string questId, IReadOnlyList<int>? pages)
    {
        var result = new List<string>();
        if (string.IsNullOrWhiteSpace(questId)) return result;

        var filter = pages is { Count: > 0 } ? new HashSet<int>(pages) : null;
        if (_store is not null || File.Exists(IndexPath))
        {
            if (!Store.TryGetValue(questId, out var byPage)) return result;
            foreach (var (page, path) in byPage.OrderBy(kv => kv.Key))
            {
                if (filter is null || filter.Contains(page)) result.Add(Path.GetFullPath(path));
            }
            return result;
        }

        // Legacy layout: guides/<questId>/<n>.webp.
        var dir = Path.Combine(Root, questId);
        if (!Directory.Exists(dir)) return result;
        try
        {
            result.AddRange(Directory.EnumerateFiles(dir, "*.webp")
                .Where(f => filter is null || filter.Contains(PageIndex(Path.GetFileName(f))))
                .OrderBy(f => PageIndex(Path.GetFileName(f)))
                .Select(f => Path.GetFullPath(f)));
        }
        catch
        {
            result.Clear();
        }
        return result;
    }

    private static int PageIndex(string name)
    {
        var stem = Path.GetFileNameWithoutExtension(name);
        return int.TryParse(stem, out var i) ? i : int.MaxValue;
    }
}
