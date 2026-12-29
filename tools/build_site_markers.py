#!/usr/bin/env python3
"""Build Assets/maps/site-markers.json from the eftarkov map snapshot (offline).

Input   research/eftarkov/mapmarkers.json  (tools/fetch_eftarkov.py fetch_maps)
        research/eftarkov/icons/            (site icons, fetched separately)
Output  TarkovAtlas/Assets/maps/site-markers.json
        TarkovAtlas/Assets/mapicons/<real site icon files>

The site category tree is kept in its own sort order (depth first). Only two
groups are left out, because they were explicitly opted out of the product:
  * 通行证文件 (whole root)
  * doll spawns: categories whose name contains 玩偶
They are absent from the tree, map and packaged assets. Counts are the static
whole-map marker totals for the remaining tree (never per-floor).
"""
import json, os, shutil, sys
from collections import defaultdict
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
sys.path.insert(0, str(ROOT / "tools" / "pyext"))
sys.path.insert(0, str(ROOT / "tools" / "pylibs"))

EF = ROOT / "research" / "eftarkov"
SNAP = EF / "mapmarkers.json"
ICON_SRC = EF / "icons"
ASSETS = ROOT / "TarkovAtlas" / "Assets"
OUT = ASSETS / "maps" / "site-markers.json"
ICON_DST = ASSETS / "mapicons"
MAPDATA = ASSETS / "maps" / "mapdata.json"

# Categories the owner explicitly does not want implemented.
HIDDEN_NAMES = {"通行证文件"}
HIDDEN_CONTAINS = ("玩偶", "通行证文件")
# Only these roots ship photos; every other root keeps its site icons.
PHOTO_ROOTS = ("撤离点", "钥匙刷新点", "任务相关", "剧情相关")
# A real eftarkov marker icon stands in for rows that have neither artwork of
# their own nor a child with artwork (on the live site: only 地图标注).
ICON_FALLBACK = "quest_objective.png"
ICON_EXTS = {".png", ".webp"}

# Site category name -> portrait stem under Assets/bosses (all real, packaged
# portraits; never use the generic "boss spawning area" pictogram where the
# actual boss is identified). Military/rogue etc. subclasses are deliberately
# not in this map: their site artwork expresses the role better and the user
# asked specifically for the BOSS to be a boss portrait.
BOSS_PORTRAITS = {
    "Reshala": "reshala",
    "Knight": "knight",
    "邪教徒": "sectant-priest",
    "Partisan": "partisan",
    "Tagilla": "tagilla",
    "Shadow of Tagilla": "tagilla",
    "Shturman": "shturman",
    "Killa": "killa",
    "Sanitar": "sanitar",
    "Glukhar": "glukhar",
    "掠夺者": "raider",
    "游荡者": "rogue",
    "Zryachiy": "zryachiy",
    "Kaban": "kaban",
    "Kollontay": "kolontay",
    "Wedge": "wedge",
    "黑色军团": "black-division",
    # "BOSS" on Terminal is one shared area where five bosses can spawn
    # (Reshala, Tagilla, Sanitar, Killa or Glukhar). It has no single face.
    # Leave it on its spawn pictogram rather than inventing one of the five.
}


def is_hidden(name):
    return name in HIDDEN_NAMES or any(s in name for s in HIDDEN_CONTAINS)


