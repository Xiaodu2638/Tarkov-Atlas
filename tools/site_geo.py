#!/usr/bin/env python3
"""Pure Python reference port of eftarkov's legacy locator coordinates.

This is build/check math only. The application implements the same equations;
terminal has no official locator entry and is deliberately not invented here.
"""
from __future__ import annotations
import math


def _finite(v) -> bool:
    return isinstance(v, (int, float)) and not isinstance(v, bool) and math.isfinite(v)


def canvas_config(raw: dict, k: float) -> dict:
    """Convert raw game-unit linear coefficients to normalized 5600 canvas px."""
    c = dict(raw)
    c["originX"] = float(raw.get("originX", 0)) * k
    c["originY"] = float(raw.get("originY", 0)) * k
    ax = raw.get("xFromX") if _finite(raw.get("xFromX")) else raw.get("scaleX", 0)
    az = raw.get("xFromZ") if _finite(raw.get("xFromZ")) else 0
    bx = raw.get("yFromX") if _finite(raw.get("yFromX")) else 0
    bz = raw.get("yFromZ") if _finite(raw.get("yFromZ")) else raw.get("scaleZ", 0)
    c.update(xFromX=ax * k, xFromZ=az * k, yFromX=bx * k, yFromZ=bz * k)
    c["correctionPoints"] = [
        {**p, "dx": p.get("dx", 0) * k, "dy": p.get("dy", 0) * k}
        for p in raw.get("correctionPoints", [])
    ]
    return c


def correction(c: dict, gx: float, gz: float) -> tuple[float, float]:
    points = c.get("correctionPoints") or []
    if not points or not math.isfinite(gx) or not math.isfinite(gz):
        return 0.0, 0.0
    power = max(1.0, float(c.get("correctionPower") or 2))
    rraw = c.get("correctionRadius")
    radius = float(rraw) if _finite(rraw) and rraw > 0 else math.inf
    total = sx = sy = 0.0
    for p in points:
        px, pz = float(p.get("x", math.nan)), float(p.get("z", math.nan))
        dx, dy = float(p.get("dx") or 0), float(p.get("dy") or 0)
        if not all(math.isfinite(v) for v in (px, pz, dx, dy)):
            continue
        dist = math.hypot(gx - px, gz - pz)
        if dist < 0.05:
            return dx, dy
        if dist > radius:
            continue
        w = 1.0 / max(dist, 0.05) ** power
        total += w
        sx += dx * w
        sy += dy * w
    return (sx / total, sy / total) if total > 0 else (0.0, 0.0)


def world_to_map(c: dict, gx: float, gz: float) -> tuple[float, float] | None:
    if not math.isfinite(gx) or not math.isfinite(gz):
        return None
    ax = c["xFromX"] if _finite(c.get("xFromX")) else c.get("scaleX", 0)
    az = c["xFromZ"] if _finite(c.get("xFromZ")) else 0
    bx = c["yFromX"] if _finite(c.get("yFromX")) else 0
    bz = c["yFromZ"] if _finite(c.get("yFromZ")) else c.get("scaleZ", 0)
    cx, cy = correction(c, gx, gz)
    return (float(c.get("originX") or 0) + gx * ax + gz * az + cx,
            float(c.get("originY") or 0) + gx * bx + gz * bz + cy)


def map_to_world(c: dict, px: float, py: float) -> tuple[float, float] | None:
    if not math.isfinite(px) or not math.isfinite(py):
        return None
    ax = c["xFromX"] if _finite(c.get("xFromX")) else c.get("scaleX", 0)
    az = c.get("xFromZ") if _finite(c.get("xFromZ")) else 0
    bx = c["yFromX"] if _finite(c.get("yFromX")) else 0
    bz = c["yFromZ"] if _finite(c.get("yFromZ")) else c.get("scaleZ", 0)
    det = ax * bz - az * bx
    if not math.isfinite(det) or abs(det) < 1e-9:
        return None
    tx, ty = px - float(c.get("originX") or 0), py - float(c.get("originY") or 0)
    gx, gz = (bz * tx - az * ty) / det, (-bx * tx + ax * ty) / det
    if not c.get("correctionPoints"):
        return gx, gz
    h = 0.1
    for _ in range(8):
        base, sx, sz = world_to_map(c, gx, gz), world_to_map(c, gx + h, gz), world_to_map(c, gx, gz + h)
        if base is None or sx is None or sz is None:
            break
        ex, ey = base[0] - px, base[1] - py
        if math.hypot(ex, ey) < 0.01:
            break
        j11, j12 = (sx[0] - base[0]) / h, (sz[0] - base[0]) / h
        j21, j22 = (sx[1] - base[1]) / h, (sz[1] - base[1]) / h
        jdet = j11 * j22 - j12 * j21
        if not math.isfinite(jdet) or abs(jdet) < 1e-8:
            break
        dx, dz = (j22 * ex - j12 * ey) / jdet, (-j21 * ex + j11 * ey) / jdet
        gx -= dx
        gz -= dz
        if not math.isfinite(gx) or not math.isfinite(gz):
            return None
    return gx, gz


