# -*- coding: utf-8 -*-
r"""生成 GitHub Pages 落地页用的演示素材（docs/demo/）。

页面里的「真实海关」交互地图不是手绘示意图：底图裁自随包地图，
标记全部来自 TarkovAtlas/Assets/maps/mapdata.json 与 hazards.json。

用法（数据刷新后重跑即可）：
    python tools/build_pages.py

产物：
    docs/demo/customs.webp       压缩后的海关底图（2200px 宽）
    docs/demo/customs-data.js    图层数据（window.ATLAS_DEMO），file:// 也能直接打开
    docs/demo/thumbs/*.webp      14 张地图的缩略图（网页地图目录用）
    docs/*.webp                  四张界面截图的网页用压缩版
"""
from __future__ import annotations

import json
import pathlib
import sys

ROOT = pathlib.Path(__file__).resolve().parents[1]
for cand in (ROOT / "tools" / "pyext", ROOT / "tools" / "pylibs"):
    if cand.is_dir():
        sys.path.insert(0, str(cand))
from PIL import Image, ImageOps  # noqa: E402

ASSETS = ROOT / "TarkovAtlas" / "Assets"
out_dir = ROOT / "docs" / "demo"
MAP_KEY = "customs"


def project(affine: list[float], x: float, z: float) -> tuple[float, float]:
    return (
        affine[0] * x + affine[1] * z + affine[2],
        affine[3] * x + affine[4] * z + affine[5],
    )


def px(affine: list[float], point: dict) -> list[float]:
    x, y = project(affine, point["x"], point["z"])
    return [round(x, 1), round(y, 1)]


