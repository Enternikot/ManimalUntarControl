# how loud every UN line ends up behind the radio filter, for Client/voice-levels.json
# usage: python tools/build_voice_levels.py <SeasonBackport server mod folder>
# needs UnityPy, numpy, scipy
import io, json, sys, wave
from concurrent.futures import ProcessPoolExecutor
from pathlib import Path

import numpy as np
import UnityPy
from scipy.signal import lfilter, resample_poly
from UnityPy.helpers.TypeTreeNode import TypeTreeNode

LINES = {33, 111, 120, 121, 122, 123, 124, 125, 127, 129, 130, 131, 132, 133, 134, 135, 136, 137}  # UnLine in Client/Radio.cs
HIGH_PASS, LOW_PASS = 600, 2800

_parse = TypeTreeNode.parse_blob.__func__


# unity 6000.5 puts 28 more bytes in front of each typetree, UnityPy 1.25 doesnt know them
def _parse_blob(cls, reader, version):
    if version < 23:
        return _parse(cls, reader, version)
    reader.read_bytes(28)
    return _parse(cls, reader, 22)


TypeTreeNode.parse_blob = classmethod(_parse_blob)


def radio_filter(x, rate):
    for f, high in (HIGH_PASS, True), (LOW_PASS, False):
        w = 2 * np.pi * f / rate
        al, c = np.sin(w) / 2, np.cos(w)
        b = np.array([(1 + c) / 2, -(1 + c), (1 + c) / 2] if high else [(1 - c) / 2, 1 - c, (1 - c) / 2])
        x = lfilter(b / (1 + al), np.array([1 + al, -2 * c, 1 - al]) / (1 + al), x)
    return x


# bs.1770 with both gates, so pauses in a line dont count
def loudness(x, rate):
    x = resample_poly(x, 48000, rate)
    x = lfilter([1.53512485958697, -2.69169618940638, 1.19839281085285], [1, -1.69065929318241, .73248077421585], x)
    x = lfilter([1, -2, 1], [1, -1.99004745483398, .99007225036621], x)
    db = lambda p: -.691 + 10 * np.log10(p)
    p = np.array([np.mean(x[i:i + 19200] ** 2) for i in range(0, max(1, len(x) - 19200), 4800)]) + 1e-12
    p = p[db(p) > -70]
    return db(p[db(p) > db(p.mean()) - 10].mean())


def voice(path):
    env, levels = UnityPy.load(str(path)), {}
    clips = {o.path_id: o for o in env.objects if o.type.name == "AudioClip"}
    for o in env.objects:
        if o.type.name != "MonoBehaviour":
            continue
        bank = o.read_typetree()
        if bank.get("Trigger") not in LINES:
            continue
        for ref in (c["Clip"]["m_PathID"] for g in bank["SpreadGroups"] for c in g["Clips"]):
            clip = clips[ref].read()
            with wave.open(io.BytesIO(next(iter(clip.samples.values())))) as w:
                x, rate = np.frombuffer(w.readframes(w.getnframes()), "<i2") / 32768, w.getframerate()
            levels[clip.m_Name] = round(float(loudness(radio_filter(x, rate), rate)), 1)
    return levels


if __name__ == "__main__":
    folder = Path(sys.argv[1]) / "bundles/assets/content/audio/phrases"
    levels = {}
    with ProcessPoolExecutor() as pool:
        for found in pool.map(voice, sorted(folder.glob("untar_*_voice.bundle"))):
            levels |= found
    client = Path(__file__).parent.parent / "Client"
    for path in (client / "radio").glob("untar_*.wav"):
        with wave.open(str(path)) as w:
            x, rate = np.frombuffer(w.readframes(w.getnframes()), "<i2") / 32768, w.getframerate()
        levels[path.stem] = round(float(loudness(radio_filter(x, rate), rate)), 1)
    out = client / "voice-levels.json"
    out.write_text(json.dumps(dict(sorted(levels.items())), indent=0) + "\n", encoding="utf-8", newline="\n")
    print(len(levels), "lines,", min(levels.values()), "to", max(levels.values()), "LUFS")
