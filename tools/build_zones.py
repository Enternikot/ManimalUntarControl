"""UN areas from copies of live's level files -> Client/zones.json
usage: build_zones.py <folder with level copies> <live client/locations answer> <scene reader folder>
never point this at the live install itself, copy the level files out first"""
import json
import re
import struct
import sys

LEVELS, LOCATIONS, READER = sys.argv[1:4]
sys.path.insert(0, READER)
import numpy as np
from scene import Scene

MAPS = {4: 'bigmap', 514: 'bigmap', 66: 'interchange', 520: 'interchange', 212: 'tarkovstreets', 396: 'tarkovstreets',
        512: 'sandbox', 505: 'sandbox', 42: 'woods', 522: 'woods', 184: 'lighthouse', 524: 'lighthouse', 24: 'shoreline', 29: 'shoreline'}

# the season's exits that this client's maps don't have
EXITS = ['ex_interchange_pmc_north_vent', 'ex_interchange_pmc_southwest', 'Shorl_free_vent', 'ex_groundzero_pmc_underground_vent',
         'E2_vent', 'un-sec_vent', 'woods_swimmer_exit']

rules = {}
live = json.load(open(LOCATIONS, encoding='utf-8-sig'))
for l in live.get('data', live)['locations'].values():
    for z in l.get('InteractiveZones') or []:
        rules[(l['Id'].lower(), z['TriggerId'])] = z

out = {}
for level, name in MAPS.items():
    scene = Scene(f'{LEVELS}/level{level}')
    place = out.setdefault(name, {'sealed': [], 'mortar': [], 'reaction': [], 'checkpoints': [], 'exits': []})
    for g in scene.go.values():
        label = g['name'].strip()
        own = b''.join(scene.o[c].get_raw_data() for c in g['c'][1:] if scene.kind.get(c) == 114)
        # its name stands in the script with its length in front
        exit_name = next((e for e in EXITS if len(e).to_bytes(4, 'little') + e.encode() in own), None)
        if not (exit_name or re.match(r'untar_art_zone_|Untar(Qrf)?RestrictZone|UntarSecurityCheckpoint', label)) or not g['active']:
            continue
        m = scene.world(g['t'])
        raws = [(scene.kind[c], scene.o[c].get_raw_data()) for c in g['c'][1:]]
        boxes = [struct.unpack('<6f', r[-24:]) for k, r in raws if k == 65]
        scale = np.linalg.norm(m[:3, :3], axis=0)
        zones = [{'id': label, 'center': (m @ np.append(b[3:], 1))[:3].round(3).tolist(),
                'right': (m[:3, 0] / scale[0]).round(5).tolist(), 'up': (m[:3, 1] / scale[1]).round(5).tolist(),
                'forward': (m[:3, 2] / scale[2]).round(5).tolist(), 'half': (np.abs(np.array(b[:3]) * scale) / 2).round(3).tolist()} for b in boxes]
        if exit_name:
            place['exits'] += [{**z, 'id': exit_name} for z in zones]
            continue
        if not zones:
            print('no box', name, label)
        script = b''.join(r for k, r in raws if k == 114)
        if label.startswith('untar_art_zone_'):
            rule = rules.get((name, label))
            if not rule:
                print('no live rule for', name, label)
            elif rule['Hostile']:
                place['sealed'] += zones
            else:
                place['mortar'] += [{**z, 'chance': rule['Chance'], 'delay': [rule['MortarDelayMinSeconds'], rule['MortarDelayMaxSeconds']]} for z in zones]
        elif 'Restrict' in label:
            call = re.search(rb'CallUntarQRF\d', script)[0].decode()
            place['reaction'] += [{**z, 'call': call} for z in zones]
        else:
            place['checkpoints'] += zones
missing = [k for k in rules if not any(z['id'] == k[1] for z in out.get(k[0], out['sandbox'] if k[0].startswith('sandbox') else {'sealed': [], 'mortar': []})['sealed'] + out.get(k[0], out['sandbox'])['mortar']) and k[1].startswith('untar')]
print({m: {k: len(v) for k, v in p.items()} for m, p in out.items()}, 'live rules without a place:', missing)
out['sandbox_high'] = out['sandbox']
json.dump(out, open('Client/zones.json', 'w'), indent=1)
for m, p in out.items():
    for z in p['reaction'] + p['checkpoints'] + p['mortar'] + p['exits']:
        print(m, z['id'], z.get('call', ''), z['center'], [round(2 * h, 1) for h in z['half']])
