#!/usr/bin/env python3
r"""Fetch task / storyline data from eftarkov.com (the Chinese wiki this app ships).

Everything the app displays as Chinese text — task names, objectives, prerequisites,
levels, maps, storyline chapters — is authored on eftarkov.com. tarkov.dev only ever
provided *coordinates*, and it is hard to reach from mainland China, so it is no
longer part of the default update path (see tools/update_data.py).

    python tools/fetch_eftarkov.py --tasks     # 任务快照 -> research/eftarkov/tasks.json
    python tools/fetch_eftarkov.py --story     # 剧情快照 -> research/story/zh-raw.json
    python tools/fetch_eftarkov.py --guides    # 攻略配图 -> TarkovAtlas/Assets/guides/<task-id>/
    python tools/fetch_eftarkov.py             # 以上全部

The script only writes the committed snapshots / images. Building the app assets from
them is build_data.py / build_story.py (no network there).

Raw HTML is cached in .tmp/eftarkov-cache/ so a parser fix can be re-run without
hitting the site again: pass --cache-only to parse the cache, --refresh to ignore it.
"""
from __future__ import annotations

import argparse
import concurrent.futures
import datetime
import hashlib
import http.client
import json
import os
import re
import shutil
import sys
import time
import urllib.error
import urllib.parse
import urllib.request
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
TOOLS = ROOT / "tools"
RES = ROOT / "research"
EF = RES / "eftarkov"
STORY_RAW = RES / "story" / "zh-raw.json"
GUIDES = ROOT / "TarkovAtlas" / "Assets" / "guides"
CACHE = ROOT / ".tmp" / "eftarkov-cache"

BASE = "https://www.eftarkov.com"
UA = ("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 "
      "(KHTML, like Gecko) Chrome/141.0.0.0 Safari/537.36")
HEADERS = {"User-Agent": UA, "Accept-Language": "zh-CN,zh;q=0.9"}
# The site's own mode picker offers PVP / PVE / 赛季(season). "PVPS" is a
# game-side matchmaking option, not a site mode: the site answers ?mode=pvps
# with the plain PVP list. The season list is NOT a superset of PVP - it has
# its own variants and lacks ~30 PVP-zone tasks - so the roster is tagged
# pvp / pve / season and the app's PVP S mode maps straight onto "season".
MODES = ("pvp", "pve", "season")
WORKERS = 6


def log(msg: str) -> None:
    print(f"[eftarkov] {msg}", flush=True)


def die(msg: str) -> None:
    log(f"!! {msg}")
    sys.exit(1)


# ------------------------------------------------------------------ http


def fetch(url: str, *, cache_name: str | None = None, refresh: bool = False,
          cache_only: bool = False, cookie: str | None = None) -> str:
    """GET with a local cache; retries transient failures.

    eftarkov serves one HTML page per mode and picks it from the
    ``tarkov_mode`` cookie (a ``?mode=`` query is ignored), so callers that
    want PVE / season data must pass ``cookie`` and use a per-mode cache
    name. Without it the site answers as default PVP."""
    if cache_name:
        p = CACHE / cache_name
        if p.is_file() and not refresh:
            return p.read_text(encoding="utf-8")
        if cache_only:
            die(f"缓存缺失 {cache_name}（先不带 --cache-only 跑一次）")
    last: Exception | None = None
    for attempt in range(4):
        try:
            headers = dict(HEADERS)
            if cookie:
                headers["Cookie"] = cookie
            req = urllib.request.Request(url, headers=headers)
            with urllib.request.urlopen(req, timeout=90) as r:
                html = r.read().decode("utf-8", "replace")
            if cache_name:
                CACHE.mkdir(parents=True, exist_ok=True)
                (CACHE / cache_name).write_text(html, encoding="utf-8")
            return html
        # http.client.HTTPException is NOT an OSError: a chunked response that
        # dies mid-body raises IncompleteRead, which used to escape the retry
        # loop entirely and abort the whole refresh after ~50 tasks.
        except (urllib.error.URLError, TimeoutError, OSError,
                http.client.HTTPException) as exc:
            last = exc
            wait = 3 * (attempt + 1)
            log(f"  {url} 失败（{str(exc)[:80]}），{wait}s 后重试 ...")
            time.sleep(wait)
    die(f"拉取失败: {url} ({last})")


def parallel(fn, items, workers=WORKERS):
    out = []
    with concurrent.futures.ThreadPoolExecutor(max_workers=workers) as pool:
        futures = {pool.submit(fn, it): it for it in items}
        for i, fut in enumerate(concurrent.futures.as_completed(futures), 1):
            out.append(fut.result())
            if i % 50 == 0 or i == len(futures):
                log(f"  {i}/{len(futures)}")
    return out


# ------------------------------------------------------------------ text


TAG = re.compile(r"<[^>]+>")
WS = re.compile(r"[ \t\r\f\v]+")


def text_of(html: str) -> str:
    """Tags -> spaces, entities decoded, whitespace collapsed (keeps CJK intact)."""
    import html as htmllib
    s = re.sub(r"<br\s*/?>", "\n", html)
    s = TAG.sub(" ", s)
    s = htmllib.unescape(s)
    s = WS.sub(" ", s)
    return "\n".join(line.strip() for line in s.split("\n")).strip()


