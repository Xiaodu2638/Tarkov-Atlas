#!/usr/bin/env python3
"""Download and downscale the eftarkov marker photos referenced by the site manifest.

Network step (not part of the offline build_all): reads the bundled photo list
from TarkovAtlas/Assets/maps/site-markers.json, caches originals under
.tmp/site-photos-raw and writes resized WebP files to Assets/sitemedia.
Re-runnable: valid cached originals and already compressed outputs are skipped.
"""
import json, os, sys, time, urllib.request, urllib.error, concurrent.futures as cf
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
sys.path.insert(0, str(ROOT / 'tools' / 'pyext')); sys.path.insert(0, str(ROOT / 'tools' / 'pylibs'))
from PIL import Image

SIDE = ROOT / 'TarkovAtlas' / 'Assets' / 'maps' / 'site-markers.json'
RAW = ROOT / '.tmp' / 'site-photos-raw'
OUT = ROOT / 'TarkovAtlas' / 'Assets' / 'sitemedia'
REPORT = ROOT / '.tmp' / 'site_photos_report.json'
BASE = 'https://www.eftarkov.com/uploads/infoImg/'
MAX_W = 1280
QUALITY = 76
HEADERS = {'User-Agent': 'Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/141.0.0.0 Safari/537.36',
           'Referer': 'https://www.eftarkov.com/', 'Accept': 'image/avif,image/webp,image/apng,image/*,*/*;q=0.8'}

def targets():
    data = json.loads(SIDE.read_text(encoding='utf-8'))
    names = set()
    for m in data['maps'].values():
        for marker in m['markers']:
            for p in marker.get('photos', []):
                if '/' in p or '\\' in p or not p.lower().endswith('.webp'): raise SystemExit(f'bad photo name {p!r}')
                names.add(p)
    return sorted(names)

def valid_image(path):
    try:
        with Image.open(path) as im:
            im.load(); return im.width > 0 and im.height > 0
    except Exception:
        return False

def download(name, raw):
    last = None
    for attempt in range(5):
        try:
            req = urllib.request.Request(BASE + name, headers=HEADERS)
            with urllib.request.urlopen(req, timeout=45) as resp:
                body = resp.read()
                ctype = resp.headers.get('Content-Type', '')
            if len(body) < 1000 or 'html' in ctype.lower(): raise ValueError(f'bad response {ctype} {len(body)} bytes')
            tmp = raw.with_suffix('.part')
            tmp.write_bytes(body)
            os.replace(tmp, raw)
            return len(body)
        except Exception as e:
            last = e; time.sleep(0.8 * (attempt + 1))
    raise last

def compress(name, raw, out):
    tmp = out.with_name(out.name + '.tmp' + out.suffix)
    with Image.open(raw) as im:
        im.load()
        fmt = (im.format or '').upper()
        w, h = im.size
        if w < 32 or h < 32: raise ValueError(f'tiny source {w}x{h}')
        mode = 'RGBA' if im.mode in ('RGBA', 'LA') or (im.mode == 'P' and 'transparency' in im.info) else 'RGB'
        img = im.convert(mode)
        if w > MAX_W:
            nh = max(1, round(h * MAX_W / w))
            img = img.resize((MAX_W, nh), Image.Resampling.LANCZOS)
        img.save(tmp, format='WEBP', quality=QUALITY, method=6)
        ow, oh = img.size
    with Image.open(tmp) as chk:
        chk.load()
        if chk.size != (ow, oh) or chk.format != 'WEBP': raise ValueError('re-encode validation failed')
    os.replace(tmp, out)
    return {'name': name, 'sourceFormat': fmt, 'sourceWidth': w, 'sourceHeight': h, 'width': ow, 'height': oh,
            'mode': mode, 'rawBytes': raw.stat().st_size, 'outBytes': out.stat().st_size}

def work(name):
    raw, out = RAW / name, OUT / name
    if out.exists() and valid_image(out):
        with Image.open(out) as im: return {'name': name, 'skipped': True, 'width': im.width, 'height': im.height, 'outBytes': out.stat().st_size}
    if not (raw.exists() and valid_image(raw)):
        download(name, raw)
    return compress(name, raw, out)

def main():
    import argparse
    ap = argparse.ArgumentParser(); ap.add_argument('--limit', type=int, default=0); ap.add_argument('--workers', type=int, default=5)
    a = ap.parse_args()
    RAW.mkdir(parents=True, exist_ok=True); OUT.mkdir(parents=True, exist_ok=True)
    names = targets()
    if a.limit: names = names[:a.limit]
    print(f'photos to ensure: {len(names)}', flush=True)
    done, errors = [], []
    t0 = time.time()
    with cf.ThreadPoolExecutor(max_workers=max(1, min(a.workers, 8))) as ex:
        futs = {ex.submit(work, n): n for n in names}
        for fut in cf.as_completed(futs):
            n = futs[fut]
            try: done.append(fut.result())
            except Exception as e:
                errors.append({'name': n, 'error': repr(e)}); print('FAILED', n, repr(e), flush=True)
            if len(done) + len(errors) == 1 or (len(done) + len(errors)) % 50 == 0:
                print(f'  {len(done)+len(errors)}/{len(names)} ok={len(done)} failed={len(errors)} {time.time()-t0:.1f}s', flush=True)
    done.sort(key=lambda r: r['name'])
    total = sum(r.get('outBytes', 0) for r in done)
    report = {'source': BASE, 'targets': len(names), 'ok': len(done), 'errors': errors, 'totalOutBytes': total,
              'maxWidth': MAX_W, 'quality': QUALITY, 'files': done}
    REPORT.write_text(json.dumps(report, ensure_ascii=False, indent=1), encoding='utf-8')
    print(f'done {len(done)}/{len(names)}, failed {len(errors)}, out {total/1048576:.1f} MB, {time.time()-t0:.1f}s', flush=True)
    if errors: raise SystemExit(1)

if __name__ == '__main__':
    main()
