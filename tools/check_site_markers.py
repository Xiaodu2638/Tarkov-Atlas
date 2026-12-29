#!/usr/bin/env python3
"""Offline integrity gate for the real eftarkov category/marker/photo bundle."""
import json, math, sys
from pathlib import Path
from collections import Counter

ROOT = Path(__file__).resolve().parent.parent
sys.path.insert(0, str(ROOT / 'tools' / 'pyext')); sys.path.insert(0, str(ROOT / 'tools' / 'pylibs'))
from PIL import Image
ASSETS = ROOT / 'TarkovAtlas' / 'Assets'
SIDE = ASSETS / 'maps' / 'site-markers.json'
MAPDATA = ASSETS / 'maps' / 'mapdata.json'
SITE_SNAP = ROOT / 'research' / 'eftarkov' / 'mapmarkers.json'
ICONS = ASSETS / 'mapicons'
PHOTOS = ASSETS / 'sitemedia'
ALLOWED_PHOTO_ROOTS = {'撤离点', '钥匙刷新点', '任务相关', '剧情相关'}

def main():
    errors = []
    def check(ok, msg):
        if not ok: errors.append(msg)
    data = json.loads(SIDE.read_text(encoding='utf-8'))
    maps = json.loads(MAPDATA.read_text(encoding='utf-8'))
    quests = json.loads((ASSETS / 'quests.json').read_text(encoding='utf-8'))['quests']
    quest_ids = {q['id'] for q in quests}
    trader_slug = {str(t.get('id') or ''): str(t.get('slug') or '')
                   for t in maps.get('traders', [])}
    quest_trader = {str(q['id']): trader_slug.get(str(q.get('trader') or ''), '')
                    for q in quests}
    # The BOSS categories that have one identifiable boss portrait. Terminal's
    # generic "BOSS" area is a random pool and intentionally stays generic.
    import build_site_markers
    boss_portraits = build_site_markers.BOSS_PORTRAITS
    boss_pngs = {p.stem for p in (ASSETS / 'bosses').glob('*.png')}
    trader_pngs = {p.stem for p in (ASSETS / 'traders').glob('*.png')}
    # Anchor derived counts to the freshly fetched site snapshot instead of a
    # monthly-maintained magic number. Upstream may legitimately add, retire or
    # rename extract/transit pins (2026-12 added the End of the Line links);
    # dropping one while building the app bundle is still a hard failure.
    raw_site = json.loads(SITE_SNAP.read_text(encoding='utf-8'))
    raw_by_id = {str(m['id']): m for raw in raw_site.values() for m in raw.get('markers', [])}
    raw_exit_names = raw_labels = raw_boss_portraits = 0
    for raw in raw_site.values():
        for m in raw.get('markers', []):
            parts = str(m.get('category_path') or '').split(' - ')
            if any('玩偶' in p or '通行证文件' in p for p in parts):
                continue
            if parts[0] == '撤离点':
                raw_exit_names += 1
            if str(m.get('marker_type') or 'point') == 'label':
                raw_labels += 1
            if len(parts) > 1 and parts[0] == '出生点' and parts[1] in boss_portraits:
                raw_boss_portraits += 1
    check(data.get('version') == 3, 'manifest version != 3')
    site_maps = data.get('maps', {})
    keys = list(site_maps)
    check(len(keys) == 14, f'expected 14 maps, got {len(keys)}')
    icon_refs, photo_refs = set(), set()
    total_rows = total_markers = total_areas = total_attached = total_photos_refs = total_task_markers = total_labels = 0
    total_task_portraits = total_boss_portraits = total_exit_names = total_task_names = 0
    mode_totals = {m: Counter() for m in ('pvp', 'pve', 'season')}
    mode_exits = {m: 0 for m in ('pvp', 'pve', 'season')}
    mode_exit_pmc = {m: 0 for m in ('pvp', 'pve', 'season')}
    all_modes = {'pvp', 'pve', 'season'}
    mode_markers = Counter()
    for key, sm in site_maps.items():
        md = next((x for x in maps.get('maps', []) if x.get('key') == key), None)
        check(md is not None, f'{key}: not in mapdata')
        if md:
            check(isinstance(sm['mapId'], str) and sm['mapId'] != '', f'{key}: missing mapId')
            check((sm['width'], sm['height']) == (md.get('width'), md.get('height')), f'{key}: size differs from mapdata')
        w, h = sm['width'], sm['height']
        check(w > 0 and h > 0, f'{key}: bad map size')
        cats = sm['categories']; byid = {}
        for i, c in enumerate(cats):
            cid = c['id']
            check(cid and cid not in byid, f'{key}: bad/duplicate category id {cid!r}')
            byid[cid] = c
            check(c['name'].strip() != '', f'{key}/{cid}: empty name')
            check('玩偶' not in c['name'] and '通行证文件' not in c['name'], f'{key}/{cid}: opted-out category visible: {c["name"]}')
            if c['parentId'] is not None:
                check(c['parentId'] in byid and cats.index(byid[c['parentId']]) < i, f'{key}/{cid}: bad parent order')
                check(c['depth'] == byid[c['parentId']]['depth'] + 1, f'{key}/{cid}: bad depth')
            else:
                check(c['depth'] == 0, f'{key}/{cid}: root depth != 0')
            icon_refs.add(c['icon'])
        # category order is a depth-first preorder: descendants stay under one root
        last_root = None
        for c in cats:
            if c['parentId'] is None: last_root = c['id']
            else:
                cur = c
                while cur['parentId'] is not None: cur = byid[cur['parentId']]
                check(cur['id'] == last_root, f'{key}/{c["id"]}: non-contiguous category tree')
        # static whole-map counts
        kids = Counter(c['parentId'] for c in cats if c['parentId'] is not None)
        mcount = Counter(m['categoryId'] for m in sm['markers'])
        check(sum(mcount.values()) == len(sm['markers']), f'{key}: marker count mismatch')
        for c in reversed(cats):
            own = mcount[c['id']]
            check(c['ownCount'] == own, f'{key}/{c["id"]}: ownCount {c["ownCount"]} != {own}')
            if c['id'] in kids: check(own == 0, f'{key}/{c["id"]}: non-leaf owns markers')
            else: check(c['ownCount'] == c['count'] and c['count'] > 0, f'{key}/{c["id"]}: leaf count mismatch')
            check(isinstance(c['nativeIcon'], bool) and (not c['nativeIcon'] or c['icon'] != ''), f'{key}/{c["id"]}: nativeIcon/icon mismatch')
        # compute totals separately so sibling order cannot affect counts
        def total(cid): return mcount[cid] + sum(total(k) for k in byid if byid[k]['parentId'] == cid)
        for c in cats: check(c['count'] == total(c['id']), f'{key}/{c["id"]}: count != subtree total')
        # markers
        mids = set(); path_ok = True
        for m in sm['markers']:
            mid = m['id']; check(mid and mid not in mids, f'{key}: duplicate marker id {mid!r}'); mids.add(mid)
            c = byid.get(m['categoryId']); check(c is not None, f'{key}/{mid}: missing category')
            if not c: continue
            expected = []; cur = c
            while cur is not None: expected.append(cur['name']); cur = byid.get(cur['parentId'])
            check(m['categoryPath'] == ' - '.join(reversed(expected)), f'{key}/{mid}: bad path {m["categoryPath"]!r} expected {expected}')
            check(m['type'] in ('point','area','label'), f'{key}/{mid}: bad type')
            is_task_root = (m['categoryPath'].split(' - ', 1)[0] == '任务相关')
            if m.get('taskId') is not None:
                check(isinstance(m['taskId'], str) and m['taskId'] in quest_ids, f'{key}/{mid}: unknown taskId {m["taskId"]!r}')
                total_task_markers += 1
                want = quest_trader.get(str(m['taskId']), '')
                check(want in trader_pngs, f'{key}/{mid}: task {m["taskId"]} has no trader portrait')
                check(m.get('trader') == want,
                      f'{key}/{mid}: task portrait {m.get("trader")!r} != giver {want!r}')
                if m.get('trader') in trader_pngs:
                    total_task_portraits += 1
                qname = next((str(q.get('name') or '') for q in quests if q['id'] == m['taskId']), '')
                check(qname.strip() != '' and m.get('taskName') == qname,
                      f'{key}/{mid}: task name {m.get("taskName")!r} != quest database {qname!r}')
                if qname.strip() and m.get('taskName') == qname:
                    total_task_names += 1
            if is_task_root:
                check(m.get('taskId') in quest_ids, f'{key}/{mid}: task marker lacks a real taskId')
            spawn_parts = m['categoryPath'].split(' - ')
            spawn_boss = spawn_parts[0] == '出生点' and len(spawn_parts) > 1
            if spawn_boss and spawn_parts[1] in boss_portraits:
                want = boss_portraits[spawn_parts[1]]
                check(want in boss_pngs, f'{key}/{mid}: boss portrait file missing {want}')
                check(m.get('boss') == want,
                      f'{key}/{mid}: boss portrait {m.get("boss")!r} != {want!r} ({m["categoryPath"]})')
                if m.get('boss') in boss_pngs:
                    total_boss_portraits += 1
            else:
                check(not m.get('boss'),
                      f'{key}/{mid}: unexpected boss portrait on {m["categoryPath"]}')
            if m['categoryPath'].startswith('撤离点'):
                check(str(m.get('title') or '').strip() != '',
                      f'{key}/{mid}: extract/transit name is empty')
                total_exit_names += 1
            if m.get('icon'): icon_refs.add(m['icon'])
            # Game-mode tagging: every pin lists its modes and the bundle's
            # list must equal the merged site snapshot's. PVP S reads "season".
            modes = m.get('modes')
            check(isinstance(modes, list) and len(modes) == len(set(modes)) and modes
                  and all(x in all_modes for x in modes), f'{key}/{mid}: bad modes {modes!r}')
            if isinstance(modes, list):
                for x in modes: mode_totals[x][mid] += 1
                raw_modes = raw_by_id.get(str(mid), {}).get('modes')
                check(raw_modes is None or list(modes) == list(raw_modes),
                      f'{key}/{mid}: modes {modes!r} != snapshot {raw_modes!r}')
                if m['categoryPath'].startswith('撤离点'):
                    for x in modes: mode_exits[x] += 1
                    if m['categoryPath'].startswith('撤离点 - PMC'):
                        for x in modes: mode_exit_pmc[x] += 1
                mode_markers[tuple(modes)] += 1
            if m.get('photos'):
                check(m['type'] in ('point','area'), f'{key}/{mid}: label has photos')
                root = c
                while root['parentId'] is not None: root = byid[root['parentId']]
                check(root['name'] in ALLOWED_PHOTO_ROOTS, f'{key}/{mid}: photos outside four roots ({m["categoryPath"]})')
                check(len(set(m['photos'])) == len(m['photos']), f'{key}/{mid}: duplicate photos')
                for p in m['photos']:
                    check('/' not in p and '\\' not in p and p.lower().endswith('.webp'), f'{key}/{mid}: unsafe photo {p!r}')
                photo_refs.update(m['photos']); total_photos_refs += len(m['photos'])
            if m['type'] == 'label':
                check('area' not in m, f'{key}/{mid}: label has area')
                check(str(m.get('title') or '').strip() != '', f'{key}/{mid}: label has no title')
                check(m['px'] > 0 and m['py'] > 0, f'{key}/{mid}: label has no anchor')
                total_labels += 1
            check(all(isinstance(m.get(k),(int,float)) and math.isfinite(m[k]) for k in ('px','py')), f'{key}/{mid}: missing px/py')
            check(0 <= m['px'] <= w and 0 <= m['py'] <= h, f'{key}/{mid}: px/py out of bounds')
            if m['type'] == 'area':
                pts = m.get('area', []); total_areas += 1
                check(len(pts) >= 3, f'{key}/{mid}: area fewer than 3 points')
                for p in pts: check(len(p) == 2 and all(isinstance(v,(int,float)) and math.isfinite(v) for v in p) and -0.01 <= p[0] <= w + 0.01 and -0.01 <= p[1] <= h + 0.01, f'{key}/{mid}: area point outside {w}x{h}: {p!r}')
            for a in m.get('attached', []) or []:
                total_attached += 1; pts = a.get('area', [])
                check(len(pts) >= 3, f'{key}/{mid}/{a.get("id")}: attached fewer than 3 points')
                for p in pts: check(len(p) == 2 and all(isinstance(v,(int,float)) and math.isfinite(v) for v in p) and -0.01 <= p[0] <= w + 0.01 and -0.01 <= p[1] <= h + 0.01, f'{key}/{mid}/{a.get("id")}: attached point outside {w}x{h}: {p!r}')
                check(a.get('floor') is not None, f'{key}/{mid}: attached missing floor')
        total_rows += len(cats); total_markers += len(sm['markers'])
        print(f'  {key:18s} rows {len(cats):2d} markers {len(sm["markers"]):3d} areas {sum(m["type"]=="area" for m in sm["markers"]):3d} attached {sum(len(m.get("attached",[]) or []) for m in sm["markers"]):3d} photos {len({p for m in sm["markers"] for p in m.get("photos",[]) or []}):3d}')
    icon_refs.discard('')
    packaged_icons = {p.name for p in ICONS.iterdir() if p.is_file() and p.suffix.lower() in ('.png','.webp','.jpg','.jpeg','.gif')}
    check(icon_refs == packaged_icons, f'icon set mismatch: missing={sorted(icon_refs-packaged_icons)} orphan={sorted(packaged_icons-icon_refs)}')
    for name in sorted(icon_refs):
        p = ICONS / name; check(p.exists(), f'missing icon {name}')
        if p.exists():
            try:
                with Image.open(p) as im: im.load(); check(im.width > 0 and im.height > 0, f'empty icon {name}')
            except Exception as e: errors.append(f'icon decode {name}: {e}')
    packaged_photos = {p.name for p in PHOTOS.iterdir() if p.is_file() and p.suffix.lower() == '.webp'}
    check(packaged_photos == photo_refs, f'photo set mismatch: missing={len(photo_refs-packaged_photos)} orphan={len(packaged_photos-photo_refs)}')
    total_out = 0; maxw = maxh = 0
    for name in sorted(photo_refs):
        p = PHOTOS / name
        if not p.exists(): continue
        try:
            with Image.open(p) as im:
                check(im.format == 'WEBP', f'photo {name}: not WEBP ({im.format})'); im.load()
                check(max(im.size) <= 1280, f'photo {name}: >1280 ({im.size})'); check(im.width >= 32 and im.height >= 32, f'photo {name}: too small {im.size}')
                check(im.mode in ('RGB','RGBA'), f'photo {name}: unexpected mode {im.mode}')
                maxw = max(maxw, im.width); maxh = max(maxh, im.height); total_out += p.stat().st_size
        except Exception as e: errors.append(f'photo decode {name}: {e}')
    print(f'maps {len(keys)} | rows {total_rows} | markers {total_markers} | areas {total_areas} | attached {total_attached}')
    print(f'task-owned markers {total_task_markers} (hidden until their task is checked)')
    print(f'task trader portraits {total_task_portraits} | boss portraits {total_boss_portraits} | extract/transit names {total_exit_names}')
    print(f'task name captions {total_task_names}')
    print('per-mode bundled markers:', {m: sum(1 for _ in mode_totals[m]) for m in ('pvp','pve','season')})
    print('per-mode bundle extract counts:', mode_exits,
          'pmc:', mode_exit_pmc)
    check(mode_markers.get(('season',), 0) >= 28, f'expected season-only pins, got {mode_markers.get(("season",), 0)}')
    check(any(len(k) == 3 for k in mode_markers), 'expected all-mode pins')
    check(all(mode_exits[m] > 0 for m in ('pvp','pve','season')), 'every mode needs extracts')
    # Regression anchors for the reported bug: the season server uses its own
    # extract set, PVP/PVE keep the legacy one. Both sets now coexist in the
    # merged bundle and are selected at runtime by `modes`.
    customs = site_maps.get('customs', {}).get('markers', [])
    def has_exit(title, mode, path='撤离点'):
        # Compare within one extract faction: SCAV exits with the same name
        # stay available in every mode even when the PMC pin is season-only.
        return any(m['categoryPath'].startswith(path) and m['title'] == title and mode in m.get('modes', [])
                   for m in customs)
    for title in ('UN 宿舍载具撤离点（150欧元）', 'ZB-1011（开局15分钟后）',
                  '拖车停车场（携带GPS导航）', '通往储备站的铁路（单人开局10分钟后）'):
        check(has_exit(title, 'season') and not has_exit(title, 'pvp') and not has_exit(title, 'pve'),
              f'customs season-only extract missing or leaking: {title}')
    for title in ('老加油站', '走私者的船', '走私者的地堡 (ZB-1012)', '宿舍载具撤离点'):
        check(not has_exit(title, 'season', '撤离点 - PMC') and has_exit(title, 'pvp', '撤离点 - PMC')
              and has_exit(title, 'pve', '撤离点 - PMC'),
              f'customs legacy extract should be PVP/PVE only: {title}')
    check(sum(1 for m in customs if m['categoryPath'].startswith('撤离点') and 'pvp' in m.get('modes', [])) == 29
          and sum(1 for m in customs if m['categoryPath'].startswith('撤离点') and 'season' in m.get('modes', [])) == 25,
          'customs extract counts must stay 29 (PVP/PVE) vs 25 (season)')
    check(total_task_markers > 0 and total_task_portraits == total_task_markers,
          f'expected every task marker to have a trader portrait, got {total_task_portraits}/{total_task_markers}')
    check(total_boss_portraits == raw_boss_portraits,
          f'expected {raw_boss_portraits} boss portrait markers from the site snapshot, got {total_boss_portraits}')
    check(total_exit_names == raw_exit_names,
          f'expected {raw_exit_names} extract/transit names from the site snapshot, got {total_exit_names}')
    check(total_task_markers > 0 and total_task_names == total_task_markers,
          f'expected every task marker to have a task name caption, got {total_task_names}/{total_task_markers}')
    print(f'anchored map labels {total_labels}')
    check(total_labels == raw_labels, f'expected {raw_labels} map labels from the site snapshot, got {total_labels}')
    print(f'icons referenced=present: {len(packaged_icons)} | unique photo refs={len(photo_refs)} with refs={total_photos_refs} | photos present={len(packaged_photos)} | max {maxw}x{maxh} | {total_out/1048576:.1f} MB')
    if errors:
        print(f'FAILED: {len(errors)} error(s)')
        for e in errors[:50]: print(' -', e)
        raise SystemExit(1)
    print('site marker bundle OK')

if __name__ == '__main__':
    main()
