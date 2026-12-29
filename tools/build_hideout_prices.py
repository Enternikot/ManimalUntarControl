"""Ref's Builders: what each hideout level costs in GP coins and Lega Medals. usage: build_hideout_prices.py <SPT database> <out json>
first levels are live's (a player's list, 2026-12), the rest is estimated: live's prices follow the normal cost of a module, so the
same line gives the later levels, each at least 10 above the one before"""
import json
import pathlib
import sys

LIVE = {17: (400, 4), 20: (90, 0), 19: (75, 4), 4: (50, 0), 5: (45, 0), 15: (50, 0), 11: (45, 0), 2: (55, 0), 13: (85, 0), 7: (50, 0),
        8: (45, 0), 9: (60, 0), 14: (200, 4), 1: (55, 0), 12: (50, 0), 18: (500, 4), 0: (65, 0), 6: (50, 0), 24: (85, 0), 10: (65, 0)}
# normal cost in roubles against GP, read off the list above
LINE = [(0, 50), (200_000, 55), (600_000, 85), (1_300_000, 90), (3_400_000, 300), (5_600_000, 500)]
KEEP = {3, 22}  # the stash by the modifier's own text. the defective wall is torn down, not built

db = pathlib.Path(sys.argv[1])
prices = {h['Id']: h['Price'] for h in json.loads((db / 'templates/handbook.json').read_text(encoding='utf-8'))['Items']}
names = json.loads((db / 'locales/global/en.json').read_text(encoding='utf-8'))


def guess(cost):
    for (a, x), (b, y) in zip(LINE, LINE[1:]):
        if cost <= b:
            return 5 * round((x + (y - x) * (cost - a) / (b - a)) / 5)
    return LINE[-1][1]


out, live = {}, [0, 0]
for area in sorted(json.loads((db / 'hideout/areas.json').read_text(encoding='utf-8')), key=lambda a: a['type']):
    if area['type'] in KEEP:
        continue
    before, line = 0, {}
    for level, stage in sorted(area['stages'].items(), key=lambda s: int(s[0])):
        cost = sum(r['count'] * prices.get(r['templateId'], 0) for r in stage['requirements'] if r['type'] == 'Item')
        if not cost:
            continue
        gp, medals = LIVE.get(area['type']) if level == '1' and area['type'] in LIVE else (max(guess(cost), before + 10 if before else 0), 0)
        line[level], before = [gp, medals], gp
    if line:
        out[area['type']] = line
        print(f"{names.get(f'hideout_area_{area['type']}_name', '?'):22}", 'live ' if area['type'] in LIVE else 'guess', line)

assert sum(v[0] for v in LIVE.values()) == 2120 and sum(v[1] for v in LIVE.values()) == 16  # the total given under the list
assert set(LIVE) <= set(out)
print('everything:', sum(v[0] for a in out.values() for v in a.values()), 'GP', sum(v[1] for a in out.values() for v in a.values()), 'medals')
pathlib.Path(sys.argv[2]).write_text(json.dumps(out, indent=1), encoding='utf-8')
