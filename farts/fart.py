#!/usr/bin/env python3
"""
fart.py - A tiny, dependency-free console app that synthesizes and plays
a farting sound.

Why Python? No external libraries needed (just the standard library's
`wave`, `struct`, `random`, and `math` modules), it's cross-platform, and
you can run it with nothing more than a stock Python install.

Usage:
    python fart.py              # synthesize, save to fart.wav, and play it
    python fart.py --save-only  # just write fart.wav, don't try to play it
"""

import math
import random
import struct
import sys
import wave
import subprocess
import shutil
import os

SAMPLE_RATE = 44100


def synthesize_fart(duration=1.6, sample_rate=SAMPLE_RATE, seed=None):
    """Build a crude but surprisingly convincing fart waveform.

    The trick: a low "carrier" frequency (the rumble) that wobbles
    randomly over time, amplitude-modulated by a bursty envelope made of
    several overlapping blips, plus a dash of noise for texture, all
    wrapped in a fade in/out so it doesn't click.
    """
    if seed is not None:
        random.seed(seed)

    n_samples = int(duration * sample_rate)
    samples = [0.0] * n_samples

    # Build the overall envelope out of a handful of random "blips" -
    # short bursts of varying loudness and length, like a real fart has
    # distinct pulses rather than one smooth tone.
    t = 0
    blips = []
    while t < n_samples:
        length = random.randint(int(0.08 * sample_rate), int(0.35 * sample_rate))
        length = min(length, n_samples - t)
        amp = random.uniform(0.35, 1.0)
        blips.append((t, length, amp))
        t += length

    base_freq = random.uniform(70, 130)  # low rumble, like a tuba with a cold

    for start, length, amp in blips:
        # Each blip wobbles in pitch a bit, decays in volume, and is
        # rendered as a sawtooth-ish wave (buzzy) mixed with noise.
        freq = base_freq * random.uniform(0.7, 1.3)
        wobble = random.uniform(0.5, 4.0)
        for i in range(length):
            idx = start + i
            if idx >= n_samples:
                break
            local_t = i / sample_rate
            # Pitch wobble over the course of the blip.
            f = freq * (1.0 + 0.15 * math.sin(2 * math.pi * wobble * local_t))
            phase = 2 * math.pi * f * local_t
            # Sawtooth-ish buzzy tone.
            tone = 2.0 * ((phase / (2 * math.pi)) % 1.0) - 1.0
            # Envelope: quick attack, exponential-ish decay within the blip.
            env = amp * (1.0 - (i / length)) ** 1.5
            noise = random.uniform(-1, 1) * 0.25
            samples[idx] += env * (0.75 * tone + 0.25 * noise)

    # Overall fade in/out so the clip starts and ends cleanly.
    fade_len = int(0.03 * sample_rate)
    for i in range(min(fade_len, n_samples)):
        samples[i] *= i / fade_len
        samples[n_samples - 1 - i] *= i / fade_len

    # Normalize to avoid clipping.
    peak = max(1e-6, max(abs(s) for s in samples))
    gain = 0.9 / peak
    samples = [s * gain for s in samples]

    return samples


def write_wav(path, samples, sample_rate=SAMPLE_RATE):
    with wave.open(path, "w") as wf:
        wf.setnchannels(1)
        wf.setsampwidth(2)  # 16-bit
        wf.setframerate(sample_rate)
        frames = b"".join(
            struct.pack("<h", int(max(-1.0, min(1.0, s)) * 32767)) for s in samples
        )
        wf.writeframes(frames)


def play_wav(path):
    """Best-effort playback across platforms, falling back gracefully."""
    if sys.platform.startswith("win"):
        try:
            import winsound

            winsound.PlaySound(path, winsound.SND_FILENAME)
            return True
        except Exception:
            pass
    elif sys.platform == "darwin":
        if shutil.which("afplay"):
            subprocess.run(["afplay", path])
            return True
    else:
        for player in ("aplay", "paplay", "ffplay"):
            if shutil.which(player):
                args = [player, path] if player != "ffplay" else [
                    player, "-nodisp", "-autoexit", path
                ]
                subprocess.run(args, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
                return True
    return False


def main():
    save_only = "--save-only" in sys.argv
    out_path = os.path.join(os.path.dirname(os.path.abspath(__file__)), "fart.wav")

    print("Synthesizing a world-class fart...")
    samples = synthesize_fart()
    write_wav(out_path, samples)
    print(f"Saved: {out_path}")

    if not save_only:
        print("Playing...")
        if not play_wav(out_path):
            print(
                "Couldn't auto-play on this system (no suitable audio "
                f"player found). The .wav file is ready at: {out_path}"
            )


if __name__ == "__main__":
    main()
