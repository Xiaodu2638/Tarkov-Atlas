using System.Text.Json;
using TarkovAtlas.Models;

namespace TarkovAtlas.Services;

public static class ProgressBundleFormat
{
    public const string Current = "tarkov-atlas-progress/1";
}

/// <summary>
/// Export/import the per-mode progress files as one document.
///
/// Progress is stored as three separate files (quest-progress-pvp.json, -pvps,
/// -pve) because the checklists are independent. That is right at runtime and
/// wrong for moving a player to a new machine: nobody wants to hunt down three
/// files, and restoring only one silently loses the other two. This bundles
/// them, and refuses files it cannot vouch for instead of half-applying them.
/// </summary>
public static class ProgressBundleService
{
    /// <summary>Read every mode's progress file; missing modes come back empty.</summary>
    public static ProgressBundle Export()
    {
        var bundle = new ProgressBundle
        {
            ExportedAt = DateTime.Now,
            AppVersion = typeof(ProgressBundleService).Assembly.GetName().Version?.ToString() ?? "",
        };
        foreach (var mode in QuestModes.All)
        {
            var path = AppPaths.QuestProgressFile(mode);
            var file = new QuestProgressFile();
            try
            {
                if (File.Exists(path))
                {
                    var loaded = JsonSerializer.Deserialize(File.ReadAllText(path),
                        AppJsonContext.Default.QuestProgressFile);
                    if (loaded is not null) file = loaded;
                }
            }
            catch (Exception ex)
            {
                AppPaths.LogCrash(ex);
            }
            bundle.Modes[mode] = file;
        }
        return bundle;
    }

    public static string Serialize(ProgressBundle bundle) =>
        JsonSerializer.Serialize(bundle, AppJsonContext.Default.ProgressBundle);

    /// <summary>
    /// Parse a bundle without touching the saved progress, so the caller can
    /// confirm with the user first. Throws with a readable reason when the file
    /// is not one of ours.
    /// </summary>
    public static ProgressBundle Parse(string json)
    {
        ProgressBundle? bundle;
        try
        {
            bundle = JsonSerializer.Deserialize(json, AppJsonContext.Default.ProgressBundle);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("不是有效的进度文件（JSON 解析失败）", ex);
        }
        if (bundle is null) throw new InvalidDataException("进度文件为空");
        if (!string.Equals(bundle.Format, ProgressBundleFormat.Current, StringComparison.Ordinal))
            throw new InvalidDataException($"进度文件格式不支持：{bundle.Format}");
        if (bundle.Modes.Count == 0) throw new InvalidDataException("进度文件里没有任何模式的数据");
        foreach (var mode in bundle.Modes.Keys)
        {
            if (QuestModes.Normalize(mode) != mode || !QuestModes.All.Contains(mode))
                throw new InvalidDataException($"进度文件包含未知模式：{mode}");
        }
        return bundle;
    }

    /// <summary>Human summary of a parsed bundle, for the confirmation prompt.</summary>
    public static string Describe(ProgressBundle bundle)
    {
        var parts = new List<string>();
        foreach (var mode in QuestModes.All)
        {
            if (!bundle.Modes.TryGetValue(mode, out var file)) continue;
            parts.Add($"{QuestModes.Label(mode)} {file.Completed.Count(kv => kv.Value)} 已完成 / {file.Tracked.Count} 追踪");
        }
        return string.Join("，", parts);
    }

    /// <summary>
    /// Write every mode's file. Each file is written atomically from a full
    /// in-memory copy, so a failure part-way leaves some modes updated and some
    /// not — the caller is expected to have taken a backup first.
    /// </summary>
    public static void Import(ProgressBundle bundle)
    {
        foreach (var mode in QuestModes.All)
        {
            if (!bundle.Modes.TryGetValue(mode, out var file)) continue;
            var data = new QuestProgressFile
            {
                Completed = new Dictionary<string, bool>(file.Completed),
                Tracked = file.Tracked.ToList(),
                StoryDone = file.StoryDone.ToList(),
                StoryObjectiveDone = file.StoryObjectiveDone.ToList(),
            };
            AppPaths.WriteAllTextAtomic(AppPaths.QuestProgressFile(mode),
                JsonSerializer.Serialize(data, AppJsonContext.Default.QuestProgressFile));
        }
    }

    /// <summary>Copy the current progress files aside before an import overwrites them.</summary>
    public static string Backup()
    {
        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
        var dir = Path.Combine(AppPaths.DataDir, "progress-backup-" + stamp);
        Directory.CreateDirectory(dir);
        foreach (var mode in QuestModes.All)
        {
            var path = AppPaths.QuestProgressFile(mode);
            if (File.Exists(path)) File.Copy(path, Path.Combine(dir, Path.GetFileName(path)), true);
        }
        return dir;
    }
}
