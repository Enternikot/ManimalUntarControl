"""puts both halves into the game folder. usage: install.py <game folder> [seasonal profile.json]
wont touch anything while the game or its server runs, and never overwrites a profile"""
import hashlib
import json
import pathlib
import shutil
import subprocess
import sys

game = pathlib.Path(sys.argv[1])
here = pathlib.Path(__file__).resolve().parent.parent
running = subprocess.run(['tasklist', '/fo', 'csv'], capture_output=True, text=True).stdout.lower()
# the launcher only cares about profiles
busy = [n for n in ('escapefromtarkov.exe', 'spt.server.exe', *(['spt.launcher.exe'] if len(sys.argv) > 2 else [])) if n in running]
if busy:
    sys.exit(f'close these first: {busy}')

name = 'Manimal-UntarControl'
server, client = game / 'SPT_Runtime/user/mods' / name, game / 'BepInEx/plugins' / name
files = {client / f'{name}.dll': here / f'Client/bin/Release/net10.0/{name}.dll'}
built = here / 'Server/bin/Release/net10.0'
dll = next(p for p in built.glob('*.dll') if 'ntar' in p.name)
files[server / dll.name] = dll
if not (server / 'config.json').exists():
    files[server / 'config.json'] = here / 'Server/config.json'
for p in [*(here / 'data').rglob('*.json'), *(here / 'data').rglob('*.jpg')]:
    files[server / 'data' / p.relative_to(here / 'data')] = p

for p in (here / 'Client/paint').glob('*.dxt5'):
    files[client / 'paint' / p.name] = p
for p in (here / 'Client/sounds').glob('*.bundle'):
    files[client / 'sounds' / p.name] = p

if len(sys.argv) > 2:
    source = pathlib.Path(sys.argv[2])
    target = game / 'SPT_Runtime/user/profiles' / (json.loads(source.read_text(encoding='utf-8'))['info']['id'] + '.json')
    if target.exists():
        sys.exit(f'{target} exists already, not touching it')
    files[target] = source

digest = lambda p: hashlib.sha256(p.read_bytes()).hexdigest()
for target, source in files.items():
    target.parent.mkdir(parents=True, exist_ok=True)
    shutil.copyfile(source, target)
bad = [str(t) for t, s in files.items() if digest(t) != digest(s)]
print(len(files), 'files in place', 'BAD: ' + str(bad) if bad else 'and verified')