def block(html: str, start: int, opener: str = "<div", closer: str = "</div>") -> str:
    """Extract a balanced <div>...</div> starting at `start` (a tag position)."""
    depth = 0
    i = start
    while True:
        nxt_open = html.find("<div", i)
        nxt_close = html.find("</div>", i)
        if nxt_close == -1:
            return html[start:]
        if nxt_open != -1 and nxt_open < nxt_close:
            depth += 1
            i = nxt_open + 4
        else:
            depth -= 1
            i = nxt_close + 6
            if depth == 0:
                return html[start:i]


# ------------------------------------------------------------------ parse


def parse_task(tid: str, html: str) -> dict:
    rec: dict = {"id": tid, "source": f"{BASE}/task/{tid}"}

    m = re.search(r"<h1[^>]*>([\s\S]*?)</h1>", html)
    rec["name"] = text_of(m.group(1)) if m else ""
    m = re.search(r'class="task-title-en[^"]*"[^>]*>([\s\S]*?)</div>', html)
    rec["nameEn"] = text_of(m.group(1)) if m else ""

    # Trader: the avatar URL carries the BSG/tarkov.dev trader id, which is what
    # traders.json is keyed by — no name matching needed.
    m = re.search(r'/uploads/trader/([0-9a-f]{24})\.webp"\s+alt="([^"]*)"', html)
    rec["trader"] = m.group(1) if m else ""
    rec["traderName"] = m.group(2) if m else ""

    m = re.search(r"等级\s*(\d+)\s*\+", html)
    rec["level"] = int(m.group(1)) if m else 0

    # Map chips: "<i class='fas fa-map mr-1'></i>海关". "不限制地图" means no map.
    # Do NOT match "fa-map-marker-alt" (the per-objective "在互动地图上查看位置"
    # link): the old loose regex swallowed that button's <span> and polluted
    # maps with a fake "在互动地图上查看位置" entry for most tasks.
    maps = []
    for chip in re.findall(r'<i class="fas fa-map(?:\s[^"]*)?"></i>([\s\S]*?)</span>', html):
        name = text_of(chip)
        if not name or "不限制" in name or "互动地图" in name:
            continue
        for part in re.split(r"[/、,，]", name):
            part = part.strip()
            if part and part not in maps:
                maps.append(part)
    rec["maps"] = maps

    # Objectives: the 任务目标 card's <ul>. Each <li> starts with an index badge.
    objectives = []
    head = re.search(r"fa-bullseye[\s\S]{0,400}?</h2>", html)
    if head:
        ul = re.search(r'<ul class="space-y-2">([\s\S]*?)</ul>', html[head.end():])
        if ul:
            for li in re.findall(r"<li[\s\S]*?</li>", ul.group(1)):
                t = text_of(li)
                t = re.sub(r"^\d+\s*", "", t).strip()
                if t:
                    objectives.append(t)
    rec["objectives"] = objectives

    # Prerequisites: the relation card lists "<status> <name>" per link.
    prereqs = []
    card = html.find("task-relation-card")
    if card != -1:
        for href, body in re.findall(
                r'<a href="/task/([0-9a-f]{24})"[\s\S]*?</i>([\s\S]*?)</a>',
                html[card:card + 12000]):
            t = text_of(body)
            status = ""
            sm = re.match(r"\((完成|激活|失败)\)", t)
            if sm:
                status = sm.group(1)
                t = t[sm.end():].strip()
            prereqs.append({"id": href, "name": t, "status": status})
    rec["prerequisites"] = prereqs

    # Structured prerequisite groups (beyond the legacy flat prerequisite list).
    # Each relation card is its own AND/OR group: "完成以下任意 K 个" means
    # need=K, otherwise every link in the card is required. Accept-gated links
    # unlock the task by being offered, complete-gated links by being finished;
    # conflict links are not prerequisites and are dropped.
    groups: list[dict] = []
    card_at = 0
    while True:
        pos = html.find("task-relation-card", card_at)
        if pos == -1:
            break
        start = html.rfind("<div", 0, pos)
        card_html = block(html, start) if start != -1 else ""
        card_at = pos + len("task-relation-card")
        title_m = re.search(r"<div[^>]*>([\s\S]*?)</div>", card_html)
        title = text_of(title_m.group(1)) if title_m else ""
        if not title.startswith("前置任务"):
            continue
        km = re.search(r"完成以下任意\s*(\d+)\s*个", title)
        by_kind: dict[str, list[str]] = {"complete": [], "accept": []}
        links = 0
        for href, body in re.findall(
                r'<a href="/task/([0-9a-f]{24})"[^>]*>([\s\S]*?)</a>', card_html):
            links += 1
            t = text_of(body)
            if t.startswith("(完成任务)") or t.startswith("(完成解锁)"):
                kind = "complete"
            elif t.startswith("(接受解锁)") or t.startswith("(接受任务)"):
                kind = "accept"
            else:
                continue
            if href not in by_kind[kind]:
                by_kind[kind].append(href)
        for kind in ("complete", "accept"):
            if not by_kind[kind]:
                continue
            need = int(km.group(1)) if km else links
            groups.append({"kind": kind, "need": need, "tasks": by_kind[kind]})
    rec["prereqGroups"] = groups

    # Task tier from the page header badge. The tree section is only a fallback
    # downstream, so an absent/renamed badge must stay empty rather than guess.
    h1 = html.find("<h1")
    header = text_of(html[max(0, h1 - 6000):h1]) if h1 != -1 else ""
    tm = re.search(r"好感\s*LL\s*(\d+)", header)
    rec["tier"] = ("ll" + tm.group(1)) if tm else ("core" if "核心任务" in header else "")

    # Guide pictures live inside 任务攻略: /uploads/infoImg/*. The block also
    # embeds interactive mini-maps (/assets/maps/*.svg + quest_objective.png
    # marker icons) - those are page furniture, not guide images.
    #
    # Take the whole block, not a fixed-size window: a task with many location
    # cards (这是什么梗？ has 27, each with its own screenshots) runs past any
    # guess, and the old 40 KB cap silently truncated the gallery. Cards beyond
    # the cut then pointed at images that were never in the list, so they fell
    # back to "whole album" and the coordinate mapping died for half the task.
    # The block ends at the page's detail sidebar (or the footer/comments when
    # the sidebar is absent), whichever comes first.
    imgs = []
    gi = html.find("rich-guide-content")
    if gi != -1:
        seg = html[gi:]
        for marker in ("task-detail-sidebar", "task-status-card", "<footer",
                       "comment-section", "id=\"comments\""):
            end = seg.find(marker)
            if end != -1:
                seg = seg[:end]
        for src in re.findall(r'<img[^>]+src="([^"]+)"', seg):
            if "/uploads/infoImg/" not in src:
                continue
            if src.startswith("/"):
                src = BASE + src
            if src not in imgs:
                imgs.append(src)
    rec["guideImages"] = imgs
    # Global image order is also the on-disk page number (Assets/guides/<id>/<n>.webp),
    # so a location card can point at its own pictures by index without copying or
    # renaming anything. Keep this mapping stable: downstream build_data relies on it.
    img_pos = {src: i for i, src in enumerate(imgs)}
    rec["cover"] = f"{BASE}/uploads/task/{tid}.webp"

    # Per-objective location cards: the site draws each objective's position on
    # its own SVG grid (/assets/maps/<mapId>/<floor>.svg + data-marker-x/y).
    # "obj" is the 1-based objective index and repeats when one objective is
    # doable on several maps. Read the stage divs (one per floor, hidden ones
    # hold the other floors' points) rather than the header link: multi-point
    # objectives put a COMMA-separated marker list in it, and some cards have
    # no link at all. These pixel points are what site_calibrate.py turns into
    # game coordinates (research/eftarkov/pxaffine.json).
    # The site adds per-card attributes over time (id="task-objective-guide-N"),
    # so match the class anywhere in the opening tag instead of the exact
    # "<article class=\"task-og-card\">" string: an exact match silently yields
    # zero cards and every task loses its coordinates.
    locs = []
    for c in re.findall(r'<article[^>]*class="[^"]*\btask-og-card\b[^"]*"[^>]*>([\s\S]*?)</article>',
                        html):
        idx = re.search(r'task-og-index">(\d+)', c)
        link = re.search(r'href="/map/([0-9a-f]{24})\?marker=', c)
        if not idx or not link:
            continue
        map_id = link.group(1)

        # This card's own guide pictures. A card may contain several markers, but
        # they all belong to the same location description, so they share the set.
        # If even one image is not in the global gallery, keep the whole card
        # unmapped: a partial set would be worse than today's all-pages fallback.
        card_images: list[int] = []
        for src in re.findall(r'<img[^>]+src="([^"]+)"', c):
            if "/uploads/infoImg/" not in src:
                continue
            if src.startswith("/"):
                src = BASE + src
            pos = img_pos.get(src)
            if pos is None:
                card_images = []
                break
            if pos not in card_images:
                card_images.append(pos)
        card_images.sort()

        for stage in re.finditer(
                r'data-floor-key="([^"]*)"[^>]*'
                r'data-map-width="([\d.]+)"[^>]*data-map-height="([\d.]+)"([\s\S]*?)(?=data-floor-key=|<button|$)', c):
            for m in re.finditer(r'data-marker-x="([\d.\-]+)"\s+data-marker-y="([\d.\-]+)"',
                                 stage.group(4)):
                loc = {
                    "obj": int(idx.group(1)),
                    "map": map_id,
                    "floor": stage.group(1),
                    "w": float(stage.group(2)),
                    "h": float(stage.group(3)),
                    "x": float(m.group(1)),
                    "y": float(m.group(2)),
                }
                if card_images:
                    loc["images"] = card_images
                locs.append(loc)
    rec["locations"] = locs

    m = re.search(r'<p class="text-stone-300 leading-relaxed[^"]*">([\s\S]*?)</p>', html)
    rec["description"] = text_of(m.group(1)) if m else ""
    m = re.search(r"更新于\s*([0-9]{4}-[0-9]{2}-[0-9]{2})", html)
    rec["updated"] = m.group(1) if m else ""
    return rec


