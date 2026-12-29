using System.Text.Json;
using TarkovAtlas;
using TarkovAtlas.Models;

// Data-layer checks that do not need a display: projection round-trips,
// localized names, marker counts, quest/map scoping and tracked markers,
// plus the invariant that each image rectangle agrees with its declared bounds.
internal static class DataChecks
{
    private static int _failures;
    private static int _known;

    public static int Main()
    {
        var assets = Path.Combine(AppContext.BaseDirectory, "Assets");
        Check("mapdata.json exists", File.Exists(Path.Combine(assets, "maps", "mapdata.json")));
        Check("quests.json exists", File.Exists(Path.Combine(assets, "quests.json")));

        var manifest = JsonSerializer.Deserialize(
            File.ReadAllText(Path.Combine(assets, "maps", "mapdata.json")),
            AppJsonContext.Default.MapManifest);
        var quests = JsonSerializer.Deserialize(
            File.ReadAllText(Path.Combine(assets, "quests.json")),
            AppJsonContext.Default.QuestDatabase);

        Check("manifest parsed", manifest is not null);
        Check("quest db parsed", quests is not null);
        if (manifest is null || quests is null) return 1;

        Check("14 maps", manifest.Maps.Count == 14, manifest.Maps.Count.ToString());
        Check("traders listed", manifest.Traders.Count >= 10, manifest.Traders.Count.ToString());
        Check("tasks loaded", quests.Quests.Count > 400, quests.Quests.Count.ToString());

        // Raid-mode tagging: without it every mode shows the same mixed list.
        // PVE has ~30 exclusive tasks, PVP has ~30 the other way, and the season
        // list overlaps both without being a superset (own variants, and ~30
        // PVP-zone tasks missing).
        var modeCounts = new[] { QuestModes.Pvp, QuestModes.Pvps, QuestModes.Pve }
            .Select(m => quests.Quests.Count(q => QuestModes.Matches(q, m)))
            .ToArray();
        Check("every task is tagged with a raid mode",
            quests.Quests.All(q => q.Modes.Count > 0),
            $"{quests.Quests.Count(q => q.Modes.Count == 0)} untagged");
        Check("pvp/pve rosters are both substantial",
            modeCounts[0] > 400 && modeCounts[2] > 400,
            $"pvp={modeCounts[0]} pve={modeCounts[2]}");
        // PVP S is the season list, not PVP ∪ season. A superset would pass
        // every task-tag check while still showing both copies of a same-title
        // task that only exists once per list (圣诞晚餐 PVP + 赛季).
        Check("pvps is the season-tagged roster",
            quests.Quests.Count(q => QuestModes.Matches(q, QuestModes.Pvps)) ==
            quests.Quests.Count(q => q.Modes.Contains("season")),
            $"pvps={modeCounts[1]} season={quests.Quests.Count(q => q.Modes.Contains("season"))}");
        Check("pvps leaves out pvp-only tasks",
            quests.Quests.Any(q => q.Modes.Contains("pvp") && !q.Modes.Contains("season")) &&
            quests.Quests.Where(q => q.Modes.Contains("pvp") && !q.Modes.Contains("season"))
                .All(q => !QuestModes.Matches(q, QuestModes.Pvps)),
            $"pvp-only={quests.Quests.Count(q => q.Modes.Contains("pvp") && !q.Modes.Contains("season"))}");
        Check("pvp and pve are not the same roster",
            quests.Quests.Any(q => QuestModes.Matches(q, QuestModes.Pvp) && !QuestModes.Matches(q, QuestModes.Pve)) &&
            quests.Quests.Any(q => QuestModes.Matches(q, QuestModes.Pve) && !QuestModes.Matches(q, QuestModes.Pvp)),
            $"pve-only={quests.Quests.Count(q => QuestModes.Matches(q, QuestModes.Pve) && !QuestModes.Matches(q, QuestModes.Pvp))}");

        // Loot/cache markers only appear at a per-map zoom gate. The gate flips
        // to the small-map value below a world-footprint cut-off, so a bounds
        // edit that moves a map across it silently changes when its loot shows
        // up. Pin the current classification.
        var smallMaps = manifest.Maps
            .Where(m => m.IsSmallMap)
            .Select(m => $"{m.Key}({m.WorldArea / 1000:0}k)")
            .OrderBy(s => s, StringComparer.Ordinal)
            .ToList();
        Check("small maps use the 2x loot gate",
            string.Join(",", smallMaps.Select(s => s.Split('(')[0])) == "factory,icebreaker,the-lab,the-labyrinth",
            string.Join(",", smallMaps));

        // All names localized (no raw "extension Name" artifacts).
        var badNames = manifest.Maps.Where(m => m.Name.Contains(" Name") || m.NameEn.Contains(" Name")).ToList();
        Check("map names localized", badNames.Count == 0,
            string.Join(",", badNames.Select(m => m.Key)));

        // English secondary names are real English, not ids.
        var badEn = manifest.Maps.Where(m => m.NameEn.Length == 0 || m.NameEn.All(char.IsDigit)).ToList();
        Check("english names present", badEn.Count == 0, string.Join(",", badEn.Select(m => m.Key)));

        // Projection must round-trip through the inverse for every map. With a
        // spline correction the mapping is intentionally non-invertible-by-affine,
        // so only the plain-affine maps must round-trip exactly.
        foreach (var map in manifest.Maps.Where(m => m.Spline is null))
        {
            var px = map.GameToImage(map.MinX, map.MinZ);
            var back = map.ImageToGame(px.X, px.Y);
            var ok = Math.Abs(back.X - map.MinX) < 0.5 && Math.Abs(back.Z - map.MinZ) < 0.5;
            Check($"affine roundtrip {map.Key}", ok, $"{back.X:0.0},{back.Z:0.0} vs {map.MinX:0.0},{map.MinZ:0.0}");

            // Every corner must land inside the image bounds. Only meaningful for
            // an axis-aligned affine: a rotated image is a tilted rectangle, so
            // the corners of its world-space bbox fall outside it by design. The
            // spline also warps the frame locally, so it skips this check too.
            // The legacy locator's radial correction is also non-affine: like
            // the spline, it bends the frame so an axis-aligned world bbox
            // corner need not project inside the rectangle.
            if (Math.Abs(map.Affine[1]) < 1e-9 && Math.Abs(map.Affine[3]) < 1e-9
                && map.Spline is null && map.CorrectionPoints.Count == 0)
            {
                foreach (var (gx, gz) in new[] { (map.MinX, map.MinZ), (map.MaxX, map.MinZ), (map.MinX, map.MaxZ), (map.MaxX, map.MaxZ) })
                {
                    var p = map.GameToImage(gx, gz);
                    var inside = p.X >= -1 && p.Y >= -1 && p.X <= map.Width + 1 && p.Y <= map.Height + 1;
                    if (!inside)
                    {
                        Check($"corner inside image {map.Key}", false, $"{gx:0},{gz:0} -> {p.X:0},{p.Y:0} of {map.Width}x{map.Height}");
                    }
                }
            }
        }

        // ---- geometry consistency ------------------------------------------
        // The bitmap rectangle (via the affine) and the declared bounds must
        // describe the same world area, and every marker has to land inside both.
        var knownGeometryDefects = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // Maps the tarkov.dev API serves container loot for (terminal has no
        // container table, icebreaker's loot lives on the decks not modelled
        // here). Buried caches only exist on six maps.
        var LootMaps = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "ground-zero", "customs", "factory", "woods", "interchange", "shoreline",
            "reserve", "the-lab", "lighthouse", "streets-of-tarkov", "the-labyrinth",
        };
        var CacheMaps = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "customs", "woods", "interchange", "shoreline", "lighthouse", "streets-of-tarkov",
        };
        // Upstream serves PMC insertion points for every map except the
        // Icebreaker (1.2 map, the snapshot only has bot/boss entries there).
        // Same class of guard as loot/caches: the scav-strict filter must not
        // silently zero a served map's spawn layer.
        var SpawnMaps = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "ground-zero", "customs", "factory", "woods", "interchange", "shoreline",
            "reserve", "the-lab", "lighthouse", "streets-of-tarkov", "the-labyrinth", "terminal",
        };
        foreach (var map in manifest.Maps)
        {
            var known = knownGeometryDefects.Contains(map.Key);
            var (dx, dz) = BoundsMismatch(map);
            Report(known, $"image rect matches bounds {map.Key}", dx <= 0.5 && dz <= 0.5,
                $"{dx:0.0} m on x, {dz:0.0} m on z");

            // The view fits Content, so a wrong rect would crop or letterbox the
            // map. It is a pixel rect and must exist inside the canvas.
            var contentOk = map.HasContent
                && map.ContentMinX >= -1 && map.ContentMinZ >= -1
                && map.ContentMaxX <= map.Width + 1 && map.ContentMaxZ <= map.Height + 1;
            Check($"content rect inside canvas {map.Key}", contentOk,
                $"{map.ContentMinX:0},{map.ContentMinZ:0} .. {map.ContentMaxX:0},{map.ContentMaxZ:0} of {map.Width}x{map.Height}");

            var markers = new List<(double X, double Z)>();
            markers.AddRange(map.Extracts.Select(e => (e.X, e.Z)));
            markers.AddRange(map.Spawns.Select(s => (s.X, s.Z)));
            markers.AddRange(map.Bosses.SelectMany(b => b.Points).Select(p => (p.X, p.Z)));
            markers.AddRange(map.Transits.Select(t => (t.X, t.Z)));
            markers.AddRange(map.Btrs.Select(b => (b.X, b.Z)));

            // The legend only offers a BTR row when the map has stops, so a
            // pipeline regression that drops the data silently removes the
            // toggle. The BTR serves exactly these three maps in 1.3.
            if (map.Key is "woods" or "lighthouse" or "streets-of-tarkov")
            {
                Check($"btr stops present {map.Key}", map.Btrs.Count > 0,
                    $"{map.Btrs.Count} stops");
                Check($"btr stop names {map.Key}",
                    map.Btrs.All(b => !string.IsNullOrWhiteSpace(b.Name)));
            }

            // Same class of regression bit loot/caches once (an indentation
            // slip zeroed every map and the suite stayed green): maps the API
            // actually serves must never come out of the pipeline empty.
            if (LootMaps.Contains(map.Key))
            {
                Check($"loot spots present {map.Key}", map.Loot.Count > 0,
                    $"{map.Loot.Count} spots");
            }
            if (CacheMaps.Contains(map.Key))
            {
                Check($"buried caches present {map.Key}", map.Caches.Count > 0,
                    $"{map.Caches.Count} caches");
            }
            if (SpawnMaps.Contains(map.Key))
            {
                Check($"pmc spawns present {map.Key}", map.Spawns.Count > 0,
                    $"{map.Spawns.Count} points");
                Check($"no scav-side spawns {map.Key}",
                    map.Spawns.All(s => !string.Equals(s.Side, "scav", StringComparison.OrdinalIgnoreCase)),
                    $"{map.Spawns.Count(s => string.Equals(s.Side, "scav", StringComparison.OrdinalIgnoreCase))} scav");
            }

            // Floor-filtered markers need their world height. A point without y
            // falls back to "draw on every floor" (the old behaviour, no crash),
            // so guard the pipeline output instead: missing heights would be
            // invisible in the app until someone compared floors by hand.
            if (map.Loot.Count > 0) CheckHeights($"loot heights {map.Key}", map.Loot);
            if (map.Caches.Count > 0) CheckHeights($"cache heights {map.Key}", map.Caches);
            if (map.Spawns.Count > 0) CheckHeights($"spawn heights {map.Key}", map.Spawns);

            // A few assets legitimately sit just past the edge (factory has 7).
            const int allowedOutliers = 8;
            var outsideBounds = markers.Count(m => !map.Contains(m.X, m.Z));
            var outsideImage = markers.Count(m =>
            {
                var p = map.GameToImage(m.X, m.Z);
                return p.X < -1 || p.Y < -1 || p.X > map.Width + 1 || p.Y > map.Height + 1;
            });
            Report(known, $"markers inside bounds {map.Key}", outsideBounds <= allowedOutliers,
                $"{outsideBounds}/{markers.Count} outside");
            Report(known, $"markers inside image {map.Key}", outsideImage <= allowedOutliers,
                $"{outsideImage}/{markers.Count} outside");
        }

        // Maps the user cares about must have extracts.
        foreach (var key in new[] { "customs", "factory", "woods", "interchange", "shoreline", "reserve", "streets-of-tarkov" })
        {
            var m = manifest.Maps.FirstOrDefault(x => x.Key == key);
            Check($"extracts {key}", m is not null && m.Extracts.Count > 0, m?.Extracts.Count.ToString() ?? "no map");
            Check($"bosses {key}", m is not null && m.Bosses.Count > 0, m?.Bosses.Count.ToString() ?? "no map");
        }

        // Extract factions must be one of the three known values.
        var badFaction = manifest.Maps.SelectMany(m => m.Extracts)
            .Count(e => e.Faction is not ("pmc" or "scav" or "shared"));
        Check("extract factions valid", badFaction == 0, badFaction.ToString());

        // Every extract/quest coordinate must fall inside its map's bounds.
        foreach (var m in manifest.Maps)
        {
            var outside = m.Extracts.Count(e => !m.Contains(e.X, e.Z, 40));
            Check($"extracts inside bounds {m.Key}", outside == 0, $"{outside} outside");
        }

        // Quest localization + multi-map detection.
        var chinese = quests.Quests.Count(q => q.Name.Any(c => c >= 0x4E00 && c <= 0x9FFF));
        Check("quest names localized", chinese > 400, chinese.ToString());

        var withZones = quests.Quests.Count(q => q.HasAnyZones);
        // Lower bound above the tarkov.dev-only figure (~222): pxaffine.json is
        // committed, so the site-pixel overlay must keep contributing pins for
        // the 2026 tasks td does not cover. Silent loss of that layer (bad fit,
        // dropped file) regresses the map and the app would look fine.
        Check("quests carry coordinates", withZones > 240, withZones.ToString());

        var multi = quests.Quests.Where(q => q.ZoneMaps.Count() > 1).ToList();
        Check("multi-map quests exist", multi.Count > 0, multi.Count.ToString());

        // Prerequisite relations. They were silently zero for months: the site
        // labels the link with a Chinese state while build_data filtered on
        // "complete"/"active", so every edge was dropped and nothing failed.
        // 225 tasks carry at least one prerequisite in the current snapshot;
        // anything near zero means the parser vocabulary drifted again.
        var knownIds = quests.Quests.Select(q => q.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var withPrereqs = quests.Quests.Where(q => q.Prerequisites.Count > 0).ToList();
        Check("tasks carry prerequisites", withPrereqs.Count > 150, withPrereqs.Count.ToString());
        var badPrereq = withPrereqs
            .SelectMany(q => q.Prerequisites.Select(p => (Quest: q.Id, Pre: p)))
            .Where(x => !knownIds.Contains(x.Pre))
            .Select(x => $"{x.Quest}->{x.Pre}")
            .ToList();
        Check("prerequisites resolve to known tasks", badPrereq.Count == 0,
            string.Join(",", badPrereq.Take(5)));

        // Faction tagging. BEAR and USEC each own a small batch of exclusive
        // chains that the other side never receives, and the two variants often
        // share a title (枪匠 - AKM / 枪匠 - M4A1), so the tag is the only thing
        // that distinguishes them. A snapshot that lost `factionName` would make
        // the whole roster look neutral and the app's switch would be a no-op.
        var badQuestFaction = quests.Quests
            .Count(q => QuestFactions.Normalize(q.Faction) != q.Faction);
        Check("quest factions valid", badQuestFaction == 0, badQuestFaction.ToString());

        var bearOnly = quests.Quests.Count(q => q.Faction == QuestFactions.Bear);
        var usecOnly = quests.Quests.Count(q => q.Faction == QuestFactions.Usec);
        var neutral = quests.Quests.Count(q => q.Faction.Length == 0);
        Check("both factions own exclusive tasks", bearOnly > 10 && usecOnly > 10,
            $"bear={bearOnly} usec={usecOnly}");
        Check("most tasks are neutral", neutral > quests.Quests.Count / 2,
            $"neutral={neutral}/{quests.Quests.Count}");
        // Faction comes from the site's task tree (data-faction). The frozen
        // tarkov.dev snapshot missed ~10 exclusives - 猎虎行动 (Tigr Safari,
        // Peacekeeper, USEC) showed up for BEAR because its tag was empty.
        var tigr = quests.Quests.FirstOrDefault(q => q.NameEn == "Tigr Safari");
        Check("Tigr Safari is tagged USEC-only",
            tigr is not null && tigr.Faction == QuestFactions.Usec,
            tigr?.Faction ?? "missing");

        // The paired chains are the reason the tag exists: a same-title BEAR and
        // USEC row must both be present (and be the opposite side).
        var factionPairs = quests.Quests
            .Where(q => q.Faction.Length > 0)
            .GroupBy(q => q.Name)
            .Count(g => g.Select(q => q.Faction).Distinct().Count() > 1);
        Check("faction chains are paired by title", factionPairs >= 4, factionPairs.ToString());
        var selfPrereq = withPrereqs.Count(q => q.Prerequisites.Contains(q.Id, StringComparer.OrdinalIgnoreCase));
        Check("no task is its own prerequisite", selfPrereq == 0, selfPrereq.ToString());

        // Boss spawn chance rides on the map label; the field used to be
        // dropped by the deserializer while the legend promised 「概率」.
        var bossTotal = manifest.Maps.Sum(m => m.Bosses.Count);
        var noChance = manifest.Maps
            .SelectMany(m => m.Bosses.Select(b => (m.Key, b.Name, b.Chance)))
            .Where(x => x.Chance is <= 0 or > 1)
            .Select(x => $"{x.Key}/{x.Name}")
            .ToList();
        Check("boss spawns exist", bossTotal >= 20, bossTotal.ToString());
        Check("boss spawn chance in (0,1]", noChance.Count == 0,
            string.Join(",", noChance.Take(5)));

        // Quest zone coordinates must be inside the referenced map.
        var byKey = manifest.Maps.ToDictionary(m => m.Key, StringComparer.OrdinalIgnoreCase);
        var zoneErrors = 0;
        foreach (var q in quests.Quests)
        {
            foreach (var zone in q.Objectives.SelectMany(o => o.Zones))
            {
                if (!byKey.TryGetValue(zone.Map, out var map)) { zoneErrors++; continue; }
                if (!map.Contains(zone.X, zone.Z, 200)) zoneErrors++;
            }
        }
        Check("quest zones inside their maps", zoneErrors == 0, zoneErrors.ToString());

        // Coordinate-scoped guide pictures: a marker click opens only the pages
        // owned by that location card. Every referenced page must exist on disk,
        // otherwise the click either lands on the wrong picture or falls back to
        // the whole gallery (the mismatch guard in build_data would silently
        // stop delivering per-spot pages at all).
        var zonesWithPages = 0;
        var badPageIndexes = new List<string>();
        var missingPageFiles = new List<string>();
        // Guide pictures now live in a content store (guides/_blobs + index.json);
        // an older package still uses guides/<id>/<n>.webp. Resolve both so the
        // gate keeps meaning "the click will find a file", not "one layout is
        // hard-coded here".
        var guideIndexPath = Path.Combine(assets, "guides", "index.json");
        Dictionary<string, string> guideIndex = new(StringComparer.OrdinalIgnoreCase);
        if (File.Exists(guideIndexPath))
        {
            try
            {
                var idx = JsonSerializer.Deserialize(File.ReadAllText(guideIndexPath),
                    AppJsonContext.Default.GuideIndex);
                if (idx?.Pages is not null) guideIndex = idx.Pages;
            }
            catch (Exception ex) { Check("guides/index.json parses", false, ex.Message); }
        }
        var useContentStore = guideIndex.Count > 0;
        string? GuideFile(string questId, int page)
        {
            if (useContentStore &&
                guideIndex.TryGetValue(questId + "/" + page, out var blob))
                return Path.Combine(assets, "guides", "_blobs", blob);
            return Path.Combine(assets, "guides", questId, page + ".webp");
        }

        foreach (var q in quests.Quests)
        {
            foreach (var zone in q.Objectives.SelectMany(o => o.Zones))
            {
                if (zone.GuidePages.Count == 0) continue;
                zonesWithPages++;
                foreach (var page in zone.GuidePages)
                {
                    if (page < 0)
                    {
                        badPageIndexes.Add($"{q.Id}:{page}");
                        continue;
                    }
                    var file = GuideFile(q.Id, page);
                    if (file is null || !File.Exists(file)) missingPageFiles.Add($"{q.Id}/{page}");
                }
            }
        }

        Check("quest zones carry guide pages", zonesWithPages > 200, zonesWithPages.ToString());
        Check("guide page indexes valid", badPageIndexes.Count == 0,
            string.Join(",", badPageIndexes.Take(5)));
        Check("guide page files bundled", missingPageFiles.Count == 0,
            string.Join(",", missingPageFiles.Take(5)));

        // A gallery that stops before the location cards do is the failure mode
        // behind "clicking a task pin shows the whole album": fetch_eftarkov used
        // to read the guide block through a fixed-size window, so a long task
        // (这是什么梗？ has 27 cards / 54 pictures) was cut off and every card past
        // the cut could not be mapped. Assert coverage against the site snapshot
        // so a truncated scrape fails the build instead of shipping quietly.
        var siteTasksPath = Path.Combine(AppContext.BaseDirectory, "site-tasks.json");
        if (File.Exists(siteTasksPath))
        {
            var truncated = new List<string>();
            // The other direction: the index must not carry pages the site
            // snapshot no longer owns. A gallery the site emptied (长路漫漫,
            // 人口过剩) or a task that left the roster used to survive every
            // rebuild, so a kill task kept opening a 40+ picture toolbox album
            // that did not belong to it. The snapshot is the sole authority:
            // a task owns exactly pages 0..len(guideImages)-1.
            var stalePages = new List<string>();
            var unexpectedTasks = new List<string>();
            var siteIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using var site = JsonDocument.Parse(File.ReadAllText(siteTasksPath));
            foreach (var t in site.RootElement.GetProperty("tasks").EnumerateArray())
            {
                var id = t.GetProperty("id").GetString() ?? "";
                if (id.Length > 0) siteIds.Add(id);
                var siteCount = t.TryGetProperty("guideImages", out var gi) && gi.ValueKind == JsonValueKind.Array
                    ? gi.GetArrayLength()
                    : 0;
                foreach (var key in guideIndex.Keys)
                {
                    if (!key.StartsWith(id + "/", StringComparison.OrdinalIgnoreCase)) continue;
                    if (!int.TryParse(key[(key.LastIndexOf('/') + 1)..], out var n) || n < 0 || n >= siteCount)
                        stalePages.Add(key);
                }
                if (!t.TryGetProperty("locations", out var locs)) continue;
                var maxIndex = -1;
                foreach (var l in locs.EnumerateArray())
                {
                    if (!l.TryGetProperty("images", out var images)) continue;
                    foreach (var p in images.EnumerateArray())
                        if (p.TryGetInt32(out var v) && v > maxIndex) maxIndex = v;
                }
                if (maxIndex < 0) continue;
                var available = guideIndex.Keys
                    .Where(k => k.StartsWith(id + "/", StringComparison.OrdinalIgnoreCase))
                    .Select(k => int.TryParse(k[(k.LastIndexOf('/') + 1)..], out var n) ? n : -1)
                    .Where(n => n >= 0)
                    .ToHashSet();
                if (!available.Contains(maxIndex))
                    truncated.Add($"{id} needs {maxIndex + 1} pages but has {available.Count}");
            }
            Check("no task gallery was truncated by the scraper",
                truncated.Count == 0, string.Join(",", truncated.Take(5)));
            // A page without a site owner is a stale gallery, not a typo: it
            // would still be reachable through HasLocalImages and the whole-
            // album fallback. Fail the build so no such page can ship.
            foreach (var key in guideIndex.Keys)
            {
                var qid = key.Contains('/') ? key[..key.LastIndexOf('/')] : key;
                if (!siteIds.Contains(qid)) unexpectedTasks.Add(key);
            }
            var stale = stalePages.Concat(unexpectedTasks).ToList();
            Check("no guide page outlives its site gallery",
                stale.Count == 0, string.Join(",", stale.Take(10)));
        }

        // The content store must not carry blobs nothing points at, and every
        // index entry must resolve — that is exactly what broke when the folders
        // were collapsed without a rebuild.
        if (useContentStore)
        {
            var blobsDir = Path.Combine(assets, "guides", "_blobs");
            var referenced = guideIndex.Values.ToHashSet(StringComparer.OrdinalIgnoreCase);
            var orphanBlobs = Directory.Exists(blobsDir)
                ? Directory.EnumerateFiles(blobsDir, "*.webp")
                    .Select(Path.GetFileName)
                    .Where(n => !referenced.Contains(n!))
                    .ToList()
                : new List<string?>();
            Check("no orphaned guide blobs", orphanBlobs.Count == 0,
                string.Join(",", orphanBlobs.Take(5)));
            var absent = referenced.Where(b => !File.Exists(Path.Combine(blobsDir, b))).ToList();
            Check("every guide blob exists", absent.Count == 0, string.Join(",", absent.Take(5)));
            var legacyDirs = Directory.EnumerateDirectories(Path.Combine(assets, "guides"))
                .Select(Path.GetFileName)
                .Count(n => n is not null && !n.Equals("_blobs", StringComparison.OrdinalIgnoreCase));
            Check("no legacy guide folders beside the store", legacyDirs == 0, legacyDirs.ToString());
        }

        // Trader avatars referenced by quests should exist on disk.
        var traderBySlug = manifest.Traders.ToDictionary(t => t.Id, t => t.Slug, StringComparer.OrdinalIgnoreCase);
        var missingAvatar = new HashSet<string>();
        foreach (var q in quests.Quests.Where(q => q.HasAnyZones))
        {
            if (!traderBySlug.TryGetValue(q.Trader, out var slug)) continue;
            var path = Path.Combine(assets, "traders", slug + ".png");
            if (!File.Exists(path)) missingAvatar.Add(slug);
        }
        Check("trader avatars bundled", missingAvatar.Count == 0, string.Join(",", missingAvatar));

        // ---- floor layers -------------------------------------------------
        var layersDir = Path.Combine(assets, "maps", "layers");
        var layerIndexPath = Path.Combine(layersDir, "index.json");
        Check("layers/index.json exists", File.Exists(layerIndexPath));

        Dictionary<string, List<MapLayer>>? layerIndex = null;
        try
        {
            if (File.Exists(layerIndexPath))
            {
                layerIndex = JsonSerializer.Deserialize(File.ReadAllText(layerIndexPath),
                    AppJsonContext.Default.DictionaryStringListMapLayer);
            }
        }
        catch (Exception ex)
        {
            Check("layers index parses", false, ex.Message);
        }
        Check("layers index parsed", layerIndex is not null);

        if (layerIndex is not null)
        {
            var layerTotal = 0;
            var missingLayerImages = new List<string>();
            var badLayerSizes = new List<string>();
            var badLayerOrder = new List<string>();
            var badExtents = new List<string>();
            var mapsWithFootprints = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var pair in layerIndex)
            {
                var mapKey = pair.Key;
                var layers = pair.Value;
                layerTotal += layers.Count;
                if (!byKey.TryGetValue(mapKey, out var owner))
                {
                    missingLayerImages.Add("unknown map:" + mapKey);
                    continue;
                }
                if (layers.Count > 1 && layers.Select(l => l.Name).Distinct().Count() != layers.Count)
                    badLayerOrder.Add(mapKey + ": duplicate names");
                for (var i = 1; i < layers.Count; i++)
                {
                    if (layers[i].Order <= layers[i - 1].Order)
                    {
                        badLayerOrder.Add(mapKey + ": order not ascending");
                        break;
                    }
                }
                // The map's own bounds, used to catch an upstream coordinate
                // change that would silently put every footprint somewhere else.
                var (mapMinX, mapMinZ, mapMaxX, mapMaxZ) =
                    (owner.MinX, owner.MinZ, owner.MaxX, owner.MaxZ);
                var boundsKnown = owner.Bounds.Length >= 4;

                foreach (var layer in layers)
                {
                    // An empty image is the map's own artwork: the ground/base
                    // level needs no extra PNG, so nothing to verify on disk.
                    var isBase = string.IsNullOrWhiteSpace(layer.Image);

                    CheckExtents(mapKey, layer, isBase, boundsKnown,
                        mapMinX, mapMinZ, mapMaxX, mapMaxZ, badExtents, mapsWithFootprints);

                    if (isBase) continue;
                    var path = Path.Combine(assets, "maps", layer.Image.Replace('/', Path.DirectorySeparatorChar));
                    if (!File.Exists(path)) { missingLayerImages.Add(layer.Image); continue; }
                    var size = ReadPngSize(path);
                    if (size is null || size.Value.Width != owner.Width || size.Value.Height != owner.Height)
                        badLayerSizes.Add($"{layer.Image} {size?.Width}x{size?.Height} vs {owner.Width}x{owner.Height}");
                    if (layer.MinHeight is not null && layer.MaxHeight is not null && layer.MinHeight > layer.MaxHeight)
                        badLayerSizes.Add(layer.Image + ": minHeight > maxHeight");
                }
            }

            Check("floor layers listed", layerTotal > 20, layerTotal.ToString());
            Check("floor layer images exist", missingLayerImages.Count == 0, string.Join(",", missingLayerImages));
            Check("floor layer images match base grid", badLayerSizes.Count == 0, string.Join("; ", badLayerSizes));
            Check("floor layer order sane", badLayerOrder.Count == 0, string.Join(",", badLayerOrder));
            Check("floor layer extents sane", badExtents.Count == 0, string.Join("; ", badExtents.Take(6)));

            // Auto-layer needs real footprints on the maps rebuilt from upstream.
            // A regression here means the picker silently falls back to height
            // bands, i.e. the Customs hill / Reserve bunker bugs come back.
            foreach (var key in new[]
                     {
                         "customs", "reserve", "interchange", "shoreline",
                     })
            {
                Check($"floor extents present {key}", mapsWithFootprints.Contains(key));
            }
        }

        // ---- hazards -------------------------------------------------------
        var hazardsPath = Path.Combine(assets, "maps", "hazards.json");
        Check("hazards.json exists", File.Exists(hazardsPath));
        Dictionary<string, List<HazardZone>>? hazards = null;
        try
        {
            if (File.Exists(hazardsPath))
            {
                hazards = JsonSerializer.Deserialize(File.ReadAllText(hazardsPath),
                    AppJsonContext.Default.DictionaryStringListHazardZone);
            }
        }
        catch (Exception ex)
        {
            Check("hazards parses", false, ex.Message);
        }
        Check("hazards parsed", hazards is not null);
        if (hazards is not null)
        {
            var hazardTotal = hazards.Values.Sum(v => v.Count);
            var badHazard = new List<string>();
            foreach (var (mapKey, zones) in hazards)
            {
                if (!byKey.TryGetValue(mapKey, out var owner)) { badHazard.Add("unknown map:" + mapKey); continue; }
                foreach (var zone in zones)
                {
                    if (zone.Points.Count < 3) { badHazard.Add(mapKey + ": <3 points"); continue; }
                    if (zone.Type is not ("minefield" or "sniper" or "hazard"))
                        badHazard.Add($"{mapKey}: bad type {zone.Type}");
                    if (zone.Points.Any(p => !owner.Contains(p.X, p.Z, 200)))
                        badHazard.Add(mapKey + ": point outside bounds");
                }
            }
            Check("hazards present", hazardTotal > 100, hazardTotal.ToString());
            Check("hazards well formed", badHazard.Count == 0, string.Join("; ", badHazard.Take(5)));

            // Area-level generic hazards are drawn as a single warning marker
            // instead of a filled polygon (see HazardRules). Only the Labyrinth
            // has one upstream; flag any other map so a new giant box cannot
            // silently blanket the map again.
            var areaLevel = new List<string>();
            foreach (var (mapKey, zones) in hazards)
            {
                if (!byKey.TryGetValue(mapKey, out var owner)) continue;
                foreach (var zone in zones.Where(z => HazardRules.IsAreaLevel(z, owner)))
                {
                    var share = HazardRules.Area(zone.Points) / Math.Max(1, HazardRules.Area(owner));
                    areaLevel.Add($"{mapKey} {share:P1}");
                }
            }
            var unexpected = areaLevel
                .Where(x => !x.StartsWith("the-labyrinth ", StringComparison.Ordinal))
                .ToList();
            Check("no unexpected full-map hazards", unexpected.Count == 0,
                string.Join("; ", unexpected.Concat(areaLevel).Take(5)));
        }

        // ---- extract names ------------------------------------------------
        // The zh table is machine translated and produced three player-visible
        // errors: Warehouse 17 for the med-block gate, an English "Crossroads"
        // next to its Chinese PMC twin, and a PMC RUAF exit the game retired.
        // EXTRACT_ZH / EXTRACT_RETIRED in build_data pin the real strings.
        var customsExtracts = manifest.Maps.FirstOrDefault(m => m.Key == "customs")?.Extracts
                              ?? new List<ExtractPoint>();
        Check("customs med-block gate is named 医疗楼外大门",
            customsExtracts.Any(e => e.En == "ex_customs_scav_medgate"
                                     && e.Name == "医疗楼外大门"),
            string.Join(",", customsExtracts.Where(e => e.En.Contains("medgate")).Select(e => e.Name)));
        Check("customs crossroads is a shared pin named 十字路口",
            customsExtracts.Count(e => e.Name == "十字路口" && e.Faction == "shared"
                                       && e.En.Contains("crossroads")) == 1,
            string.Join(",", customsExtracts.Where(e => e.En.Contains("crossroads"))
                .Select(e => e.Faction + ":" + e.Name)));
        // Same name + same spot = one gate listed twice (must be shared); a
        // different name nearby is a separate exit, not a duplicate.
        Check("no PMC/SCAV pair duplicates one gate",
            !manifest.Maps.Any(m =>
                m.Extracts.Any(a => a.Faction == "pmc" && m.Extracts.Any(b =>
                    b.Faction == "scav" && a.Name == b.Name &&
                    Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Z - b.Z) * (a.Z - b.Z)) <= 8.0))),
            string.Join(",", manifest.Maps.Where(m =>
                m.Extracts.Any(a => a.Faction == "pmc" && m.Extracts.Any(b =>
                    b.Faction == "scav" && a.Name == b.Name &&
                    Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Z - b.Z) * (a.Z - b.Z)) <= 8.0)))
                .Select(m => m.Key)));
        // The API ids still say "rail_milbase" (pre-rework layout), but the exit
        // leads to 储备站 and that is the string the game shows.
        var customsRail = customsExtracts
            .Where(e => e.En is "ex_customs_pmc_rail_milbase" or "ex_customs_scav_rail_milbase")
            .ToList();
        Check("customs rail exit reads 通往储备站的铁路",
            customsRail.Count > 0 && customsRail.All(e => e.Name == "通往储备站的铁路"),
            string.Join(",", customsRail.Select(e => e.En + ":" + e.Name)));
        Check("retired PMC RUAF exit is gone",
            customsExtracts.All(e => !(e.En == "RUAF Roadblock" && e.Faction == "pmc")),
            string.Join(",", customsExtracts.Where(e => e.En.StartsWith("RUAF")).Select(e => e.Faction + ":" + e.Name)));
        Check("no extract keeps a bare ASCII English name",
            manifest.Maps.All(m => m.Extracts.All(e =>
                e.Name.Any(ch => ch > 0x7F) || e.Name.StartsWith("ZB-") || e.Name == "D-2")),
            string.Join(",", manifest.Maps
                .SelectMany(m => m.Extracts)
                .Where(e => !e.Name.Any(ch => ch > 0x7F) && !e.Name.StartsWith("ZB-") && e.Name != "D-2")
                .Select(e => e.En).Distinct().Take(5)));

        // ---- floor coverage regressions -----------------------------------
        // The Lab, Interchange and Factory are the maps users reported as
        // missing levels. All need a base-artwork entry plus their overlays.
        foreach (var key in new[] { "the-lab", "interchange", "factory" })
        {
            var ok = layerIndex is not null
                     && layerIndex.TryGetValue(key, out var floors)
                     && floors.Count >= 3
                     && floors.Any(l => string.IsNullOrWhiteSpace(l.Image));
            Check($"{key} has >=3 floors incl. base artwork", ok,
                layerIndex is not null && layerIndex.TryGetValue(key, out var listed)
                    ? $"{listed.Count} floors"
                    : "no layer entry");
        }

        // ---- boss data regressions ----------------------------------------
        foreach (var map in manifest.Maps)
        {
            var dupes = map.Bosses.GroupBy(b => b.Mob, StringComparer.OrdinalIgnoreCase)
                .Where(g => g.Count() > 1)
                .Select(g => g.Key)
                .ToList();
            Check($"bosses deduped {map.Key}", dupes.Count == 0, string.Join(",", dupes));

            var badName = map.Bosses.Where(b =>
                b.Name.Equals("PMC", StringComparison.OrdinalIgnoreCase)
                || b.Name.Equals("Boss", StringComparison.OrdinalIgnoreCase)
                || TraderInfo.IsRawId(b.Name)
                || string.IsNullOrWhiteSpace(b.Name)).ToList();
            Check($"boss names resolved {map.Key}", badName.Count == 0,
                string.Join(",", badName.Select(b => b.Mob + "=" + b.Name)));

            // Every boss point must sit in the map it is attached to.
            var stray = map.Bosses.SelectMany(b => b.Points.Select(p => (b.Mob, p)))
                .Count(x => !map.Contains(x.p.X, x.p.Z, 200));
            Check($"boss points inside {map.Key}", stray == 0, stray.ToString());
        }

        // ---- puzzle item points (解谜道具) --------------------------------
        var labyrinth = manifest.Maps.FirstOrDefault(k => k.Key == "the-labyrinth");
        Check("labyrinth puzzle items present",
            labyrinth is not null && labyrinth.Pois.Count > 0,
            labyrinth?.Pois.Count.ToString() ?? "no map");
        if (labyrinth is not null)
        {
            var outOfBounds = labyrinth.Pois.Count(p => !labyrinth.Contains(p.X, p.Z, 1));
            Check("labyrinth puzzle items inside map", outOfBounds == 0, outOfBounds.ToString());

            var blank = labyrinth.Pois.Count(p => string.IsNullOrWhiteSpace(p.Text));
            Check("labyrinth puzzle items labelled", blank == 0, blank.ToString());
        }

        // Lighthouse: the mansion guards are rogues (exUsecFree), never a
        // "USEC" boss. The old aggregation emitted a boss literally called
        // USEC from five duplicate exUsecFree rows.
        var lighthouse = manifest.Maps.FirstOrDefault(m => m.Key == "lighthouse");
        if (lighthouse is not null)
        {
            var rogue = lighthouse.Bosses.FirstOrDefault(b =>
                b.Mob.Equals("exUsecFree", StringComparison.OrdinalIgnoreCase));
            Check("lighthouse rogue boss present", rogue is not null && rogue.Name == "游荡者",
                rogue?.Name ?? "missing");
            var usecBoss = lighthouse.Bosses.Any(b =>
                b.Name.Equals("USEC", StringComparison.OrdinalIgnoreCase)
                || b.Mob.Equals("ExUsec", StringComparison.OrdinalIgnoreCase));
            Check("lighthouse has no USEC boss", !usecBoss,
                string.Join(",", lighthouse.Bosses.Select(b => b.Mob + "/" + b.Name)));

            // Every Lighthouse boss must have portrait art; a missing file used
            // to leave a blank initial in the boss rail.
            var missingAvatars = lighthouse.Bosses
                .Where(b => !File.Exists(Path.Combine(assets, "bosses", b.AvatarSlug + ".png")))
                .Select(b => b.Mob + "->" + b.AvatarSlug)
                .ToList();
            Check("lighthouse boss avatars exist", missingAvatars.Count == 0,
                string.Join(",", missingAvatars));

            // "流氓" (thug) is the wrong translation for the rogue mob; the
            // Chinese wiki and in-game name are 游荡者.
            var mislabelled = manifest.Maps
                .Where(m => m.Bosses.Any(b => b.Name == "流氓"))
                .Select(m => m.Key)
                .ToList();
            Check("no boss named 流氓", mislabelled.Count == 0, string.Join(",", mislabelled));
        }

        // Glukhar patrols the Reserve depot (he was on Lighthouse until the
        // 1.3 relocation). Pinning both sides: the snapshot is hand-corrected,
        // so a future re-pull that silently restores him under Lighthouse
        // would drop the map description out of sync with the pins.
        {
            var reserve = manifest.Maps.FirstOrDefault(m => m.Key == "reserve");
            var gluReserve = reserve?.Bosses.FirstOrDefault(b =>
                b.Mob.Equals("bossGluhar", StringComparison.OrdinalIgnoreCase));
            Check("reserve Glukhar present", gluReserve is not null && gluReserve.Name == "Glukhar",
                gluReserve is null ? "missing" : $"{gluReserve.Points.Count} points");
            Check("reserve Glukhar avatar exists",
                gluReserve is not null
                && File.Exists(Path.Combine(assets, "bosses", gluReserve.AvatarSlug + ".png")),
                gluReserve?.AvatarSlug ?? "missing");
            var gluLighthouse = lighthouse?.Bosses.Any(b =>
                b.Mob.Equals("bossGluhar", StringComparison.OrdinalIgnoreCase)) ?? false;
            Check("lighthouse has no Glukhar", !gluLighthouse);
        }

        // Lighthouse boss layout (1.1.5 rework + 1.3): the new-town peninsula
        // belongs to Zryachiy, the chalet to the rogues; Knight is gone.
        // Upstream ships bossZryachiy with an EMPTY Zone_Island position list
        // and still spawns Knight at Zone_Chalet, so tools/boss_relocate.py
        // pins/removes both — assert the corrected state, not the snapshot.
        if (lighthouse is not null)
        {
            var zryachiy = lighthouse.Bosses.FirstOrDefault(b =>
                b.Mob.Equals("bossZryachiy", StringComparison.OrdinalIgnoreCase));
            var onNewTown = zryachiy is not null && zryachiy.Points.Any(p =>
                Math.Sqrt((p.X - 382) * (p.X - 382) + (p.Z - 496) * (p.Z - 496)) <= 120);
            Check("lighthouse Zryachiy at the new town", onNewTown,
                zryachiy is null ? "missing" : string.Join(",", zryachiy.Points.Select(p => $"{p.X:0},{p.Z:0}")));
            Check("lighthouse has no Knight",
                !lighthouse.Bosses.Any(b => b.Mob.Equals("bossKnight", StringComparison.OrdinalIgnoreCase)),
                string.Join(",", lighthouse.Bosses.Select(b => b.Mob)));
            var chaletRogue = lighthouse.Bosses.FirstOrDefault(b =>
                b.Mob.Equals("exUsecFree", StringComparison.OrdinalIgnoreCase));
            var atChalet = chaletRogue is not null && chaletRogue.Points.Any(p =>
                Math.Sqrt((p.X + 81) * (p.X + 81) + (p.Z - 19.3) * (p.Z - 19.3)) <= 60);
            Check("lighthouse chalet held by rogues", atChalet);
            // Rogues must not appear in the new town (that is Zryachiy's zone)
            // nor at the water treatment plant (pre-1.1.5 leftover, dropped by
            // BOSS_ZONE_FILTER). All their points sit inside the chalet /
            // Big Cabin / Tennis Court triangle the user verified.
            var strays = chaletRogue?.Points
                .Where(p => Math.Sqrt((p.X + 60) * (p.X + 60) + (p.Z - 40) * (p.Z - 40)) > 260)
                .Select(p => $"{p.X:0},{p.Z:0}")
                .ToList() ?? new List<string>();
            Check("rogues stay inside the chalet camp", strays.Count == 0, string.Join(";", strays));
            var nearNewTown = lighthouse.Bosses
                .Where(b => !b.Mob.Equals("bossZryachiy", StringComparison.OrdinalIgnoreCase))
                .SelectMany(b => b.Points)
                .Count(p => Math.Sqrt((p.X - 382) * (p.X - 382) + (p.Z - 496) * (p.Z - 496)) <= 120);
            Check("new town has only Zryachiy", nearNewTown == 0, nearNewTown.ToString());
        }

        // Shturman spawns on Woods are all in the Sawmill, not at USEC Camp or
        // Scav Town (upstream mixes ZoneWoodCutter entries from those areas).
        var woods = manifest.Maps.FirstOrDefault(m => m.Key == "woods");
        var shturman = woods?.Bosses.FirstOrDefault(b =>
            b.Mob.Equals("bossKojaniy", StringComparison.OrdinalIgnoreCase));
        Check("woods Shturman present", shturman is not null);
        if (shturman is not null)
        {
            var far = shturman.Points
                .Where(p => Math.Sqrt(Math.Pow(p.X - 10, 2) + Math.Pow(p.Z + 3, 2)) > 260)
                .ToList();
            Check("Shturman points at Sawmill", far.Count == 0 && shturman.Points.Count > 0,
                $"{far.Count} far of {shturman.Points.Count}");
        }

        // ---- story data regressions ---------------------------------------
        var storyPath = Path.Combine(assets, "story.json");
        Check("story.json exists", File.Exists(storyPath));
        StoryDatabase? story = null;
        try
        {
            if (File.Exists(storyPath))
                story = JsonSerializer.Deserialize(File.ReadAllText(storyPath),
                    AppJsonContext.Default.StoryDatabase);
        }
        catch (Exception ex)
        {
            Check("story.json parses", false, ex.Message);
        }
        Check("story.json parsed", story is not null);
        if (story is not null)
        {
            Check("story has 10 chapters", story.Chapters.Count == 10, story.Chapters.Count.ToString());
            Check("story chapter ids unique",
                story.Chapters.Select(c => c.Id).Distinct().Count() == story.Chapters.Count);
            Check("story chapter titles localized",
                story.Chapters.All(c => !string.IsNullOrWhiteSpace(c.NameZh)
                                        && !TraderInfo.IsRawId(c.NameZh)));

            var objectives = story.Chapters.SelectMany(c => c.Objectives).ToList();
            Check("story objectives populated", objectives.Count > 200, objectives.Count.ToString());
            // Objective-level ticks are keyed by the eftarkov objective id, so
            // it must survive the build and stay unique.
            Check("story objectives carry ids",
                objectives.All(o => !string.IsNullOrWhiteSpace(o.Id)));
            Check("story objective ids unique",
                objectives.Select(o => o.Id).Distinct().Count() == objectives.Count);
            var cjk = objectives.Count(o => o.Text.Any(ch => ch >= 0x4E00 && ch <= 0x9FFF));
            Check("story objective text is Chinese", cjk >= objectives.Count * 0.9,
                $"{cjk}/{objectives.Count}");

            var unknownStoryMap = objectives
                .Where(o => o.HasLocation && !byKey.ContainsKey(o.Map))
                .Select(o => o.Map)
                .Distinct()
                .ToList();
            Check("story maps resolve", unknownStoryMap.Count == 0, string.Join(",", unknownStoryMap));
            Check("story map names present",
                objectives.Where(o => o.HasLocation).All(o => !string.IsNullOrWhiteSpace(o.MapName)));

            var badStoryCoords = objectives
                .Where(o => o.HasCoordinates
                            && (!byKey.TryGetValue(o.Map, out var owner)
                                || !owner.Contains(o.X, o.Z, 200)))
                .Select(o => $"{o.Map}@{o.X:0},{o.Z:0}")
                .Take(5)
                .ToList();
            Check("story coordinates inside their maps", badStoryCoords.Count == 0,
                string.Join("; ", badStoryCoords));
            Check("story calibrated markers exist",
                objectives.Count(o => o.HasCoordinates) > 20,
                objectives.Count(o => o.HasCoordinates).ToString());

            // Every objective that names a map must also carry its calibrated
            // point: the UI's "前往" jump silently turns into a bare map switch
            // otherwise, which is exactly the bug this assertion guards against.
            var mappedWithoutCoords = objectives
                .Where(o => o.HasLocation && !o.HasCoordinates)
                .Select(o => $"{o.Map}:{o.Text}")
                .Take(5)
                .ToList();
            Check("story mapped objectives carry coordinates", mappedWithoutCoords.Count == 0,
                string.Join("; ", mappedWithoutCoords));

            // ---- story branches ------------------------------------------
            // A branch is only useful if picking it actually changes the steps.
            // The Ticket's 留箱/交箱 routes differ by 12 objectives; if a future
            // scrape stops following ?branch_preview both routes collapse to
            // one and the UI would offer a choice that does nothing.
            var branching = story.Chapters.Where(c => c.Routes.Count > 1).ToList();
            Check("story branches exist", branching.Count > 0,
                string.Join(",", branching.Select(c => c.Id)));

            var badChoice = story.Chapters
                .Where(c => c.Choice is not null)
                .Where(c => c.Choice!.Options.Count < 2
                            || c.Choice.Options.Any(o => string.IsNullOrWhiteSpace(o.Value)
                                                         || string.IsNullOrWhiteSpace(o.Title)))
                .Select(c => c.Id)
                .ToList();
            Check("story choices well formed", badChoice.Count == 0, string.Join(",", badChoice));

            // Every option the UI offers must land on some route, otherwise the
            // radio button would silently do nothing.
            var orphanOptions = new List<string>();
            foreach (var chapter in story.Chapters.Where(c => c.Choice is not null && c.Routes.Count > 0))
            {
                var covered = chapter.Routes.SelectMany(r => r.Values)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                foreach (var option in chapter.Choice!.Options)
                    if (!covered.Contains(option.Value))
                        orphanOptions.Add($"{chapter.Id}:{option.Value}");
            }
            Check("every story option selects a route", orphanOptions.Count == 0,
                string.Join(",", orphanOptions));

            var differing = branching.All(c =>
                c.Routes.Select(r => string.Join("|", r.Objectives.Select(o => o.Id))).Distinct().Count() > 1);
            Check("story routes differ in their steps", differing,
                string.Join(",", branching.Select(c => $"{c.Id}:{c.Routes.Count}")));

            // A prelude must name a chapter that really exists.
            var badPrelude = story.Chapters
                .Where(c => c.Prelude is not null)
                .Where(c => !story.Chapters.Any(o =>
                    string.Equals(o.Id, c.Prelude!.Chapter, StringComparison.OrdinalIgnoreCase)))
                .Select(c => c.Id)
                .ToList();
            Check("story preludes resolve", badPrelude.Count == 0, string.Join(",", badPrelude));
        }

        // ---- XAML resource keys -------------------------------------------
        // A missing StaticResource key only fails at runtime, when the window is
        // constructed. Catch it here instead: every key referenced from the
        // markup must also be declared in App.axaml.
        {
            var projectDir = Path.GetDirectoryName(AssetsRoot()) ?? ".";
            var xamlFiles = Directory.Exists(projectDir)
                ? Directory.GetFiles(projectDir, "*.axaml")
                : Array.Empty<string>();

            var declared = new HashSet<string>(StringComparer.Ordinal);
            var referenced = new Dictionary<string, string>(StringComparer.Ordinal);

            foreach (var file in xamlFiles)
            {
                var text = File.ReadAllText(file);
                foreach (var key in MatchAll(text, "x:Key=\"([^\"]+)\""))
                    declared.Add(key);
                foreach (var key in MatchAll(text, "StaticResource\\s+([A-Za-z0-9_.]+)"))
                    referenced[key] = Path.GetFileName(file);
            }

            var missing = referenced
                .Where(kv => !declared.Contains(kv.Key))
                .Select(kv => $"{kv.Key} (used in {kv.Value})")
                .OrderBy(x => x)
                .ToList();

            Check("xaml resource keys resolve", missing.Count == 0, string.Join("; ", missing));
        }

        // ---- offline task tracker snapshot ---------------------------------
        var trackerPath = Path.Combine(assets, "task-tracker.json");
        Check("task-tracker.json exists", File.Exists(trackerPath));
        QuestTrackerDatabase? tracker = null;
        if (File.Exists(trackerPath))
        {
            try
            {
                tracker = JsonSerializer.Deserialize(File.ReadAllText(trackerPath), AppJsonContext.Default.QuestTrackerDatabase);
            }
            catch (Exception ex) { Check("task-tracker parses", false, ex.Message); }
        }
        Check("task-tracker parsed", tracker is not null);
        if (tracker is not null)
        {
            var roster = quests.Quests.Select(q => q.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var missing = roster.Where(id => !tracker.Tasks.ContainsKey(id)).ToList();
            var extra = tracker.Tasks.Keys.Where(id => !roster.Contains(id)).ToList();
            Check("task-tracker metadata present", tracker.GeneratedAt.Length > 0 && tracker.Source.Length > 0);
            Check("task-tracker covers current quest roster", missing.Count == 0 && extra.Count == 0,
                $"missing={missing.Count} extra={extra.Count}");
            var tiers = tracker.Tasks.Values.GroupBy(t => t.Tier).ToDictionary(g => g.Key, g => g.Count());
            int Tier(string key) => tiers.TryGetValue(key, out var n) ? n : 0;
            var validTiers = new HashSet<string> { "ll1", "ll2", "ll3", "ll4", "core", "unknown" };
            Check("task-tracker tiers valid", tracker.Tasks.Values.All(t => validTiers.Contains(t.Tier)));
            Check("task-tracker factions valid", tracker.Tasks.Values.All(t => t.Faction is "" or "bear" or "usec"));
            Check("task-tracker tiers populated",
                Tier("core") > 30 && Tier("ll1") > 10 && Tier("ll2") > 10 && Tier("ll3") > 10 && Tier("ll4") > 10,
                $"ll1={Tier("ll1")} ll2={Tier("ll2")} ll3={Tier("ll3")} ll4={Tier("ll4")} core={Tier("core")} unknown={Tier("unknown")}");
            Check("task-tracker unknown tier below 20%", tracker.Tasks.Count > 0 && Tier("unknown") * 5 < tracker.Tasks.Count,
                $"unknown={Tier("unknown")}/{tracker.Tasks.Count}");
            var invalidPrereq = new List<string>();
            var badNeed = new List<string>();
            var selfRef = new List<string>();
            foreach (var (id, entry) in tracker.Tasks)
            {
                foreach (var g in entry.Prerequisites ?? new())
                {
                    if (g.Kind is not ("complete" or "accept")) invalidPrereq.Add(id + ":kind=" + g.Kind);
                    foreach (var dep in g.Tasks ?? new())
                    {
                        if (!roster.Contains(dep) || !tracker.Tasks.ContainsKey(dep)) invalidPrereq.Add(id + "->" + dep);
                        if (dep.Equals(id, StringComparison.OrdinalIgnoreCase)) selfRef.Add(id);
                    }
                    var count = g.Tasks?.Count ?? 0;
                    if (count == 0 || g.Need < 1 || g.Need > count) badNeed.Add($"{id}:{g.Need}/{count}");
                }
            }
            Check("task-tracker prerequisite ids resolve", invalidPrereq.Count == 0, string.Join(",", invalidPrereq.Take(4)));
            Check("task-tracker prerequisite needs valid", badNeed.Count == 0, string.Join(",", badNeed.Take(4)));
            Check("task-tracker has no self prerequisite", selfRef.Count == 0, string.Join(",", selfRef.Take(4)));
            Check("task-tracker follows quest mode tagging",
                quests.Quests.All(q => q.Modes.Count > 0) && tracker.Tasks.Count == quests.Quests.Count);
        }

        if (_known > 0)
            Console.WriteLine($"\n{_known} known defect(s) reported above - see AGENTS.md section 7");
        Console.WriteLine(_failures == 0 ? "\nALL CHECKS PASSED" : $"\n{_failures} CHECK(S) FAILED");
        return _failures == 0 ? 0 : 1;
    }

    /// <summary>Every first capture group of <paramref name="pattern"/> in <paramref name="text"/>.</summary>
    private static IEnumerable<string> MatchAll(string text, string pattern) =>
        System.Text.RegularExpressions.Regex.Matches(text, pattern)
            .Select(m => m.Groups[1].Value);

    /// <summary>Assets directory used by the app, resolved from the test binary location.</summary>
    private static string AssetsRoot()
    {
        var project = ProjectDir();
        return Path.Combine(project, "Assets");
    }

    /// <summary>The TarkovAtlas project directory (…/default-workspace/TarkovAtlas).</summary>
    private static string ProjectDir()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "TarkovAtlas", "App.axaml");
            if (File.Exists(candidate)) return Path.Combine(dir.FullName, "TarkovAtlas");
            dir = dir.Parent;
        }
        return AppContext.BaseDirectory;
    }

    /// <summary>How far the image rectangle, mapped back to game space, misses the declared bounds.</summary>
    private static (double Dx, double Dz) BoundsMismatch(MapDefinition map)
    {
        // All four corners: with a rotated affine the diagonal pair does not
        // cover the image rect, so the game-space extent needs every corner.
        var xs = new List<double>();
        var zs = new List<double>();
        foreach (var (px, py) in new[] { (0.0, 0.0), (map.Width, 0.0), (0.0, map.Height), (map.Width, map.Height) })
        {
            var g = map.ImageToGame(px, py);
            xs.Add(g.X);
            zs.Add(g.Z);
        }
        var dx = Math.Max(Math.Abs(xs.Min() - map.MinX), Math.Abs(xs.Max() - map.MaxX));
        var dz = Math.Max(Math.Abs(zs.Min() - map.MinZ), Math.Abs(zs.Max() - map.MaxZ));
        return (dx, dz);
    }

    /// <summary>Fail normally, unless the map is a documented known defect.</summary>
    private static void Report(bool known, string name, bool ok, string? detail)
    {
        if (ok) { Check(name, true, detail); return; }
        if (!known) { Check(name, false, detail); return; }
        _known++;
        Console.WriteLine($"[KNOWN] {name}  ({detail})");
    }

    /// <summary>
    /// Validate one layer's per-footprint extents: bands ordered, rectangles
    /// well-formed and normalized, envelope consistent with the bands, and every
    /// rectangle inside the map's own bounds. The envelope check is what stops
    /// build_layers.py's two emitters from drifting apart; the bounds check is
    /// the early warning for an upstream coordinate-frame change, which would
    /// otherwise silently park every footprint somewhere off the map.
    /// </summary>
    private static void CheckExtents(
        string mapKey, MapLayer layer, bool isBase, bool boundsKnown,
        double mapMinX, double mapMinZ, double mapMaxX, double mapMaxZ,
        List<string> bad, HashSet<string> mapsWithFootprints)
    {
        var label = mapKey + "/" + layer.Name;

        if (layer.Extents.Count == 0)
        {
            // The synthetic base level is baked artwork with no upstream
            // extents. A non-base layer without any means the picker has no
            // footprint to test and would fall back to raw height.
            if (!isBase) bad.Add(label + ": no extents");
            if (isBase && layer.MinHeight is null && layer.MaxHeight is null)
                bad.Add(label + ": base level without height band");
            return;
        }

        var lowest = double.MaxValue;
        var highest = double.MinValue;

        foreach (var extent in layer.Extents)
        {
            if (extent.MinHeight is null || extent.MaxHeight is null)
            {
                bad.Add(label + ": extent without height band");
                continue;
            }
            if (extent.MinHeight > extent.MaxHeight + 1e-6)
            {
                bad.Add($"{label}: extent {extent.MinHeight}..{extent.MaxHeight}");
                continue;
            }
            lowest = Math.Min(lowest, extent.MinHeight.Value);
            highest = Math.Max(highest, extent.MaxHeight.Value);

            foreach (var rect in extent.Bounds)
            {
                if (rect.Length != 4)
                {
                    bad.Add($"{label}: rect of {rect.Length} numbers");
                    continue;
                }
                if (!rect.All(double.IsFinite))
                {
                    bad.Add(label + ": non-finite rect");
                    continue;
                }
                if (rect[0] > rect[2] || rect[1] > rect[3])
                {
                    bad.Add($"{label}: rect not normalized [{rect[0]},{rect[1]},{rect[2]},{rect[3]}]");
                    continue;
                }
                if (boundsKnown &&
                    (rect[2] < mapMinX || rect[0] > mapMaxX || rect[3] < mapMinZ || rect[1] > mapMaxZ))
                {
                    bad.Add($"{label}: rect outside map bounds");
                }
                mapsWithFootprints.Add(mapKey);
            }
        }

        if (lowest == double.MaxValue) return;

        // The envelope (old field, still the degradation path) must be exactly
        // the union of the bands. Divergence means one emitter was edited alone.
        if (layer.MinHeight is null || Math.Abs(layer.MinHeight.Value - lowest) > 1e-6)
            bad.Add($"{label}: envelope min {layer.MinHeight} vs {lowest}");
        if (layer.MaxHeight is null || Math.Abs(layer.MaxHeight.Value - highest) > 1e-6)
            bad.Add($"{label}: envelope max {layer.MaxHeight} vs {highest}");
    }

    /// <summary>Read width/height straight from the PNG IHDR chunk (no decoder needed).</summary>
    private static (int Width, int Height)? ReadPngSize(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            Span<byte> header = stackalloc byte[24];
            if (stream.Read(header) < 24) return null;
            if (!header[..8].SequenceEqual(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }))
                return null;
            var width = (header[16] << 24) | (header[17] << 16) | (header[18] << 8) | header[19];
            var height = (header[20] << 24) | (header[21] << 16) | (header[22] << 8) | header[23];
            return (width, height);
        }
        catch
        {
            return null;
        }
    }

    private static void CheckHeights(string name, IReadOnlyList<IHeightMarker> points)
    {
        var missing = 0;
        foreach (var point in points)
            if (point.Y is null) missing++;
        Check(name, missing == 0, $"{missing}/{points.Count} missing y");
    }

    private static void Check(string name, bool ok, string? detail = null)
    {
        if (!ok) _failures++;
        var status = ok ? "PASS" : "FAIL";
        Console.WriteLine($"[{status}] {name}{(detail is null ? "" : "  (" + detail + ")")}");
    }
}
