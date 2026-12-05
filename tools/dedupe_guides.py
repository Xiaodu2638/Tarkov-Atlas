#!/usr/bin/env python3
"""Collapse duplicate task-guide pictures into a content-addressed store.

Why this exists
---------------
The site serves one upload to several task pages. A seasonal task ships as three
records (PVP / PVE / 赛季) that carry identical pictures, and one activity batch
had the same 9 uploads attached to 9 tasks. `fetch_guides` writes per task id, so
the same bytes landed on disk up to nine times: 1702 files holding 1551 unique
images (18.7 MB redundant), and the release zip carried every copy.

Hard links do NOT solve the release size: Compress-Archive expands them back into
full files. So the pictures move into a content store

    Assets/guides/_blobs/<sha1>.webp        one file per unique image
    Assets/guides/index.json               "<taskId>/<page>" -> "<sha1>.webp"

and the per-task folders are removed. LocalGuideService reads index.json; a
package built before this change (folders, no index) still works through its
directory-scan fallback, so the reader degrades instead of breaking.

Idempotent: running twice is a no-op, and a partially deduped tree is finished.
"""
from __future__ import annotations

import hashlib
import json
import shutil
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
GUIDES = ROOT / "TarkovAtlas" / "Assets" / "guides"
BLOBS = GUIDES / "_blobs"
INDEX = GUIDES / "index.json"
# Site snapshot: the authority for how many pictures each task's gallery has.
# Page numbers are positions in that list, so anything past its end is stale.
SITE_TASKS = ROOT / "research" / "eftarkov" / "tasks.json"


def log(msg: str) -> None:
    print(f"[dedupe_guides] {msg}", flush=True)


def sha1_of(path: Path) -> str:
    h = hashlib.sha1()
    with path.open("rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()


def load_index() -> dict[str, str]:
    if not INDEX.is_file():
        return {}
    try:
        data = json.loads(INDEX.read_text(encoding="utf-8"))
        return {k: v for k, v in (data.get("pages") or {}).items() if isinstance(v, str)}
    except Exception as exc:  # a corrupt index is rebuilt from the folders below
        log(f"index.json 无法解析（{exc}），按现有目录重建")
        return {}


def site_gallery_sizes() -> dict[str, int]:
    """task id -> current gallery length, for tasks the site still lists.

    Empty when the snapshot is missing; a task whose gallery is gone is left
    alone (its pictures are still usable, they just cannot be mapped to cards).
    """
    if not SITE_TASKS.is_file():
        return {}
    try:
        data = json.loads(SITE_TASKS.read_text(encoding="utf-8"))
    except Exception as exc:
        log(f"tasks.json 无法解析（{exc}），跳过按站点图集裁剪")
        return {}
    sizes: dict[str, int] = {}
    for task in data.get("tasks") or []:
        images = task.get("guideImages")
        if isinstance(images, list) and images and isinstance(task.get("id"), str):
            sizes[task["id"]] = len(images)
    return sizes


def main() -> int:
    if not GUIDES.is_dir():
        log(f"缺少 {GUIDES}")
        return 1

    pages = load_index()
    # Folders still present mean the tree is pre-dedupe (or a fresh download).
    # Their files win: they are what the current snapshot actually references.
    moved = 0
    for folder in sorted(p for p in GUIDES.glob("*") if p.is_dir() and p.name != "_blobs"):
        quest = folder.name
        for f in sorted(folder.glob("*.webp"), key=lambda p: int(p.stem) if p.stem.isdigit() else 0):
            digest = sha1_of(f)
            target = BLOBS / f"{digest}.webp"
            BLOBS.mkdir(parents=True, exist_ok=True)
            if not target.exists():
                shutil.move(str(f), target)
                moved += 1
            else:
                f.unlink()
            pages[f"{quest}/{f.stem}"] = target.name
        try:
            folder.rmdir()
        except OSError:
            log(f"目录非空，保留: {quest}")

    # A gallery that shrank (or was replaced) leaves pages past its end in the
    # index. They are not "extra pictures": page N means the site's Nth picture,
    # and a tail that no longer exists there is what silently disables the
    # per-location mapping downstream, so drop it here where the index is
    # written.
    trimmed = 0
    for quest, size in site_gallery_sizes().items():
        for key in [k for k in pages if k.startswith(quest + "/")]:
            page = key.split("/", 1)[1]
            if not page.isdigit() or int(page) >= size:
                del pages[key]
                trimmed += 1
    if trimmed:
        log(f"按站点图集回收 {trimmed} 个越界页")

    if not pages:
        log("没有任何攻略图，跳过")
        return 1

    referenced = set(pages.values())
    orphans = [b for b in BLOBS.glob("*.webp") if b.name not in referenced]
    orphan_bytes = sum(b.stat().st_size for b in orphans)
    for b in orphans:
        b.unlink()

    INDEX.write_text(
        json.dumps({"pages": dict(sorted(pages.items()))}, ensure_ascii=False, indent=0,
                   separators=(",", ":")),
        encoding="utf-8", newline="\n")

    total = sum((BLOBS / v).stat().st_size for v in referenced)
    log(f"{len(pages)} 页 -> {len(referenced)} 份唯一内容，"
        f"{total / 1048576:.1f} MB（移动 {moved} 个文件，清掉 {len(orphans)} 个孤立块"
        f" {orphan_bytes / 1048576:.1f} MB）")
    return 0


if __name__ == "__main__":
    sys.exit(main())
