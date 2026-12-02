#!/usr/bin/env python3
"""Rebuild TarkovAtlas/Assets/story.json from the eftarkov.com storyline.

Inputs (committed under research/, not shipped):
  research/story/zh-raw.json   Chinese chapter + objective scrape
  research/story/coords.json   validated objective coordinates + map-id table

The eftarkov objective list is the authoritative Chinese text. Coordinates are
only emitted for objectives listed in `coords.json`, which holds the points that
were validated against this app's own tarkov.dev label positions. Everything
else keeps its map (so the UI can still jump to it) but carries no coordinate:
a wrong marker is worse than no marker.
"""
from __future__ import annotations

import json
import pathlib

ROOT = pathlib.Path(__file__).resolve().parents[1]
RES = ROOT / "research"
ASSETS = ROOT / "TarkovAtlas" / "Assets"
MAPS = ASSETS / "maps"
RAW = RES / "story" / "zh-raw.json"
COORDS = RES / "story" / "coords.json"

# eftarkov's storyline id -> stable local chapter id / English title.
CHAPTERS = {
    "68cbcdc4c964ab83cc0c928e": ("story-falling-skies", "Falling Skies"),
    "68cbd33676fe74b1e80bfd91": ("story-tour", "Tour"),
    "68da33fe00868edcb6025ac4": ("story-the-ticket", "The Ticket"),
    "68da36cf7cff54fc6109874a": ("story-batya", "Batya"),
    "68e3a35002661eb2d30ce387": ("story-the-labyrinth", "The Labyrinth"),
    "68e784b7fa3f1fa3770094ba": ("story-blue-fire", "Blue Fire"),
    "6900927ab7d28358f80b9421": ("story-the-unheard", "The Unheard"),
    "6903d779fdfc4078740a4bd0": ("story-they-are-already-here", "They Are Already Here"),
    "69052e18e680c2d3e3034d3a": ("story-accidental-witness", "Accidental Witness"),
    "69d38381cea4b428690ea1d9": ("story-boreas", "Boreas"),
}


def _objective(entry: dict, map_ids: dict, map_names: dict, points: dict) -> dict:
    text = (entry.get("title") or "").strip()
    map_key = map_ids.get(entry.get("map") or "", "")
    point = points.get(str(entry.get("id") or ""))
    x, z = (point["x"], point["z"]) if point else (0.0, 0.0)
    return {
        "id": str(entry.get("id") or ""),
        "text": text,
        "map": map_key,
        "mapName": map_names.get(map_key, map_key),
        "x": round(float(x), 2),
        "z": round(float(z), 2),
        "hasCoordinates": point is not None,
    }


def main() -> None:
    raw = json.loads(RAW.read_text(encoding="utf-8"))
    table = json.loads(COORDS.read_text(encoding="utf-8"))
    map_ids = table["maps"]
    points = table["objectives"]

    manifest = json.loads((MAPS / "maps.json").read_text(encoding="utf-8"))["maps"]
    map_names = {m["key"]: m.get("nameZh") or m["key"] for m in manifest}

    # Site chapter id -> local id, so a prelude reference can name its chapter
    # instead of a raw 24-hex id.
    local_ids = {}
    for chapter in raw:
        href = chapter["href"].rstrip("/").split("/")[-1]
        local_ids[href] = CHAPTERS.get(href, (f"story-{href}", chapter.get("name", href)))[0]

    out = []
    for order, chapter in enumerate(raw):
        href = chapter["href"].rstrip("/").split("/")[-1]
        cid, english = CHAPTERS.get(href, (f"story-{href}", chapter.get("name", href)))
        objectives = [
            _objective(o, map_ids, map_names, points)
            for o in chapter.get("objectives", [])
            if (o.get("title") or "").strip()
        ]
        used_maps: list[str] = []
        for obj in objectives:
            if obj["map"] and obj["map"] not in used_maps:
                used_maps.append(obj["map"])

        record = {
            "id": cid,
            "name": english,
            "nameZh": chapter.get("name") or english,
            "order": order,
            "maps": used_maps,
            "mapNames": [map_names.get(k, k) for k in used_maps],
            "objectives": objectives,
            "objectiveCount": len(objectives),
        }

        choices = chapter.get("choices") or []
        if choices:
            choice = choices[0]
            record["choice"] = {
                "key": choice["key"],
                "title": choice.get("title") or "",
                "desc": choice.get("desc") or "",
                "options": [
                    {"value": o["value"], "title": o["title"], "text": o.get("text", "")}
                    for o in choice["options"]
                ],
            }

        preludes = chapter.get("preludes") or []
        if preludes:
            pre = preludes[0]
            record["prelude"] = {
                "chapter": local_ids.get(pre["chapter"], pre["chapter"]),
                "key": pre["key"],
                "sourceKey": pre["sourceKey"],
            }

        # Branches: one entry per reachable objective list. The site re-renders
        # the whole route for each combination, so routes that share a list are
        # merged into one entry whose `values` covers every ending that selects
        # it — the Ticket's four endings collapse to two lists (23 / 35 steps),
        # but all four still have to be pickable in the UI.
        variants = chapter.get("variants") or []
        if variants:
            routes: list[dict] = []
            index: dict[tuple, dict] = {}
            for var in variants:
                objs = [
                    _objective(o, map_ids, map_names, points)
                    for o in var.get("objectives", [])
                    if (o.get("title") or "").strip()
                ]
                if not objs:
                    continue
                # Identity is the objective list INCLUDING text: endings differ
                # in wording even when the step ids line up.
                sig = tuple((o["id"], o["text"]) for o in objs)
                entry = index.get(sig)
                if entry is None:
                    # Normalise the site's "<siteChapterId>|<key>" pick keys to
                    # the LOCAL chapter ids the app persists against; otherwise
                    # the saved choice never matches the route again.
                    pick = {}
                    for site_key, value in (var.get("prelude") or {}).items():
                        owner, _, choice_key = site_key.partition("|")
                        pick[f"{local_ids.get(owner, owner)}|{choice_key}"] = value
                    entry = {
                        "pick": pick,
                        "values": [],
                        "objectives": objs,
                    }
                    index[sig] = entry
                    routes.append(entry)
                if var["value"] not in entry["values"]:
                    entry["values"].append(var["value"])
            if len(routes) > 1:
                for route in routes:
                    route["values"].sort()
                record["routes"] = routes

        out.append(record)

    db = {
        "generatedAt": "2026-10-28",
        "source": "https://www.eftarkov.com/storyline (Chinese objectives); "
                  "marker coordinates calibrated against this app's map labels",
        "chapters": out,
    }
    (ASSETS / "story.json").write_text(
        json.dumps(db, ensure_ascii=False, indent=1), encoding="utf-8", newline="")

    total = sum(len(c["objectives"]) for c in out)
    located = sum(o["hasCoordinates"] for c in out for o in c["objectives"])
    mapped = sum(bool(o["map"]) for c in out for o in c["objectives"])
    print(f"chapters={len(out)} objectives={total} with-map={mapped} with-coords={located}")
    for c in out:
        print(f"  {c['id']:32s} {c['nameZh']:12s} {len(c['objectives']):3d} objs")


if __name__ == "__main__":
    main()
