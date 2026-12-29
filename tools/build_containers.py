"""UN containers from copies of live's files -> Client/containers.json, Client/paint/*.dxt5, data/containers.json
usage: build_containers.py <folder with level copies> <copy of live's sharedassets8.assets> <live's EscapeFromTarkov_Data> <scene reader folder> <live items.json> <this client's EscapeFromTarkov_Data>
the folder of live's is only ever read: the paint sits in a 1 GB file that isn't worth copying"""
import json
import pathlib
import re
import struct
import sys

LEVELS, SHARED, LIVE, READER, ITEMS, HERE_DATA = sys.argv[1:7]
sys.path.insert(0, READER)
import numpy as np
import UnityPy
from scene import Scene
from UnityPy.helpers.MeshHelper import MeshHandler

HERE = pathlib.Path(__file__).resolve().parent.parent
LEVEL_MAPS = {8: 'bigmap', 31: 'shoreline', 52: 'interchange', 166: 'woods', 189: 'lighthouse',
              386: 'tarkovstreets', 389: 'tarkovstreets', 390: 'tarkovstreets', 391: 'tarkovstreets', 456: 'tarkovstreets', 504: 'sandbox', 593: 'sandbox'}
# live's template, the ordinary container it is a repaint of, that one's lid, live's material and stencil mesh, and what the stencil sits on
TYPES = {
    'med': ('6b12a3782ca284496d028dc9', '5909d4c186f7746ad34e805a', 'scontainer_medcase_01_cover', 114, 575, 'body'),
    'food': ('6b12a7ec3c6557b4df0c6019', '5d6fd13186f77424ad2a8c69', 'container_supplyBox_opened_Cap', 45, None, None),
    'long': ('6b1295df4327e619a508dd73', '5909d76c86f77471e53d2adf', 'plastic_suitcase_140_open_cover', 55, 996, 'lid'),
    'sqr': ('6b12a9418125f9fad802e472', '5909d89086f77472591234a0', 'plastic_suitcase_110_open_cover', 52, 570, 'lid'),
    'safe': ('6b12a5e118f5188e36020a7a', '578f8782245977354405a1e3', 'safe_01_boor', 109, None, None),
}
STENCIL = 51
LOOK = {'_Color', '_ReflectColor', '_SpecColor', '_SpecVals', '_DefVals', '_Glossness', '_Specularness'}
STENCIL_LOOK = {'_Color', '_MainColor', '_ReflectColor', '_SpecColor', '_SpecVals', '_DefVals', '_specular', '_Cutoff', '_Smoothness', '_ReflectionStrength'}

shared = next(iter(UnityPy.load(SHARED).assets))
(HERE / 'Client/paint').mkdir(exist_ok=True)


def paint(name, material, wanted):
    saved = shared.objects[material].read_typetree()['m_SavedProperties']
    texture = dict(saved['m_TexEnvs'])['_MainTex']['m_Texture']
    assert texture['m_FileID'] == 0
    tex = shared.objects[texture['m_PathID']].read_typetree()
    assert tex['m_TextureFormat'] == 12 and tex['m_Width'] == tex['m_Height']
    where = tex['m_StreamData']
    with open(f'{LIVE}/{where["path"].split("/")[-1]}', 'rb') as f:
        f.seek(where['offset'])
        (HERE / f'Client/paint/{name}.dxt5').write_bytes(f.read(where['size']))
    return {'size': tex['m_Width'],
            'floats': {k: round(v, 4) for k, v in saved['m_Floats'] if k in wanted},
            'colors': {k: [round(v[c], 4) for c in 'rgba'] for k, v in saved['m_Colors'] if k in wanted}}


def mesh(path_id):
    m = shared.objects[path_id].read()
    h = MeshHandler(m)
    h.process()
    flat = lambda rows, n: [round(float(x), 5) for row in rows for x in row[:n]]
    return {'points': flat(h.m_Vertices, 3), 'normals': flat(h.m_Normals, 3), 'tangents': flat(h.m_Tangents, 4), 'uv': flat(h.m_UV0, 2),
            'triangles': [int(i) for part in h.get_triangles() for t in part for i in t]}


