"""live's radio clicks, static and "hostile" recordings -> Client/radio/*.wav, 22 kHz mono
usage: build_radio_sounds.py <folder with the .fsb sounds copied out of live's resources>
needs numpy, scipy, fmod_toolkit"""
import io
import sys
import wave
from pathlib import Path

import fmod_toolkit
import numpy as np
from scipy.signal import resample_poly

RATE = 22050
out = Path(__file__).parent.parent / 'Client/radio'
out.mkdir(exist_ok=True)
for f in sorted(Path(sys.argv[1]).glob('*.fsb')):
    raw = fmod_toolkit.raw_to_wav(f.read_bytes(), f.stem, 1, 48000 if 'loop' in f.stem else 44100)
    with wave.open(io.BytesIO(next(iter(raw.values())))) as w:
        rate, x = w.getframerate(), np.frombuffer(w.readframes(w.getnframes()), '<i2') / 32768
    x = resample_poly(x, RATE // 150, rate // 150)
    with wave.open(str(out / (f.stem + '.wav')), 'wb') as w:
        w.setnchannels(1), w.setsampwidth(2), w.setframerate(RATE)
        w.writeframes((np.clip(x, -1, 1) * 32767).astype('<i2').tobytes())
    print(f.stem, round(len(x) / RATE, 2), 's')