def task_list(refresh: bool, cache_only: bool) -> dict[str, list[str]]:
    """Task id -> the modes whose list page contains it.

    A task can appear in more than one mode (most of PVP is also in PVE and in
    the season list), and that overlap is what lets the app filter a raid mode
    without keeping three copies of the database. The three lists overlap but
    are not nested: each mode, the season list included, has tasks the others'
    lists lack, so membership must come from each list page itself.
    """
    modes_of: dict[str, list[str]] = {}
    for mode in MODES:
        page = 1
        seen_here: set[str] = set()
        while True:
            html = fetch(f"{BASE}/task?mode={mode}&page={page}",
                         cache_name=f"list-{mode}-{page}.html",
                         refresh=refresh, cache_only=cache_only)
            found = re.findall(r'href="/task/([0-9a-f]{24})"', html)
            fresh = [i for i in found if i not in seen_here]
            for i in fresh:
                seen_here.add(i)
                modes_of.setdefault(i, [])
                if mode not in modes_of[i]:
                    modes_of[i].append(mode)
            pages = [int(p) for p in re.findall(rf"/task\?mode={mode}&(?:amp;)?page=(\d+)", html)]
            last = max(pages) if pages else page
            if page >= last or not found:
                break
            page += 1
        log(f"{mode}: 列表共 {len(seen_here)} 个任务")
    return modes_of