def to_quaternion(m):
    k = np.array([[m[0, 0] - m[1, 1] - m[2, 2], 0, 0, 0], [m[0, 1] + m[1, 0], m[1, 1] - m[0, 0] - m[2, 2], 0, 0],
                  [m[0, 2] + m[2, 0], m[1, 2] + m[2, 1], m[2, 2] - m[0, 0] - m[1, 1], 0],
                  [m[2, 1] - m[1, 2], m[0, 2] - m[2, 0], m[1, 0] - m[0, 1], m[0, 0] + m[1, 1] + m[2, 2]]]) / 3
    values, vectors = np.linalg.eigh(k)
    return vectors[:, np.argmax(values)]


def text(raw, at):
    n, = struct.unpack_from('<I', raw, at)
    return raw[at + 4:at + 4 + n].decode('utf-8'), (at + 4 + n + 3) & ~3


def ordinary(scene):
    """id, template and place of every container, and where the fields after its group start"""
    for g in scene.go.values():
        for c in g['c']:
            raw = scene.o[c].get_raw_data() if scene.kind.get(c) == 114 else b''
            if len(raw) < 150:
                continue
            try:
                key, at = text(raw, 60)
                ident, at = text(raw, at + 12)
            except (struct.error, UnicodeDecodeError):
                continue
            found = re.compile(rb'\x18\x00\x00\x00([0-9a-f]{24})').search(raw, at)
            if found and re.fullmatch(r'[0-9a-f]{24}|', key) and re.fullmatch(r'[\w.\- ()]{4,80}', ident):
                yield ident, found.group(1), scene.world(scene.tr[g['t']]['f'])[:3, 3], raw, text(raw, found.end() + 24)[1]


def in_season(raw, at):
    # live's new fields: the modes a container is for (0 pvp, 1 pve, 2 season, none = all), then its chance
    n, = struct.unpack_from('<i', raw, at)
    modes = struct.unpack_from(f'<{n}i', raw, at + 4)
    after = at + 4 + 4 * n + 20
    kind, chance = struct.unpack_from('<2i', raw, after + 12)
    assert n < 4 and set(modes) <= {0, 1, 2} and kind in (0, 1, 2) and 0 <= chance <= 100
    return chance > 0 and (not modes or 2 in modes)


types = {}
for name, (tpl, twin, lid, material, stencil, side) in TYPES.items():
    types[name] = {'template': tpl, 'twin': twin, 'lid': lid, **paint(name, material, LOOK)}
    if stencil:
        types[name]['stencil'] = {'onLid': side == 'lid', **mesh(stencil)}
stencil_paint = paint('stencil', STENCIL, STENCIL_LOOK)

