"""
fart-cody.py - Cody Pando's entry in the house fart-sound collection.

Standard library only (wave, struct, math, random, winsound on Windows).
Unlike the single-wobble takes already in this folder, this one strings
together a short *sequence* of 2-4 discrete toots of varying pitch and
length - each with a sharp plosive "pop" at the attack and a resonant,
low-passed noise body for the wet rasp - with little silent gaps between
them, the way a real multi-part fart actually sounds.

Run it with:
    python fart-cody.py
"""

import math
import os
import random
import struct
import sys
import tempfile
import wave

SAMPLE_RATE = 44100


def synthesize_toot(duration, base_freq):
    """One toot: plosive click attack, raspy tone + resonant filtered
    noise body, ragged decay tail."""
    n = int(SAMPLE_RATE * duration)
    out = []
    phase = 0.0
    filt = 0.0
    filt_cutoff = random.uniform(0.08, 0.2)  # lower = more muffled/resonant

    for i in range(n):
        t = i / SAMPLE_RATE
        progress = i / n

        # Plosive attack: a very fast click right at the start, then settle.
        attack = 1.0 if t < 0.004 else max(0.0, 1.0 - (t - 0.004) / 0.02)
        attack = max(attack, min(1.0, t / 0.01))  # fast rise, no total silence
        decay = (1.0 - progress) ** 1.4
        envelope = min(1.0, attack + 0.4) * decay if t < 0.01 else attack * decay + decay * 0.3
        envelope = min(1.0, envelope)

        # Pitch sags over the toot, like a note running out of pressure.
        freq = base_freq * (1.0 - 0.35 * progress) + random.uniform(-4, 4)
        phase += 2 * math.pi * freq / SAMPLE_RATE
        tone = math.sin(phase) * 0.55 + math.sin(phase * 1.5) * 0.2

        raw_noise = random.uniform(-1, 1)
        filt += (raw_noise - filt) * filt_cutoff
        noise = filt * 0.9

        out.append((tone + noise) * envelope)

    return out


def synthesize_fart():
    """Chains 2-4 toots together with short gaps for a multi-part fart."""
    n_toots = random.randint(2, 4)
    samples = []
    for k in range(n_toots):
        base_freq = random.uniform(60, 130)
        dur = random.uniform(0.25, 0.7)
        samples.extend(synthesize_toot(dur, base_freq))
        if k < n_toots - 1:
            gap = int(SAMPLE_RATE * random.uniform(0.03, 0.12))
            samples.extend([0.0] * gap)

    peak = max(abs(s) for s in samples) or 1.0
    return [s / peak for s in samples]


def write_wav(path, samples):
    with wave.open(path, "w") as wf:
        wf.setnchannels(1)
        wf.setsampwidth(2)  # 16-bit PCM
        wf.setframerate(SAMPLE_RATE)
        frames = b"".join(
            struct.pack("<h", int(max(-1.0, min(1.0, s)) * 32767)) for s in samples
        )
        wf.writeframes(frames)


def play(path):
    if sys.platform.startswith("win"):
        try:
            import winsound
            winsound.PlaySound(path, winsound.SND_FILENAME)
            return True
        except Exception:
            return False
    for player in ("afplay", "aplay", "paplay"):
        if os.system(f"{player} '{path}' >/dev/null 2>&1") == 0:
            return True
    return False


def main():
    random.seed()
    samples = synthesize_fart()
    fd, path = tempfile.mkstemp(suffix=".wav", prefix="fart_cody_")
    os.close(fd)
    write_wav(path, samples)

    print("*brrrt* ... *toot* (Cody Pando's edition) -> " + path)
    if not play(path):
        print(f"Could not auto-play audio here; the generated sound is saved at: {path}")


if __name__ == "__main__":
    main()
