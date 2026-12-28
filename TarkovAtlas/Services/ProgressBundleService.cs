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
            parts.Add($"{QuestModes.Label(mode)} {file.Completed.Count(kv => kv.Value)} 已完成 / {file.InProgress?.Count ?? 0} 进行中");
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
                Completed = new Dictionary<string, bool>(file.Completed ?? new()),
                InProgress = (file.InProgress ?? new()).ToList(),
                StoryDone = (file.StoryDone ?? new()).ToList(),
                StoryObjectiveDone = (file.StoryObjectiveDone ?? new()).ToList(),
                StoryChoices = new Dictionary<string, string>(file.StoryChoices ?? new()),
            };
            // Older bundles carried a separate "tracked on map" list. Importing
            // keeps old map pins working by treating tracked, unfinished tasks
            // as in-progress - the state that now owns the map markers.
            foreach (var id in file.Tracked ?? new())
            {
                var done = data.Completed.TryGetValue(id, out var flag) && flag;
                if (!done && !data.InProgress.Contains(id, StringComparer.OrdinalIgnoreCase))
                    data.InProgress.Add(id);
            }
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

    public static QuestProgressFile EmptyProgress() => new();

    private static QuestProgressFile? ReadMode(string mode)
    {
        try
        {
            var path = AppPaths.QuestProgressFile(mode);
            return File.Exists(path)
                ? JsonSerializer.Deserialize(File.ReadAllText(path), AppJsonContext.Default.QuestProgressFile)
                : new QuestProgressFile();
        }
        catch (Exception ex)
        {
            AppPaths.LogCrash(ex);
            return null;
        }
    }

    private static string Summarize(string mode, QuestProgressFile file) =>
        $"{QuestModes.Label(mode)}：已完成 {file.Completed?.Count(kv => kv.Value) ?? 0} · 进行中 {file.InProgress?.Count ?? 0} · 剧情 {file.StoryDone?.Count ?? 0} 章";

    /// <summary>Human-readable counts currently stored for one mode (for confirmation prompts).</summary>
    public static string DescribeMode(string mode)
    {
        if (!QuestModes.All.Contains(mode, StringComparer.Ordinal))
            throw new ArgumentException("未知模式：" + mode, nameof(mode));
        var file = ReadMode(mode);
        return file is null ? QuestModes.Label(mode) + "：进度文件无法读取，仍可备份后重置" : Summarize(mode, file);
    }

    /// <summary>
    /// Reset one mode only. The old file is copied aside first; the target is
    /// overwritten with an empty progress document (never deleted) so a missing
    /// PVP file cannot reseed itself from the legacy pre-mode checklist. Other
    /// modes, settings and the legacy file are left untouched.
    /// </summary>
    public static (string BackupDir, string Summary) ResetMode(string mode)
    {
        if (!QuestModes.All.Contains(mode, StringComparer.Ordinal))
            throw new ArgumentException("未知模式：" + mode, nameof(mode));
        var path = AppPaths.QuestProgressFile(mode);
        var summary = QuestModes.Label(mode) + "：已完成 0 · 进行中 0 · 剧情 0 章";
        var backupDir = "";
        if (File.Exists(path))
        {
            var old = ReadMode(mode);
            if (old is not null) summary = Summarize(mode, old);
            backupDir = Path.Combine(AppPaths.DataDir, "progress-backup-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"));
            Directory.CreateDirectory(backupDir);
            File.Copy(path, Path.Combine(backupDir, Path.GetFileName(path)), overwrite: true);
        }
        AppPaths.WriteAllTextAtomic(path,
            JsonSerializer.Serialize(new QuestProgressFile(), AppJsonContext.Default.QuestProgressFile));
        return (backupDir, summary);
    }
}