def build():
    snap = json.loads(SNAP.read_text(encoding="utf-8"))
    mapdefs = {m["key"]: m for m in json.loads(MAPDATA.read_text(encoding="utf-8"))["maps"]}
    # Story markers get the same stable identity as the story tab. Matching
    # titles is not enough (the same wording appears in several chapters), so
    # carry eftarkov's storyline / objective relation ids into the bundle.
    from build_story import CHAPTERS as STORY_CHAPTERS
    story_db = json.loads((ASSETS / "story.json").read_text(encoding="utf-8"))
    story_objective_ids = {}
    story_map_chapters = defaultdict(set)
    for chapter in story_db["chapters"]:
        ids = {str(o.get("id") or "") for o in chapter.get("objectives", [])}
        for route in chapter.get("routes", []):
            ids.update(str(o.get("id") or "") for o in route.get("objectives", []))
        story_objective_ids[chapter["id"]] = ids
        for map_key in chapter.get("maps", []):
            story_map_chapters[str(map_key)].add(chapter["id"])
    # Task markers are painted with the portrait of the merchant who gives the
    # task. Resolve the stable trader id through mapdata's slug table so the
    # C# side never has to hold a hard-coded trader-id -> portrait mapping.
    quest_db = json.loads((ASSETS / "quests.json").read_text(encoding="utf-8"))
    trader_slug = {str(t.get("id") or ""): str(t.get("slug") or "") for t in json.loads(MAPDATA.read_text(encoding="utf-8")).get("traders", [])}
    task_trader = {}
    task_name = {}
    for q in quest_db["quests"]:
        slug = trader_slug.get(str(q.get("trader") or ""), "")
        task_name[str(q["id"])] = str(q.get("name") or "")
        if slug:
            task_trader[str(q["id"])] = slug
    out = {"version": 3, "maps": {}}
    stats = {}
    used_icons = set()
    photo_urls = {}
   
    for key, data in snap.items():
        if key not in mapdefs:
            raise SystemExit(f"未知地图 {key}")
        appW, appH = int(mapdefs[key]["width"]), int(mapdefs[key]["height"])
        floors = {str(f["key"]): f for f in data["floors"]}
        raw_markers = data["markers"]
        raw_cats = data["categories"]
        by_id = {str(c["id"]): c for c in raw_cats}
        children = defaultdict(list)
        for c in raw_cats:
            by_id[str(c["id"])] = c
            parent = c.get("parent_id")
            children["" if parent in (None, "", 0) else str(parent)].append(c)
        for lst in children.values():
            lst.sort(key=lambda c: (c.get("sort_order") or 0, str(c["id"])))
        # validate structure before pruning
        for parent, lst in children.items():
            if parent and parent not in by_id:
                raise SystemExit(f"{key}: 分类 {parent} 的 parent_id 不存在")
        def walk_raw(cid, seen):
            if cid in seen:
                raise SystemExit(f"{key}: 分类环 {cid}")
            seen.add(cid)
            for ch in children[cid]: walk_raw(str(ch["id"]), seen)
        for r in children[""]: walk_raw(str(r["id"]), set())
        if len(by_id) != len(raw_cats):
            raise SystemExit(f"{key}: 分类 id 重复")
        raw_by_cat = defaultdict(list)
        for m in raw_markers:
            cid = str(m.get("category_id") or "")
            if cid not in by_id:
                raise SystemExit(f"{key}: 标记 {m.get('id')} 的分类 {cid!r} 不存在")
            raw_by_cat[cid].append(m)
        # prune opted-out branches (root or nested)
        def removed(c):
            while c:
                if is_hidden(str(c.get("name") or "")): return True
                c = by_id.get(str(c.get("parent_id"))) if c.get("parent_id") else None
            return False
        removed_ids = {cid for cid, c in by_id.items() if removed(c)}
        kept_cats = {cid: c for cid, c in by_id.items() if cid not in removed_ids}
        kept_markers = [m for m in raw_markers if str(m.get("category_id")) not in removed_ids]
        by_cat = defaultdict(list)
        for m in kept_markers: by_cat[str(m["category_id"])].append(m)
       
        def raw_total(cid):
            return len(raw_by_cat[cid]) + sum(raw_total(str(ch["id"])) for ch in children[cid])
        def total(cid):
            if cid not in kept_cats: return 0
            return len(by_cat[cid]) + sum(total(str(ch["id"])) for ch in children[cid])
        # every node with children must have no own markers (leaf toggles only)
        for cid, c in kept_cats.items():
            if any(str(ch["id"]) in kept_cats for ch in children[cid]) and by_cat[cid]:
                raise SystemExit(f"{key}: 非叶分类 {c['name']} 自身还有 {len(by_cat[cid])} 个标记，需独立开关支持")
        root_name = {}
        def mark_roots(cid, root):
            root_name[cid] = root
            for ch in children[cid]:
                if str(ch["id"]) in kept_cats: mark_roots(str(ch["id"]), root)
        for r in children[""]:
            cid = str(r["id"])
            if cid in kept_cats: mark_roots(cid, str(r["name"]))

        def base_icon(c):
            icon = os.path.basename(str(c.get("icon") or ""))
            return icon if icon else ""
        native = {cid: base_icon(c) for cid, c in kept_cats.items()}
        for icon in native.values():
            if icon and icon not in os.listdir(ICON_SRC):
                raise SystemExit(f"{key}: 侧栏图标 {icon} 不在 research/eftarkov/icons")
        def first_desc_icon(cid):
            for ch in children[cid]:
                cc = str(ch["id"])
                if cc not in kept_cats: continue
                if native[cc]: return native[cc]
                got = first_desc_icon(cc)
                if got: return got
            return ""

        # helper: normalise floor pixel coords into the app's 3624x5600 (etc) canvas
        def floor_size(fk):
            f = floors.get(str(fk))
            if not f: raise SystemExit(f"{key}: 未找到楼层 {fk!r}")
            return float(f["width"]), float(f["height"])
        def norm_xy(x, y, fk):
            fw, fh = floor_size(fk)
            nx = round(float(x) * appW / fw, 3)
            ny = round(float(y) * appH / fh, 3)
            if not (-0.01 <= nx <= appW + 0.01 and -0.01 <= ny <= appH + 0.01):
                raise SystemExit(f"{key}: 坐标归一化越界 ({x},{y}) floor {fk} -> ({nx},{ny}) out of {appW}x{appH}")
            return nx, ny
        def norm_area(points, fk):
            if not isinstance(points, list) or len(points) < 3:
                raise SystemExit(f"{key}: area_points 少于 3 点: {str(points)[:80]}")
            outpts = []
            for p in points:
                if isinstance(p, dict): px, py = p.get("x"), p.get("y")
                else: px, py = p[0], p[1]
                outpts.append(list(norm_xy(px, py, fk)))
            return outpts

        categories_out = []
        cat_out_by_id = {}
        resolved_icon = {}
        def emit(cid, depth, parent):
            c = kept_cats[cid]
            cnt = total(cid)
            if cnt <= 0: return
            kids = [ch for ch in children[cid] if str(ch["id"]) in kept_cats and total(str(ch["id"])) > 0]
            for ch in kids: emit(str(ch["id"]), depth + 1, cid)
            icon = native[cid] or first_desc_icon(cid) or ICON_FALLBACK
            if icon not in os.listdir(ICON_SRC): raise SystemExit(f"{key}: 代表图标缺失 {icon}")
            resolved_icon[cid] = icon
            used_icons.add(icon)
            row = {"id": cid, "parentId": parent, "name": str(c["name"]), "depth": depth,
                   "sortOrder": int(c.get("sort_order") or 0), "icon": icon, "count": cnt,
                   "ownCount": len(by_cat[cid]), "nativeIcon": bool(native[cid])}
            categories_out.append(row); cat_out_by_id[cid] = row
        for r in children[""]:
            cid = str(r["id"])
            if cid in kept_cats: emit(cid, 0, None)
        # emitted children before parents: re-order to DFS pre-order for the UI
        order = {}
        def tag(cid):
            if cid not in cat_out_by_id: return
            order[cid] = len(order)
            for ch in children[cid]: tag(str(ch["id"]))
        for r in children[""]: tag(str(r["id"]))
        categories_out.sort(key=lambda r: order[r["id"]])

        # markers (only categories that survived zero-count pruning)
        markers_out = []
        for cid, lst in by_cat.items():
            for m in lst:
                if cid not in cat_out_by_id or not cat_out_by_id[cid]["ownCount"]:
                    raise SystemExit(f"{key}: 标记落在了被剪掉或非叶分类 {cid}")
        for cid in order:
            for m in by_cat[cid]:
                mtype = str(m.get("marker_type") or "point")
                if mtype not in ("point", "area", "label"):
                    raise SystemExit(f"{key}: 未知 marker_type {mtype!r}")
                fk = str(m.get("floor_key") if m.get("floor_key") is not None else "")
                row = {"id": str(m["id"]), "categoryId": cid,
                       "categoryPath": str(m.get("category_path") or ""),
                       "floor": fk, "title": str(m.get("title") or ""), "type": mtype}
                # Game modes the pin exists in (pvp / pve / season), from the
                # merged site snapshot. The app draws a pin only when the
                # selected mode is listed (PVP S -> season). Older snapshots
                # without the field fall back to every mode.
                raw_modes = m.get("modes")
                if raw_modes is None:
                    raw_modes = [mode for mode, bit in (("pvp", 1), ("pve", 2), ("season", 4))
                                 if int(m.get("mode_mask") or 7) & bit]
                modes = [mode for mode in ("pvp", "pve", "season") if mode in raw_modes]
                if not modes:
                    raise SystemExit(f"{key}: marker {m.get('id')} has no game mode")
                row["modes"] = modes
                # Task ownership is what lets the app apply the user's task
                # checkboxes to the real site points. Only the 任务相关 branch
                # is task-controlled: story markers keep their own category
                # switch even when the site also associates them with a task.
                # This is a stable task id, not a title (titles collide/change).
                is_task_root = str(m.get("category_path") or "").split(" - ", 1)[0] == "任务相关"
                if is_task_root and m.get("task_id"):
                    row["taskId"] = str(m["task_id"])
                if is_task_root and not row.get("taskId"):
                    raise SystemExit(f"{key}: task marker {m.get('id')} has no task_id")
                is_story = str(m.get("category_path") or "").split(" - ", 1)[0] == "剧情相关"
                if is_story:
                    chapter_id = ""
                    objective_ids = []
                    for relation in m.get("story_relations") or []:
                        site_chapter = STORY_CHAPTERS.get(str(relation.get("storyline_id") or ""))
                        if site_chapter is None:
                            raise SystemExit(f"{key}: story marker {m.get('id')} has an unknown storyline")
                        local_id = site_chapter[0]
                        if local_id not in story_objective_ids:
                            raise SystemExit(f"{key}: story marker {m.get('id')} references missing chapter {local_id}")
                        if chapter_id and chapter_id != local_id:
                            raise SystemExit(f"{key}: story marker {m.get('id')} spans several chapters")
                        chapter_id = local_id
                        if relation.get("relation_type") == "objective":
                            oid = str(relation.get("objective_id") or "")
                            # Some upstream relation ids do not exist in the crawled
                            # story objective lists. Keep them out of the objective
                            # filter but keep the chapter-level location.
                            if oid in story_objective_ids[local_id] and oid not in objective_ids:
                                objective_ids.append(oid)
                    if not chapter_id:
                        # A legacy story point without any relation: only accept
                        # it when exactly one chapter owns that map.
                        candidates = story_map_chapters.get(key, set())
                        if len(candidates) == 1:
                            chapter_id = next(iter(candidates))
                    if not chapter_id:
                        raise SystemExit(f"{key}: story marker {m.get('id')} cannot be tied to a chapter")
                    row["storyChapterId"] = chapter_id
                    if objective_ids:
                        row["storyObjectiveIds"] = objective_ids
                if row.get("taskId"):
                    slug = task_trader.get(row["taskId"], "")
                    if not slug:
                        raise SystemExit(f"{key}: task {row['taskId']} has no trader portrait slug")
                    name = task_name.get(row["taskId"], "")
                    if not name.strip():
                        raise SystemExit(f"{key}: task {row['taskId']} has no quest name")
                    row["trader"] = slug
                    row["taskName"] = name
                raw_icon = os.path.basename(str(m.get("icon") or ""))
                if raw_icon:
                    if raw_icon not in os.listdir(ICON_SRC):
                        raise SystemExit(f"{key}: 标记图标缺失 {raw_icon}")
                    row["icon"] = raw_icon; used_icons.add(raw_icon)
                if m.get("color"): row["color"] = str(m["color"])
                if m.get("display_title"): row["showTitle"] = True
                parts = str(m.get("category_path") or "").split(" - ")
                if parts[0] == "出生点" and len(parts) > 1 and parts[1] in BOSS_PORTRAITS:
                    row["boss"] = BOSS_PORTRAITS[parts[1]]
                # Labels need their canvas anchor too: the app draws them at
                # (px, py). Omitting this for type=label left every map label at
                # 0,0 and effectively invisible.
                if m.get("x") is None or m.get("y") is None:
                    raise SystemExit(f"{key}: {mtype} {m.get('id')} 缺少 x/y")
                row["px"], row["py"] = norm_xy(m["x"], m["y"], fk)
                if mtype == "area":
                    row["area"] = norm_area(m.get("area_points"), fk)
                if mtype == "label" and not row["title"]:
                    raise SystemExit(f"{key}: label {m.get('id')} 没有文字")
                root = root_name[cid]
                if root in PHOTO_ROOTS and mtype in ("point", "area"):
                    urls = m.get("image_urls") or []
                    if isinstance(urls, str):
                        urls = json.loads(urls) if urls.strip() else []
                    if not urls and m.get("image_url"): urls = [m["image_url"]]
                    local = []
                    for u in urls:
                        u = str(u)
                        path = u.split("?", 1)[0].split("#", 1)[0]
                        prefix = "/uploads/infoImg/"
                        if not path.startswith(prefix):
                            raise SystemExit(f"{key}: 意外照片地址 {u!r}")
                        name = path[len(prefix):]
                        if not name or "/" in name or "\\" in name or os.path.splitext(name)[1].lower() not in (".webp", ".png", ".jpg", ".jpeg"):
                            raise SystemExit(f"{key}: 非法图片文件名 {name!r}")
                        if name not in local: local.append(name)
                        photo_urls[name] = "https://www.eftarkov.com/uploads/infoImg/" + name
                    if local: row["photos"] = local
                attached = []
                for a in m.get("attached_areas") or []:
                    afk = str(a.get("floor_key") if a.get("floor_key") is not None else fk)
                    ap = a.get("area_points")
                    if ap is None and a.get("area_points_json"):
                        ap = json.loads(a["area_points_json"]) if isinstance(a["area_points_json"], str) else a["area_points_json"]
                    item = {"id": str(a.get("id") or ""), "floor": afk, "area": norm_area(ap, afk)}
                    if a.get("color"): item["color"] = str(a["color"])
                    if a.get("title"): item["title"] = str(a["title"])
                    attached.append(item)
                if attached: row["attached"] = attached
                markers_out.append(row)
        out["maps"][key] = {"mapId": str(data["mapId"]), "width": appW, "height": appH,
                            "categories": categories_out, "markers": markers_out}
        # validation summary
        for c in categories_out:
            rawcnt = raw_total(c["id"])
            raw_name = by_id[c["id"]]["name"]
            # only 物品刷新点 loses children to the doll opt-out; all other counts must equal the site
            has_hidden_child = any(is_hidden(str(ch.get("name") or "")) for ch in children[c["id"]])
            if not has_hidden_child and c["count"] != rawcnt:
                raise SystemExit(f"{key}/{raw_name}: count {c['count']} != site {rawcnt}")
        selected = sum(1 for m in raw_markers if str(m.get("category_id")) not in removed_ids)
        if selected != len(markers_out): raise SystemExit(f"{key}: kept marker 数量不符")
        stats[key] = {"categories": len(categories_out), "markers": len(markers_out),
                      "removedMarkers": len(raw_markers) - selected,
                      "photos": sum(len(m.get("photos", [])) for m in markers_out),
                      "roots": [(c["name"], c["count"]) for c in categories_out if c["depth"] == 0]}
    return out, stats, used_icons, photo_urls