by_template = {v[0].encode(): k for k, v in TYPES.items()}
places, server, hidden = {}, {}, {}
for level, map_id in LEVEL_MAPS.items():
    scene = Scene(f'{LEVELS}/level{level}')
    spots, loot = places.setdefault(map_id, []), server.setdefault(map_id, {'groups': {}, 'members': {}, 'containers': []})
    limits = {}
    for g in scene.go.values():
        for c in g['c']:
            raw = scene.o[c].get_raw_data() if scene.kind.get(c) == 114 else b''
            if 40 <= len(raw) <= 120:
                try:
                    label, at = text(raw, 32)
                    if label and at + 8 == len(raw) and label.isprintable():
                        limits[label] = struct.unpack_from('<2i', raw, at)
                except (struct.error, UnicodeDecodeError):
                    pass
    for g in scene.go.values():
        for c in g['c']:
            raw = scene.o[c].get_raw_data() if scene.kind.get(c) == 114 else b''
            kind = next((k for t, k in by_template.items() if t in raw), None)
            if not kind:
                continue
            tpl = TYPES[kind][0]
            group = text(raw, raw.index(tpl.encode()) + 24 + 24)[0]
            ident, at = text(raw, 76)
            assert re.fullmatch(r'[\w.\- ]+', ident), ident
            # some of live's ids belong to other containers in this client
            ident = 'un_' + ident
            assert g['active']
            if not in_season(raw, text(raw, raw.index(tpl.encode()) + 24 + 24)[1]):
                continue
            m = scene.world(scene.tr[g['t']]['f'])
            assert np.allclose(m[:3, :3] @ m[:3, :3].T, np.eye(3), atol=2e-3)
            spots.append([ident, kind, *[round(float(x), 4) for x in m[:3, 3]], *[round(float(x), 6) for x in to_quaternion(m[:3, :3])]])
            root = tpl[:16] + f'{len(loot["containers"]):08x}'
            loot['containers'].append({
                'probability': 0.5 if group else 1,
                'template': {'Id': ident, 'IsContainer': True, 'useGravity': False, 'randomRotation': False, 'Position': {'x': 0, 'y': 0, 'z': 0},
                             'Rotation': {'x': 0, 'y': 0, 'z': 0}, 'IsAlwaysSpawn': not group, 'IsGroupPosition': False, 'GroupPositions': [],
                             'Root': root, 'Items': [{'_id': root, '_tpl': tpl, 'upd': {'StackObjectsCount': 1}}]}})
            if group:
                low, high = limits[group]
                loot['groups']['un_' + group] = {'minContainers': low, 'maxContainers': high}
                loot['members'][ident] = {'groupId': 'un_' + group}
    # ordinary ones that live leaves out during the season, most of them stand right where a UN one does.
    # the season backport adds live's newer ones under live's ids, so those go by id
    live = [(ident, tpl, where, in_season(raw, at)) for ident, tpl, where, raw, at in ordinary(scene)]
    spot = np.array([w for _, _, w, _ in live])
    own = [(ident, tpl, where) for ident, tpl, where, _, _ in ordinary(Scene(f'{HERE_DATA}/level{level}'))]
    out = hidden.setdefault(map_id, [])
    for ident, tpl, where in own:
        same = [live[i][3] for i in np.flatnonzero(np.linalg.norm(spot - where, axis=1) < 0.05) if live[i][1] == tpl]
        if same and not any(same):
            out.append(ident)
    known = {ident for ident, _, _ in own}
    out += [ident for ident, tpl, _, season in live if not season and tpl not in by_template and ident not in known and ident not in out]
    reused = [ident for ident, tpl, _, season in live if not season and tpl not in by_template and ident in known and ident not in out]
    if reused:
        print('  ', map_id, level, 'live hides these, but here the id is another container:', reused)
for map_id, m in server.items():
    m['hidden'] = hidden[map_id] = sorted(set(hidden[map_id]))
for d in (places, server, hidden):
    d['sandbox_high'] = d['sandbox']

items = json.load(open(ITEMS, encoding='utf-8-sig'))
items = items.get('data', items)
(HERE / 'Client/containers.json').write_text(json.dumps({'types': types, 'stencil': stencil_paint, 'maps': places, 'hidden': hidden}, separators=(',', ':')), encoding='utf-8')
(HERE / 'data/containers.json').write_text(json.dumps({
    'twins': {v[0]: v[1] for v in TYPES.values()}, 'items': {v[0]: items[v[0]] for v in TYPES.values()}, 'maps': server}, indent=1), encoding='utf-8')
for name, spots in places.items():
    groups = server[name]['groups']
    print(name, len(spots), 'containers,', sum(g['minContainers'] for g in groups.values()), '-', sum(g['maxContainers'] for g in groups.values()), 'per raid,', len(hidden[name]), 'ordinary ones out', {k: tuple(v.values()) for k, v in groups.items()})