def fetch_tasks(refresh: bool, cache_only: bool) -> int:
    modes_of = task_list(refresh, cache_only)
    ids = list(modes_of)
    if not ids:
        die("任务列表为空，站点结构可能变了")

    def one(tid: str) -> dict:
        html = fetch(f"{BASE}/task/{tid}", cache_name=f"task-{tid}.html",
                     refresh=refresh, cache_only=cache_only)
        rec = parse_task(tid, html)
        rec["modes"] = modes_of.get(tid) or ["pvp"]
        return rec

    recs = parallel(one, ids)
    # 只按 name 排序不够稳：站点有 27 个同名任务（「新起点」就有 11 个），
    # sort 是稳定的，并列项的先后取决于 as_completed 的到达顺序，于是每次
    # 重抓都会产出几十到几百行纯顺序抖动，把真实数据变化淹没在 diff 里。
    # 用 (name, id) 做全序，id 是 BSG 24-hex、生来唯一且稳定。
    recs.sort(key=lambda r: (r["name"], r["id"]))
    EF.mkdir(parents=True, exist_ok=True)
    db = {
        "generatedAt": datetime.date.today().isoformat(),
        "source": f"{BASE}/task (PVP + PVE + 赛季 任务列表)",
        "tasks": recs,
    }
    (EF / "tasks.json").write_text(
        json.dumps(db, ensure_ascii=False, indent=1), encoding="utf-8", newline="\n")
    no_en = [r for r in recs if not r["nameEn"]]
    counts = {m: sum(1 for r in recs if m in r["modes"]) for m in MODES}
    log(f"tasks.json: {len(recs)} 条，缺英文名 {len(no_en)}，"
        f"有目标 {sum(1 for r in recs if r['objectives'])}，"
        f"有配图 {sum(1 for r in recs if r['guideImages'])}")
    log("按模式: " + "  ".join(f"{m}={counts[m]}" for m in MODES))
    return len(recs)


def fetch_tree(refresh: bool, cache_only: bool) -> int:
    html = fetch(f"{BASE}/task-tree", cache_name="task-tree.html",
                 refresh=refresh, cache_only=cache_only)
    nodes = []
    for m in re.finditer(r'<div class="task-tree-node ([^"]+)"([^>]*)>', html):
        attrs = dict(re.findall(r'data-([a-z0-9-]+)="([^"]*)"', m.group(2)))
        if "task-tree-node-section" in m.group(1):
            kind = "section"
        elif "task-tree-node-task" in m.group(1):
            kind = "task"
        elif "task-tree-node-trader" in m.group(1):
            kind = "trader"
        else:
            continue
        nodes.append((kind, attrs))

    sections = []
    tasks = []
    current_section: str = ""
    current_trader: str = ""
    first_trader = next((a.get("node-key", "") for k, a in nodes if k == "trader"), "")
    for kind, a in nodes:
        if kind == "trader":
            current_trader = a.get("node-key", "")
        elif kind == "section":
            key = a.get("node-key", "")
            parts = key.split(":")
            if len(parts) == 3 and parts[0] == "section":
                current_section = parts[2]
                current_trader = parts[1]
                sections.append({"traderId": parts[1], "tier": parts[2]})
        elif kind == "task":
            faction = a.get("faction", "")
            tasks.append({
                "id": a.get("task-id", "") or a.get("node-key", ""),
                "traderId": current_trader or first_trader,
                "tier": current_section,
                "modes": [x for x in a.get("modes", "").split(",") if x],
                "faction": "" if faction == "all" else faction,
                "title": a.get("title", ""),
            })

    em = re.search(r"window\.TASK_TREE_EDGES\s*=\s*(\[[\s\S]*?\])\s*;", html)
    if not em:
        die("任务树缺少 TASK_TREE_EDGES，站点结构可能变了")
    edges = []
    seen_edges = set()
    for e in json.loads(em.group(1)):
        a, b = e.get("from_task_id", ""), e.get("to_task_id", "")
        # Traders and sections use their own synthetic ids; keep every task ->
        # task edge, including endpoints the tree does not render yet. The
        # tracker intersects these with the actual roster before drawing.
        if not (re.fullmatch(r"[0-9a-f]{24}", a) and re.fullmatch(r"[0-9a-f]{24}", b)):
            continue
        if a != b and (a, b) not in seen_edges:
            seen_edges.add((a, b))
            edges.append({"from": a, "to": b})
    if len(tasks) < 500 or len(sections) < 30:
        die(f"任务树解析异常：任务 {len(tasks)}（需 >=500）、分区 {len(sections)}（需 >=30）")
    EF.mkdir(parents=True, exist_ok=True)
    db = {
        "generatedAt": datetime.date.today().isoformat(),
        "source": f"{BASE}/task-tree",
        "sections": sections,
        "tasks": tasks,
        "edges": edges,
    }
    (EF / "task-tree.json").write_text(
        json.dumps(db, ensure_ascii=False, indent=1), encoding="utf-8", newline="\n")
    log(f"task-tree.json: {len(tasks)} 个任务节点，{len(sections)} 个分区，{len(edges)} 条任务→任务连线")
    return len(tasks)


