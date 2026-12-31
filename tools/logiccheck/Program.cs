using System.Text.Json;
using TarkovAtlas;
using TarkovAtlas.Models;
using TarkovAtlas.Services;

// Logic-level checks for the quest scoping rules and marker generation that the
// UI depends on. Runs headless: no window is created.
internal static class LogicChecks
{
    private static int _failures;

    public static int Main()
    {
        var assets = Path.Combine(AppContext.BaseDirectory, "Assets");
        // Keep progress/settings reads out of the host profile.
        Environment.SetEnvironmentVariable("TARKOVATLAS_DATA_DIR",
            Path.Combine(AppContext.BaseDirectory, "data"));
        var manifest = JsonSerializer.Deserialize(
            File.ReadAllText(Path.Combine(assets, "maps", "mapdata.json")),
            AppJsonContext.Default.MapManifest)!;
        var db = JsonSerializer.Deserialize(
            File.ReadAllText(Path.Combine(assets, "quests.json")),
            AppJsonContext.Default.QuestDatabase)!;

        var maps = manifest.Maps.ToDictionary(m => m.Key, StringComparer.OrdinalIgnoreCase);
        var traders = manifest.Traders.ToDictionary(t => t.Id, StringComparer.OrdinalIgnoreCase);

        // End of the Line was added mid-2026 alongside its own API record.
        // Guard that the new map is a real playable entry, not just a catalog
        // label: six decks, real extracts/transit, boss positions and a quest.
        if (maps.TryGetValue("end-of-the-line", out var eol))
        {
            Check("end-of-the-line localised", eol.Name == "末路" && eol.NameEn == "End of the Line");
            Check("end-of-the-line portal data",
                eol.Extracts.Count == 2 && eol.Transits.Count == 1
                && eol.Transits[0].Dest == "woods",
                $"{eol.Extracts.Count} exits, {eol.Transits.Count} transit");
            var pov = eol.Bosses.FirstOrDefault(b => b.Mob == "bossPovadyr");
            var guard = eol.Bosses.FirstOrDefault(b => b.Mob == "followerPovadyr");
            Check("end-of-the-line Povodyr and escort positions",
                pov is not null && guard is not null
                && pov.Points.Count == 4 && guard.Points.Count > 20
                && File.Exists(Path.Combine(assets, "bosses", pov.AvatarSlug + ".png"))
                && File.Exists(Path.Combine(assets, "bosses", guard.AvatarSlug + ".png")),
                $"{pov?.Points.Count ?? 0} boss points, {guard?.Points.Count ?? 0} guard points");
            var eolTasks = db.Quests.Where(q => q.AppliesTo("end-of-the-line")).ToList();
            Check("end-of-the-line has task coverage",
                eolTasks.Count >= 6 && eolTasks.Count(q => q.ObjectivesFor("end-of-the-line").Any()) >= 3,
                $"{eolTasks.Count} offered / {eolTasks.Count(q => q.ObjectivesFor("end-of-the-line").Any())} located");
            var smarter = db.Quests.FirstOrDefault(q => q.Id == "675c1cf4a757ddd00404f0a3");
            Check("new API task zone mapped to end-of-the-line",
                smarter is not null && smarter.Maps.Contains("end-of-the-line")
                && smarter.ObjectivesFor("end-of-the-line").Any(o =>
                    o.Zones.Any(z => Math.Abs(z.X - 7.13) < 0.01 && Math.Abs(z.Z - 18.31) < 0.01)),
                smarter?.Name ?? "<missing>");
        }
        else
        {
            Check("end-of-the-line entry missing", false);
        }

        // 1. Every task that claims a map must exist in the manifest.
        var unknownMaps = db.Quests.SelectMany(q => q.Maps)
            .Where(k => !maps.ContainsKey(k)).Distinct().ToList();
        Check("task map keys resolve", unknownMaps.Count == 0, string.Join(",", unknownMaps));

        // 2. Scoping: a task with zones on customs must be offered on customs, and
        //    the list must stay meaningfully smaller than the whole database.
        foreach (var key in new[] { "customs", "factory", "woods", "interchange", "reserve", "streets-of-tarkov" })
        {
            var offered = db.Quests.Count(q => q.AppliesTo(key));
            var withZones = db.Quests.Count(q => q.ObjectivesFor(key).Any());
            Check($"tasks offered on {key}", offered > 10 && offered < db.Quests.Count / 2,
                $"{offered}/{db.Quests.Count}");
            Check($"tasks with zones on {key}", withZones > 3, withZones.ToString());
            // A task may list a map without typed-out zones (e.g. only a "kill in
            // this area" note), so offered >= withZones; the gap must stay small.
            Check($"offered covers zones {key}", offered >= withZones, $"{offered} >= {withZones}");
            // maps[] also carries the eftarkov "任务地图" chips (kill-anywhere
            // style tasks list their eligible maps without typed-out zones), so
            // offered legitimately exceeds withZones. What must never happen is
            // one map claiming a large share of the whole DB (the scoping bug
            // this guard exists for).
            Check($"offered not inflated {key}", offered * 3 <= db.Quests.Count, $"{offered}/{db.Quests.Count}");
        }

        // 3. Objectives for a map must actually be located on that map.
        var wrongZone = 0;
        foreach (var q in db.Quests)
        {
            foreach (var mapKey in q.Maps)
            {
                foreach (var o in q.ObjectivesFor(mapKey))
                {
                    if (o.Zones.Any(z => string.Equals(z.Map, mapKey, StringComparison.OrdinalIgnoreCase))) continue;
                    wrongZone++;
                }
            }
        }
        Check("ObjectivesFor stays on its map", wrongZone == 0, wrongZone.ToString());

        // 4. Every coordinate zone map must be declared in Maps (the reverse is
        //    fine: chip-only entries carry no zones by design).
        var badZoneScope = db.Quests.Count(q => q.ZoneMaps.Any(m =>
            !q.Maps.Any(x => string.Equals(x, m, StringComparison.OrdinalIgnoreCase))));
        Check("zone maps stay inside Maps", badZoneScope == 0, badZoneScope.ToString());
        var multi = db.Quests.Where(q => q.IsMultiMap).ToList();
        var zonedMulti = multi.Count(q => q.ZoneMaps.Count() > 1);
        Check("true multi-zone tasks exist", zonedMulti > 10, $"{zonedMulti}/{multi.Count}");

        // 5. Markers: tracked tasks on customs must produce markers inside the map
        //    and each marker must resolve to a bundled trader avatar.
        var customs = maps["customs"];
        var tracked = db.Quests.Where(q => q.AppliesTo("customs") && q.ObjectivesFor("customs").Any())
            .Take(25).ToList();
        var markerCount = 0;
        var missingAvatar = new List<string>();
        foreach (var q in tracked)
        {
            if (!traders.TryGetValue(q.Trader, out var trader)) continue;
            var avatar = Path.Combine(assets, "traders", trader.Slug + ".png");
            if (!File.Exists(avatar)) missingAvatar.Add(trader.Slug);
            foreach (var o in q.ObjectivesFor("customs"))
            {
                foreach (var z in o.Zones.Where(z => z.Map == "customs"))
                {
                    markerCount++;
                    if (!customs.Contains(z.X, z.Z, 200))
                        Check("quest marker inside map", false, $"{q.Name} @ {z.X:0},{z.Z:0}");
                }
            }
        }
        Check("markers generated for tracked tasks", markerCount > 10, markerCount.ToString());
        Check("markers have trader avatars", missingAvatar.Count == 0, string.Join(",", missingAvatar.Distinct()));

        // 5b. Coordinate-scoped guide pages: a marker click must open only the
        //     pictures owned by that location card, so the zone list has to
        //     survive into the marker and the service has to honour it.
        var guides = new LocalGuideService();
        // Pick a quest whose card genuinely owns a SUBSET of its gallery - that
        // is the case the feature exists for. Many cards own every page, which
        // proves nothing about filtering.
        (Quest Quest, ObjectiveZone Zone)? scoped = null;
        foreach (var q in db.Quests.Where(q => QuestModes.Matches(q, QuestModes.Pvp)))
        {
            if (!guides.HasLocalImages(q.Id)) continue;
            var total = guides.GetLocalImages(q.Id).Count;
            var hit = q.Objectives.SelectMany(o => o.Zones)
                .FirstOrDefault(z => z.GuidePages.Count > 0 && z.GuidePages.Count < total);
            if (hit is null) continue;
            scoped = (q, hit);
            break;
        }
        Check("a quest carries coordinate guide pages", scoped is not null);

        if (scoped is { } pick)
        {
            var (scopedQuest, zone) = pick;
            var subset = guides.GetLocalImages(scopedQuest.Id, zone.GuidePages);
            var whole = guides.GetLocalImages(scopedQuest.Id);
            Check("guide page filter narrows the gallery",
                subset.Count == zone.GuidePages.Count && subset.Count < whole.Count,
                $"{subset.Count} of {whole.Count} for {scopedQuest.Name}");
            // The store names files by content hash, so page numbers no longer
            // survive in the path. The invariant that matters is still order:
            // the filtered list must be a subsequence of the full gallery.
            Check("guide page filter keeps page order",
                subset.SequenceEqual(whole.Where(subset.Contains)));
            Check("empty filter returns the whole gallery",
                guides.GetLocalImages(scopedQuest.Id, Array.Empty<int>()).Count == whole.Count);

            // Marker generation must copy the zone's pages, not drop them: the
            // click handler reads QuestMarker.GuidePages.
            var markerService = new QuestService();
            markerService.Load();
            markerService.SetTrackerState(scopedQuest.Id, QuestState.InProgress);
            try
            {
                var markers = markerService.BuildMarkers(zone.Map)
                    .Where(m => m.QuestId == scopedQuest.Id).ToList();
                var withPages = markers.Where(m => m.GuidePages.Count > 0).ToList();
                Check("markers carry their zone guide pages", withPages.Count > 0,
                    $"{withPages.Count}/{markers.Count} on {zone.Map}");
                var zoning = scopedQuest.Objectives.SelectMany(o => o.Zones)
                    .Where(z => z.Map == zone.Map).ToList();
                Check("marker pages match their coordinate",
                    withPages.All(m => zoning.Any(z =>
                        Math.Abs(z.X - m.X) < 1e-6 && Math.Abs(z.Z - m.Z) < 1e-6
                        && z.GuidePages.SequenceEqual(m.GuidePages))));
            }
            finally
            {
                markerService.SetTrackerState(scopedQuest.Id, QuestState.NotStarted);
            }
        }

        // 6. Search should be able to reach tasks from other maps.
        var searchable = db.Quests.Count(q => q.Name.Length > 1);
        Check("all tasks searchable", searchable == db.Quests.Count, searchable.ToString());

        // 5c. Kill-area objectives: a "kill N in this polygon" objective has a
        //     four-corner outline and one anchor point. That anchor is not a
        //     destination, so it must never be drawn as a pin nor jumped to as
        //     a point. Markers still come from the other (point) objectives of
        //     the same task, and tasks whose only zoned objectives are kill
        //     areas contribute no marker at all.
        var areaQuest = db.Quests.FirstOrDefault(q =>
            q.Objectives.Any(o => o.IsKillArea && o.Zones.Count > 0));
        Check("kill-area objectives are typed", areaQuest is not null);
        if (areaQuest is not null)
        {
            Check("kill-area objective is flagged",
                areaQuest.Objectives.Any(o => string.Equals(o.Type, "shoot", StringComparison.OrdinalIgnoreCase) && o.IsKillArea));
            Check("kill-area task still exposes its map",
                areaQuest.Maps.Count > 0 && areaQuest.ZoneMaps.Any());
            var markerService = new QuestService();
            markerService.Load();
            markerService.SetTrackerState(areaQuest.Id, QuestState.InProgress);
            try
            {
                foreach (var mapKey in areaQuest.ZoneMaps)
                    Check($"no point marker for kill area on {mapKey}",
                        markerService.BuildMarkers(mapKey).All(m => m.QuestId != areaQuest.Id),
                        mapKey);
                Check("kill-area task has no point zones to jump to",
                    !areaQuest.PointZonesFor(areaQuest.ZoneMaps.First()).Any());
            }
            finally
            {
                markerService.SetTrackerState(areaQuest.Id, QuestState.NotStarted);
            }
        }

        // A mixed task (points + one kill area) must keep its point markers
        // and only lose the kill-area anchor.
        var mixedQuest = db.Quests.FirstOrDefault(q =>
            q.Objectives.Any(o => o.IsKillArea && o.Zones.Count > 0)
            && q.Objectives.Any(o => !o.IsKillArea && o.Zones.Count > 0));
        Check("mixed kill-area tasks exist", mixedQuest is not null);
        if (mixedQuest is not null)
        {
            var pointTotal = mixedQuest.Objectives
                .Where(o => !o.IsKillArea).Sum(o => o.Zones.Count);
            Check("kill-area anchors are excluded from point zones",
                mixedQuest.Objectives.Sum(o => o.Zones.Count) > pointTotal
                && mixedQuest.Objectives.Where(o => o.IsKillArea).All(o => o.Zones.Count > 0)
                && mixedQuest.PointZonesFor(mixedQuest.ZoneMaps.First()).Count() <= pointTotal);
            var killZones = mixedQuest.Objectives.Where(o => o.IsKillArea)
                .SelectMany(o => o.Zones).ToList();
            var pointZones = mixedQuest.Objectives.Where(o => !o.IsKillArea)
                .SelectMany(o => o.Zones).ToList();
            Check("point zone helper excludes kill-area anchors",
                pointZones.Count > 0
                && killZones.All(k => !pointZones.Any(p =>
                    string.Equals(p.Map, k.Map, StringComparison.OrdinalIgnoreCase)
                    && Math.Abs(p.X - k.X) < 1e-6 && Math.Abs(p.Z - k.Z) < 1e-6)));
        }

        // 10. "Anywhere" tasks (no map coordinates) must stay reachable on every
        //     map but sort behind the map-specific ones.
        var anywhere = db.Quests.Where(q => q.IsAnyLocation).ToList();
        Check("any-location tasks exist", anywhere.Count > 50, anywhere.Count.ToString());
        Check("any-location tasks carry no maps", anywhere.All(q => q.Maps.Count == 0));

        var customsSpecific = db.Quests.Count(q => !q.IsAnyLocation && q.AppliesTo("customs"));
        Check("customs has map-specific tasks", customsSpecific > 10, customsSpecific.ToString());

        // The anywhere bucket must be a strict subset of the database, and none
        // of them may claim a concrete map.
        Check("anywhere tasks are a subset", anywhere.Count < db.Quests.Count,
            $"{anywhere.Count}/{db.Quests.Count}");

        // Sorting: anywhere tasks must never precede map-specific tasks in the
        // ordered list that Apply() produces.
        var ordered = db.Quests
            .OrderBy(q => q.IsAnyLocation)
            .ToList();
        var firstAnywhere = ordered.FindIndex(q => q.IsAnyLocation);
        if (firstAnywhere >= 0)
        {
            var tail = ordered.Skip(firstAnywhere).ToList();
            Check("anywhere tasks sort last", tail.All(q => q.IsAnyLocation),
                $"{tail.Count(q => !q.IsAnyLocation)} misplaced");
        }

        // 7. Extract filters behave as documented.
        var c = maps["customs"];
        var pmcOnly = c.Extracts.Where(e => e.Faction is "pmc" or "shared").Count();
        var scavOnly = c.Extracts.Where(e => e.Faction is "scav" or "shared").Count();
        var sharedOnly = c.Extracts.Count(e => e.Faction is "shared");
        Check("pmc filter non-empty", pmcOnly > 0, pmcOnly.ToString());
        Check("scav filter non-empty", scavOnly > 0, scavOnly.ToString());
        Check("shared subset of both", sharedOnly <= Math.Min(pmcOnly, scavOnly),
            $"{sharedOnly} <= min({pmcOnly},{scavOnly})");

        // 8. Boss spawn points must be inside the map.
        var badBoss = 0;
        foreach (var m in manifest.Maps)
        {
            foreach (var b in m.Bosses)
            {
                foreach (var p in b.Points)
                {
                    if (!m.Contains(p.X, p.Z, 100)) badBoss++;
                }
            }
        }
        Check("boss spawns inside maps", badBoss == 0, badBoss.ToString());

        // 9. Screenshot heading math: forward vector must be unit length.
        foreach (var (qx, qy, qz, qw) in new[]
                 {
                     (0.0, 0.0, 0.0, 1.0),          // identity
                     (-0.03307, -0.13322, 0.00384, -0.99053), // real capture
                     (0.0, 0.7071, 0.0, 0.7071),    // 90 deg yaw
                 })
        {
            var len = Math.Sqrt(qx * qx + qy * qy + qz * qz + qw * qw);
            var nx = qx / len; var ny = qy / len; var nz = qz / len; var nw = qw / len;
            var fx = 2 * (nx * nz + nw * ny);
            var fz = 1 - 2 * (nx * nx + ny * ny);
            var mag = Math.Sqrt(fx * fx + fz * fz);
            Check("heading forward vector sane", mag is > 0.2 and < 1.6, mag.ToString("0.000"));
        }

        // 11. Story chapters: loaded through the source-generated context, ids
        //     unique, every listed map resolvable, objective counts consistent.
        var storyPath = Path.Combine(assets, "story.json");
        Check("story.json exists", File.Exists(storyPath));
        if (File.Exists(storyPath))
        {
            var story = JsonSerializer.Deserialize(File.ReadAllText(storyPath),
                AppJsonContext.Default.StoryDatabase)!;
            var chapters = story.Chapters;
            Check("story chapters loaded", chapters.Count > 0, chapters.Count.ToString());
            Check("story ids unique",
                chapters.Select(c => c.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count() == chapters.Count);
            Check("story ids non-empty", chapters.All(c => !string.IsNullOrWhiteSpace(c.Id)));
            Check("story titles resolve", chapters.All(c => !string.IsNullOrWhiteSpace(c.Title)));
            var badStoryMaps = chapters.SelectMany(c => c.Maps)
                .Where(k => !maps.ContainsKey(k)).Distinct().ToList();
            Check("story map keys resolve", badStoryMaps.Count == 0, string.Join(",", badStoryMaps));
            Check("story chapters have objectives", chapters.All(c => c.Objectives.Count > 0));
            Check("story objective counts match",
                chapters.All(c => c.ObjectiveCount == c.Objectives.Count),
                chapters.Count(c => c.ObjectiveCount != c.Objectives.Count).ToString());
            Check("story rows build in order",
                chapters.OrderBy(c => c.Order).Select(c => c.Id)
                    .SequenceEqual(chapters.Select(c => c.Id)));

            // The tab-data wrapper must mirror the chapter it was built from.
            var rows = new List<StoryRow>();
            for (var i = 0; i < chapters.Count; i++)
                rows.Add(new StoryRow(chapters[i], i, i % 2 == 0));
            Check("story rows carry index", rows.All(r => r.Index >= 0 && r.Index < chapters.Count));
            Check("story rows carry objectives", rows.All(r => r.Objectives.Count == r.Chapter.Objectives.Count));
            Check("story rows keep tick state", rows.Where((_, i) => i % 2 == 0).All(r => r.IsDone));
        }

        // 12. Progress file: legacy files (no storyDone) must still load, and a
        //     save/load roundtrip must preserve both task and story state.
        const string legacy = "{\"completed\":{\"q1\":true},\"tracked\":[\"q1\"]}";
        var legacyFile = JsonSerializer.Deserialize(legacy, AppJsonContext.Default.QuestProgressFile)!;
        Check("legacy progress loads", legacyFile.Completed.Count == 1 && legacyFile.Tracked.Count == 1);
        Check("legacy progress has no story state", legacyFile.StoryDone.Count == 0);
        Check("legacy progress has no story objective state", legacyFile.StoryObjectiveDone.Count == 0);

        var roundtrip = new QuestProgressFile
        {
            Completed = new Dictionary<string, bool> { ["q1"] = true, ["q2"] = false },
            InProgress = new List<string> { "q2" },
            StoryDone = new List<string> { "story-accidental-witness", "story-batya" },
            StoryObjectiveDone = new List<string> { "6ab719d971b30671e7b58701", "6ab719d9870f6e5e987e3804" },
        };
        var json = JsonSerializer.Serialize(roundtrip, AppJsonContext.Default.QuestProgressFile);
        Check("progress json carries storyDone", json.Contains("\"storyDone\"", StringComparison.Ordinal));
        Check("saved progress has no separate tracked list", !json.Contains("\"tracked\"", StringComparison.Ordinal));
        var back = JsonSerializer.Deserialize(json, AppJsonContext.Default.QuestProgressFile)!;
        Check("progress roundtrip tasks", back.Completed.Count == 2 && back.InProgress.SequenceEqual(roundtrip.InProgress));
        Check("progress roundtrip story", back.StoryDone.OrderBy(x => x).SequenceEqual(roundtrip.StoryDone.OrderBy(x => x)));
        Check("progress roundtrip story objectives",
            back.StoryObjectiveDone.OrderBy(x => x).SequenceEqual(roundtrip.StoryObjectiveDone.OrderBy(x => x)));

        // 13. Hazard sizing: generic zones that cover a large part of a map are
        //     area-level triggers (drawn as one marker), while genuinely small
        //     patches - and every minefield/sniper - keep their polygon.
        var lab = maps["the-labyrinth"];
        var bigBox = new HazardZone
        {
            Type = "hazard",
            Points = new List<GameMarker>
            {
                new() { X = -10, Z = -10 }, new() { X = 10, Z = -10 },
                new() { X = 10, Z = 10 }, new() { X = -10, Z = 10 },
            },
        };
        Check("hazard shoelace area", Math.Abs(HazardRules.Area(bigBox.Points) - 400) < 1e-6,
            HazardRules.Area(bigBox.Points).ToString("0"));
        Check("map bounds area resolves", HazardRules.Area(lab) > 0, HazardRules.Area(lab).ToString("0"));
        Check("big generic hazard is area-level", HazardRules.IsAreaLevel(bigBox, lab));
        Check("big minefield stays an area", !HazardRules.IsAreaLevel(
            new HazardZone { Type = "minefield", Points = bigBox.Points }, lab));
        Check("small hazard stays an area", !HazardRules.IsAreaLevel(new HazardZone
        {
            Type = "hazard",
            Points = new List<GameMarker>
            {
                new() { X = 0, Z = 0 }, new() { X = 2, Z = 0 },
                new() { X = 2, Z = 2 }, new() { X = 0, Z = 2 },
            },
        }, lab));

        // 14. Live service resolution: the sidebar and markers must never print a
        //     raw 24-hex trader id, must keep the trader's English nickname, and
        //     story jumps must only point at maps that exist.
        //     Default mode is PVP, so TotalCount counts PVP-tagged tasks only.
        var service = new QuestService();
        service.Load();
        Check("service loads every PVP task",
            service.TotalCount == db.Quests.Count(q => QuestModes.Matches(q, QuestModes.Pvp)),
            $"{service.TotalCount}/{db.Quests.Count}");

        var badDisplay = service.Quests
            .Where(q => string.IsNullOrWhiteSpace(q.TraderDisplay) || TraderInfo.IsRawId(q.TraderDisplay))
            .Select(q => q.Trader)
            .Distinct()
            .ToList();
        Check("trader display resolved", badDisplay.Count == 0, string.Join(",", badDisplay));

        var badSlug = service.Quests
            .Where(q => string.IsNullOrWhiteSpace(q.TraderSlug) || TraderInfo.IsRawId(q.TraderSlug))
            .Select(q => q.Trader)
            .Distinct()
            .ToList();
        Check("trader slug resolved", badSlug.Count == 0, string.Join(",", badSlug));

        // Tasks keep the English original nickname (e.g. "Prapor"), not the
        // Chinese display name used elsewhere.
        var englishNameMismatch = service.Quests
            .Where(q => traders.TryGetValue(q.Trader, out var t) && q.TraderDisplay != t.Name)
            .Select(q => $"{q.TraderDisplay}!={traders[q.Trader].Name}")
            .Take(5)
            .ToList();
        Check("trader display keeps English name", englishNameMismatch.Count == 0,
            string.Join("; ", englishNameMismatch));

        var missingSlugPng = service.Quests
            .Select(q => q.TraderSlug)
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(s => !File.Exists(Path.Combine(assets, "traders", s + ".png")))
            .ToList();
        Check("every task trader has an avatar", missingSlugPng.Count == 0,
            string.Join(",", missingSlugPng));

        // Search must work off the precomputed key: a task found by a Chinese
        // substring and one found by its English name must both surface.
        Check("search key precomputed", service.Quests.All(q => q.SearchKey.Length > 0));
        var probeQuest = service.Quests.First(q => q.Name.Length > 2 && q.NameEn.Length > 2);
        service.SetQuery(probeQuest.Name[..2]);
        service.Apply();
        Check("search finds task by Chinese name",
            service.VisibleQuests.Any(r => r.Quest.Id == probeQuest.Id));
        service.SetQuery(probeQuest.NameEn[..Math.Min(6, probeQuest.NameEn.Length)].ToLowerInvariant());
        service.Apply();
        Check("search finds task by English name",
            service.VisibleQuests.Any(r => r.Quest.Id == probeQuest.Id));
        service.SetQuery("");
        service.Apply();

        // Regression: Chinese titles with " - N" suffixes. Normalize must keep
        // CJK (it used to strip it, leaving only "2" which matched dozens of
        // part-2 tasks or none at all when the dash spacing differed).
        // Pick a task from the ACTIVE mode's roster - a season-only task is
        // filtered out under PVP, and searching would (correctly) find nothing.
        // The English titles use " - " too (e.g. "The Guiding Hand - Blind
        // Ones"), but dropping spaces inside an English sentence joins words
        // and is not a search the UI promises to support. Pick a Chinese
        // spaced title, which is what this regression is about.
        var spaced = service.Quests.FirstOrDefault(q =>
            q.Name.Contains(" - ") && q.Name.Any(ch => ch >= '\u4e00' && ch <= '\u9fff')
            && QuestModes.Matches(q, service.CurrentMode));
        if (spaced is not null)
        {
            var tight = spaced.Name.Replace(" ", "");   // user drops the spaces
            service.SetQuery(tight);
            service.Apply();
            Check("compact Chinese query finds its task",
                service.VisibleQuests.Any(r => r.Quest.Id == spaced.Id), tight);
            Check("compact Chinese query stays specific",
                service.VisibleQuests.Count <= 3, service.VisibleQuests.Count.ToString());
            service.SetQuery("");
            service.Apply();
        }

        // Raid-mode task isolation. The roster is one tagged database:
        //   pvp  = tasks tagged pvp (515)
        //   pvps = tasks tagged season (500) - the site's season roster; it is
        //          NOT pvp ∪ season, because several variants only exist on
        //          one side (Christmas Dinner has a PVP/PVE copy and a season
        //          copy) and ~30 PVP-zone tasks are missing from the season list
        //   pve  = tasks tagged pve (515, ~30 exclusive)
        // The counts only have to be sane (the site decides them), but the
        // relationships must hold, and switching modes must change the roster.
        var allQuests = service.Quests.ToList();
        var pvpN = allQuests.Count(q => QuestModes.Matches(q, QuestModes.Pvp));
        var pvpsN = allQuests.Count(q => QuestModes.Matches(q, QuestModes.Pvps));
        var pveN = allQuests.Count(q => QuestModes.Matches(q, QuestModes.Pve));
        Check("pvp roster is large", pvpN > 400, pvpN.ToString());
        Check("pve roster is large", pveN > 400, pveN.ToString());
        Check("pvps is the season roster", pvpsN == allQuests.Count(q => q.Modes.Contains("season")),
            $"{pvpsN}/{allQuests.Count(q => q.Modes.Contains("season"))}");
        Check("pvps does not inherit pvp-only tasks",
            allQuests.Any(q => q.Modes.Contains("pvp") && !q.Modes.Contains("season")) &&
            allQuests.Where(q => q.Modes.Contains("pvp") && !q.Modes.Contains("season"))
                .All(q => !QuestModes.Matches(q, QuestModes.Pvps)),
            $"{allQuests.Count(q => q.Modes.Contains("pvp") && !q.Modes.Contains("season"))} pvp-only");
        Check("pvp and pve have exclusive tasks",
            allQuests.Any(q => QuestModes.Matches(q, QuestModes.Pvp) && !QuestModes.Matches(q, QuestModes.Pve)) &&
            allQuests.Any(q => QuestModes.Matches(q, QuestModes.Pve) && !QuestModes.Matches(q, QuestModes.Pvp)),
            $"pve-only={allQuests.Count(q => QuestModes.Matches(q, QuestModes.Pve) && !QuestModes.Matches(q, QuestModes.Pvp))}");
        var seasonOnly = allQuests.Where(q => q.Modes.Contains("season") && !q.Modes.Contains("pvp")).ToList();
        Check("season-only tasks exist and stay out of pvp",
            seasonOnly.Count > 0 &&
            seasonOnly.All(q => !QuestModes.Matches(q, QuestModes.Pvp)) &&
            seasonOnly.All(q => QuestModes.Matches(q, QuestModes.Pvps)),
            $"{seasonOnly.Count} season-only");
        // A variant pair (same title, disjoint mode tags) must never share a
        // roster. This is the 圣诞晚餐 bug: PVP S was pvp ∪ season, so the PVP
        // copy and the season copy appeared together in the season roster.
        var leakedVariants = new List<string>();
        var byTitle = allQuests.GroupBy(q => q.NameEn).Where(g => g.Count() > 1);
        foreach (var g in byTitle)
        {
            var list = g.ToList();
            for (var i = 0; i < list.Count; i++)
                for (var j = i + 1; j < list.Count; j++)
                {
                    if (list[i].Modes.SequenceEqual(list[j].Modes)) continue;
                    foreach (var m in QuestModes.All)
                        if (QuestModes.Matches(list[i], m) && QuestModes.Matches(list[j], m))
                            leakedVariants.Add($"{g.Key}@{m}");
                }
        }
        Check("same-title mode variants never share a roster", leakedVariants.Count == 0,
            string.Join(",", leakedVariants.Take(5)));
        var dinnerSeason = allQuests.FirstOrDefault(q =>
            q.NameEn == "Christmas Dinner" && q.Modes.Contains("season"));
        Check("season copy of Christmas Dinner is the only one in pvps",
            dinnerSeason is not null &&
            allQuests.Where(q => q.NameEn == "Christmas Dinner")
                .Count(q => QuestModes.Matches(q, QuestModes.Pvps)) == 1 &&
            allQuests.Where(q => q.NameEn == "Christmas Dinner")
                .Count(q => QuestModes.Matches(q, QuestModes.Pvp)) == 1);
        Check("every task carries mode tags", allQuests.All(q => q.Modes.Count > 0),
            allQuests.Count(q => q.Modes.Count == 0).ToString());

        service.SetMode(QuestModes.Pve);
        Check("switching to pve narrows the roster", service.TotalCount == pveN,
            $"{service.TotalCount}/{pveN}");
        service.SetMode(QuestModes.Pvps);
        Check("switching to pvps shows the season roster", service.TotalCount == pvpsN,
            $"{service.TotalCount}/{pvpsN}");
        service.SetMode(QuestModes.Pvp);
        Check("switching back to pvp restores the roster", service.TotalCount == pvpN,
            $"{service.TotalCount}/{pvpN}");

        // Faction filter. The roster is one tagged database: BEAR and USEC each
        // own a batch of exclusive chains, everything else is neutral and shown
        // to both. An unset faction ("" - fresh install, or any headless caller
        // that never installed one) must NOT filter, which is what keeps the
        // counts above valid.
        Check("no faction installed means no filtering", service.CurrentFaction == "",
            service.CurrentFaction);
        var bearTasks = allQuests.Where(q => q.Faction == QuestFactions.Bear).ToList();
        var usecTasks = allQuests.Where(q => q.Faction == QuestFactions.Usec).ToList();
        Check("faction-tagged tasks exist", bearTasks.Count > 10 && usecTasks.Count > 10,
            $"bear={bearTasks.Count} usec={usecTasks.Count}");
        Check("neutral tasks exist",
            allQuests.Any(q => q.Faction.Length == 0 && QuestModes.Matches(q, QuestModes.Pvp)));

        service.SetFactions(new Dictionary<string, string> { [QuestModes.Pvp] = QuestFactions.Bear });
        Check("installing a faction applies it to the current mode",
            service.CurrentFaction == QuestFactions.Bear, service.CurrentFaction);

        service.SetQuery("");
        service.SetFilter(0);
        service.SetMap(null, false);
        service.Apply();
        var bearIds = service.VisibleQuests.Select(r => r.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Check("bear roster keeps bear-exclusive tasks",
            bearTasks.Where(q => QuestModes.Matches(q, QuestModes.Pvp)).All(q => bearIds.Contains(q.Id)));
        Check("bear roster drops usec-exclusive tasks",
            usecTasks.All(q => !bearIds.Contains(q.Id)),
            usecTasks.Count(q => bearIds.Contains(q.Id)).ToString());
        // Regression: 猎虎行动 (Tigr Safari) is a Peacekeeper USEC-exclusive
        // task, but its faction was read from the stale tarkov.dev snapshot
        // (empty there) and it leaked into the BEAR roster.
        var tigr = allQuests.FirstOrDefault(q => q.NameEn == "Tigr Safari");
        Check("Tigr Safari is in the roster, tagged USEC-only",
            tigr is not null && tigr.Faction == QuestFactions.Usec,
            tigr?.Faction ?? "missing");
        Check("bear roster hides Tigr Safari",
            tigr is not null && !bearIds.Contains(tigr.Id));
        service.SetFactions(new Dictionary<string, string> { [QuestModes.Pvp] = QuestFactions.Usec });
        service.Apply();
        var usecIds = service.VisibleQuests.Select(r => r.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Check("usec roster shows Tigr Safari",
            tigr is not null && usecIds.Contains(tigr.Id));
        service.SetFactions(new Dictionary<string, string> { [QuestModes.Pvp] = QuestFactions.Bear });
        service.Apply();
        bearIds = service.VisibleQuests.Select(r => r.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var neutralVisible = allQuests
            .Where(q => q.Faction.Length == 0 && QuestModes.Matches(q, QuestModes.Pvp))
            .Count(q => bearIds.Contains(q.Id));
        Check("bear roster keeps neutral tasks",
            neutralVisible == allQuests.Count(q => q.Faction.Length == 0 && QuestModes.Matches(q, QuestModes.Pvp)),
            neutralVisible.ToString());
        Check("faction narrows TotalCount by exactly the other side",
            service.TotalCount == pvpN - usecTasks.Count(q => QuestModes.Matches(q, QuestModes.Pvp)),
            $"{service.TotalCount}/{pvpN}");

        // Markers must follow the same scope: pointing a BEAR player at a
        // USEC-only objective is worse than drawing nothing.
        var usecWithMap = usecTasks
            .FirstOrDefault(q => q.Maps.Count > 0 && QuestModes.Matches(q, QuestModes.Pvp));
        if (usecWithMap is not null)
        {
            service.SetTrackerState(usecWithMap.Id, QuestState.InProgress);
            Check("markers hide the other faction's in-progress task",
                service.BuildMarkers(usecWithMap.Maps[0]).Count == 0, usecWithMap.Maps[0]);
            service.SetTrackerState(usecWithMap.Id, QuestState.NotStarted);
        }
        var bearWithZones = bearTasks.FirstOrDefault(q => q.HasAnyZones && QuestModes.Matches(q, QuestModes.Pvp));
        if (bearWithZones is not null)
        {
            service.SetTrackerState(bearWithZones.Id, QuestState.InProgress);
            Check("markers keep this faction's in-progress task",
                service.BuildMarkers(bearWithZones.ZoneMaps.First()).Count > 0, bearWithZones.Name);
            service.SetTrackerState(bearWithZones.Id, QuestState.NotStarted);
        }

        // The faction belongs to the MODE: each mode is a different character,
        // so PVP can be BEAR while PVE is USEC.
        service.SetFactions(new Dictionary<string, string>
        {
            [QuestModes.Pvp] = QuestFactions.Bear,
            [QuestModes.Pve] = QuestFactions.Usec,
        });
        Check("faction follows the mode (pvp)", service.CurrentFaction == QuestFactions.Bear,
            service.CurrentFaction);
        service.SetMode(QuestModes.Pve);
        Check("faction follows the mode (pve)", service.CurrentFaction == QuestFactions.Usec,
            service.CurrentFaction);
        service.SetMode(QuestModes.Pvps);
        Check("unset mode falls back to no filtering", service.CurrentFaction == "",
            service.CurrentFaction);
        service.SetMode(QuestModes.Pvp);
        service.SetFactions(null);
        // Apply() must reflect the restored roster, not just the count.
        service.Apply();
        Check("clearing the faction map restores the full roster",
            service.CurrentFaction == "" && service.TotalCount == pvpN
            && service.VisibleQuests.Count == pvpN,
            $"{service.TotalCount}/{pvpN} shown={service.VisibleQuests.Count}");

        // The completed view is the player's progress log. A finished task on
        // another map must remain findable even with "only current map" on.
        var completedElsewhere = service.Quests.FirstOrDefault(q =>
            q.Maps.Count > 0 && !q.AppliesTo("customs") && service.MatchesScope(q));
        if (completedElsewhere is not null)
        {
            service.SetCompleted(completedElsewhere.Id, true);
            service.SetQuery("");
            service.SetMap("customs", true);
            service.SetFilter(2);
            service.Apply();
            Check("completed view lists a finished task from another map",
                service.VisibleQuests.Any(r => r.Id == completedElsewhere.Id)
                && service.VisibleQuests.All(r => r.IsCompleted),
                completedElsewhere.Name);
            service.SetFilter(0);
            service.Apply();
            Check("all view still honours the current-map filter",
                service.VisibleQuests.All(r => r.Id != completedElsewhere.Id),
                "completed row leaked past map filter");
            service.SetCompleted(completedElsewhere.Id, false);
            service.SetMap(null, false);
        }


        // Progress must be per mode: ticking a task in PVP must not appear in
        // PVE, and each mode writes its own file. Uses a throwaway data dir so
        // the author's real checklist is never touched.
        var probeDir = Path.Combine(Path.GetTempPath(), "atlas-modeprog-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(probeDir);
        var prevDataDir = Environment.GetEnvironmentVariable("TARKOVATLAS_DATA_DIR");
        try
        {
            Environment.SetEnvironmentVariable("TARKOVATLAS_DATA_DIR", probeDir);
            typeof(AppPaths).GetField("_dataDir",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)
                ?.SetValue(null, null);

            var iso = new QuestService();
            iso.SetMode(QuestModes.Pvp);
            iso.Load();
            var target = iso.Quests.First(q => QuestModes.Matches(q, QuestModes.Pvp));
            iso.SetCompleted(target.Id, true);
            iso.FlushProgress();

            var files = Directory.GetFiles(probeDir, "quest-progress-*.json").Select(Path.GetFileName).ToList();
            Check("pvp progress written to its own file",
                files.Any(f => f == "quest-progress-pvp.json"), string.Join(",", files));

            iso.SetMode(QuestModes.Pve);
            Check("pve starts with an empty checklist", iso.CompletedCount == 0,
                iso.CompletedCount.ToString());

            iso.SetMode(QuestModes.Pvp);
            Check("pvp keeps its own tick after a round trip", iso.IsCompleted(target.Id), target.Name);
        }
        finally
        {
            Environment.SetEnvironmentVariable("TARKOVATLAS_DATA_DIR", prevDataDir);
            typeof(AppPaths).GetField("_dataDir",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)
                ?.SetValue(null, null);
            try { Directory.Delete(probeDir, true); } catch { }
        }

        // Legacy migration: the pre-mode quest-progress.json belonged to PVP, so
        // the first PVP load must adopt it (seed quest-progress-pvp.json) and
        // leave PVPS/PVE empty. Players must not lose their checklist when they
        // start the new build.
        var migDir = Path.Combine(Path.GetTempPath(), "atlas-migrate-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(migDir);
        var prevDir2 = Environment.GetEnvironmentVariable("TARKOVATLAS_DATA_DIR");
        try
        {
            Environment.SetEnvironmentVariable("TARKOVATLAS_DATA_DIR", migDir);
            typeof(AppPaths).GetField("_dataDir",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)
                ?.SetValue(null, null);

            var ticked = service.Quests.First(q => QuestModes.Matches(q, QuestModes.Pvp));
            var seed = new QuestProgressFile();
            seed.Completed[ticked.Id] = true;
            File.WriteAllText(Path.Combine(migDir, "quest-progress.json"),
                JsonSerializer.Serialize(seed, AppJsonContext.Default.QuestProgressFile));

            var mig = new QuestService();
            mig.SetMode(QuestModes.Pvp);
            mig.Load();
            Check("legacy progress is adopted by pvp on first run", mig.IsCompleted(ticked.Id), ticked.Name);
            Check("legacy file seeds quest-progress-pvp.json",
                File.Exists(Path.Combine(migDir, "quest-progress-pvp.json")));

            mig.SetMode(QuestModes.Pvps);
            Check("pvps does not inherit legacy progress", mig.CompletedCount == 0,
                mig.CompletedCount.ToString());
            mig.SetMode(QuestModes.Pve);
            Check("pve does not inherit legacy progress", mig.CompletedCount == 0,
                mig.CompletedCount.ToString());
        }
        finally
        {
            Environment.SetEnvironmentVariable("TARKOVATLAS_DATA_DIR", prevDir2);
            typeof(AppPaths).GetField("_dataDir",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)
                ?.SetValue(null, null);
            try { Directory.Delete(migDir, true); } catch { }
        }

        // Raid detection from the game log. 1.3.0.0 moved application logs
        // into per-session directories and dropped the old "Load location"
        // lines; both layouts plus the rcid scene names must still resolve,
        // and lobby/menu scenes must never fire.
        Check("1.3 scene preset line resolves",
            GameLogParsing.RaidLocationId(
                "2026-10-30 17:45:25.889|1.3.0.0.48484|Info|application|scene preset path:maps/factory_day_preset.bundle rcid:factory_day.scenespreset.asset")
            == "factory_day");
        Check("interchange rcid resolves",
            GameLogParsing.RaidLocationId(
                "scene preset path:maps/shopping_mall.bundle rcid:Shopping_Mall.ScenesPreset.asset")
            == "Shopping_Mall");
        Check("transit locations line resolves",
            GameLogParsing.RaidLocationId(
                "2026-10-30 17:45:43.261|1.3.0.0.48484|Info|application|[Transit] Flag:None, RaidId:6ae4674544203dd6df03fbc6, Count:0, Locations:factory4_day -> ")
            == "factory4_day");
        Check("legacy Load location line resolves",
            GameLogParsing.RaidLocationId("2026-01-01 00:00:00.000|Load location: bigmap") == "bigmap");
        Check("non-marker lines are not markers",
            GameLogParsing.RaidLocationId("2026-10-30 17:45:40.193|Info|application|LocationLoaded:9.91 real:15.51 diff:5.6") is null);
        Check("new factory ids map to factory",
            MapRepository.LocationToMap["factory_day"] == "factory" &&
            MapRepository.LocationToMap["shopping_mall"] == "interchange");

        var known = MapRepository.LocationToMap.ContainsKey;
        Check("newest marker wins",
            GameLogParsing.NewestRaidLocation(
                "line1 scene preset path:maps/woods_preset.bundle rcid:woods.x\n" +
                "line2 [Transit] Flag:None, RaidId:abc, Count:0, Locations:bigmap -> \n", known)
            == "bigmap");
        Check("unknown scenes never fire",
            GameLogParsing.NewestRaidLocation(
                "scene preset path:maps/SomeLobby.bundle rcid:SomeLobby.asset\n", known) is null);

        // Log discovery in both directory layouts.
        var logRoot = Path.Combine(AppContext.BaseDirectory, "atlas-logtest-" + Guid.NewGuid().ToString("N"));
        try
        {
            var sess = Directory.CreateDirectory(Path.Combine(logRoot, "log_2026.10.30_17-40-33_1.3.0.0.48484"));
            File.WriteAllText(Path.Combine(sess.FullName, "2026.10.30_17-40-33_1.3.0.0.48484 application_000.log"), "x");
            File.WriteAllText(Path.Combine(sess.FullName, "2026.10.30_17-40-33_1.3.0.0.48484 output_000.log"), "x");
            var found13 = GameLogParsing.FindApplicationLog(logRoot);
            Check("1.3 session dir log found", found13 is not null && found13!.EndsWith("application_000.log"),
                found13 is null ? "null" : Path.GetFileName(found13));

            Directory.Delete(sess.FullName, true);
            File.WriteAllText(Path.Combine(logRoot, "application_2026.10.24.log"), "x");
            var foundLegacy = GameLogParsing.FindApplicationLog(logRoot);
            Check("legacy flat log found", foundLegacy is not null, foundLegacy ?? "null");
        }
        finally
        {
            try { Directory.Delete(logRoot, true); } catch { }
        }

        // Deleting the player's own screenshots must never be a default.
        Check("screenshot deletion is opt-in", !new AppSettings().DeleteScreenshotsAfterScan);

        // Overlay silhouette defaults to the pre-feature square, and an unknown
        // value from a hand-edited settings.json must not silently become round.
        Check("overlay shape defaults to square",
            new AppSettings().OverlayShape == OverlayShapes.Square);
        Check("overlay shape recognizes circle",
            OverlayShapes.IsCircle(OverlayShapes.Circle) && !OverlayShapes.IsCircle(null)
            && !OverlayShapes.IsCircle("round"));
        var shaped = new AppSettings { OverlayShape = "triangle" };
        shaped.Normalize();
        Check("normalize rejects an unknown overlay shape",
            shaped.OverlayShape == OverlayShapes.Square, shaped.OverlayShape);

        // Faction settings: per mode, and a mode that was never asked about must
        // stay absent - the missing key is exactly what makes the one-time picker
        // fire. Normalize must not fill it in.
        var fs = new AppSettings();
        Check("no faction is recorded by default", fs.FactionFor(QuestModes.Pvp) == "");
        fs.SetFactionFor(QuestModes.Pvp, QuestFactions.Usec);
        Check("faction is stored per mode",
            fs.FactionFor(QuestModes.Pvp) == QuestFactions.Usec && fs.FactionFor(QuestModes.Pve) == "");
        Check("faction labels are readable",
            QuestFactions.Label(QuestFactions.Bear) == "BEAR"
            && QuestFactions.Label(QuestFactions.Usec) == "USEC");
        fs.SetFactionFor(QuestModes.Pve, "somehow-both");
        Check("unknown faction value is dropped", fs.FactionFor(QuestModes.Pve) == "");
        fs.QuestFaction["junk-mode"] = QuestFactions.Bear;
        fs.Normalize();
        Check("normalize keeps chosen factions and drops junk modes",
            fs.FactionFor(QuestModes.Pvp) == QuestFactions.Usec
            && fs.QuestFaction.Count == 1
            && !fs.QuestFaction.ContainsKey("junk-mode"),
            string.Join(",", fs.QuestFaction.Keys));
        Check("normalize does not invent a faction for an unasked mode",
            !fs.QuestFaction.ContainsKey(QuestModes.Pvps));

        // The settings dialog edits a clone; cancelling it must not leak a
        // faction edit back into the live settings (MemberwiseClone used to
        // share the dictionary).
        var liveSettings = new AppSettings();
        liveSettings.SetFactionFor(QuestModes.Pvp, QuestFactions.Bear);
        var clonedSettings = liveSettings.Clone();
        clonedSettings.SetFactionFor(QuestModes.Pvp, QuestFactions.Usec);
        clonedSettings.SelectedLayer["customs"] = "2nd Floor";
        Check("clone deep-copies the faction map",
            liveSettings.FactionFor(QuestModes.Pvp) == QuestFactions.Bear,
            liveSettings.FactionFor(QuestModes.Pvp));
        Check("clone deep-copies the selected layers", liveSettings.SelectedLayer.Count == 0,
            liveSettings.SelectedLayer.Count.ToString());

        // New display model: per-faction extract switches default on, and an old
        // settings file's single ExtractFilter string migrates onto them.
        var fresh = new AppSettings();
        Check("faction extract switches default on",
            fresh.ShowPmcExtracts && fresh.ShowScavExtracts && fresh.ShowSharedExtracts);
        Check("marker panel on, task panel collapsed by default",
            fresh.ShowMarkerPanel && !fresh.ShowQuestPanel);
        foreach (var (oldFilter, pmc, scav, shared) in new[]
                 {
                     ("all", true, true, true),
                     ("pmc", true, false, true),
                     ("scav", false, true, true),
                     ("shared", false, false, true),
                 })
        {
            var migrated = new AppSettings { LegacyExtractFilter = oldFilter };
            Check($"legacy ExtractFilter {oldFilter} migrates",
                migrated.ShowPmcExtracts == pmc && migrated.ShowScavExtracts == scav
                && migrated.ShowSharedExtracts == shared,
                $"{migrated.ShowPmcExtracts}/{migrated.ShowScavExtracts}/{migrated.ShowSharedExtracts}");
        }


        // Jump affordance: a task naming a map must expose the jump button even
        // when its objectives carry no typed coordinates.
        var mappedNoZones = service.Quests
            .Where(q => q.Maps.Count > 0 && !q.HasAnyZones)
            .ToList();
        Check("mapped tasks without zones exist", mappedNoZones.Count > 0, mappedNoZones.Count.ToString());
        Check("mapped tasks can still jump", mappedNoZones.All(q => q.CanJump),
            mappedNoZones.Count(q => !q.CanJump).ToString());
        Check("zoneless tasks without maps cannot jump",
            service.Quests.Where(q => q.Maps.Count == 0 && !q.HasAnyZones).All(q => !q.CanJump));

        // Story objectives exposed to the UI must resolve their map and keep
        // calibrated coordinates inside that map.
        var storyRows = service.StoryRows;
        var allStoryObjectives = storyRows.SelectMany(r => r.Objectives).ToList();
        Check("story rows expose objectives", allStoryObjectives.Count > 200,
            allStoryObjectives.Count.ToString());
        Check("story objective text kept",
            allStoryObjectives.All(o => !string.IsNullOrWhiteSpace(o.Text)));
        var brokenStoryMap = allStoryObjectives
            .Where(o => o.HasLocation && !maps.ContainsKey(o.Map))
            .Select(o => o.Map)
            .Distinct()
            .Take(5)
            .ToList();
        Check("story objective maps resolve", brokenStoryMap.Count == 0,
            string.Join(",", brokenStoryMap));
        var brokenStoryCoord = allStoryObjectives
            .Where(o => o.HasCoordinates
                        && (!maps.TryGetValue(o.Map, out var owner) || !owner.Contains(o.X, o.Z, 200)))
            .Select(o => $"{o.Map}@{o.X:0},{o.Z:0}")
            .Take(5)
            .ToList();
        Check("story objective coords resolve", brokenStoryCoord.Count == 0,
            string.Join("; ", brokenStoryCoord));

        // ---- story branches ----------------------------------------------
        // Picking a branch must swap the chapter's objective list, every option
        // must be selectable, and the pick has to survive a reload.
        var branchingRows = service.StoryRows.Where(r => r.HasChoice && r.Chapter.Routes.Count > 0).ToList();
        Check("story branch rows exist", branchingRows.Count > 0, branchingRows.Count.ToString());

        var ticket = service.Chapters.FirstOrDefault(c => c.Routes.Count > 1);
        Check("a story chapter has multiple routes", ticket is not null);

        if (ticket is not null)
        {
            var preludeRow = service.StoryRows.FirstOrDefault(r =>
                ticket.Prelude is not null
                && string.Equals(r.Id, ticket.Prelude.Chapter, StringComparison.OrdinalIgnoreCase));
            Check("prelude chapter is present", preludeRow is not null, ticket.Prelude?.Chapter ?? "");

            var sizes = new List<int>();
            foreach (var route in ticket.Routes)
            {
                // Drive the route the way the UI does: set the ROW's choice and
                // let its ChoiceChanged wiring persist it. Calling the service
                // directly here would hide a broken row<->service connection
                // (which is exactly how the "two options selected, nothing
                // saved" bug shipped).
                if (preludeRow is not null && route.Pick.Count > 0)
                {
                    var picked = route.Pick.Values.First();
                    var option = preludeRow.ChoiceOptions.FirstOrDefault(o => o.Value == picked);
                    if (option is not null)
                    {
                        preludeRow.SelectedChoice = option.Value;
                    }
                }
                var live = service.Chapters.First(c => c.Id == ticket.Id);
                sizes.Add(live.Objectives.Count);
            }
            Check("switching a branch changes the step count",
                sizes.Distinct().Count() > 1, string.Join(",", sizes));
            Check("story route counts match the data",
                sizes.All(n => n > 0 && ticket.Routes.Any(r => r.Objectives.Count == n)),
                string.Join(",", sizes));

            // Every radio option must know its owning row, or the click handler
            // cannot reach it (the DataContext there is the OPTION).
            var orphanOption = service.StoryRows
                .Where(r => r.HasChoice)
                .SelectMany(r => r.ChoiceOptions)
                .FirstOrDefault(o => o.Owner is null);
            Check("story options expose their owning row", orphanOption is null,
                orphanOption?.Value ?? "");

            // Picking one option must deselect its siblings: the radio group is
            // driven by IsChecked, not by a shared GroupName.
            var ticketRow = service.StoryRows.FirstOrDefault(r => r.Id == ticket.Id);
            if (ticketRow is { HasChoice: true })
            {
                var first = ticketRow.ChoiceOptions[0];
                var second = ticketRow.ChoiceOptions[1];
                ticketRow.SelectedChoice = first.Value;
                var singleSelected = ticketRow.ChoiceOptions.Count(o => o.IsSelected) == 1
                                     && first.IsSelected;
                ticketRow.SelectedChoice = second.Value;
                var swapped = ticketRow.ChoiceOptions.Count(o => o.IsSelected) == 1
                              && second.IsSelected && !first.IsSelected;
                Check("story options stay mutually exclusive", singleSelected && swapped,
                    $"{singleSelected}/{swapped}");
                Check("story choice summary reflects the pick",
                    ticketRow.ChoiceSummary.Contains(second.Title), ticketRow.ChoiceSummary);
            }

            // Persisted? Re-load from disk and confirm the pick came back.
            // SaveProgress() debounces by 600 ms, so flush explicitly first.
            service.FlushProgress();
            var reloaded = new QuestService();
            reloaded.Load();
            var probeChapter = preludeRow?.Chapter;
            var persisted = probeChapter is null
                ? ""
                : reloaded.GetStoryChoice(probeChapter.Id, probeChapter.Choice!.Key);
            Check("branch pick survives a reload", persisted.Length > 0, persisted);

            // Tidy up so the remaining checks see the default database.
            if (preludeRow is not null)
                service.SetStoryChoice(preludeRow.Id, preludeRow.Chapter.Choice!.Key, "");
        }

        // The story tab's tick is display state on top of the progress file:
        // ticking a chapter must fold its objective list, and the optional
        // 「隐藏已完成」 filter must drop exactly the ticked rows without
        // touching the full list the count is derived from.
        var filterProbe = new StoryRow(service.Chapters[0], 0, false) { IsExpanded = true };
        filterProbe.IsDone = true;
        Check("ticking a story chapter folds its objective list", !filterProbe.IsExpanded,
            filterProbe.IsExpanded.ToString());

        service.SetStoryDoneByIndex(0, true);
        var allRows = service.StoryRows.Count;
        var doneRows = service.StoryDoneCount;
        service.HideDoneStories = true;
        service.RefreshStoryView();
        Check("story view hides completed chapters",
            service.StoryView.Count == allRows - doneRows && service.StoryView.All(r => !r.IsDone),
            $"{service.StoryView.Count}/{allRows} done={doneRows}");
        service.HideDoneStories = false;
        service.RefreshStoryView();
        Check("story view restores every chapter", service.StoryView.Count == allRows,
            service.StoryView.Count.ToString());

        // Chapter and objective ticks are two views of one state: ticking the
        // chapter ticks every objective, unticking any objective reopens the
        // chapter, and 「隐藏已完成」 folds finished objectives too.
        var syncChapter = service.Chapters.First(c => c.Objectives.Count > 1);
        var syncChapterId = syncChapter.Id;
        service.SetStoryDone(syncChapterId, true);
        Check("ticking a chapter ticks its objectives",
            syncChapter.Objectives.All(o => o.IsDone),
            $"{syncChapter.Objectives.Count(o => o.IsDone)}/{syncChapter.Objectives.Count}");
        Check("story objective progress is countable",
            service.StoryObjectiveDoneCount >= syncChapter.Objectives.Count,
            service.StoryObjectiveDoneCount.ToString());

        service.SetStoryObjectiveDone(syncChapter.Objectives[0].Id, false);
        Check("unticking one objective reopens the chapter", !service.IsStoryDone(syncChapterId),
            service.IsStoryDone(syncChapterId).ToString());

        service.SetStoryDone(syncChapterId, true);
        Check("re-ticking the chapter restores every objective",
            syncChapter.Objectives.All(o => o.IsDone));

        service.HideDoneStories = true;
        service.RefreshStoryView();
        Check("hide done also folds finished objectives",
            syncChapter.Objectives.All(o => !o.IsVisible));
        service.HideDoneStories = false;
        service.RefreshStoryView();
        Check("clearing hide-done restores objectives",
            syncChapter.Objectives.All(o => o.IsVisible));

        // 12. Floor picking from a capture's world position. Height alone used
        //     to decide, which read a Customs hillside as "2nd Floor" and kept
        //     the whole Reserve underground on "Ground" (its band overlaps the
        //     synthetic ground entry, and that entry sorts first).
        CheckFloorPicking(assets, maps);

        // 12b. Real eftarkov task-site points have to follow the task tick boxes,
        //      not be always-on. Non-task categories remain independent.
        CheckTaskOwnedSiteMarkers(assets, db);

        // 13. Progress export/import. The bundle is the only supported way to
        //     move a player's three checklists between machines; getting the
        //     round-trip or the format guard wrong loses months of progress.
        CheckProgressBundle();
        CheckAutoComplete();

        Console.WriteLine(_failures == 0 ? "\nALL LOGIC CHECKS PASSED" : $"\n{_failures} LOGIC CHECK(S) FAILED");
        return _failures == 0 ? 0 : 1;
    }

    private static void CheckTaskOwnedSiteMarkers(string assets, QuestDatabase db)
    {
        var manifest = JsonSerializer.Deserialize(
            File.ReadAllText(Path.Combine(assets, "maps", "site-markers.json")),
            AppJsonContext.Default.SiteMarkersManifest);
        Check("site marker manifest loads for task visibility", manifest is not null);
        if (manifest is null) return;
        Check("site marker manifest is the mode-aware bundle", manifest.Version == 3);

        var all = manifest.Maps.Values.SelectMany(m => m.Markers).ToList();
        // Task/extract pins differ per game mode (PVP S is the site's "season"
        // set). Every pin must carry its mode list and the merged bundle must
        // hold all three sets, otherwise PVP S silently shows the PVP exits.
        var modeKeys = new HashSet<string>(StringComparer.Ordinal) { "pvp", "pve", "season" };
        Check("every site marker is tagged with its game modes",
            all.All(m => m.Modes is { Count: > 0 } && m.Modes.All(modeKeys.Contains)));
        Check("site bundle carries mode-specific pins",
            all.Any(m => m.Modes.SequenceEqual(new[] { "season" }))
            && all.Any(m => m.Modes.SequenceEqual(new[] { "pvp", "pve", "season" })));
        var sampleCustoms = manifest.Maps["customs"];
        bool ShowsPmcExit(string title, string mode) => sampleCustoms.Markers.Any(m =>
            m.CategoryPath == "撤离点 - PMC" && m.Title == title
            && SiteMarkerRules.IsVisible(m, null, null, false, null, null, mode));
        Check("PVP S shows the season customs extracts",
            ShowsPmcExit("UN 宿舍载具撤离点（150欧元）", QuestModes.Pvps)
            && ShowsPmcExit("ZB-1011（开局15分钟后）", QuestModes.Pvps)
            && ShowsPmcExit("拖车停车场（携带GPS导航）", QuestModes.Pvps)
            && ShowsPmcExit("通往储备站的铁路（单人开局10分钟后）", QuestModes.Pvps));
        Check("PVP S hides the legacy PVP/PVE customs extracts",
            !ShowsPmcExit("老加油站", QuestModes.Pvps)
            && !ShowsPmcExit("走私者的船", QuestModes.Pvps)
            && !ShowsPmcExit("走私者的地堡 (ZB-1012)", QuestModes.Pvps)
            && !ShowsPmcExit("宿舍载具撤离点", QuestModes.Pvps)
            && !ShowsPmcExit("ZB-1011", QuestModes.Pvps)
            && !ShowsPmcExit("拖车停车场", QuestModes.Pvps)
            && !ShowsPmcExit("通往储备站的铁路", QuestModes.Pvps)
            && !ShowsPmcExit("地下室锅炉房（合作撤离）", QuestModes.Pvps));
        Check("PVP and PVE keep the legacy customs extracts",
            ShowsPmcExit("老加油站", QuestModes.Pvp) && ShowsPmcExit("走私者的船", QuestModes.Pvp)
            && ShowsPmcExit("老加油站", QuestModes.Pve) && ShowsPmcExit("走私者的船", QuestModes.Pve)
            && !ShowsPmcExit("UN 宿舍载具撤离点（150欧元）", QuestModes.Pvp)
            && !ShowsPmcExit("UN 宿舍载具撤离点（150欧元）", QuestModes.Pve)
            && !ShowsPmcExit("拖车停车场（携带GPS导航）", QuestModes.Pvp)
            && !ShowsPmcExit("拖车停车场（携带GPS导航）", QuestModes.Pve));
        Check("mode-independent customs extracts stay visible in every mode",
            ShowsPmcExit("UN 检查站", QuestModes.Pvp) && ShowsPmcExit("UN 检查站", QuestModes.Pve)
            && ShowsPmcExit("UN 检查站", QuestModes.Pvps));
        Check("omitting the mode keeps every pin (older callers unchanged)",
            ShowsPmcExit("老加油站", "") && ShowsPmcExit("UN 宿舍载具撤离点（150欧元）", ""));
        // Per-map invariants anchored to the bundle itself: PVE shares PVP's
        // extracts, while the season set differs exactly on the six maps that
        // got a new season exit layout.
        var pvpPveSame = true;
        var differingMaps = new List<string>();
        foreach (var (key, map) in manifest.Maps)
        {
            var exits = map.Markers.Where(m => m.IsExtractOrTransit).ToList();
            var byMode = (string mode) => exits.Where(m => SiteMarkerRules.IsVisible(m, null, null, false, null, null, mode))
                                               .Select(m => m.Title).OrderBy(t => t, StringComparer.Ordinal).ToList();
            if (!byMode(QuestModes.Pvp).SequenceEqual(byMode(QuestModes.Pve))) pvpPveSame = false;
            if (!byMode(QuestModes.Pvp).SequenceEqual(byMode(QuestModes.Pvps))) differingMaps.Add(key);
        }
        var expectedDiffering = new HashSet<string>(StringComparer.Ordinal)
        {
            "ground-zero", "customs", "woods", "interchange", "shoreline", "streets-of-tarkov",
        };
        Check("PVE extracts equal PVP extracts on every map", pvpPveSame);
        Check("PVP S extract layout differs only on the six season maps",
            expectedDiffering.SetEquals(differingMaps), string.Join(", ", differingMaps));
        var seasonOnlyTaskPin = all.FirstOrDefault(m =>
            m.CategoryPath.StartsWith("任务相关", StringComparison.Ordinal)
            && !string.IsNullOrWhiteSpace(m.TaskId)
            && m.Modes.SequenceEqual(new[] { "season" }));
        Check("a season-only task pin is mode-gated even when tracked",
            seasonOnlyTaskPin is not null
            && SiteMarkerRules.IsVisible(seasonOnlyTaskPin, null,
                new HashSet<string> { seasonOnlyTaskPin.TaskId }, true, null, null, QuestModes.Pvps)
            && !SiteMarkerRules.IsVisible(seasonOnlyTaskPin, null,
                new HashSet<string> { seasonOnlyTaskPin.TaskId }, true, null, null, QuestModes.Pvp)
            && !SiteMarkerRules.IsVisible(seasonOnlyTaskPin, null,
                new HashSet<string> { seasonOnlyTaskPin.TaskId }, true, null, null, QuestModes.Pve));
        var owned = all.Where(m => !string.IsNullOrWhiteSpace(m.TaskId)).ToList();
        var taskIds = db.Quests.Select(q => q.Id).ToHashSet(StringComparer.Ordinal);
        Check("site task markers carry real task ids", owned.Count > 0 && owned.Select(m => m.TaskId).Distinct().Count() > 200,
            $"{owned.Count} markers / {owned.Select(m => m.TaskId).Distinct().Count()} tasks");
        var labels = all.Where(m => m.Type == "label").ToList();
        Check("every map label has a real canvas anchor",
            labels.Count == 370 && labels.All(m => m.Px > 0 && m.Py > 0 && m.Title.Length > 0),
            $"{labels.Count} labels, anchored={labels.Count(m => m.Px > 0 && m.Py > 0)}");
        var firstLabel = labels.FirstOrDefault(m => m.Title == "17号仓库");
        Check("map label anchor is normalized to the app canvas",
            firstLabel is not null && Math.Abs(firstLabel.Px - 3513.288) < 0.01 && Math.Abs(firstLabel.Py - 1115.788) < 0.01,
            firstLabel is null ? "<none>" : $"{firstLabel.Px:0.###},{firstLabel.Py:0.###}");
        Check("other-floor markers are dimmed, never dropped",
            SiteMarkerRules.OtherFloorOpacity == 0.35
            && SiteMarkerRules.IsOtherFloor("-1", "1")
            && !SiteMarkerRules.IsOtherFloor("1", "1"));
        Check("missing layer keys stay full-opacity",
            !SiteMarkerRules.IsOtherFloor("", "1") && !SiteMarkerRules.IsOtherFloor("-1", null));
        Check("same-floor label anchoring is independent of task checkboxes",
            firstLabel is not null && firstLabel.TaskId == ""
            && SiteMarkerRules.IsVisible(firstLabel, null, new HashSet<string>(), false));
        Check("every task-site marker resolves to the task database", owned.All(m => taskIds.Contains(m.TaskId)));
        Check("every task-category marker is task-gated",
            all.Where(m => m.CategoryPath.StartsWith("任务相关", StringComparison.Ordinal))
                .All(m => !string.IsNullOrWhiteSpace(m.TaskId)));
        Check("task-site points include the site photo carriers",
            owned.Any(m => m.HasPhotos) && owned.Any(m => m.Type == "area"));
        Check("every task-site marker has its giver's trader portrait",
            owned.All(m => !string.IsNullOrWhiteSpace(m.Trader))
            && owned.Where(m => !string.IsNullOrWhiteSpace(m.Trader))
                .All(m => File.Exists(Path.Combine(assets, "traders", m.Trader + ".png"))),
            $"{owned.Count(m => !string.IsNullOrWhiteSpace(m.Trader))}/{owned.Count} portraits");
        var taskNames = db.Quests.ToDictionary(q => q.Id, q => q.Name, StringComparer.Ordinal);
        Check("every task pin carries the full task-database name",
            owned.All(m => taskNames.TryGetValue(m.TaskId, out var name)
                              && name.Length > 0 && m.TaskName == name)
            && owned.Any(m => m.TaskName.Contains('【') && m.TaskCaption.Contains('【')),
            $"{owned.Count(m => taskNames.TryGetValue(m.TaskId, out var n) && m.TaskName == n)}/{owned.Count} task captions");
        var exampleTask = owned.First(m => m.TaskName.Contains('【'));
        Check("task caption follows the same visibility as its pin",
            !SiteMarkerRules.IsVisible(exampleTask, null, new HashSet<string>(), true)
            && SiteMarkerRules.IsVisible(exampleTask, null, new HashSet<string> { exampleTask.TaskId }, true)
            && exampleTask.TaskCaption == exampleTask.TaskName
            && !SiteMarkerRules.IsVisible(exampleTask, null, new HashSet<string> { exampleTask.TaskId }, false));
        Check("main map captions are never zoom-gated or width-capped",
            CompactLabelRules.ShowsTaskNames(false, 0.35)
            && CompactLabelRules.ShowsExitNames(false, 0.35)
            && CompactLabelRules.ShowsMapCaptions(false, 0.35)
            && double.IsPositiveInfinity(CompactLabelRules.MaxCaptionWidth(false, 260))
            && double.IsPositiveInfinity(CompactLabelRules.MaxCaptionWidth(false, 120)));
        Check("compact task names hide below their own zoom gate",
            !CompactLabelRules.ShowsTaskNames(true, 0.5)
            && !CompactLabelRules.ShowsTaskNames(true, CompactLabelRules.TaskNameMinZoom - 0.01)
            && CompactLabelRules.ShowsTaskNames(true, CompactLabelRules.TaskNameMinZoom)
            && CompactLabelRules.ShowsTaskNames(true, 2.4));
        Check("compact extracts need a higher zoom than task names",
            CompactLabelRules.ExitNameMinZoom > CompactLabelRules.TaskNameMinZoom
            && !CompactLabelRules.ShowsExitNames(true, 1.0)
            && !CompactLabelRules.ShowsExitNames(true, CompactLabelRules.ExitNameMinZoom - 0.01)
            && CompactLabelRules.ShowsExitNames(true, CompactLabelRules.ExitNameMinZoom)
            && CompactLabelRules.ShowsExitNames(true, 2.4));
        Check("compact map captions need the highest zoom and stay independent",
            CompactLabelRules.MapCaptionMinZoom > CompactLabelRules.ExitNameMinZoom
            && !CompactLabelRules.ShowsMapCaptions(true, 1.0)
            && CompactLabelRules.ShowsMapCaptions(true, CompactLabelRules.MapCaptionMinZoom)
            && CompactLabelRules.MapCaptionMinZoom >= CompactLabelRules.ExitNameMinZoom);
        // Woods' ZB-014/ZB-016 are bunker extracts whose markers live on the
        // underground (-1) deck; the overlay sits on the ground deck by
        // default. Their dimmed pins stayed visible but the compact-only
        // active-floor filter dropped the names, so the mini-map showed an
        // anonymous pin. Extract/transit names are navigation captions and
        // must survive the compact floor filter; task names and geographic
        // captions still stay on the active floor only.
        var woodsMarkers = manifest.Maps["woods"].Markers;
        bool IsWoodsBunkerExtract(SiteMarker m, string title) =>
            m.Title == title && m.IsExtractOrTransit && m.Floor == "-1"
            && SiteMarkerRules.MatchesMode(m, "pvp");
        Check("compact extract names are not dropped on other floors (woods ZB-014/ZB-016)",
            IsWoodsBunkerExtract(woodsMarkers.First(m => m.Title == "ZB-016"), "ZB-016")
            && IsWoodsBunkerExtract(woodsMarkers.First(m => m.Title == "ZB-014"), "ZB-014")
            && CompactLabelRules.ShowsFloorPass(true, true, navigationCaption: true)
            && CompactLabelRules.ShowsFloorPass(false, true, navigationCaption: true)
            && !CompactLabelRules.ShowsFloorPass(true, true, navigationCaption: false)
            && CompactLabelRules.ShowsFloorPass(true, false, navigationCaption: false)
            && CompactLabelRules.ShowsFloorPass(false, true, navigationCaption: false));
        Check("compact captions are capped by window width",
            CompactLabelRules.MaxCaptionWidth(true, 260) < 120
            && Math.Abs(CompactLabelRules.MaxCaptionWidth(true, 260) - 260 * 0.42) < 0.001
            && CompactLabelRules.MaxCaptionWidth(true, 120) == CompactLabelRules.MinCaptionWidth
            && CompactLabelRules.MaxCaptionWidth(true, 260) > CompactLabelRules.MapCaptionFontSize * 2);
        // A 260 DIP overlay draws compact extract pins only ~14 DIP tall while
        // the player marker reserves a 32 DIP square. Standing on Terminal's
        // only extract therefore used to block all four hugging label slots.
        var exitCandidates = CompactLabelRules.ExitCaptionCandidates(130, 130, 53.0, 14.43, 14.31, 5.72);
        var playerReserve = new Avalonia.Rect(114, 114, 32, 32);
        Avalonia.Rect ExitCaptionBox((double X, double Y) p) => new(p.X - 2, p.Y - 1, 57.0, 16.43);
        var huggingSlotsBlocked = exitCandidates.Take(4).All(p => ExitCaptionBox(p).Intersects(playerReserve));
        var firstFreeExitSlot = exitCandidates.Select((p, i) => (p, i)).First(x => !ExitCaptionBox(x.p).Intersects(playerReserve));
        Check("compact extract names keep looking outward when the player covers all four near slots",
            exitCandidates.Length == 16 && huggingSlotsBlocked
            && firstFreeExitSlot.i == 5
            && firstFreeExitSlot.p.X == 130 - 53.0 / 2 && firstFreeExitSlot.p.Y == 130 + 3 + 16
            && !ExitCaptionBox(exitCandidates[7]).Intersects(playerReserve) // nearer above slot is also clear
            && ExitCaptionBox(firstFreeExitSlot.p).X >= 1
            && ExitCaptionBox(firstFreeExitSlot.p).Right <= 260 - 1
            && ExitCaptionBox(firstFreeExitSlot.p).Y >= 1
            && ExitCaptionBox(firstFreeExitSlot.p).Bottom <= 260 - 1);
        var sampleCaption = owned.First(m => m.TaskName.Contains('【')).TaskName;
        Check("long task names are wider than the compact text budget at 9 DIP",
            sampleCaption.Length > 14 && CompactLabelRules.TaskCaptionFontSize == 9.0
            && CompactLabelRules.ShowsTaskNames(true, 2.4)
            && CompactLabelRules.MaxCaptionWidth(true, 260) - 8 <= 101.2);
        var bossesWithPortrait = all.Where(m => m.CategoryPath.StartsWith("出生点", StringComparison.Ordinal)
                                                && !string.IsNullOrWhiteSpace(m.Boss)).ToList();
        Check("identified boss spawns use their own portrait",
            bossesWithPortrait.Count > 0
            && bossesWithPortrait.Count == all.Count(m => !string.IsNullOrWhiteSpace(m.Boss))
            && bossesWithPortrait.All(m => File.Exists(Path.Combine(assets, "bosses", m.Boss + ".png")))
            && bossesWithPortrait.Any(m => m.Boss == "reshala")
            && bossesWithPortrait.Any(m => m.Boss == "sectant-priest")
            && bossesWithPortrait.Any(m => m.Boss == "black-division"),
            $"{bossesWithPortrait.Count} boss-portrait markers");
        Check("terminal's shared random boss pool stays generic",
            all.Where(m => m.CategoryPath == "出生点 - BOSS")
                .All(m => string.IsNullOrWhiteSpace(m.Boss)));
        var exitPins = all.Where(m => m.CategoryPath.StartsWith("撤离点", StringComparison.Ordinal)).ToList();
        Check("extract and transit pins all carry their names",
            exitPins.Count > 0 && exitPins.All(m => m.IsExtractOrTransit && m.Caption.Length > 0));
        Check("non-task categories keep unconditional visibility",
            all.Any(m => string.IsNullOrWhiteSpace(m.TaskId)
                         && SiteMarkerRules.IsVisible(m, null, new HashSet<string>(), false)));
        Check("story markers stay category-controlled",
            all.Any(m => m.CategoryPath.StartsWith("剧情相关", StringComparison.Ordinal))
            && all.Where(m => m.CategoryPath.StartsWith("剧情相关", StringComparison.Ordinal))
                .All(m => string.IsNullOrWhiteSpace(m.TaskId)));
        var storyMarkers = all.Where(m => m.IsStoryLocation).ToList();
        Check("every story location names its story chapter",
            storyMarkers.Count == 153
            && storyMarkers.All(m => !string.IsNullOrWhiteSpace(m.StoryChapterId)),
            $"{storyMarkers.Count} story markers");
        Check("story locations are hidden until a chapter is selected",
            storyMarkers.All(m => !SiteMarkerRules.IsVisible(m, null, new HashSet<string>(), true))
            && storyMarkers.All(m => SiteMarkerRules.IsVisible(m, null, new HashSet<string>(), true, m.StoryChapterId)));
        Check("a story selection does not reveal another chapter or ordinary labels",
            storyMarkers.GroupBy(m => m.StoryChapterId).Count() > 3
            && storyMarkers.Any(m => !SiteMarkerRules.IsVisible(m, null, new HashSet<string>(), true,
                storyMarkers.First().StoryChapterId))
            && all.Any(m => !m.IsStoryLocation && string.IsNullOrWhiteSpace(m.TaskId)
                            && SiteMarkerRules.IsVisible(m, null, new HashSet<string>(), true, "story-the-ticket")));
        var locatedStory = storyMarkers.First(m => m.StoryObjectiveIds.Count > 0);
        Check("a selected story objective narrows markers to that objective",
            locatedStory.StoryObjectiveIds.Count > 0
            && SiteMarkerRules.IsVisible(locatedStory, null, null, true,
                locatedStory.StoryChapterId, locatedStory.StoryObjectiveIds[0])
            && !SiteMarkerRules.IsVisible(locatedStory, null, null, true,
                locatedStory.StoryChapterId, "not-a-real-objective")
            && storyMarkers.Where(m => m.StoryChapterId == locatedStory.StoryChapterId && m.StoryObjectiveIds.Count == 0)
                .Any(m => !SiteMarkerRules.IsVisible(m, null, null, true,
                    locatedStory.StoryChapterId, locatedStory.StoryObjectiveIds[0])));
        var selectionProbe = new QuestService();
        selectionProbe.Load();
        var storyWithLocations = storyMarkers.First();
        selectionProbe.SetStorySelection("", "");
        Check("story selection starts empty", selectionProbe.SelectedStoryChapter == "");
        selectionProbe.SetStorySelection(storyWithLocations.StoryChapterId, "");
        Check("story selection activates exactly one chapter",
            selectionProbe.SelectedStoryChapter == storyWithLocations.StoryChapterId
            && selectionProbe.StoryRows.Count(r => r.IsSelected) == 1
            && selectionProbe.StoryRows.Count(r => r.IsSelected && r.Id == storyWithLocations.StoryChapterId) == 1);
        var selectableObjective = selectionProbe.Chapters
            .First(c => c.Id == storyWithLocations.StoryChapterId).Objectives
            .FirstOrDefault(o => storyWithLocations.StoryObjectiveIds.Contains(o.Id));
        if (selectableObjective is not null)
        {
            selectionProbe.SetStorySelection(storyWithLocations.StoryChapterId, selectableObjective.Id);
            Check("story objective selection is reflected on the row",
                selectionProbe.SelectedStoryObjective == selectableObjective.Id
                && selectableObjective.IsSelected
                && selectionProbe.SelectedStoryObjectiveText == selectableObjective.Text);
            selectionProbe.SetStorySelection(storyWithLocations.StoryChapterId, "bogus");
            Check("story objective selection clears an unknown objective",
                selectionProbe.SelectedStoryObjective == "");
        }
        var storySearchProbe = new QuestService();
        storySearchProbe.Load();
        storySearchProbe.SetStoryQuery("Boreas");
        storySearchProbe.RefreshStoryView();
        Check("story search filters only its own list",
            storySearchProbe.StoryView.Count == 1 && storySearchProbe.VisibleQuests.Count == 0,
            $"{storySearchProbe.StoryView.Count}/{storySearchProbe.VisibleQuests.Count}");
        storySearchProbe.SetStoryQuery("");
        storySearchProbe.RefreshStoryView();
        Check("story search clears without changing chapters", storySearchProbe.StoryView.Count == storySearchProbe.StoryRows.Count);

        var sample = owned.First();
        var other = owned.First(m => m.TaskId != sample.TaskId);
        Check("unchecked task-site marker is hidden",
            !SiteMarkerRules.IsVisible(sample, null, new HashSet<string>(), true));
        Check("checked task-site marker is visible",
            SiteMarkerRules.IsVisible(sample, null, new HashSet<string> { sample.TaskId }, true));
        Check("one checked task does not reveal another",
            !SiteMarkerRules.IsVisible(other, null, new HashSet<string> { sample.TaskId }, true));
        Check("category off still hides its checked task point",
            !SiteMarkerRules.IsVisible(sample,
                new HashSet<string> { sample.CategoryId },
                new HashSet<string> { sample.TaskId }, true));
        Check("task marker switch off hides task points only",
            !SiteMarkerRules.IsVisible(sample, null, new HashSet<string> { sample.TaskId }, false)
            && all.Any(m => string.IsNullOrWhiteSpace(m.TaskId)
                            && SiteMarkerRules.IsVisible(m, null, new HashSet<string>(), false)));

        // The active-scope side of the same contract: in-progress in the
        // current mode/faction exposes site points, leaving in-progress removes
        // them immediately. Completed tasks never expose points.
        var service = new QuestService();
        service.Load();
        service.SetFactions(new Dictionary<string, string> { [QuestModes.Pvp] = QuestFactions.Usec });
        service.SetMode(QuestModes.Pvp);
        var task = db.Quests.FirstOrDefault(q => owned.Any(m => m.TaskId == q.Id)
            && QuestModes.Matches(q, QuestModes.Pvp) && QuestFactions.Matches(q, QuestFactions.Usec));
        Check("an in-scope task has site points", task is not null);
        if (task is not null)
        {
            service.SetTrackerState(task.Id, QuestState.InProgress);
            Check("in-progress in-scope task exposes its site points",
                service.IsTracked(task.Id) && service.TrackedIdsInScope().Contains(task.Id)
                && owned.Any(m => m.TaskId == task.Id
                    && SiteMarkerRules.IsVisible(m, null, service.TrackedIdsInScope(), true)));
            service.SetTrackerState(task.Id, QuestState.Completed);
            Check("completing removes the task's site points immediately",
                !service.IsTracked(task.Id) && !service.TrackedIdsInScope().Contains(task.Id)
                && owned.Where(m => m.TaskId == task.Id)
                    .All(m => !SiteMarkerRules.IsVisible(m, null, service.TrackedIdsInScope(), true)));
        }
    }

    /// <summary>
    /// Table-driven floor-selection checks against the real baked index, plus a
    /// structural sweep that every layer can actually be reached by the picker
    /// (that is what would silently regress into "always Ground").
    /// </summary>
    private static void CheckFloorPicking(string assets, IReadOnlyDictionary<string, MapDefinition> maps)
    {
        Dictionary<string, List<MapLayer>>? index = null;
        try
        {
            index = JsonSerializer.Deserialize(
                File.ReadAllText(Path.Combine(assets, "maps", "layers", "index.json")),
                AppJsonContext.Default.DictionaryStringListMapLayer);
        }
        catch (Exception ex)
        {
            Check("floor index parses for picker checks", false, ex.Message);
            return;
        }

        Check("floor index parses for picker checks", index is not null);
        if (index is null) return;

        // (map, x, z, y, expected layer) -- every entry is a bug this change
        // fixes or behaviour it must not break.
        var cases = new (string Map, double X, double Z, double Y, string Expect)[]
        {
            // Reserve: the reported bug. The bunkers hand out -10000..18 which
            // overlaps the surface band, so only the footprint can separate them.
            ("reserve", -82, 156.5, -13.5, "Bunkers"),
            ("reserve", 73, -120, -8, "Bunkers"),
            ("reserve", 0, 0, 5, "4th Floor"),
            ("reserve", 12, 12, 12, "5th Floor"),
            ("reserve", -8, 181.5, 23.9, "2nd Floor"),
            ("reserve", -8, 181.5, 27.0, "3rd Floor"),
            ("reserve", -127, 66, 2.0, "3rd Floor"),
            ("reserve", -127, 66, -2.0, "2nd Floor"),

            // Customs: an outdoor hill at building height must stay on Ground.
            ("customs", 0, 0, 5, "Ground"),
            ("customs", -300, -200, 8, "Ground"),
            ("customs", 204, 157.5, 4.5, "2nd Floor"),
            ("customs", 204, 157.5, 7.0, "3rd Floor"),
            ("customs", 262.5, -40, 12.0, "2nd Floor"),
            ("customs", 627, -131, -1.0, "Ground"),

            // Ground Zero: the garage band used to lose to the surface.
            ("ground-zero", 80, 45, 19.5, "Ground"),
            ("ground-zero", 94.5, 222, 28.5, "2nd Floor"),
            ("ground-zero", 0, 0, 25, "Ground"),

            // No footprints upstream: pure height bands must keep working.
            ("factory", 0, 0, 1, "Ground Floor"),
            ("factory", 0, 0, 4, "2nd Floor"),
            ("factory", 0, 0, 7, "2nd Floor"),
            ("factory", 0, 0, -2, "Tunnels"),

            ("the-lab", -180, -300, 1, "First Level"),
            ("the-lab", -186, -346, 4.5, "Second Level"),
            ("the-lab", -180, -300, -2, "Technical"),

            ("interchange", -51, -54, 23, "Ground Floor"),
            ("interchange", -51, -54, 29, "2nd Floor"),
            ("interchange", -51, -54, 35, "3rd Floor"),

            ("streets-of-tarkov", 0, 0, 12, "3rd Floor"),
            ("streets-of-tarkov", 0, 0, 17, "5th Floor"),
            ("streets-of-tarkov", 0, 0, 22, "5th Floor"),
            ("streets-of-tarkov", 0, 0, 27, "5th Floor"),
            ("streets-of-tarkov", 0, 0, -7, "Underground"),

            ("icebreaker", 0, 0, 1, "Control Room"),
            ("icebreaker", 0, 0, 10, "Control Room"),
            ("icebreaker", 0, 0, 18.5, "Storage/Security"),
            ("icebreaker", 0, 0, 20, "Infirmary"),

            // End of the Line: six shared-grid decks. These bands are
            // approximate (API elevation clusters), but every layer must be
            // reachable and the signed coordinate frame must not be inverted.
            ("end-of-the-line", 0, 0, -20, "车站"),
            ("end-of-the-line", 32, 4.7, 17.55, "生活层"),
            ("end-of-the-line", 0, 0, 5, "通道"),
            ("end-of-the-line", 0, 0, 9.5, "TerraGroup 层"),
            ("end-of-the-line", 0, 0, 21.6, "医疗层"),
            ("end-of-the-line", 7.13, 18.31, 26.49, "上层"),
        };

        foreach (var c in cases)
        {
            if (!index.TryGetValue(c.Map, out var layers))
            {
                Check($"floor pick {c.Map} layers present", false);
                continue;
            }
            var got = FloorPicker.Select(layers, c.X, c.Z, c.Y)?.Name;
            Check($"floor pick {c.Map} ({c.X:0.#},{c.Z:0.#}) y={c.Y:0.#}",
                got == c.Expect, $"expected {c.Expect}, got {got ?? "<null>"}");
        }

        // Off all footprints the site locator falls through to its fallback
        // floor, which is the base artwork.
        if (index.TryGetValue("shoreline", out var shoreline))
        {
            var got = FloorPicker.Select(shoreline, 0, 0, 5)?.Name;
            Check("floor pick shoreline surface stays ground", got == "Ground", got ?? "<null>");
        }

        // Structural sweep: every layer of every map must be reachable at the
        // centre of one of its own extents (at a height inside that extent).
        // This is the guard against "one layer can never be auto-selected".
        var unreachable = new List<string>();
        foreach (var (mapKey, layers) in index)
        {
            if (layers.Count < 2) continue;
            foreach (var layer in layers)
            {
                // Base artwork is reached by falling back, not by a footprint,
                // so it has nothing to prove here.
                if (string.IsNullOrWhiteSpace(layer.Image)) continue;

                var reachable = false;
                foreach (var extent in layer.Extents)
                {
                    if (extent.MinHeight is null || extent.MaxHeight is null) continue;
                    var y = (extent.MinHeight.Value + extent.MaxHeight.Value) / 2;
                    if (extent.MaxHeight >= 1000) y = extent.MinHeight.Value + 1.5;
                    if (extent.MinHeight <= -1000) y = extent.MaxHeight.Value - 1.5;

                    var probes = extent.IsWholeMap
                        ? new (double, double)[] { (0, 0) }
                        : extent.Bounds.Select(r => ((r[0] + r[2]) / 2, (r[1] + r[3]) / 2)).ToArray();

                    foreach (var (px, pz) in probes)
                    {
                        if (FloorPicker.Select(layers, px, pz, y)?.Name == layer.Name)
                        {
                            reachable = true;
                            break;
                        }
                    }
                    if (reachable) break;
                }

                if (!reachable) unreachable.Add($"{mapKey}/{layer.Name}");
            }
        }
        Check("every floor layer is reachable", unreachable.Count == 0, string.Join(", ", unreachable));

        // Degradation path: data written before extents must still pick floors
        // instead of sticking to the base artwork forever.
        var legacyLayers = new List<MapLayer>
        {
            new() { Name = "Ground", Image = "", Order = 0, MinHeight = -1, MaxHeight = 3 },
            new() { Name = "2nd Floor", Image = "x.png", Order = 1, MinHeight = 3, MaxHeight = 6 },
        };
        var legacy = FloorPicker.Select(legacyLayers, 0, 0, 4)?.Name;
        Check("legacy height-only data still switches floors", legacy == "2nd Floor", legacy ?? "<null>");

        var noBase = new List<MapLayer>
        {
            new() { Name = "Only", Image = "x.png", Order = 0, MinHeight = -1, MaxHeight = 1 },
        };
        Check("picker tolerates a map with no base layer",
            FloorPicker.Select(noBase, 0, 0, 0)?.Name == "Only");
        Check("picker returns null for an empty layer list",
            FloorPicker.Select(Array.Empty<MapLayer>(), 0, 0, 0) is null);

        // Marker→floor binding (loot / PMC spawns / caches) shares
        // FloorPicker.Select with the player pin; these pin the helper semantics
        // the canvas and the legend both rely on.
        var markerLayers = new List<MapLayer>
        {
            new() { Name = "Ground", Image = "", Order = 0, MinHeight = -1, MaxHeight = 3 },
            new() { Name = "2nd", Image = "2.png", Order = 1, MinHeight = 3, MaxHeight = 6 },
            new() { Name = "Tunnels", Image = "t.png", Order = 2, MinHeight = -4, MaxHeight = -1.5 },
        };
        var markers = new IHeightMarker[]
        {
            new LootPoint { X = 0, Z = 0, Y = 4 },
            new LootPoint { X = 0, Z = 0, Y = -2 },
            new LootPoint { X = 0, Z = 0, Y = 1 },
            new LootPoint { X = 0, Z = 0 },   // legacy data: no height
        };
        var floors = FloorPicker.ResolveMarkerLayers(markerLayers, markers);
        Check("marker floors resolved by height",
            floors is not null && floors.SequenceEqual(new[] { 1, 2, 0, -1 }),
            floors is null ? "<null>" : string.Join(",", floors));
        Check("legacy markers stay on every floor",
            FloorPicker.ShowsOnFloor(floors, 3, 0) && FloorPicker.ShowsOnFloor(floors, 3, 2));
        Check("marker hidden from a floor it does not belong to",
            FloorPicker.ShowsOnFloor(floors, 0, 1) && !FloorPicker.ShowsOnFloor(floors, 0, 0));
        Check("no active floor shows every marker",
            FloorPicker.CountShown(markers, floors, -1) == markers.Length);
        Check("map without layers shows every marker",
            FloorPicker.ResolveMarkerLayers(Array.Empty<MapLayer>(), markers) is null
            && FloorPicker.ShowsOnFloor(null, 0, 0));
        Check("selected layer index lookup",
            FloorPicker.IndexOfSelected(markerLayers, markerLayers[1]) == 1
            && FloorPicker.IndexOfSelected(markerLayers, null) == -1
            && FloorPicker.IndexOfSelected(markerLayers, new MapLayer { Name = "Ghost" }) == -1);

        // Real data must spread across decks instead of collapsing onto one:
        // that is what a pipeline that drops y (or writes a constant) looks
        // like, and it would keep every check above green.
        CheckMarkerSpread(index, maps, "factory", 3, 3);
        CheckMarkerSpread(index, maps, "customs", 3, 1);
        CheckMarkerSpread(index, maps, "reserve", 4, 2);
        CheckMarkerSpread(index, maps, "ground-zero", 3, 2);
        if (index.TryGetValue("end-of-the-line", out var eolLayers)
            && maps.TryGetValue("end-of-the-line", out var eolMap))
        {
            Check("end-of-the-line has six ordered decks",
                eolLayers.Count == 6 && eolLayers[0].Name == "车站"
                && eolLayers[0].Image == "" && eolLayers[^1].Name == "上层",
                string.Join(",", eolLayers.Select(l => l.Name)));
            var eolSpawnFloors = FloorPicker.ResolveMarkerLayers(eolLayers, eolMap.Spawns);
            Check("end-of-the-line spawns resolve to a deck",
                eolMap.Spawns.Count > 0 && eolMap.Spawns.All(p => p.Y is not null)
                && eolSpawnFloors is not null && eolSpawnFloors.All(i => i >= 0),
                $"{eolMap.Spawns.Count} spawns");
        }
        else
        {
            Check("end-of-the-line layers and map present", false);
        }
        // Customs / Interchange / Shoreline / Streets PMC spawns are outdoors,
        // so their spawn deck count is 1; the loot spread above still proves
        // the resolution path works on those maps.

        // Every PMC spawn on Shoreline is outdoors, so all stay on the surface.
        if (index.TryGetValue("shoreline", out var shorelineSpawnLayers)
            && maps.TryGetValue("shoreline", out var shorelineSpawnMap))
        {
            var spawnFloors = FloorPicker.ResolveMarkerLayers(shorelineSpawnLayers, shorelineSpawnMap.Spawns);
            var distinct = spawnFloors is null ? 0 : spawnFloors.Where(i => i >= 0).Distinct().Count();
            Check("shoreline spawns stay on the surface", distinct == 1, $"{distinct} floors");
        }
    }

    /// <summary>
    /// Assert real baked markers land on a plausible number of distinct floors.
    /// A missing height resolves to -1 (visible everywhere), so count those
    /// separately: they would otherwise make the spread look fine.
    /// </summary>
    private static void CheckMarkerSpread(
        Dictionary<string, List<MapLayer>> index,
        IReadOnlyDictionary<string, MapDefinition> maps,
        string mapKey, int minLootFloors, int minSpawnFloors)
    {
        if (!index.TryGetValue(mapKey, out var layers) || !maps.TryGetValue(mapKey, out var map))
        {
            Check($"marker floor spread {mapKey}", false, "map or layers missing");
            return;
        }

        var lootFloors = FloorPicker.ResolveMarkerLayers(layers, map.Loot);
        var spawnFloors = FloorPicker.ResolveMarkerLayers(layers, map.Spawns);
        var unresolved = (lootFloors?.Count(i => i < 0) ?? 0) + (spawnFloors?.Count(i => i < 0) ?? 0);
        var lootDecks = lootFloors is null ? 0 : lootFloors.Where(i => i >= 0).Distinct().Count();
        var spawnDecks = spawnFloors is null ? 0 : spawnFloors.Where(i => i >= 0).Distinct().Count();
        Check($"marker floors complete {mapKey}", unresolved == 0, $"{unresolved} unresolved");
        Check($"marker floor spread {mapKey}",
            lootDecks >= minLootFloors && spawnDecks >= minSpawnFloors,
            $"loot on {lootDecks} floors, spawns on {spawnDecks}");
    }

    /// <summary>
    /// Export/import round-trip for the three per-mode progress files. Runs in a
    /// throw-away data directory (TARKOVATLAS_DATA_DIR) so it can never touch the
    /// real checklists.
    /// </summary>
    private static void CheckProgressBundle()
    {
        var probe = Path.Combine(Path.GetTempPath(), "ta-progress-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(probe);
        var previous = Environment.GetEnvironmentVariable("TARKOVATLAS_DATA_DIR");
        Environment.SetEnvironmentVariable("TARKOVATLAS_DATA_DIR", probe);
        try
        {
            // AppPaths caches the directory on first use; this check runs before
            // anything else touches it, so the override is what gets cached.
            var source = new ProgressBundle
            {
                Format = ProgressBundleFormat.Current,
                ExportedAt = new DateTime(2026, 12, 1, 12, 0, 0),
                Modes =
                {
                    [QuestModes.Pvp] = new QuestProgressFile
                    {
                        Completed = new Dictionary<string, bool> { ["a"] = true, ["b"] = false },
                        InProgress = new List<string> { "a" },
                        StoryDone = new List<string> { "ch1" },
                        StoryObjectiveDone = new List<string> { "o1", "o2" },
                    },
                    [QuestModes.Pve] = new QuestProgressFile
                    {
                        Completed = new Dictionary<string, bool> { ["c"] = true },
                    },
                },
            };

            var json = ProgressBundleService.Serialize(source);
            Check("progress bundle serializes", json.Contains("\"format\"", StringComparison.Ordinal)
                                                && json.Contains("tarkov-atlas-progress/1", StringComparison.Ordinal));

            var parsed = ProgressBundleService.Parse(json);
            Check("exported bundle has no separate tracked list", parsed.Modes[QuestModes.Pvp].Tracked is null);
            Check("progress bundle round-trips in-progress tasks",
                parsed.Modes[QuestModes.Pvp].InProgress.SequenceEqual(new[] { "a" }));
            var legacyProgress = JsonSerializer.Deserialize("{}", AppJsonContext.Default.QuestProgressFile)!;
            Check("legacy progress without inProgress still reads", legacyProgress.InProgress.Count == 0);
            // Old progress files have a tracked list and no inProgress: loading
            // one turns the tracked-but-unfinished task into in-progress, the
            // state that now owns the map markers.
            var legacyWithTracked = JsonSerializer.Deserialize(
                "{\"completed\":{\"done\":true},\"tracked\":[\"doing\",\"done\"]}",
                AppJsonContext.Default.QuestProgressFile)!;
            Check("legacy tracked list still parses", legacyWithTracked.Tracked is not null
                && legacyWithTracked.Tracked.Count == 2);
            Check("progress bundle round-trips story ticks",
                parsed.Modes[QuestModes.Pvp].StoryObjectiveDone.Count == 2);
            Check("progress bundle keeps completed flags",
                parsed.Modes[QuestModes.Pvp].Completed.TryGetValue("b", out var b) && !b);

            // Unknown modes and foreign files must be refused, not half-applied.
            var badMode = ParseThrows("{\"format\":\"tarkov-atlas-progress/1\",\"modes\":{\"hardcore\":{}}}");
            Check("progress bundle rejects unknown modes", badMode);
            var badFormat = ParseThrows("{\"format\":\"something-else/9\",\"modes\":{\"pvp\":{}}}");
            Check("progress bundle rejects unknown format", badFormat);
            Check("progress bundle rejects broken json", ParseThrows("{not json"));

            var described = ProgressBundleService.Describe(parsed);
            Check("progress bundle description mentions each mode",
                described.Contains("PVP") && described.Contains("PVE"), described);

            // Import writes every mode's file; a missing mode must not wipe one.
            ProgressBundleService.Import(parsed);
            var reExported = ProgressBundleService.Export();
            var legacyBundle = new ProgressBundle
            {
                Format = ProgressBundleFormat.Current,
                Modes =
                {
                    [QuestModes.Pvp] = new QuestProgressFile
                    {
                        Completed = new Dictionary<string, bool> { ["done"] = true },
                        Tracked = new List<string> { "doing", "done" },
                    },
                },
            };
            ProgressBundleService.Import(legacyBundle);
            var migrated = ProgressBundleService.Export().Modes[QuestModes.Pvp];
            Check("importing an old bundle turns unfinished tracked tasks into in-progress",
                migrated.InProgress.SequenceEqual(new[] { "doing" }) && !migrated.InProgress.Contains("done")
                && migrated.Tracked is null, string.Join(",", migrated.InProgress));
            ProgressBundleService.Import(parsed);
            Check("import then export keeps pvp progress",
                reExported.Modes[QuestModes.Pvp].Completed.TryGetValue("a", out var a) && a);
            Check("import leaves untouched modes empty rather than deleted",
                reExported.Modes.ContainsKey(QuestModes.Pvps)
                && reExported.Modes[QuestModes.Pvps].Completed.Count == 0);

            CheckTrackerStates();
            CheckResetIsolation(probe);
        }
        finally
        {
            Environment.SetEnvironmentVariable("TARKOVATLAS_DATA_DIR", previous);
            try { Directory.Delete(probe, true); } catch { }
        }
    }

    private static void CheckTrackerStates()
    {
        // Earlier checks use other QuestService instances and leave the debounced
        // writer (600 ms) armed. Let those timers drain before this block asserts
        // on files, or another service's legitimate save lands mid-test.
        Thread.Sleep(800);
        var svc = new QuestService();
        svc.Load();
        Check("tracker check database loaded", svc.Quests.Count > 10 && svc.LoadWarning is null,
            svc.LoadWarning ?? svc.Quests.Count.ToString());
        if (svc.Quests.Count < 2) return;
        var id = svc.Quests[0].Id;
        var second = svc.Quests[1].Id;
        var changed = 0;
        svc.ProgressChanged += (_, _) => changed++;
        // IsTracked is a pure derivation of the three-state progress, and a row
        // whose IsTracked changes is never independent from IsInProgress.
        var row = new QuestRow(svc.Quests[0], false, true);
        row.RefreshState(false, false);
        Check("row map visibility follows the requested state", !row.IsTracked);
        row.RefreshState(false, true);
        Check("row map visibility can be refreshed without a callback", row.IsTracked);

        svc.SetCompleted(id, true);
        Check("completed task is not in progress", svc.IsCompleted(id) && !svc.IsInProgress(id));
        svc.SetInProgress(id, true);
        Check("in-progress replaces completed", !svc.IsCompleted(id) && svc.IsInProgress(id));
        svc.SetCompleted(id, true);
        Check("completing clears in-progress", svc.IsCompleted(id) && !svc.IsInProgress(id));
        svc.SetInProgress(id, false);
        Check("clearing in-progress does not resurrect completed", svc.IsCompleted(id) && !svc.IsInProgress(id));

        svc.SetTrackerState(id, QuestState.NotStarted);
        Check("not started clears all state", !svc.IsCompleted(id) && !svc.IsInProgress(id) && !svc.IsTracked(id));
        svc.SetTrackerState(id, QuestState.InProgress);
        Check("in-progress is on the map", svc.IsInProgress(id) && !svc.IsCompleted(id) && svc.IsTracked(id));
        Check("in-progress exposes map markers through the single source of truth",
            svc.TrackedIdsInScope().Contains(id) || !svc.MatchesScope(svc.Quests.First(q => q.Id == id)));
        svc.SetTrackerState(id, QuestState.Completed);
        Check("completing removes it from the map", svc.IsCompleted(id) && !svc.IsInProgress(id) && !svc.IsTracked(id));

        // There is no "sync off" any more: the map always mirrors in-progress.
        changed = 0;
        svc.SetTrackerState(id, QuestState.InProgress);
        Check("in-progress shows on the map", svc.IsInProgress(id) && svc.IsTracked(id));
        Check("tracker in-progress emits one event", changed == 1, changed.ToString());
        changed = 0;
        svc.SetTrackerState(id, QuestState.Completed);
        Check("completing hides from the map", svc.IsCompleted(id) && !svc.IsTracked(id));
        Check("single tracker transition emits one event", changed == 1, changed.ToString());
        svc.SetTrackerState(id, QuestState.NotStarted);
        Check("not started hides from the map", !svc.IsCompleted(id) && !svc.IsInProgress(id) && !svc.IsTracked(id));

        changed = 0;
        svc.SetTrackerState(id, QuestState.InProgress);
        changed = 0;
        svc.ApplyTrackerCompleted(new[] { id, id, second });
        Check("batch completion clears in-progress and map visibility", svc.IsCompleted(id) && svc.IsCompleted(second)
            && !svc.IsInProgress(id) && !svc.IsTracked(id));
        Check("batch completion emits one event even with duplicate ids", changed == 1, changed.ToString());
        changed = 0;
        svc.ApplyTrackerCompleted(Array.Empty<string>());
        Check("empty batch emits no event", changed == 0, changed.ToString());

        // Map visibility is the in-progress state: every map filter that uses it
        // must agree, and no separate "tracked" flag survives a save.
        svc.FlushProgress();
        var savedFile = File.ReadAllText(AppPaths.QuestProgressFile(QuestModes.Pvp));
        Check("saved progress no longer writes a tracked list",
            !savedFile.Contains("\"tracked\"", StringComparison.Ordinal) && savedFile.Contains("\"inProgress\"", StringComparison.Ordinal));

        // Legacy progress file: a tracked-but-unfinished task loads as
        // in-progress (so its map pins appear), while a completed tracked task
        // stays completed and never comes back to the map.
        File.WriteAllText(AppPaths.QuestProgressFile(QuestModes.Pvp),
            "{\"completed\":{\"" + second + "\":true},\"tracked\":[\"" + id + "\",\"" + second + "\"]}");
        svc.Load();
        Check("legacy tracked unfinished task loads as in-progress and visible on map",
            svc.IsInProgress(id) && svc.IsTracked(id) && !svc.IsCompleted(id));
        Check("legacy tracked completed task stays completed and off the map",
            svc.IsCompleted(second) && !svc.IsInProgress(second) && !svc.IsTracked(second));

        // Restore the progress saved a moment ago so the reload assertion below
        // keeps testing the real three states rather than this legacy fixture.
        File.WriteAllText(AppPaths.QuestProgressFile(QuestModes.Pvp), savedFile);
        svc.Load();
        svc.SetMode(QuestModes.Pve);
        Check("other mode does not see PVP completion", !svc.IsCompleted(id));
        svc.SetMode(QuestModes.Pvp);
        Check("three states survive reload from PVP file", svc.IsCompleted(id) && svc.IsCompleted(second)
            && !svc.IsInProgress(id) && !svc.IsTracked(id),
            $"first={svc.IsCompleted(id)} second={svc.IsCompleted(second)} inProgress={svc.IsInProgress(id)} tracked={svc.IsTracked(id)} file={File.ReadAllText(AppPaths.QuestProgressFile(QuestModes.Pvp))}");
    }

    private static void CheckResetIsolation(string probe)
    {
        var bundle = new ProgressBundle
        {
            Format = ProgressBundleFormat.Current,
            ExportedAt = new DateTime(2026, 12, 2, 8, 30, 0),
        };
        bundle.Modes[QuestModes.Pvp] = new QuestProgressFile
        {
            Completed = new Dictionary<string, bool> { ["pvp-done"] = true },
            InProgress = new List<string> { "pvp-doing" },
            StoryDone = new List<string> { "ch" },
        };
        bundle.Modes[QuestModes.Pvps] = new QuestProgressFile
        {
            Completed = new Dictionary<string, bool> { ["pvps-done"] = true },
        };
        bundle.Modes[QuestModes.Pve] = new QuestProgressFile
        {
            Completed = new Dictionary<string, bool> { ["pve-done"] = true },
            InProgress = new List<string> { "pve-doing" },
        };
        ProgressBundleService.Import(bundle);
        var settingsPath = AppPaths.SettingsFile;
        var legacyPath = AppPaths.QuestProgressFile();
        File.WriteAllText(settingsPath, "settings-sentinel");
        File.WriteAllText(legacyPath, "legacy-sentinel");
        var pvpPath = AppPaths.QuestProgressFile(QuestModes.Pvp);
        var before = File.ReadAllText(pvpPath);

        var (backup, summary) = ProgressBundleService.ResetMode(QuestModes.Pvp);
        Check("reset backs up the selected PVP file", backup.Length > 0 && Directory.Exists(backup)
            && File.Exists(Path.Combine(backup, Path.GetFileName(pvpPath))), backup);
        Check("reset backup is byte-for-byte old progress",
            backup.Length > 0 && File.Exists(Path.Combine(backup, Path.GetFileName(pvpPath)))
                && File.ReadAllText(Path.Combine(backup, Path.GetFileName(pvpPath))) == before);
        Check("reset summary describes old progress", summary.Contains("已完成 1") && summary.Contains("进行中 1"), summary);
        var after = ProgressBundleService.Export();
        Check("reset empties all PVP counters", after.Modes[QuestModes.Pvp].Completed.Count == 0
            && after.Modes[QuestModes.Pvp].InProgress.Count == 0
            && after.Modes[QuestModes.Pvp].Tracked is null
            && after.Modes[QuestModes.Pvp].StoryDone.Count == 0);
        Check("reset leaves PVPS progress intact",
            after.Modes[QuestModes.Pvps].Completed.TryGetValue("pvps-done", out var keepPvps) && keepPvps);
        Check("reset leaves PVE progress intact",
            after.Modes[QuestModes.Pve].Completed.TryGetValue("pve-done", out var keepPve) && keepPve
            && after.Modes[QuestModes.Pve].InProgress.SequenceEqual(new[] { "pve-doing" }));
        Check("reset leaves settings and legacy progress untouched",
            File.ReadAllText(settingsPath) == "settings-sentinel" && File.ReadAllText(legacyPath) == "legacy-sentinel");
        // Missing PVP file must stay missing-to-service instead of reseeding from legacy.
        var svc = new QuestService();
        svc.Load();
        svc.SetFactions(new Dictionary<string, string> { [QuestModes.Pvp] = "bear" });
        svc.SetMode(QuestModes.Pvp);
        Check("reset PVP does not reseed from legacy checklist", !svc.IsCompleted("pvp-done") && svc.TotalCount > 0);

        var pvpsPath = AppPaths.QuestProgressFile(QuestModes.Pvps);
        File.Delete(pvpsPath);
        var (missingBackup, _) = ProgressBundleService.ResetMode(QuestModes.Pvps);
        Check("reset without an old file writes a fresh empty file",
            missingBackup.Length == 0 && File.Exists(pvpsPath)
            && ProgressBundleService.Export().Modes[QuestModes.Pvps].Completed.Count == 0);

        var invalidMode = false;
        try { ProgressBundleService.ResetMode("nightmare"); }
        catch (ArgumentException) { invalidMode = true; }
        Check("reset rejects an unknown mode", invalidMode);

        var pvePath = AppPaths.QuestProgressFile(QuestModes.Pve);
        File.WriteAllText(pvePath, "{broken-progress");
        Check("damaged progress summary warns before reset", ProgressBundleService.DescribeMode(QuestModes.Pve).Contains("无法读取"));
        var (badBackup, _) = ProgressBundleService.ResetMode(QuestModes.Pve);
        Check("damaged file is backed up before reset",
            badBackup.Length > 0
            && File.ReadAllText(Path.Combine(badBackup, Path.GetFileName(pvePath))) == "{broken-progress");
        Check("reset after damage leaves valid empty progress", ProgressBundleService.Export().Modes[QuestModes.Pve].Completed.Count == 0);
        CheckPendingWriteSafety();
    }

    private static void CheckPendingWriteSafety()
    {
        // Reproduce the reset race without sleeping before the reset: a task is
        // ticked (scheduling the 600 ms debounce), then the selected mode is
        // reset and the live service reloads. The stale timer must not resurrect
        // the progress that reset just backed up and deleted.
        var svc = new QuestService();
        svc.Load();
        svc.SetMode(QuestModes.Pvp);
        if (svc.Quests.Count < 2) return;
        var a = svc.Quests[0].Id;
        var b = svc.Quests[1].Id;
        svc.SetTrackerState(a, QuestState.Completed);
        ProgressBundleService.ResetMode(QuestModes.Pvp);
        svc.Load();
        Check("live service clears state immediately after reset", !svc.IsCompleted(a) && svc.CompletedCount == 0);
        Thread.Sleep(850);
        var afterReset = ProgressBundleService.Export();
        Check("stale debounce cannot write old progress after reset reload",
            afterReset.Modes[QuestModes.Pvp].Completed.Count == 0
            && afterReset.Modes[QuestModes.Pvp].InProgress.Count == 0);

        // Pending edits belong to the mode that was left. Switching must flush
        // them to PVP before PVE is loaded; otherwise the old timer may write
        // the new mode's dictionary into PVP's file.
        svc.SetTrackerState(a, QuestState.Completed);
        svc.SetMode(QuestModes.Pve);
        svc.SetTrackerState(b, QuestState.InProgress);
        svc.SetMode(QuestModes.Pvp);
        Thread.Sleep(850);
        var modes = ProgressBundleService.Export();
        Check("mode switch flushes pending edits to the mode being left",
            modes.Modes[QuestModes.Pvp].Completed.ContainsKey(a)
            && !modes.Modes[QuestModes.Pvp].Completed.ContainsKey(b)
            && !modes.Modes[QuestModes.Pvp].InProgress.Contains(b));
        Check("mode switch flushes pending edits to the new mode separately",
            modes.Modes[QuestModes.Pve].InProgress.Contains(b)
            && !modes.Modes[QuestModes.Pve].Completed.ContainsKey(a)
            && !modes.Modes[QuestModes.Pve].Completed.ContainsKey(b));

        // Startup sets the saved mode BEFORE the first Load. CurrentMode still
        // defaults to PVP then, so flushing eagerly there would replace the
        // player's real PVP file with the empty, not-yet-loaded in-memory sets.
        var beforeStartup = File.ReadAllText(AppPaths.QuestProgressFile(QuestModes.Pvp));
        var startup = new QuestService();
        startup.SetMode(QuestModes.Pve);
        startup.Load();
        Check("startup into another mode keeps saved PVP progress", File.ReadAllText(AppPaths.QuestProgressFile(QuestModes.Pvp)) == beforeStartup
            && ProgressBundleService.Export().Modes[QuestModes.Pvp].Completed.ContainsKey(a)
            && startup.CurrentMode == QuestModes.Pve && !startup.IsCompleted(a));
    }

    private static QuestTrackerEntry E(string tier, string faction, params (string Kind, int Need, string[] Tasks)[] groups) => new()
    {
        Tier = tier,
        Faction = faction,
        Prerequisites = groups.Select(g => new TrackerPrereqGroup
        {
            Kind = g.Kind, Need = g.Need, Tasks = g.Tasks.ToList(),
        }).ToList(),
    };

    private static void CheckAutoComplete()
    {
        var entries = new Dictionary<string, QuestTrackerEntry>(StringComparer.OrdinalIgnoreCase)
        {
            ["T"] = E("core", "bear", ("complete", 1, new[] { "A" })),
            ["A"] = E("ll1", "bear", ("complete", 1, new[] { "B" }), ("accept", 1, new[] { "OnlyAccept" })),
            ["B"] = E("ll1", "", ("complete", 1, new[] { "C" })),
            ["C"] = E("core", "usec"),
            ["OnlyAccept"] = E("ll2", "bear"),
        };
        var all = entries.Keys.Concat(new[] { "Out" }).ToArray();
        var chain = QuestTrackerService.AutoComplete("T", all, new[] { "T" }, Array.Empty<string>(), entries);
        Check("chain fills transitive complete prerequisites", chain.Fill.SequenceEqual(new[] { "A", "B", "C" }), string.Join(",", chain.Fill));
        Check("chain leaves accept-only prerequisites alone", !chain.Fill.Contains("OnlyAccept"));
        Check("successful chain reports no unmet slots", chain.Unmet == 0, chain.Unmet.ToString());
        var filled = new HashSet<string>(chain.Fill) { "T" };
        Check("completed or target tasks are never suggested", !chain.Fill.Contains("T") && !chain.Fill.Contains("OnlyAccept"));

        var diamond = new Dictionary<string, QuestTrackerEntry>(StringComparer.OrdinalIgnoreCase)
        {
            ["D"] = E("ll1", "", ("complete", 2, new[] { "L", "R" })),
            ["L"] = E("ll1", "", ("complete", 1, new[] { "Shared" })),
            ["R"] = E("ll1", "", ("complete", 1, new[] { "Shared" })),
            ["Shared"] = E("core", "", ("complete", 1, new[] { "D" })),
        };
        var graph = QuestTrackerService.AutoComplete("D", diamond.Keys, new[] { "D" }, Array.Empty<string>(), diamond);
        Check("diamond and cycle fill once each", graph.Fill.Count == 3 && graph.Fill.Distinct().Count() == 3
            && graph.Fill.SequenceEqual(new[] { "L", "Shared", "R" }), string.Join(",", graph.Fill));

        var multi = new Dictionary<string, QuestTrackerEntry>(StringComparer.OrdinalIgnoreCase)
        {
            ["M"] = E("ll2", "", ("complete", 2, new[] { "A", "B", "C" }), ("complete", 1, new[] { "D" })),
            ["A"] = E("ll1", ""), ["B"] = E("ll1", ""), ["C"] = E("ll1", ""), ["D"] = E("ll1", ""),
        };
        var m = QuestTrackerService.AutoComplete("M", multi.Keys, new[] { "M" }, Array.Empty<string>(), multi);
        Check("need-two fills only missing slots then next group", m.Fill.SequenceEqual(new[] { "A", "B", "D" }) && m.Unmet == 0,
            string.Join(",", m.Fill));
        var mScope = QuestTrackerService.AutoComplete("M", new[] { "M", "A", "B", "C" }, new[] { "M" }, Array.Empty<string>(), multi);
        Check("out-of-scope prerequisites remain unmet", mScope.Fill.SequenceEqual(new[] { "A", "B" }) && mScope.Unmet == 1,
            $"{string.Join(",", mScope.Fill)} unmet={mScope.Unmet}");
        var mPartial = QuestTrackerService.AutoComplete("M", multi.Keys, new[] { "M", "A" }, Array.Empty<string>(), multi);
        Check("partially met group reports only remaining unmet slots", mPartial.Fill.SequenceEqual(new[] { "B", "D" }) && mPartial.Unmet == 0,
            $"{string.Join(",", mPartial.Fill)} unmet={mPartial.Unmet}");

        var f = new Dictionary<string, QuestTrackerEntry>(StringComparer.OrdinalIgnoreCase)
        {
            ["F"] = E("ll2", "bear", ("complete", 1, new[] { "Usec", "Neutral", "Unknown", "Doing" })),
            ["Usec"] = E("ll1", "usec"), ["Neutral"] = E("ll1", ""), ["Unknown"] = E("ll1", ""),
            ["Doing"] = E("ll1", ""),
        };
        var choice = QuestTrackerService.AutoComplete("F", f.Keys, new[] { "F" }, new[] { "Doing" }, f);
        Check("in-progress candidate chosen first", choice.Fill.SequenceEqual(new[] { "Doing" }), string.Join(",", choice.Fill));
        var faction = QuestTrackerService.AutoComplete("F", f.Keys, new[] { "F" }, Array.Empty<string>(), f);
        Check("known neutral beats unknown; opposite faction excluded", faction.Fill.SequenceEqual(new[] { "Neutral" }),
            string.Join(",", faction.Fill));

        var missing = new Dictionary<string, QuestTrackerEntry>(StringComparer.OrdinalIgnoreCase)
        {
            ["N"] = E("ll2", "", ("complete", 2, new[] { "Known", "Absent" })),
            ["Known"] = E("ll1", ""),
        };
        var unmet = QuestTrackerService.AutoComplete("N", missing.Keys, new[] { "N" }, Array.Empty<string>(), missing);
        Check("missing prerequisite definition still fills what is known and counts unmet",
            unmet.Fill.SequenceEqual(new[] { "Known" }) && unmet.Unmet == 1, $"{string.Join(",", unmet.Fill)} unmet={unmet.Unmet}");
        var targetMissing = QuestTrackerService.AutoComplete("None", all, Array.Empty<string>(), Array.Empty<string>(), entries);
        Check("unknown target is a safe no-op", targetMissing.Fill.Count == 0 && targetMissing.Unmet == 0);
        var nullEntries = QuestTrackerService.AutoComplete("T", all, new[] { "T" }, Array.Empty<string>(), null);
        Check("missing definition map is a safe no-op", nullEntries.Fill.Count == 0 && nullEntries.Unmet == 0);

        var settings = new AppSettings();
        Check("tracker settings default to safe useful values",
            settings.AutoCompletePrerequisites && !settings.ShowTaskHud
            && settings.TaskHudX is null && settings.TaskHudY is null && settings.TaskHudWidth is null && settings.TaskHudHeight is null);
        settings.TaskHudWidth = 20;
        settings.TaskHudHeight = 5000;
        settings.TaskHudX = 30000;
        settings.TaskHudY = -30000;
        settings.Normalize();
        Check("HUD size and coordinates are clamped when normalized",
            settings.TaskHudWidth == 240 && settings.TaskHudHeight == 800
            && settings.TaskHudX == 20000 && settings.TaskHudY == -20000);
        settings.QuestMode = "pve";
        settings.QuestFaction["pvp"] = "bear";
        settings.Normalize();
        Check("mode normalizes and missing faction picks stay absent",
            settings.QuestMode == QuestModes.Pve && !settings.QuestFaction.ContainsKey(QuestModes.Pvps));
        settings.QuestMode = QuestModes.Pvp;
        var clone = settings.Clone();
        clone.TaskHudX = 1;
        Check("settings clone owns its HUD and mode fields", settings.TaskHudX == 20000 && clone.TaskHudX == 1);
        var defaults = new AppSettings { TaskHudWidth = 10, TaskHudHeight = 2 };
        defaults.Normalize();
        Check("absent HUD dimensions receive default clamped size", defaults.TaskHudWidth == 240 && defaults.TaskHudHeight == 140,
            $"{defaults.TaskHudWidth}x{defaults.TaskHudHeight}");
    }

    private static bool ParseThrows(string json)
    {
        try
        {
            ProgressBundleService.Parse(json);
            return false;
        }
        catch (InvalidDataException)
        {
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static void Check(string name, bool ok, string? detail = null)
    {
        if (!ok) _failures++;
        Console.WriteLine($"[{(ok ? "PASS" : "FAIL")}] {name}{(detail is null ? "" : "  (" + detail + ")")}");
    }
}
