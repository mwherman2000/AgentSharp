#!/usr/bin/env python3
"""
fart.py -- a console app that synthesizes and plays a fart sound.

No external dependencies: it builds a WAV file from scratch using only the
Python standard library (math, random, struct, wave) and then plays it.

Usage:
    python fart.py                    # generate + play a randomized fart
    python fart.py --save out.wav     # save to a file (and still play it)
    python fart.py --save out.wav --no-play   # just save, don't play
    python fart.py --seed 42          # reproducible fart
"""

import argparse
import math
import random
import struct
import sys
import wave
import os
import tempfile

SAMPLE_RATE = 44100


def _generate_pulse(duration, base_freq, wobble, noise_mix, seed=None):
    """Generate one 'toot' as a list of floats in [-1, 1]."""
    rnd = random.Random(seed)
    n = int(SAMPLE_RATE * duration)
    samples = [0.0] * n

    # Brown-ish noise for the 'wet' rasp: integrate white noise then normalize.
    noise = [0.0] * n
    acc = 0.0
    peak = 1e-9
    for i in range(n):
        acc += rnd.uniform(-1, 1)
        acc *= 0.98  # leaky integrator keeps it from wandering off
        noise[i] = acc
        peak = max(peak, abs(acc))
    noise = [v / peak for v in noise]

    phase = 0.0
    for i in range(n):
        t = i / SAMPLE_RATE
        progress = i / n

        # Pitch: starts a bit higher, droops down, with a wobble (vibrato)
        # that makes it sound organic instead of a clean tone.
        pitch_drop = 1.0 - 0.55 * progress
        vibrato = 1.0 + wobble * math.sin(2 * math.pi * 14 * t) * (1 - progress * 0.5)
        freq = base_freq * pitch_drop * vibrato

        phase += freq / SAMPLE_RATE
        phase -= math.floor(phase)

        # Buzzy tone: a few harmonics of a sawtooth-ish wave (gives the
        # "raspberry" timbre instead of a pure sine beep).
        tone = 0.0
        for h, amp in ((1, 1.0), (2, 0.5), (3, 0.3), (4, 0.15)):
            tone += amp * math.sin(2 * math.pi * h * phase)
        tone /= 1.95

        # Amplitude envelope: fast attack, tremolo sustain, decay to 0.
        attack = min(1.0, i / (0.02 * SAMPLE_RATE + 1))
        release = min(1.0, (n - i) / (0.08 * SAMPLE_RATE + 1))
        tremolo = 1.0 + 0.25 * math.sin(2 * math.pi * 30 * t)
        envelope = attack * release * tremolo

        mixed = (1 - noise_mix) * tone + noise_mix * noise[i]
        samples[i] = max(-1.0, min(1.0, mixed * envelope))

    return samples


def make_fart(num_pulses=None, seed=None):
    """Build a whole fart 'performance' as a list of floats in [-1, 1]."""
    rnd = random.Random(seed)
    if num_pulses is None:
        num_pulses = rnd.randint(2, 4)

    all_samples = []
    for i in range(num_pulses):
        duration = rnd.uniform(0.25, 0.9)
        base_freq = rnd.uniform(70, 160)
        wobble = rnd.uniform(0.05, 0.25)
        noise_mix = rnd.uniform(0.25, 0.45)
        all_samples.extend(
            _generate_pulse(duration, base_freq, wobble, noise_mix, seed=rnd.random())
        )
        if i < num_pulses - 1:
            gap = int(SAMPLE_RATE * rnd.uniform(0.05, 0.3))
            all_samples.extend([0.0] * gap)

    return all_samples


def write_wav(path, samples):
    with wave.open(path, "wb") as wav_file:
        wav_file.setnchannels(1)
        wav_file.setsampwidth(2)  # 16-bit
        wav_file.setframerate(SAMPLE_RATE)
        frames = b"".join(
            struct.pack("<h", int(max(-1.0, min(1.0, s)) * 32767)) for s in samples
        )
        wav_file.writeframes(frames)


def play_wav(path):
    if sys.platform.startswith("win"):
        import winsound

        winsound.PlaySound(path, winsound.SND_FILENAME)
    elif sys.platform == "darwin":
        os.system(f'afplay "{path}"')
    else:
        # Try a couple of common Linux players; ignore failure silently.
        if os.system(f'aplay "{path}" >/dev/null 2>&1') != 0:
            os.system(f'paplay "{path}" >/dev/null 2>&1')


def main():
    parser = argparse.ArgumentParser(description="Make a fart sound.")
    parser.add_argument("--save", metavar="FILE", help="save the sound to a .wav file")
    parser.add_argument("--seed", type=int, default=None, help="random seed for reproducibility")
    parser.add_argument("--no-play", action="store_true", help="don't play it, just save/generate")
    args = parser.parse_args()

    samples = make_fart(seed=args.seed)

    if args.save:
        write_wav(args.save, samples)
        print(f"Saved fart to {args.save}")
        out_path = args.save
    else:
        tmp = tempfile.NamedTemporaryFile(suffix=".wav", delete=False)
        tmp.close()
        write_wav(tmp.name, samples)
        out_path = tmp.name

    if not args.no_play:
        print("PFFFFFFFFT...")
        try:
            play_wav(out_path)
        except Exception as exc:  # pragma: no cover
            print(f"(couldn't play audio automatically: {exc})")
            print(f"The sound was written to: {out_path}")
    if not args.save:
        # Clean up the temp file after playing, if we made one.
        try:
            os.remove(out_path)
        except OSError:
            pass


if __name__ == "__main__":
    main()