# ------------------------------------------------------------------ story


def _story_objectives(html: str) -> list[dict]:
    """One record per objective block on a storyline page."""
    objectives = []
    # One block per objective; blocks for mapless steps ("交给我吧") have no
    # story-og-maps panel, so cut on the block start instead of requiring it.
    # Marker pixel positions are NOT scraped from here: every /map/<id> page
    # embeds them in map-config (fetch_maps -> mapmarkers.json), which is the
    # single pixel source site_calibrate.py fits against.
    for blk in re.split(r'(?=<div class="obj-block)', html):
        oid = re.search(r'data-obj-id="([0-9a-f]{24})"', blk[:400])
        title = re.search(r'class="obj-title[^"]*">([\s\S]*?)</h3>', blk)
        if not oid or not title:
            continue
        link = re.search(r'href="/map/([0-9a-f]{24})\?marker=([0-9a-f]{24})"', blk)
        objectives.append({
            "id": oid.group(1),
            "title": text_of(title.group(1)),
            "map": link.group(1) if link else "",
            "marker": link.group(2) if link else "",
        })
    return objectives


def _story_choices(html: str, cid: str) -> dict:
    """Choice cards a storyline page offers, grouped by choice key.

    Only the cards belonging to THIS chapter are returned: the page also shows
    its prelude's card ("前置剧情抉择 · 陨落星辰"), which is another chapter's
    decision and is handled there. Each option is a real branch: the site
    re-renders the objective list from the picked combination, so the options
    are not cosmetic.
    """
    choices: dict[str, dict] = {}
    for card in re.split(r'(?=<div class="story-choice-card)', html):
        m = re.search(r'data-choice-key="([^"]+)"', card[:600])
        if not m:
            continue
        if f'data-storyline-id="{cid}"' not in card:
            continue
        key = m.group(1)
        head = re.search(r'<strong>([\s\S]*?)</strong>', card)
        desc = re.search(r'class="text-xs mt-1 story-choice-desc">([\s\S]*?)</div>', card)
        options = []
        for opt in re.split(r'(?=<button type="button" class="story-choice-option)', card):
            value = re.search(r'data-option-value="([^"]+)"', opt[:600])
            title = re.search(r'class="story-choice-option-title">([\s\S]*?)</span>', opt)
            text = re.search(r'class="story-choice-option-desc">([\s\S]*?)</span>', opt)
            if not value or not title:
                continue
            options.append({
                "value": value.group(1),
                "title": text_of(title.group(1)),
                "text": text_of(text.group(1)) if text else "",
            })
        if not options:
            continue
        choices[key] = {
            "key": key,
            "title": text_of(head.group(1)) if head else key,
            "desc": text_of(desc.group(1)) if desc else "",
            "options": options,
        }
    return choices


def _prelude_choices(html: str, cid: str) -> list[dict]:
    """The predecessor chapter's decision this page depends on.

    The page renders another chapter's card under 「前置剧情抉择 · …」 and reads
    its saved value from `preludeChoiceKeys`. It is reported here (not in
    `choices`) so the app can drive that chapter's choice instead of offering a
    duplicate control on every downstream chapter.
    """
    keys = re.findall(r'data-source-key="([0-9a-f]{24}\|[A-Za-z0-9_]+)"', html)
    out: list[dict] = []
    for source_key in dict.fromkeys(keys):
        owner, _, choice_key = source_key.partition("|")
        if owner == cid:
            continue
        options = []
        for blk in re.split(r'(?=<button type="button" class="story-choice-option)', html):
            sk = re.search(r'data-source-key="([^"]+)"', blk[:700])
            if not sk or sk.group(1) != source_key:
                continue
            value = re.search(r'data-option-value="([^"]+)"', blk[:700])
            title = re.search(r'class="story-choice-option-title">([\s\S]*?)</span>', blk)
            text = re.search(r'class="story-choice-option-desc">([\s\S]*?)</span>', blk)
            if not value or not title:
                continue
            options.append({
                "value": value.group(1),
                "title": text_of(title.group(1)),
                "text": text_of(text.group(1)) if text else "",
            })
        if options:
            out.append({
                "chapter": owner,
                "key": choice_key,
                "sourceKey": source_key,
                "options": options,
            })
    return out


