#!/usr/bin/env python3
"""Build Assets/task-tracker.json offline from eftarkov task pages + task-tree."""
from __future__ import annotations

import json
import sys
from collections import Counter
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
EF = ROOT / "research" / "eftarkov"
ASSETS = ROOT / "TarkovAtlas" / "Assets"
TIERS = ("ll1", "ll2", "ll3", "ll4", "core", "unknown")


def die(msg: str) -> None:
    print(f"[tracker] !! {msg}", file=sys.stderr)
    raise SystemExit(1)


def load(name: str) -> dict:
    p = EF / name
    if not p.is_file():
        die(f"缺少 {p}")
    return json.loads(p.read_text(encoding="utf-8"))


def main() -> int:
    pages = load("tasks.json")
    tree = load("task-tree.json")
    if not (ASSETS / "quests.json").is_file():
        die("缺少 quests.json：先跑 build_data.py")
    quests = json.loads((ASSETS / "quests.json").read_text(encoding="utf-8"))["quests"]
    roster = {q["id"] for q in quests}
    page_by_id = {t["id"]: t for t in pages.get("tasks", []) if t.get("id") in roster}
    tree_by_id = {t["id"]: t for t in tree.get("tasks", []) if t.get("id") in roster}
    if not page_by_id:
        die("任务快照与 quests.json 没有交集，无法生成看板")

    out: dict[str, dict] = {}
    sources = Counter()
    for tid in sorted(page_by_id):
        rec = page_by_id[tid]
        trec = tree_by_id.get(tid) or {}
        page_tier = rec.get("tier") or ""
        tree_tier = trec.get("tier") or ""
        if page_tier in TIERS[:-1]:
            tier = page_tier
            sources["page"] += 1
        elif tree_tier in TIERS[:-1]:
            tier = tree_tier
            sources["tree"] += 1
        else:
            tier = "unknown"
            sources["unknown"] += 1

        faction = ""
        for value in (rec.get("faction"), trec.get("faction")):
            if value in ("bear", "usec"):
                faction = value
                break

        groups = []
        seen_groups = set()
        for g in rec.get("prereqGroups") or []:
            kind = g.get("kind") if isinstance(g, dict) else None
            if kind not in ("complete", "accept"):
                continue
            ids = []
            for pid in g.get("tasks") or []:
                if pid in roster and pid != tid and pid not in ids:
                    ids.append(pid)
            if not ids:
                continue
            try:
                need = int(g.get("need") or len(ids))
            except (TypeError, ValueError):
                need = len(ids)
            need = max(1, min(need, len(ids)))
            key = (kind, need, tuple(ids))
            if key in seen_groups:
                continue
            seen_groups.add(key)
            groups.append({"kind": kind, "need": need, "tasks": ids})
        out[tid] = {"tier": tier, "faction": faction, "prerequisites": groups}

    counts = Counter(v["tier"] for v in out.values())
    total = len(out)
    print(f"[tracker] roster={total}  " + "  ".join(f"{t}={counts.get(t, 0)}" for t in TIERS))
    print(f"[tracker] tier 来源：页面徽章 {sources['page']} / 树分区兜底 {sources['tree']} / unknown {sources['unknown']}")
    missing_tree = [tid for tid in out if tid not in tree_by_id]
    print(f"[tracker] 树中未找到的当前任务 {len(missing_tree)}；含前置组 {sum(1 for v in out.values() if v['prerequisites'])}")
    if not out or counts["unknown"] == total:
        die("tier 全为空，检查任务页徽章和任务树分区解析")
    if counts["unknown"] / total > 0.20:
        die(f"unknown tier 占比 {counts['unknown'] / total:.1%} 超过 20%，上游可能改版")

    db = {
        "generatedAt": max(str(pages.get("generatedAt") or ""), str(tree.get("generatedAt") or "")) or __import__("datetime").date.today().isoformat(),
        "source": "eftarkov.com task pages + task-tree",
        "tasks": out,
    }
    (ASSETS / "task-tracker.json").write_text(
        json.dumps(db, ensure_ascii=False, indent=1) + "\n", encoding="utf-8", newline="\n")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
