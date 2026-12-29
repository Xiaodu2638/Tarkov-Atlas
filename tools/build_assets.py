#!/usr/bin/env python3
"""Rasterise eftarkov's complete site SVGs offline and emit maps.json.

The site locator (research/eftarkov/locator.json) is authoritative for the 12
maps that have one. Terminal has no locator config and is explicitly handled as
a provisional affine carried from the previous artwork, not as official locator.
"""
from __future__ import annotations

import html
import json
import math
import os
import subprocess
import sys
import threading
import time
import uuid
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path
import xml.etree.ElementTree as ET

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / "tools" / "pyext"))
sys.path.insert(0, str(ROOT / "tools" / "pylibs"))
sys.path.insert(0, str(ROOT / "tools"))
from PIL import Image, ImageChops  # noqa: E402
import site_catalog as catalog  # noqa: E402
import site_geo as geo  # noqa: E402

RESEARCH = ROOT / "research"
SVG_ROOT = RESEARCH / "eftarkov" / "svg"
LOCATOR = RESEARCH / "eftarkov" / "locator.json"
OUT = ROOT / "TarkovAtlas" / "Assets" / "maps"
SCRATCH = ROOT / ".tmp" / "build"
BG = (23, 27, 33)
WORKERS = max(1, min(8, (os.cpu_count() or 2) // 2))


def _find_edge() -> Path:
    override = os.environ.get("EDGE_PATH")
    if override and Path(override).is_file():
        return Path(override)
    candidates = [
        Path(os.environ.get("PROGRAMFILES(X86)", r"C:\Program Files (x86)")) / "Microsoft/Edge/Application/msedge.exe",
        Path(os.environ.get("PROGRAMFILES", r"C:\Program Files")) / "Microsoft/Edge/Application/msedge.exe",
        Path(os.environ.get("PROGRAMFILES", r"C:\Program Files")) / "Google/Chrome/Application/chrome.exe",
        Path(os.environ.get("LOCALAPPDATA", "")) / "Google/Chrome/Application/chrome.exe",
    ]
    for p in candidates:
        if p.is_file():
            return p
    for name in ("msedge", "chrome", "chromium"):
        found = __import__("shutil").which(name)
        if found:
            return Path(found)
    raise RuntimeError("Edge/Chrome not found; set EDGE_PATH to the executable")


EDGE = _find_edge()


def svg_size(kind: str, floor: str = "1") -> tuple[float, float]:
    root = ET.parse(SVG_ROOT / kind / f"{floor}.svg").getroot()
    return float(root.attrib["width"].removesuffix("px")), float(root.attrib["height"].removesuffix("px"))


def stage_size(kind: str, floor: str = "1") -> tuple[int, int]:
    w, h = svg_size(kind, floor)
    k = 5600 / max(w, h)
    return round(w * k), round(h * k)


def render_site_svg(svg: Path, width: int, height: int, out_png: Path, opaque_png: bool = False) -> None:
    """Full-document vector rasterisation on opaque dark surface."""
    scratch = SCRATCH
    scratch.mkdir(parents=True, exist_ok=True)
    uri = svg.resolve().as_uri()
    doc = f"""<!doctype html><html><head><meta charset="utf-8"><style>
html,body{{margin:0;padding:0;width:100%;height:100%;overflow:hidden;background:rgb({BG[0]},{BG[1]},{BG[2]})}}
img{{display:block;width:100vw;height:100vh;object-fit:fill;image-rendering:auto}}
</style></head><body><img src="{html.escape(uri)}"></body></html>"""
    page = scratch / f"site-render-{svg.parent.name}-{svg.stem}-{uuid.uuid4().hex[:8]}.html"
    page.write_text(doc, encoding="utf-8")
    profile = scratch / f"edge-site-profile-{threading.get_ident()}-{uuid.uuid4().hex[:8]}"
    cmd = [str(EDGE), "--headless=new", "--disable-gpu", "--no-sandbox", "--hide-scrollbars",
           "--no-first-run", "--disable-extensions", "--default-background-color=00000000",
           f"--user-data-dir={profile}", f"--window-size={width},{height}",
           "--virtual-time-budget=8000", "--screenshot=" + str(out_png), page.resolve().as_uri()]
    detail = ""
    out_png.unlink(missing_ok=True)
    try:
        for attempt in range(2):
            try:
                cp = subprocess.run(cmd, check=False, capture_output=True, timeout=180)
                detail = cp.stderr.decode("utf-8", "replace")[-1200:]
                code = cp.returncode
            except subprocess.TimeoutExpired:
                detail = "timeout"
                code = -1
            if out_png.exists() and out_png.stat().st_size >= 1000:
                break
            out_png.unlink(missing_ok=True)
    finally:
        page.unlink(missing_ok=True)
    if not out_png.exists() or out_png.stat().st_size < 1000:
        raise RuntimeError(f"Edge failed to render {svg}: exit {code}: {detail}")
    if opaque_png:
        # Floors are complete RGB layers, never translucent overlays. Flatten
        # any alpha returned by the browser onto the same dark surface as base.
        im = Image.open(out_png)
        if im.size != (width, height):
            raise RuntimeError(f"Edge size {im.size} != {(width, height)} for {svg}")
        if im.mode != "RGB":
            rgba = im.convert("RGBA")
            surface = Image.new("RGB", im.size, BG)
            surface.paste(rgba, mask=rgba.getchannel("A"))
            surface.save(out_png, format="PNG", optimize=True)
            im.close()
        else:
            im.close()


def _linear(raw: dict) -> tuple[float, float, float, float]:
    ax = raw["xFromX"] if isinstance(raw.get("xFromX"), (int, float)) else raw.get("scaleX", 0)
    az = raw["xFromZ"] if isinstance(raw.get("xFromZ"), (int, float)) else 0
    bx = raw["yFromX"] if isinstance(raw.get("yFromX"), (int, float)) else 0
    bz = raw["yFromZ"] if isinstance(raw.get("yFromZ"), (int, float)) else raw.get("scaleZ", 0)
    return float(ax), float(az), float(bx), float(bz)


def _bounds_linear(aff: list[float], width: int, height: int) -> list[float]:
    """Inverse affine extents of all four canvas corners (game X/Z)."""
    a, b, c, d, e, f = aff
    det = a * e - b * d
    pts = []
    for px, py in ((0, 0), (width, 0), (width, height), (0, height)):
        dx, dy = px - c, py - f
        pts.append(((e * dx - b * dy) / det, (-d * dx + a * dy) / det))
    xs, zs = [p[0] for p in pts], [p[1] for p in pts]
    # No artificial world-space margin: the bounds are the site canvas frame
    # inverse. Datacheck verifies that all four bounds corners project back
    # inside the image, which the old +0.25 m padding deliberately violated.
    return [min(xs), min(zs), max(xs), max(zs)]


def _bounds_site(stage: dict, width: int, height: int) -> list[float]:
    # Include edge/interior samples so the reported box also contains any
    # curvature introduced by inverse radial correction near the boundary.
    xs, zs = [], []
    steps = [0, 0.125, 0.25, 0.375, 0.5, 0.625, 0.75, 0.875, 1]
    for fx in steps:
        for fy in steps:
            w = geo.map_to_world(stage, width * fx, height * fy)
            if w is not None and math.isfinite(w[0]) and math.isfinite(w[1]):
                xs.append(w[0]); zs.append(w[1])
    if not xs:
        raise RuntimeError("site locator inverse could not resolve canvas bounds")
    return [min(xs), min(zs), max(xs), max(zs)]


def build_map(key: str, raw_locator: dict | None, old_manifest: dict) -> dict:
    # The base artwork is the catalog's first floor; new layered maps are not
    # forced to name their lowest/base drawing "1.svg".
    base_floor = str(catalog.layers(key)[0][0])
    sw, sh = svg_size(key, base_floor)
    width, height = stage_size(key, base_floor)
    k = 5600 / max(sw, sh)
    src = SVG_ROOT / key / f"{base_floor}.svg"
    png = SCRATCH / f"site-base-{key}.png"
    render_site_svg(src, width, height, png)
    with Image.open(png) as raster:
        raster.load()
        if raster.size != (width, height):
            raise RuntimeError(f"{key}: rasterizer gave {raster.size}, wanted {(width, height)}")
        rgba = raster.convert("RGBA")
        flat = Image.new("RGB", (width, height), BG)
        flat.paste(rgba, mask=rgba.getchannel("A"))
    colors = flat.getcolors(maxcolors=8)
    if colors is not None and len(colors) == 1:
        raise RuntimeError(f"{key}: rendered artwork is blank")
    out_jpg = OUT / f"{key}.jpg"
    flat.save(out_jpg, "JPEG", quality=90, optimize=True, progressive=True)
    png.unlink(missing_ok=True)
    # The view fits the visible art, not the transparent canvas. Measure the
    # baked JPEG in 16 px cells so one ringing pixel cannot stretch the rect.
    small = flat.resize((max(1, width // 16), max(1, height // 16)), Image.BOX)
    diff = ImageChops.difference(small, Image.new("RGB", small.size, BG)).convert("L")
    box = diff.point(lambda v: 255 if v > 12 else 0).getbbox()
    content = ([float(box[0] * 16), float(box[1] * 16),
                float(min(width, box[2] * 16)), float(min(height, box[3] * 16))]
               if box else [])

    if key == "end-of-the-line" and raw_locator is None:
        # New map: the site publishes no legacy locator yet. Its six SVGs share
        # one plan grid, calibrated in site_calibrate.py from actual world-space
        # spawn anchors. Convert raw SVG pixels -> app canvas before exposing
        # the canvas -> world affine expected by MapDefinition.
        pxa = json.loads((RESEARCH / "eftarkov" / "pxaffine.json").read_text(encoding="utf-8"))
        fitted = (pxa.get("maps", {}).get(key) or {}).get("*")
        if not fitted:
            raise RuntimeError(f"{key}: missing validated shared-grid calibration")
        fa, fb, fc = float(fitted["a"]), float(fitted["b"]), float(fitted["c"])
        fd, fe, ff = float(fitted["d"]), float(fitted["e"]), float(fitted["f"])
        det = fa * fe - fb * fd
        if abs(det) < 1e-12:
            raise RuntimeError(f"{key}: singular shared-grid calibration")
        # Manifest affine maps WORLD (x,z) -> app canvas (u,v), unlike pxaffine
        # which maps raw SVG pixel -> world. Invert and absorb raw->stage k.
        i00, i01, i10, i11 = fe / det, -fb / det, -fd / det, fa / det
        aff = [k * i00, k * i01, -k * (i00 * fc + i01 * ff),
               k * i10, k * i11, -k * (i10 * fc + i11 * ff)]
        correction_points, power, radius = [], None, None
        bounds = _bounds_linear(aff, width, height)
        source = "eftarkov.com site SVG artwork; shared-grid affine calibrated from world-space anchors"
    elif raw_locator is not None:
        fresh = geo.canvas_config(raw_locator, k)
        ax, az, bx, bz = _linear(fresh)
        ox, oy = float(raw_locator.get("originX", 0)) * k, float(raw_locator.get("originY", 0)) * k
        aff = [ax, az, ox, bx, bz, oy]
        correction_points = [
            {"x": float(p["x"]), "z": float(p["z"]),
             "dx": float(p.get("dx", 0)) * k, "dy": float(p.get("dy", 0)) * k}
            for p in raw_locator.get("correctionPoints", [])
        ]
        power = max(1.0, float(raw_locator.get("correctionPower") or 2)) if correction_points else None
        radius_raw = raw_locator.get("correctionRadius")
        radius = float(radius_raw) if isinstance(radius_raw, (int, float)) and radius_raw > 0 and correction_points else None
        stage = {**fresh, "correctionPoints": correction_points, "correctionPower": power}
        bounds = _bounds_site(stage, width, height)
        source = "eftarkov.com site SVG artwork; official legacy locator"
    else:
        if key != "terminal":
            raise RuntimeError(f"{key}: missing site locator and no documented migration")
        # Terminal is NOT calibrated by the site. Carry the previous whole-canvas
        # stretch forward: only the rounded normalized canvas width changes.
        prev = old_manifest.get(key)
        if not prev:
            raise RuntimeError("terminal needs previous manifest for provisional affine")
        rx, ry = width / float(prev["width"]), height / float(prev["height"])
        a, b, c, d, e, f = prev["affine"]
        aff = [a * rx, b * rx, c * rx, d * ry, e * ry, f * ry]
        correction_points, power, radius = [], None, None
        bounds = _bounds_linear(aff, width, height)
        source = "eftarkov.com site SVG artwork; TERMINAL AFFINE PROVISIONAL (site locator absent)"

    return {
        "key": key, "name": key, "nameZh": catalog.META[key][0], "subtitle": catalog.META[key][1],
        "description": catalog.META[key][5], "difficulty": catalog.META[key][2],
        "players": catalog.META[key][3], "raidMinutes": catalog.META[key][4],
        "image": f"{key}.jpg", "width": width, "height": height,
        "affine": aff, "correctionPoints": correction_points,
        "correctionPower": power, "correctionRadius": radius,
        "bounds": bounds, "content": content,
        "source": source,
    }


def main() -> None:
    OUT.mkdir(parents=True, exist_ok=True)
    SCRATCH.mkdir(parents=True, exist_ok=True)
    only = None
    if "--only" in sys.argv:
        i = sys.argv.index("--only")
        if i + 1 >= len(sys.argv):
            raise SystemExit("--only needs a comma-separated map list")
        only = {x.strip() for x in sys.argv[i + 1].split(",") if x.strip()}
        unknown = only - set(catalog.MAPS)
        if unknown:
            raise SystemExit(f"unknown map keys: {sorted(unknown)}")
    locator = json.loads(LOCATOR.read_text(encoding="utf-8"))["maps"]
    maps_path = OUT / "maps.json"
    prior = {}
    if maps_path.exists():
        prior = {x["key"]: x for x in json.loads(maps_path.read_text(encoding="utf-8")).get("maps", [])}
    # The manifest is small: --only always refreshes the named entries in place.
    jobs = [(key, locator.get(key), prior) for key in catalog.MAPS if only is None or key in only]
    with ThreadPoolExecutor(max_workers=WORKERS) as pool:
        fresh = list(pool.map(lambda j: build_map(*j), jobs))
    fresh_by_key = {e["key"]: e for e in fresh}
    # Keep the existing order, replacing refreshed entries by key; append only
    # genuinely new catalog maps. (Appending the whole catalog after preserved
    # prior entries duplicated every map on an --only rebuild.)
    ordered_keys = list(prior)
    ordered_keys += [k for k in catalog.MAPS if k not in ordered_keys]
    manifest = []
    for key in ordered_keys:
        entry = fresh_by_key.get(key) or prior.get(key)
        if entry is None:
            continue
        entry["order"] = len(manifest)
        manifest.append(entry)
    maps_path.write_text(json.dumps({"generatedAt": time.strftime("%Y-%m-%d"), "maps": manifest},
                                    ensure_ascii=False, indent=2), encoding="utf-8", newline="")
    print(f"wrote {maps_path} ({len(manifest)} maps)", flush=True)


if __name__ == "__main__":
    main()