def fetch_story(refresh: bool, cache_only: bool) -> int:
    index = fetch(f"{BASE}/storyline", cache_name="storyline.html",
                  refresh=refresh, cache_only=cache_only)
    hrefs = list(dict.fromkeys(re.findall(r'href="(/storyline/[0-9a-f]{24})"', index)))
    if not hrefs:
        die("剧情列表为空，站点结构可能变了")

    story_px = {}  # story marker pixels live in map-config (see fetch_maps); kept for diff debugging only

    def one(href: str) -> dict:
        cid = href.rstrip("/").split("/")[-1]
        html = fetch(BASE + href, cache_name=f"story-{cid}.html",
                     refresh=refresh, cache_only=cache_only)
        m = re.search(r"<h1[^>]*>([\s\S]*?)</h1>", html)
        name = text_of(m.group(1)) if m else cid
        choices = _story_choices(html, cid)
        preludes = _prelude_choices(html, cid)
        rec = {
            "href": href,
            "id": cid,
            "name": name,
            "objectives": _story_objectives(html),
            "choices": list(choices.values()),
            # A page's route is the product of its predecessor's decision and
            # its own: the Ticket's objective list is 23 steps after 留箱 but 35
            # after 交箱, and "交箱 + 某个结局" must be fetched as one combination.
            # Fetching our own options alone silently kept the shorter route.
            "preludes": preludes,
            "variants": [],
        }
        if choices:
            key = choices[sorted(choices)[0]]["key"]
            values = [o["value"] for o in choices[key]["options"]]
            prelude_sets = [{}]
            if preludes:
                first = preludes[0]
                prelude_sets = [{first["sourceKey"]: o["value"]}
                                for o in first["options"]]
            for base in prelude_sets:
                for value in values:
                    payload = dict(base)
                    payload[key] = value
                    query = urllib.parse.quote(json.dumps(payload, ensure_ascii=False))
                    vurl = f"{BASE}{href}?branch_preview={query}"
                    tag = "-".join([*(base.values()), value])
                    vhtml = fetch(vurl, cache_name=f"story-{cid}-{tag}.html",
                                  refresh=refresh, cache_only=cache_only)
                    rec["variants"].append({
                        "key": key,
                        "value": value,
                        "prelude": base,
                        "objectives": _story_objectives(vhtml),
                    })
        return rec

    chapters = parallel(one, hrefs)
    # Mongo ObjectId prefix = creation time; the story's progression order is the
    # same order (68cbcdc4 Falling Skies < 68cbd336 Tour < ... < 69d38381 Boreas).
    # Site nav order is alphabetical by title, so sort by chapter id instead.
    chapters.sort(key=lambda c: c["href"].rstrip("/").split("/")[-1])
    STORY_RAW.parent.mkdir(parents=True, exist_ok=True)
    STORY_RAW.write_text(json.dumps(chapters, ensure_ascii=False, indent=1),
                         encoding="utf-8", newline="\n")
    total = sum(len(c["objectives"]) for c in chapters)
    branching = [c for c in chapters if c.get("variants")]
    log(f"zh-raw.json: {len(chapters)} 章 / {total} 目标")
    for c in branching:
        sizes = ", ".join(f"{v['value']}={len(v['objectives'])}" for v in c["variants"])
        log(f"  分支 {c['name']}: {sizes}")
    return total


# ------------------------------------------------------------------- maps

# Our interactive-map key -> eftarkov map id (== BSG id, same space as KEY_TO_ID
# in build_data.py; kept duplicated here so the fetcher needs no import).
EF_MAP_KEYS = {
    "ground-zero": "653e6760052c01c1c805532f",
    "customs": "56f40101d2720b2a4d8b45d6",
    "factory": "55f2d3fd4bdc2d5f408b4567",
    "woods": "5704e3c2d2720bac5b8b4567",
    "interchange": "5714dbc024597771384a510d",
    "shoreline": "5704e554d2720bac5b8b456e",
    "reserve": "5704e5fad2720bc05b8b4567",
    "the-lab": "5b0fc42d86f7744a585f9105",
    "lighthouse": "5704e4dad2720bb55b8b4567",
    "streets-of-tarkov": "5714dc692459777137212e12",
    "the-labyrinth": "6733700029c367a3d40b02af",
    "terminal": "65cc8f81a9aac3e77d0cfd3e",
    "icebreaker": "69af492a4819ea4ba10a69c5",
    "end-of-the-line": "6abfb97d7cf98258c40ebf11",
}


def map_category_row_icons(html: str) -> dict[str, str]:
    """Category id -> the real icon the sidebar row carries on the site.

    The embedded map-config has no category icons (they are all null); the
    server-rendered rows do. Parents without an icon are simply absent.
    """
    icons: dict[str, str] = {}
    starts = list(re.finditer(r'<div class="map-category-node"\s+data-category-node="([^"]+)"', html))
    for n, m in enumerate(starts):
        end = starts[n + 1].start() if n + 1 < len(starts) else len(html)
        seg = html[m.start():end]
        button = re.search(r'<button\b[^>]*class="map-filter"[^>]*>(.*?)</button>', seg, re.S)
        if button is None:
            button = re.search(r'<button\b[^>]*data-category="([^"]+)"[^>]*>(.*?)</button>', seg, re.S)
            if button is None:
                continue
            inner = button.group(2)
        else:
            inner = button.group(1)
        for img in re.finditer(r'<img\b[^>]*>', inner):
            tag = img.group(0)
            if 'map-filter-marker-icon' not in tag:
                continue
            src = re.search(r'src="([^"]+)"', tag)
            if src:
                icons[m.group(1)] = src.group(1)
            break
    return icons