def main():
    out, stats, used_icons, photo_urls = build()
    OUT.parent.mkdir(parents=True, exist_ok=True)
    OUT.write_text(json.dumps(out, ensure_ascii=False, separators=(",", ":")), encoding="utf-8", newline="\n")
    ICON_DST.mkdir(parents=True, exist_ok=True)
    for old in ICON_DST.iterdir():
        if old.is_file() and old.suffix.lower() in ICON_EXTS and old.name not in used_icons:
            old.unlink()
    for icon in sorted(used_icons):
        shutil.copyfile(ICON_SRC / icon, ICON_DST / icon)
    (EF / "site-photos.json").write_text(json.dumps({"base": "https://www.eftarkov.com", "photos": photo_urls}, ensure_ascii=False, indent=1), encoding="utf-8", newline="\n")
    for key, s in stats.items():
        print(f"{key:20s} rows {s['categories']:2d} markers {s['markers']:3d} (hidden {s['removedMarkers']:2d}) photos {s['photos']:3d}")
    label_total = sum(1 for sm in out["maps"].values() for m in sm["markers"] if m["type"] == "label")
    print(f"map labels with anchor: {label_total}")
    print(f"icons packaged: {len(used_icons)} / {len(list(ICON_SRC.iterdir()))}; photos: {len(photo_urls)} unique URLs")
    print("roots:", json.dumps({k: v["roots"] for k, v in stats.items()}, ensure_ascii=False))


if __name__ == "__main__":
    main()
