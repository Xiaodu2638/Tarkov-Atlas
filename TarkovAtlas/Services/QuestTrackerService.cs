using TarkovAtlas.Models;

namespace TarkovAtlas.Services;

/// <summary>Outcome of one deterministic prerequisite auto-completion pass.</summary>
public sealed class AutoCompleteResult
{
    /// <summary>Ids newly marked completed, in the order they were chosen.</summary>
    public List<string> Fill { get; } = new();
    /// <summary>Prerequisite slots that stayed missing even after filling what could be filled.</summary>
    public int Unmet { get; set; }
}

/// <summary>Pure rules for the task board. No file or UI access lives here.</summary>
public static class QuestTrackerService
{
    /// <summary>
    /// Fill complete-gated prerequisites after the player manually completes
    /// <paramref name="targetId"/>. Accept-gated links are informational only.
    /// Only ids inside <paramref name="scopeIds"/> may be added; already
    /// completed ids and the target itself never appear in <see cref="AutoCompleteResult.Fill"/>.
    /// </summary>
    public static AutoCompleteResult AutoComplete(
        string targetId, IEnumerable<string> scopeIds, IEnumerable<string> completedIds,
        IEnumerable<string> inProgressIds,
        IReadOnlyDictionary<string, QuestTrackerEntry>? entries = null)
    {
        var result = new AutoCompleteResult();
        if (entries is null || !entries.TryGetValue(targetId, out var targetEntry)) return result;
        var scope = new HashSet<string>(scopeIds, StringComparer.OrdinalIgnoreCase);
        var completed = new HashSet<string>(completedIds.Where(id => id is not null), StringComparer.OrdinalIgnoreCase);
        var inProgress = new HashSet<string>(inProgressIds.Where(id => id is not null), StringComparer.OrdinalIgnoreCase);
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Fill(string id)
        {
            if (id.Length == 0 || !completed.Add(id)) return;
            inProgress.Remove(id);
            result.Fill.Add(id);
            Process(id);
        }

        void Process(string id)
        {
            if (!visited.Add(id) || !entries.TryGetValue(id, out var entry) || entry is null) return;
            foreach (var group in entry.Prerequisites ?? new())
            {
                if (group.Kind != "complete" || (group.Tasks?.Count ?? 0) == 0) continue;
                var groupTasks = group.Tasks ?? new();
                var need = Math.Clamp(group.Need, 1, groupTasks.Count);
                var have = groupTasks.Count(completed.Contains);
                if (have >= need) continue;
                var targetFaction = QuestFactions.Normalize(entry.Faction);
                var candidates = new List<(string Id, int Index)>();
                for (var i = 0; i < groupTasks.Count; i++)
                {
                    var candidate = groupTasks[i];
                    if (string.IsNullOrEmpty(candidate) || completed.Contains(candidate) || !scope.Contains(candidate)) continue;
                    var candidateFaction = QuestFactions.Normalize(entries.TryGetValue(candidate, out var ce) ? ce.Faction : "");
                    // A BEAR-only task must never pull in USEC-only work (or vice versa).
                    if (targetFaction.Length > 0 && candidateFaction.Length > 0 && targetFaction != candidateFaction) continue;
                    candidates.Add((candidate, i));
                }
                // In-progress first, then known same-faction / neutral, then tasks
                // whose faction is unknown; original group order breaks every tie.
                var ordered = candidates
                    .OrderBy(c => inProgress.Contains(c.Id) ? 0 : 1)
                    .ThenBy(c =>
                    {
                        var cf = QuestFactions.Normalize(entries.TryGetValue(c.Id, out var e) ? e.Faction : "");
                        return targetFaction.Length > 0 && cf.Length == 0 ? 1 : 0;
                    })
                    .ThenBy(c => c.Index);
                foreach (var (candidate, _) in ordered.Take(need - have)) Fill(candidate);
                var now = groupTasks.Distinct(StringComparer.OrdinalIgnoreCase).Count(completed.Contains);
                if (now < need) result.Unmet += need - now;
            }
        }

        // The caller has already marked the target complete; recurse into its
        // prerequisites without reporting the target itself as auto-filled.
        Process(targetId);
        return result;
    }
}