def fetch_maps(refresh: bool, cache_only: bool) -> int:
    """Pull every /map/<id> page and keep its inline map-config JSON.

    research/eftarkov/mapmarkers.json: per map -> floors + all markers in site
    pixel space (categories 任务地点/地图标注/剧情地点/PMC/... ). This is the
    anchor corpus site_calibrate.py fits pixels against game coordinates with.

    PVP, PVE and the season servers render different marker sets from the
    same map URL, selected by the ``tarkov_mode`` cookie. All three pages are
    fetched and merged by marker id so the offline bundle can answer each
    mode; every marker carries ``modes`` (the site's mode_mask bits further
    narrowed by the task's own modes in quests.json — the site gives some
    task pins mode_mask 7 even though the task exists in only one mode).
    """
    mode_cookies = {"pvp": "tarkov_mode=pvp", "pve": "tarkov_mode=pve",
                    "season": "tarkov_mode=season"}
    mode_bits = {"pvp": 1, "pve": 2, "season": 4}
    quest_modes: dict[str, list[str]] = {}
    quests_file = ROOT / "TarkovAtlas" / "Assets" / "quests.json"
    if quests_file.is_file():
        for q in json.loads(quests_file.read_text(encoding="utf-8")).get("quests", []):
            quest_modes[str(q["id"])] = list(q.get("modes") or [])
    out: dict[str, dict] = {}
    for key, mid in EF_MAP_KEYS.items():
        cfgs: dict[str, dict] = {}
        pages: dict[str, str] = {}
        for mode, cookie in mode_cookies.items():
            html = fetch(f"{BASE}/map/{mid}", cache_name=f"map-{mid}-{mode}.html",
                         refresh=refresh, cache_only=cache_only, cookie=cookie)
            pages[mode] = html
            i = html.find('id="map-config"')
            if i == -1:
                die(f"{key}/{mode}: 页面没有 map-config，站点结构可能变了")
            j = html.find(">", i) + 1
            k = html.find("</script>", j)
            cfgs[mode] = json.loads(html[j:k])
        cfg = cfgs["pvp"]
        # Sidebar icons come from the PVP page's category rows; the three
        # modes share the same category tree (asserted by the checker).
        html = pages["pvp"]
        # Keep the original layered SVG artwork under research/. The new map
        # ships six complete plan-grid SVGs (not one SVG per named floor), so
        # losing them would make a refresh impossible to rebuild offline.
        # Existing maps are already vendored; only the new map's art is pulled
        # on refresh, and any missing floor SVG is repaired from the site.
        if key == "end-of-the-line":
            for floor in cfg.get("floors", []):
                src = str(floor.get("src") or "")
                if not src.startswith(f"/assets/maps/{mid}/") or not src.endswith(".svg"):
                    die(f"{key}: unexpected floor artwork path {src!r}")
                fname = src.rsplit("/", 1)[-1]
                target = EF / "svg" / key / fname
                if refresh or not target.exists():
                    target.parent.mkdir(parents=True, exist_ok=True)
                    svg = fetch(f"{BASE}{src}", cache_name=f"svg-{mid}-{fname}", refresh=True)
                    if "<svg" not in svg[:1000]:
                        die(f"{key}: {fname} is not SVG artwork")
                    # Keep the upstream SVG verbatim. Its viewBox origin
                    # (1000,1000) is the Inkscape page offset that maps artwork
                    # onto the site marker frame; stripping it shifts the art.
                    if 'viewBox="1000 1000 5200 6400"' not in svg:
                        die(f"{key}/{fname}: unexpected upstream viewBox")
                    target.write_text(svg, encoding="utf-8", newline="")
        # Merge the three mode pages by marker id. The same id is identical
        # on every page it appears on (verified upstream), so PVP is the base
        # and only ids the PVP page lacks are appended from PVE / season.
        merged: dict[str, tuple[dict, set[str]]] = {}
        for mode in ("pvp", "pve", "season"):
            for m in cfgs[mode].get("markers", []):
                mid_str = str(m["id"])
                if mid_str not in merged:
                    merged[mid_str] = (m, set())
                merged[mid_str][1].add(mode)
        markers = []
        for m, pages_have in merged.values():
            mask = int(m.get("mode_mask") or 7)
            bits = {mode for mode, bit in mode_bits.items() if mask & bit}
            task_id = str(m.get("task_id") or "")
            if task_id and task_id in quest_modes:
                bits &= set(quest_modes[task_id])
            # Trust the per-mode pages when the two disagree: the mask is a
            # coarse hint (task pins can say 7 on the PVP page yet only be
            # rendered for the task's own mode).
            modes = [mode for mode in ("pvp", "pve", "season") if mode in bits]
            if not modes and pages_have:
                modes = [mode for mode in ("pvp", "pve", "season") if mode in pages_have]
            if not modes:
                die(f"{key}: marker {m['id']} ({m.get('title')}) is in no mode")
            # Keep the whole site record (type, colour, icon, photos, polygons,
            # attached areas, story links) for build_site_markers.py. The legacy
            # keys floor/x/y stay numeric/string at the top level so existing
            # consumers (site_calibrate.py, build_data.py) keep working.
            row = dict(m)
            row["modes"] = modes
            row["floor"] = m.get("floor_key")
            row["x"] = float(m["x"]) if m.get("x") not in (None, "") else None
            row["y"] = float(m["y"]) if m.get("y") not in (None, "") else None
            markers.append(row)
        row_icons = map_category_row_icons(html)
        categories = []
        for c in cfg.get("categories", []):
            row = dict(c)
            row["icon"] = row_icons.get(str(c.get("id")), "")
            categories.append(row)
        out[key] = {
            "mapId": mid,
            "floors": [{"key": f["key"], "name": f.get("name", ""),
                        "width": f["width"], "height": f["height"],
                        "src": f.get("src", "")} for f in cfg.get("floors", [])],
            "categories": categories,
            "markers": markers,
        }
        log(f"  {key}: {len(out[key]['markers'])} markers / {len(out[key]['floors'])} floors")
    EF.mkdir(parents=True, exist_ok=True)
    (EF / "mapmarkers.json").write_text(
        json.dumps(out, ensure_ascii=False, indent=1), encoding="utf-8", newline="\n")
    n = sum(len(v["markers"]) for v in out.values())
    log(f"mapmarkers.json: {len(out)} 图 / {n} 标记")
    return n


