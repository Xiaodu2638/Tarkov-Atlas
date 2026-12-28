namespace TarkovAtlas.Models;

/// <summary>Offline quest-board snapshot built from eftarkov task pages and task-tree.</summary>
public sealed class QuestTrackerDatabase
{
    public string GeneratedAt { get; set; } = "";
    public string Source { get; set; } = "";
    public Dictionary<string, QuestTrackerEntry> Tasks { get; set; } = new();
}

public sealed class QuestTrackerEntry
{
    public string Tier { get; set; } = "unknown";
    public string Faction { get; set; } = "";
    public List<TrackerPrereqGroup> Prerequisites { get; set; } = new();
}

public sealed class TrackerPrereqGroup
{
    public string Kind { get; set; } = "complete";
    public int Need { get; set; } = 1;
    public List<string> Tasks { get; set; } = new();
}
