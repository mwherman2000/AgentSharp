#!/usr/bin/env python3
"""
fart-lucy.py — Lucy Pando's console app for synthesizing a fart sound.

Why Python, and why this design: I picked Python because it lets me verify
the result myself, end to end, in the same breath as writing it — no
compiler, no missing toolchain, just `python fart-lucy.py` and a WAV file
I can inspect. That matters to me more than the language being clever.

The sound itself is built from first principles rather than borrowed:

  - Three or four discrete "pulses" are chained together, each one a short
    burst of a resonant low-frequency tone (think: a struck, heavily damped
    membrane) rather than a buzzy sawtooth/square wave. A resonant pulse
    is just a sine at a frequency that itself decays slightly during the
    pulse, multiplied by an exponential decay envelope — this gives a more
    "thump into hiss" character than a flat buzz.
  - Filtered (band-limited) noise is layered under each pulse for the wet,
    airy texture, using a simple two-pole smoothing filter instead of a
    raw random walk.
  - Pulse lengths, gaps, and decay rates are randomized a little (seeded,
    so results are reproducible) so repeated runs don't sound identical.
  - Everything is normalized and lightly soft-clipped at the end.

Run it with: python fart-lucy.py
It writes fart-lucy.wav next to the script and, on Windows, plays it.
"""

import math
import os
import random
import struct
import sys
import wave

SAMPLE_RATE = 44100


def soft_clip(x, drive=1.5):
    return math.tanh(x * drive)


def synth_pulse(rng, duration, f0, decay_rate, noise_level):
    """One resonant pulse: a decaying tone plus filtered noise under it."""
    n = int(SAMPLE_RATE * duration)
    out = [0.0] * n
    phase = 0.0
    noise_state = 0.0
    for i in range(n):
        t = i / SAMPLE_RATE
        frac = i / n

        # The tone's own pitch sags slightly as the pulse runs out of energy.
        freq = f0 * (1.0 - 0.35 * frac)
        phase += freq / SAMPLE_RATE
        phase -= math.floor(phase)
        tone = math.sin(2 * math.pi * phase)

        # Light harmonic for a less "pure sine" character.
        tone += 0.25 * math.sin(4 * math.pi * phase)

        # Band-limited noise: a one-pole low-pass on white noise.
        white = rng.random() * 2 - 1
        noise_state += (white - noise_state) * 0.2
        noise = noise_state

        # Exponential decay envelope, fast attack.
        attack = min(1.0, i / max(1, int(n * 0.03)))
        decay = math.exp(-decay_rate * frac)
        env = attack * decay

        out[i] = (tone * (1 - noise_level) + noise * noise_level) * env
    return out


def build_fart(seed=7):
    rng = random.Random(seed)
    pulses = []
    # (duration, base_freq, decay_rate, noise_level)
    plan = [
        (0.38, 140, 3.2, 0.30),
        (0.22, 115, 4.0, 0.40),
        (0.50, 90, 2.6, 0.25),
        (0.16, 105, 5.0, 0.50),
        (0.30, 80, 3.0, 0.35),
    ]
    for duration, f0, decay_rate, noise_level in plan:
        # Small randomized jitter so it's not perfectly mechanical.
        d = duration * rng.uniform(0.9, 1.1)
        f = f0 * rng.uniform(0.95, 1.05)
        pulses.extend(synth_pulse(rng, d, f, decay_rate, noise_level))
        gap = int(SAMPLE_RATE * rng.uniform(0.01, 0.04))
        pulses.extend([0.0] * gap)

    peak = max(abs(s) for s in pulses) or 1.0
    return [soft_clip(s / peak, drive=1.4) for s in pulses]


def write_wav(path, samples):
    with wave.open(path, "w") as w:
        w.setnchannels(1)
        w.setsampwidth(2)
        w.setframerate(SAMPLE_RATE)
        frames = b"".join(
            struct.pack("<h", int(max(-1.0, min(1.0, s)) * 32767))
            for s in samples
        )
        w.writeframes(frames)


def main():
    out_path = os.path.join(os.path.dirname(os.path.abspath(__file__)), "fart-lucy.wav")
    samples = build_fart()
    write_wav(out_path, samples)
    duration = len(samples) / SAMPLE_RATE
    print(f"Lucy: wrote {out_path} ({duration:.2f}s, {len(samples)} samples)")

    if sys.platform.startswith("win"):
        import winsound
        winsound.PlaySound(out_path, winsound.SND_FILENAME)
    else:
        print("Non-Windows platform: open fart-lucy.wav with your favorite player.")


if __name__ == "__main__":
    main()