def main() -> None:
    out_dir.mkdir(parents=True, exist_ok=True)
    maps = json.loads((ASSETS / "maps" / "mapdata.json").read_text(encoding="utf-8"))
    m = next(x for x in maps["maps"] if x["key"] == MAP_KEY)
    hazards = json.loads((ASSETS / "maps" / "hazards.json").read_text(encoding="utf-8"))
    affine = m["affine"]
    width, height = int(m["width"]), int(m["height"])

    # ---- 压缩底图：页面不需要 5600px 原图，2200px 宽足够清晰 ----
    src = ASSETS / "maps" / f"{MAP_KEY}.jpg"
    im = Image.open(src).convert("RGB")
    target_w = 2200
    target_h = round(im.height * target_w / im.width)
    if im.width != target_w:
        im = im.resize((target_w, target_h), Image.LANCZOS)
    webp = out_dir / f"{MAP_KEY}.webp"
    im.save(webp, "WEBP", quality=82, method=6)

    # ---- 弹药/数据：像素坐标（底图原始像素空间），页面按百分比定位 ----
    data = {
        "map": {"key": MAP_KEY, "name": m["name"], "nameEn": m["nameEn"],
                "width": width, "height": height, "raidMinutes": m.get("raidMinutes")},
        "extracts": [
            {"n": e.get("name", ""), "f": e.get("faction", "shared"), **dict(zip(("x", "y"), px(affine, e)))}
            for e in m.get("extracts", [])
        ],
        "bosses": [
            {"n": b.get("name", ""), "c": b.get("chance"),
             "p": [px(affine, pt) for pt in b.get("points", [])]}
            for b in m.get("bosses", [])
        ],
        "hazards": [
            {"t": h.get("type", "hazard"),
             "p": [px(affine, pt) for pt in h.get("points", [])]}
            for h in hazards.get(MAP_KEY, [])
        ],
        "loot": [px(affine, o) for o in m.get("loot", [])],
        "caches": [px(affine, o) for o in m.get("caches", [])],
        "source": "TarkovAtlas/Assets/maps/mapdata.json + hazards.json",
    }
    js = out_dir / f"{MAP_KEY}-data.js"
    js.write_text(
        "// 由 tools/build_pages.py 生成；数据来源见 source 字段。\n"
        "window.ATLAS_DEMO = " + json.dumps(data, ensure_ascii=False, separators=(",", ":")) + ";\n",
        encoding="utf-8",
    )
    print(f"{webp.relative_to(ROOT)}  {webp.stat().st_size // 1024} KB  ({target_w}x{target_h})")
    print(f"{js.relative_to(ROOT)}  {js.stat().st_size // 1024} KB  "
          f"extracts={len(data['extracts'])} bosses={sum(len(b['p']) for b in data['bosses'])} "
          f"hazards={len(data['hazards'])} loot={len(data['loot'])} caches={len(data['caches'])}")

    # ---- 地图缩略图：完整塞进 560x350 的深色画板，不裁掉南北两端 ----
    thumb_dir = out_dir / "thumbs"
    thumb_dir.mkdir(parents=True, exist_ok=True)
    for mm in maps["maps"]:
        key = mm["key"]
        src = ASSETS / "maps" / f"{key}.jpg"
        if not src.is_file():
            print(f"  skip thumbnail for {key}: missing {src.name}")
            continue
        tile = Image.open(src).convert("RGB")
        tile = ImageOps.contain(tile, (540, 330), Image.LANCZOS)
        canvas = Image.new("RGB", (560, 350), (12, 16, 13))
        canvas.paste(tile, ((560 - tile.width) // 2, (350 - tile.height) // 2))
        canvas.save(thumb_dir / f"{key}.webp", "WEBP", quality=74, method=6)
    print(f"thumbs: {len(list(thumb_dir.glob('*.webp')))} files")

    # ---- 界面截图压缩版（PNG 仍是 README / 重拍工具的原件）----
    for name in ("main", "quests", "settings", "overlay"):
        src = ROOT / "docs" / f"{name}.png"
        if src.is_file():
            shot = Image.open(src).convert("RGB")
            shot.save(ROOT / "docs" / f"{name}.webp", "WEBP", quality=84, method=6)
            print(f"shot: docs/{name}.webp  {(ROOT / 'docs' / f'{name}.webp').stat().st_size // 1024} KB")
            if name == "overlay":
                # 社交预览图 1200x630
                _social_card(shot)

    # 方形悬浮窗（demo 里跟圆形并排展示）：由 capture_docs.py 单独拍，这里只转一份 webp
    sq_src = out_dir / "overlay-square.png"
    if sq_src.is_file():
        Image.open(sq_src).convert("RGB").save(out_dir / "overlay-square.webp", "WEBP", quality=84, method=6)
        print("shot: docs/demo/overlay-square.webp")


def _font(candidates: list[str], size: int):
    from PIL import ImageFont
    for name in candidates:
        path = pathlib.Path("C:/Windows/Fonts") / name
        if path.is_file():
            try:
                return ImageFont.truetype(str(path), size)
            except OSError:
                pass
    return ImageFont.load_default()


def _social_card(main_shot) -> None:
    """og.jpg：纸色底 + 标题 + 主界面截图，1200x630。"""
    from PIL import ImageDraw
    W, H = 1200, 630
    paper, ink, signal, muted = (243, 239, 227), (20, 28, 23), (190, 59, 27), (93, 106, 95)
    card = Image.new("RGB", (W, H), paper)
    d = ImageDraw.Draw(card)
    # 边框
    d.rectangle([24, 24, W - 25, H - 25], outline=ink, width=2)
    # 品牌行
    d.rectangle([52, 54, 64, 66], fill=signal)
    d.text((78, 52), "TARKOV ATLAS", font=_font(["bahnschrift.ttf", "segoeuib.ttf"], 20), fill=ink)
    d.text((292, 55), "离线战术地图 · 任务助手", font=_font(["msyh.ttc"], 16), fill=muted)
    # 标题
    f_big = _font(["msyhbd.ttc", "msyh.ttc"], 52)
    d.text((52, 104), "地图铺在副屏，", font=f_big, fill=ink)
    d.text((52, 176), "注意力留给枪线。", font=f_big, fill=signal)
    # 副标题行
    d.text((54, 268), "截一张图，坐标与朝向自动落在地图上。", font=_font(["msyh.ttc"], 20), fill=(57, 71, 62))
    # 数据行
    stats = [("14", "张底图"), ("66", "个层条目"), ("559", "条任务"), ("1540", "张攻略图")]
    x = 54
    for num, label in stats:
        d.text((x, 344), num, font=_font(["bahnschrift.ttf"], 44), fill=ink)
        nw = d.textlength(num, font=_font(["bahnschrift.ttf"], 44))
        d.text((x + nw + 8, 366), label, font=_font(["msyh.ttc"], 15), fill=muted)
        x += max(nw + 100, 150)
    d.text((54, 442), "NativeAOT · Windows x64 · 免装 .NET · 运行时零联网", font=_font(["msyh.ttc"], 17), fill=(57, 71, 62))
    d.text((54, 538), "github.com/Xiaodu2638/Tarkov-Atlas", font=_font(["bahnschrift.ttf"], 20), fill=ink)
    d.text((52, 570), "玩家社区非官方工具 · 禁止用于作弊", font=_font(["msyh.ttc"], 13), fill=muted)
    # 右侧截图
    shot = ImageOps.contain(main_shot, (640, 420), Image.LANCZOS)
    sx, sy = W - 44 - shot.width, (H - shot.height) // 2
    d.rectangle([sx + 10, sy + 10, sx + shot.width + 10, sy + shot.height + 10], fill=(20, 28, 23))
    card.paste(shot, (sx, sy))
    d.rectangle([sx - 1, sy - 1, sx + shot.width, sy + shot.height], outline=ink, width=2)
    card.save(ROOT / "docs" / "og.jpg", "JPEG", quality=88, optimize=True)
    print("card: docs/og.jpg")


if __name__ == "__main__":
    main()