def matches_floor_zone(zone: dict, gx: float, gz: float, gy: float, floors: set[str]) -> bool:
    points = zone.get("points")
    if isinstance(points, list) and len(points) >= 3:
        eps = max(0.01, float(zone.get("boundaryEpsilon") or 0.35))
        inside = on = False
        j = len(points) - 1
        for i in range(len(points)):
            xi, zi = map(float, points[i][:2])
            xj, zj = map(float, points[j][:2])
            vx, vz = xi - xj, zi - zj
            wx, wz = gx - xj, gz - zj
            l2 = vx * vx + vz * vz
            t = max(0.0, min(1.0, (wx * vx + wz * vz) / l2 if l2 > 0 else 0.0))
            if math.hypot(gx - (xj + t * vx), gz - (zj + t * vz)) <= eps:
                on = True
                break
            crosses = ((zi > gz) != (zj > gz)) and gx < (xj - xi) * (gz - zi) / ((zj - zi) or 2.220446049250313e-16) + xi
            if crosses:
                inside = not inside
            j = i
        in_xz = on or inside
    else:
        in_xz = all(zone.get(k) is None or (gx >= float(zone[k]) if k.startswith("min") else gx <= float(zone[k])) for k in ("minX", "maxX"))
        in_xz = in_xz and all(zone.get(k) is None or (gz >= float(zone[k]) if k.startswith("min") else gz <= float(zone[k])) for k in ("minZ", "maxZ"))
    in_y = all(zone.get(k) is None or (gy >= float(zone[k]) if k.startswith("min") else gy <= float(zone[k])) for k in ("minY", "maxY"))
    plane = zone.get("planeY")
    if in_y and isinstance(plane, dict):
        expected = float(plane.get("x") or 0) * gx + float(plane.get("z") or 0) * gz + float(plane.get("c") or 0)
        in_y = math.isfinite(expected) and abs(gy - expected) <= max(0.0, float(plane.get("tolerance") or 1))
    return in_xz and in_y and str(zone.get("floor")) in floors


def floor_from_height(c: dict, gy: float, gx: float | None = None, gz: float | None = None,
                     floors: set[str] | None = None) -> str:
    """Legacy mode. When floors is supplied, unavailable zone targets are skipped."""
    order = sorted(floors or {"1"}, key=lambda s: int(s))
    floors = set(order)
    if gx is not None and gz is not None and math.isfinite(gx) and math.isfinite(gz) and math.isfinite(gy):
        for z in c.get("floorPriorityZones", []):
            if matches_floor_zone(z, gx, gz, gy, floors):
                return str(z["floor"])
        samples = c.get("floorSamples") or []
        radius = float(c.get("floorSampleRadius") or 0)
        yr = c.get("floorSampleYRadius")
        yr = float(yr) if _finite(yr) else math.inf
        if samples and radius > 0:
            best = None
            best_score = math.inf
            for s in samples:
                dx, dz, dy = gx - float(s["x"]), gz - float(s["z"]), abs(gy - float(s.get("y", 0)))
                horizontal = math.hypot(dx, dz)
                if horizontal > radius or dy > yr or str(s.get("floor")) not in floors:
                    continue
                score = horizontal + dy * 5
                if score < best_score:
                    best, best_score = s, score
            if best is not None:
                return str(best["floor"])
        for z in c.get("floorZones", []):
            if matches_floor_zone(z, gx, gz, gy, floors):
                return str(z["floor"])
    for b in c.get("floorBands", []):
        # The application normalises a missing top band as unbounded so its
        # last declared floor is reachable (upstream JS Number(null) is 0).
        hi = b.get("maxY")
        if (hi is None or gy <= float(hi)) and str(b["floor"]) in floors:
            return str(b["floor"])
    fallback = str(c.get("fallbackFloor") or c.get("floor") or "1")
    return fallback if fallback in floors else order[0]