# ------------------------------------------------------------------ guides


def fetch_guides(refresh: bool, prune: bool = False,
                 only: set[str] | None = None) -> int:
    """Download each task's guide pictures into Assets/guides/<task-id>/N.webp.

    Task ids are shared between eftarkov.com and this app (both mirror BSG ids),
    so folder names are stable. Without --prune, pictures of tasks that left the
    site are kept: the app only shows guides for tasks it ships.

    `only` limits the run to those task ids. Pages the current gallery no longer
    references are always dropped: the site's list is the authority for the
    order, and a stale tail is what makes a task's page numbers unmappable.
    """
    db = json.loads((EF / "tasks.json").read_text(encoding="utf-8"))
    tasks = [t for t in db["tasks"] if not only or t["id"] in only]
    if only:
        unknown = sorted(only - {t["id"] for t in db["tasks"]})
        if unknown:
            die(f"快照里没有这些任务: {', '.join(unknown)}")

    sys.path.insert(0, str(TOOLS / "pyext"))
    from PIL import Image  # noqa: E402
    import io

    jobs = []
    for t in tasks:
        for n, url in enumerate(t["guideImages"]):
            jobs.append((t["id"], n, url))

    def one(job) -> int:
        qid, n, url = job
        target = GUIDES / qid / f"{n}.webp"
        if target.is_file() and not refresh:
            return 0
        data = None
        last: Exception | None = None
        for attempt in range(4):
            try:
                data = urllib.request.urlopen(
                    urllib.request.Request(url, headers={**HEADERS, "Referer": BASE + "/"}),
                    timeout=90).read()
                break
            except (urllib.error.URLError, TimeoutError, OSError,
                    http.client.HTTPException, ValueError) as exc:
                last = exc
                time.sleep(3 * (attempt + 1))
        if data is None:
            die(f"攻略图下载失败: {url} ({last})")
        im = Image.open(io.BytesIO(data)).convert("RGB")
        if im.width > 1600:
            im = im.resize((1600, round(im.height * 1600 / im.width)), Image.LANCZOS)
        target.parent.mkdir(parents=True, exist_ok=True)
        buf = io.BytesIO()
        im.save(buf, "WEBP", quality=82, method=4)
        target.write_bytes(buf.getvalue())
        return 1

    done = parallel(one, jobs, workers=4)
    log(f"guides: {len(jobs)} 张引用，{sum(done)} 张新下载")

    # The gallery shrank or was replaced: drop pages past its end so a page
    # number keeps meaning "the site's Nth picture". Left in place, the stale
    # tail makes build_data refuse to map any card to pages (whole-album
    # fallback), which reads as "clicking a marker ignores the coordinate".
    stale = 0
    for t in tasks:
        folder = GUIDES / t["id"]
        if not folder.is_dir():
            continue
        keep_n = len(t["guideImages"])
        for f in folder.glob("*.webp"):
            if f.stem.isdigit() and int(f.stem) >= keep_n:
                f.unlink()
                stale += 1
    if stale:
        log(f"  回收 {stale} 张图集已不再引用的旧页")

    if prune:
        keep = {t["id"] for t in db["tasks"]}
        for d in GUIDES.glob("*/"):
            if d.is_dir() and d.name not in keep:
                shutil.rmtree(d)
                log(f"  pruned {d.name}")
    return len(jobs)


# ------------------------------------------------------------------ main


def main() -> int:
    ap = argparse.ArgumentParser(description="pull tasks/story/guides from eftarkov.com")
    ap.add_argument("--tasks", action="store_true", help="只拉任务快照")
    ap.add_argument("--tree", action="store_true", help="只拉任务树快照")
    ap.add_argument("--story", action="store_true", help="只拉剧情快照")
    ap.add_argument("--maps", action="store_true", help="只拉 14 张地图页的 marker 表")
    ap.add_argument("--guides", action="store_true", help="只下载攻略配图")
    ap.add_argument("--refresh", action="store_true", help="忽略 .tmp 缓存，重新下载")
    ap.add_argument("--cache-only", action="store_true", help="只解析 .tmp 缓存，不联网")
    ap.add_argument("--prune", action="store_true",
                    help="guides：删除已下线任务的整个攻略图目录（默认保留）")
    ap.add_argument("--only", metavar="IDS",
                    help="guides：只处理这些任务 id（逗号分隔），配合 --refresh 定向重抓")
    args = ap.parse_args()

    all_steps = not (args.tasks or args.tree or args.story or args.maps or args.guides)
    if all_steps or args.tasks:
        fetch_tasks(args.refresh, args.cache_only)
    if all_steps or args.tree:
        fetch_tree(args.refresh, args.cache_only)
    if all_steps or args.story:
        fetch_story(args.refresh, args.cache_only)
    if all_steps or args.maps:
        fetch_maps(args.refresh, args.cache_only)
    if all_steps or args.guides:
        if not (EF / "tasks.json").is_file():
            die(f"缺少 {EF / 'tasks.json'}：先跑 --tasks")
        only = {s for s in (args.only or "").split(",") if s}
        fetch_guides(args.refresh, args.prune, only)
    return 0


if __name__ == "__main__":
    sys.exit(main())
