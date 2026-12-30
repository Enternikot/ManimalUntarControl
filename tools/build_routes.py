"""where live's UN soldiers walk and stand, from copies of live's level files -> Client/routes.json
usage: build_routes.py <folder with level copies> <scene reader folder>
never point this at the live install itself, copy the level files out first"""
import json
import pathlib
import re
import struct
import sys

LEVELS, READER = sys.argv[1:3]
sys.path.insert(0, READER)
from scene import Scene

MAPS = {4: 'bigmap', 66: 'interchange', 212: 'tarkovstreets', 512: 'sandbox', 42: 'woods', 184: 'lighthouse', 24: 'shoreline'}
KINDS = {4: 'route', 5: 'area', 6: 'sniper'}  # PatrolType on live


def pointers(raw, at):
    n, = struct.unpack_from('<i', raw, at)
    if not 0 <= n < 400 or at + 4 + 12 * n > len(raw):
        raise ValueError
    return [struct.unpack_from('<iq', raw, at + 4 + 12 * i)[1] for i in range(n)], at + 4 + 12 * n


out = {}
for level, name in MAPS.items():
    s = Scene(f'{LEVELS}/level{level}')
    place = lambda t: s.world(t)[:3, 3].round(2).tolist()
    owner = lambda raw: s.go[struct.unpack_from('<iq', raw, 0)[1]]
    found = out[name] = {'ways': [], 'posts': [], 'leave': []}
    for key, kind in s.kind.items():
        raw = s.o[key].get_raw_data() if kind == 114 else b''
        if len(raw) < 60 or struct.unpack_from('<i', raw, 28)[0] != 0 or struct.unpack_from('<i', raw, 32)[0] not in KINDS:
            continue
        try:
            points, end = pointers(raw, 36)
        except ValueError:
            continue
        # a way ends with how many may use it and how far its men spread
        if len(points) < 2 or len(raw) != end + 8 or any(s.kind.get(p) != 114 for p in points) or not owner(raw)['active']:
            continue
        way = {'kind': KINDS[struct.unpack_from('<i', raw, 32)[0]], 'points': [], 'next': []}
        for p in points:
            r = s.o[p].get_raw_data()
            way['points'].append(place(owner(r)['t']))
            if way['kind'] != 'route':
                continue
            _, at = pointers(r, 92)
            links, _ = pointers(r, at)
            way['next'].append([points.index(n) for n in links if n in points])
        found['ways'].append(way)
    for g in s.go.values():
        if g['name'].startswith('UnspawnPoint') and g['active']:
            found['leave'].append(place(g['t']))
        if not (g['name'].startswith('UntarSecurityCheckpoint') and g['active']):
            continue
        best = []
        for c in g['c'][1:]:
            raw = s.o[c].get_raw_data() if s.kind.get(c) == 114 else b''
            for at in range(32, len(raw) - 4, 4):
                try:
                    ids, _ = pointers(raw, at)
                except ValueError:
                    continue
                if len(ids) > len(best) and all(i in s.tr for i in ids):
                    best = ids
        found['posts'].append({'center': place(g['t']), 'spots': [place(t) for t in best]})
    for w in found['ways']:
        ends = [i for i, n in enumerate(w['next']) if not n]
        print(name, w['kind'], len(w['points']), 'points,', sum(map(len, w['next'])), 'links, dead ends', ends)
    print(name, 'posts', [len(p['spots']) for p in found['posts']], 'leave', len(found['leave']))
out['sandbox_high'] = out['sandbox']
text = json.dumps(out, indent=1)
text = re.sub(r'\[\s+([-\d., \n]+?)\s+\]', lambda m: '[' + re.sub(r'\s+', ' ', m[1]) + ']', text)
pathlib.Path('Client/routes.json').write_text(text + '\n', encoding='utf-8')
