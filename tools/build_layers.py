#!/usr/bin/env python3
"""Rasterize the archived eftarkov site floors as full-size opaque PNG layers.

The official locator's rectangular/polygon zones, sampled walk regions and
height bands are approximated as axis-aligned floor extents for FloorPicker.
They are deliberately conservative compatibility metadata, not a claim to be a
pixel-exact replacement for the website's nearest-sample floor selector.
"""
from __future__ import annotations

import json
import math
import os
import re
import sys
from concurrent.futures import ThreadPoolExecutor, as_completed
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
MAPS = ROOT / "TarkovAtlas" / "Assets" / "maps"
SVG = ROOT / "research" / "eftarkov" / "svg"
LOCATOR = ROOT / "research" / "eftarkov" / "locator.json"
API_MAPS = ROOT / "research" / "api" / "maps.json"
sys.path.insert(0, str(Path(__file__).resolve().parent))
import site_catalog as catalog  # noqa: E402
import build_assets as assets  # noqa: E402

WORKERS = max(1, min(4, (os.cpu_count() or 2) // 2))
NEG, POS = -10000.0, 10000.0


def _slug(name: str) -> str:
    return re.sub(r"[^a-z0-9]+", "-", name.lower()).strip("-")


def _rect(zone: dict) -> list[float] | None:
    pts = zone.get("points") or []
    if len(pts) >= 3:
        try:
            xs = [float(p[0]) for p in pts]
            zs = [float(p[1]) for p in pts]
        except (TypeError, ValueError, IndexError):
            return None
        if not all(math.isfinite(v) for v in xs + zs):
            return None
        return [min(xs), min(zs), max(xs), max(zs)]
    xs = [zone.get("minX"), zone.get("maxX")]
    zs = [zone.get("minZ"), zone.get("maxZ")]
    if not all(isinstance(v, (int, float)) and math.isfinite(v) for v in xs + zs):
        return None
    return [min(xs), min(zs), max(xs), max(zs)]


def _zone_extent(zone: dict) -> dict | None:
    rect = _rect(zone)
    if rect is None:
        return None
    lo = zone.get("minY")
    hi = zone.get("maxY")
    lo = NEG if not isinstance(lo, (int, float)) or not math.isfinite(lo) else float(lo)
    hi = POS if not isinstance(hi, (int, float)) or not math.isfinite(hi) else float(hi)
    if lo > hi:
        return None
    return {"minHeight": lo, "maxHeight": hi, "bounds": [rect]}


def extents_for(key: str, raw: dict) -> tuple[list[dict], float | None, float | None]:
    """Build one or more AABB extents per non-base catalog layer.

    Returns (mapping-by-catalog-display-name not possible in a flat list), so
    callers should use layer_extents(). This companion returns base envelope.
    """
    raise RuntimeError("call layer_extents")


def layer_extents(key: str, raw: dict) -> tuple[dict[str, list[dict]], tuple[float, float]]:
    cat = catalog.layers(key)
    names_by_floor: dict[str, list[tuple[int, str]]] = {}
    for i, (floor_key, name, is_base) in enumerate(cat):
        if is_base:
            continue
        names_by_floor.setdefault(str(floor_key), []).append((i, name))

    by_name: dict[str, list[dict]] = {name: [] for _, name, is_base in cat if not is_base}
    base_range: tuple[float, float] | None = None
    bands = raw.get("floorBands") or []
    if bands:
        lo = NEG
        for band in bands:
            hi_raw = band.get("maxY")
            hi = POS if hi_raw is None else float(hi_raw)
            fkey = str(band.get("floor"))
            if fkey == str(cat[0][0]):
                # The catalog's first floor is our opaque base artwork. Its band
                # anchors FloorPicker's whole-map trust heuristic. Icebreaker
                # also keeps an old non-base alias (Infirmary) on site floor 1;
                # share that band with the base so the alias stays selectable.
                base_range = (lo, hi)
                aliases = names_by_floor.get(fkey, [])
                for _, alias_name in aliases:
                    by_name[alias_name].append({"minHeight": lo, "maxHeight": hi, "bounds": []})
                lo = hi
                continue
            aliases = names_by_floor.get(fkey, [])
            if aliases:
                if len(aliases) == 1:
                    by_name[aliases[0][1]].append({"minHeight": lo, "maxHeight": hi, "bounds": []})
                else:
                    # The website reuses one site floor key for legacy logical
                    # decks. Split that band evenly just to keep each catalog
                    # alias individually selectable. Artwork remains identical.
                    width = (hi - lo) / len(aliases)
                    for j, (_, name) in enumerate(aliases):
                        by_name[name].append({"minHeight": lo + width * j,
                                              "maxHeight": hi if j + 1 == len(aliases) else lo + width * (j + 1),
                                              "bounds": []})
            lo = hi

    for zone in (raw.get("floorPriorityZones") or []) + (raw.get("floorZones") or []):
        fkey = str(zone.get("floor"))
        extent = _zone_extent(zone)
        if extent is None:
            continue
        aliases = names_by_floor.get(fkey, [])
        if aliases:
            # A duplicate map level shares the website zone. Put it on the
            # first non-base catalog alias only, avoiding a duplicate envelope.
            by_name[aliases[0][1]].append(extent)

    samples = raw.get("floorSamples") or []
    if samples:
        radius = raw.get("floorSampleRadius")
        if not isinstance(radius, (int, float)) or not math.isfinite(radius) or radius <= 0:
            radius = 1.0
        radius = float(radius)
        # The site tests proximity in 3D, so each sample gets a small vertical
        # window instead of one huge band. Its horizontal footprint is the
        # square enclosing the sample radius (slightly more generous than the
        # circular test). This keeps adjacent vertical levels distinguishable.
        half_y = 0.4
        for s in samples:
            x, y, z = s.get("x"), s.get("y"), s.get("z")
            if not all(isinstance(v, (int, float)) and math.isfinite(v) for v in (x, y, z)):
                continue
            aliases = names_by_floor.get(str(s.get("floor")), [])
            if not aliases:
                continue
            by_name[aliases[0][1]].append({
                "minHeight": float(y) - half_y, "maxHeight": float(y) + half_y,
                "bounds": [[float(x) - radius, float(z) - radius,
                            float(x) + radius, float(z) + radius]],
            })

    if not bands:
        # No height bands are published for these maps. A broad base envelope
        # is harmless: non-base selection here is driven by footprints only.
        base_range = (NEG, POS)
    assert base_range is not None
    return by_name, base_range


def collect_hazards(api_entry: dict | None) -> list[dict]:
    if not api_entry:
        return []
    out = []
    for hz in api_entry.get("hazards") or []:
        pts = [{"x": p["x"], "z": p["z"]}
               for p in (hz.get("outline") or [])
               if isinstance(p, dict) and "x" in p and "z" in p]
        if len(pts) >= 3:
            out.append({"type": (hz.get("hazardType") or "hazard").lower(),
                        "name": hz.get("name") or "", "points": pts})
    return out


def main() -> int:
    manifest = json.loads((MAPS / "maps.json").read_text(encoding="utf-8"))
    raws = json.loads(LOCATOR.read_text(encoding="utf-8"))["maps"]
    api = json.loads(API_MAPS.read_text(encoding="utf-8"))["data"]["maps"]
    out_index = MAPS / "layers" / "index.json"
    prev_index = json.loads(out_index.read_text(encoding="utf-8")) if out_index.exists() else {}
    hz_path = MAPS / "hazards.json"
    hazards = json.loads(hz_path.read_text(encoding="utf-8")) if hz_path.exists() else {}

    only = None
    for i, arg in enumerate(sys.argv):
        if arg == "--only" and i + 1 < len(sys.argv):
            only = {x.strip() for x in sys.argv[i + 1].split(",") if x.strip()}

    entries = {m["key"]: m for m in manifest["maps"]}
    if not only and out_index.exists():
        # A full rebuild replaces the generated index; remove only generated
        # layer files, never maps.json or other assets.
        layer_root = MAPS / "layers"
        if layer_root.exists():
            for p in layer_root.rglob("*.png"):
                p.unlink()
    if not only:
        hazards = {}

    index = dict(prev_index) if only else {}
    jobs = []
    for key, entry in entries.items():
        if only and key not in only:
            continue
        cat = catalog.layers(key)
        if len(cat) < 2:
            # A single-level map has no separate overlay image. Keep the
            # picker's base layer so it still exposes the map's level name.
            floor_key, name, _ = cat[0]
            hz = collect_hazards(api.get(catalog.SITE_IDS[key]))
            if hz:
                hazards[key] = hz
            index[key] = [{"name": name, "image": "", "order": 0,
                           "floorKey": floor_key, "minHeight": NEG, "maxHeight": POS,
                           "extents": []}]
            continue
        raw_layer_source = raws.get(key)
        if raw_layer_source is None and key == "end-of-the-line":
            # No legacy locator exists for this map yet. Use the audited JSON
            # API elevation clusters recorded with the calibration evidence;
            # height bands only, with no invented horizontal footprints.
            evidence = ROOT / "research" / "eftarkov" / "end-of-the-line-world.json"
            raw_layer_source = json.loads(evidence.read_text(encoding="utf-8"))
        if raw_layer_source is None:
            raise RuntimeError(f"{key}: site locator missing for layered map")
        by_name, (base_lo, base_hi) = layer_extents(key, raw_layer_source)
        api_entry = api.get(catalog.SITE_IDS[key])
        hz = collect_hazards(api_entry)
        if hz:
            hazards[key] = hz
        old_by_name = {x["name"]: x for x in prev_index.get(key, [])}
        layers_out = []
        for i, (floor_key, name, is_base) in enumerate(cat):
            if is_base:
                layers_out.append({"name": name, "image": "", "order": i,
                                   "floorKey": floor_key,
                                   "minHeight": float(base_lo), "maxHeight": float(base_hi),
                                   "extents": []})
                continue
            ext = by_name[name]
            if not ext:
                raise RuntimeError(f"{key}/{name}: locator supplies no extent approximation")
            old = old_by_name.get(name)
            if old and old.get("image"):
                image = old["image"]
            else:
                image = f"layers/{key}/{i}_{_slug(name)}.png"
            layers_out.append({"name": name, "image": image, "order": i,
                               "floorKey": floor_key,
                               "minHeight": min(e["minHeight"] for e in ext),
                               "maxHeight": max(e["maxHeight"] for e in ext),
                               "extents": ext})
            jobs.append((key, floor_key, name, i, image, ext))
        index[key] = layers_out
        print(f"[{key}] {len(layers_out) - 1} layer(s), {len(hz)} hazard(s)", flush=True)

    def run(job):
        key, floor_key, name, order, image, ext = job
        src = SVG / key / f"{floor_key}.svg"
        dst = MAPS / image
        dst.parent.mkdir(parents=True, exist_ok=True)
        entry = entries[key]
        assets.render_site_svg(src, entry["width"], entry["height"], dst, opaque_png=True)
        return key, name, dst.stat().st_size

    with ThreadPoolExecutor(max_workers=WORKERS) as pool:
        futures = [pool.submit(run, j) for j in jobs]
        for fut in as_completed(futures):
            key, name, size = fut.result()
            print(f"    {key}/{name} -> {size:,} bytes", flush=True)

    out_index.parent.mkdir(parents=True, exist_ok=True)
    out_index.write_text(json.dumps(index, ensure_ascii=False, indent=1), encoding="utf-8", newline="")
    hz_path.write_text(json.dumps(hazards, ensure_ascii=False, indent=1), encoding="utf-8", newline="")
    print(f"wrote {out_index} ({sum(len(v) for v in index.values())} layers)")
    print(f"wrote {hz_path} ({sum(len(v) for v in hazards.values())} hazards)")
    return 0


if __name__ == "__main__":
    sys.exit(main())
