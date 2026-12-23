#!/usr/bin/env python3
"""
fart.py — a tiny console app that makes a farting sound.

No external dependencies: it synthesizes a crude-but-convincing fart
waveform (layered low-frequency "burbles" with noise and a wobbling
pitch, inside a decaying amplitude envelope), writes it to a WAV file,
and plays it back using the stdlib `winsound` module (Windows).

Usage:
    python fart.py            # generate + play fart.wav
    python fart.py --save out.wav   # also/just save to a custom path
    python fart.py --no-play  # only generate the file, don't play it
"""

import argparse
import math
import random
import struct
import sys
import wave

SAMPLE_RATE = 44100


def make_fart_samples(duration=1.6, seed=None):
    """Return a list of floats in [-1, 1] approximating a fart sound."""
    if seed is not None:
        random.seed(seed)

    n = int(SAMPLE_RATE * duration)
    samples = [0.0] * n

    # A fart is modeled as a handful of overlapping "parps": short bursts
    # of a low, wobbling tone plus noise, each with its own envelope,
    # so the overall sound isn't a flat monotone drone.
    num_bursts = random.randint(3, 5)
    t_cursor = 0.0
    for _ in range(num_bursts):
        burst_len = random.uniform(0.25, 0.55)
        start = t_cursor
        t_cursor += burst_len * random.uniform(0.6, 0.95)  # allow overlap

        base_freq = random.uniform(60, 130)          # low "brass" tone
        wobble_freq = random.uniform(8, 20)           # pitch wobble rate
        wobble_depth = random.uniform(10, 35)

        start_i = int(start * SAMPLE_RATE)
        burst_samples = int(burst_len * SAMPLE_RATE)

        phase = 0.0
        for i in range(burst_samples):
            idx = start_i + i
            if idx >= n:
                break
            local_t = i / SAMPLE_RATE
            # envelope: quick attack, ragged decay
            progress = i / burst_samples
            envelope = (1 - math.exp(-progress * 25)) * math.exp(-progress * 4.5)

            freq = base_freq + wobble_depth * math.sin(2 * math.pi * wobble_freq * local_t)
            phase += 2 * math.pi * freq / SAMPLE_RATE
            tone = math.sin(phase)
            # a bit of a harsher edge (square-ish) for that "brassy" buzz
            tone = math.copysign(abs(tone) ** 0.6, tone)

            noise = random.uniform(-1, 1) * 0.35

            sample = envelope * (0.75 * tone + noise)
            samples[idx] += sample

    # normalize to avoid clipping
    peak = max(1e-9, max(abs(s) for s in samples))
    samples = [s / peak * 0.9 for s in samples]

    # gentle low-pass smoothing so it doesn't sound like static
    smoothed = []
    acc = 0.0
    alpha = 0.25
    for s in samples:
        acc = acc + alpha * (s - acc)
        smoothed.append(acc)

    return smoothed


def write_wav(path, samples, sample_rate=SAMPLE_RATE):
    with wave.open(path, "w") as wf:
        wf.setnchannels(1)
        wf.setsampwidth(2)  # 16-bit
        wf.setframerate(sample_rate)
        frames = b"".join(
            struct.pack("<h", max(-32768, min(32767, int(s * 32767))))
            for s in samples
        )
        wf.writeframes(frames)


def main():
    parser = argparse.ArgumentParser(description="Make a farting sound.")
    parser.add_argument("--save", default="fart.wav", help="output WAV path")
    parser.add_argument("--seed", type=int, default=None, help="random seed")
    parser.add_argument("--duration", type=float, default=1.6, help="seconds")
    parser.add_argument("--no-play", action="store_true", help="don't play the sound")
    args = parser.parse_args()

    print("Brewing a fart... 💨")
    samples = make_fart_samples(duration=args.duration, seed=args.seed)
    write_wav(args.save, samples)
    print(f"Wrote {args.save}")

    if not args.no_play:
        try:
            import winsound
            winsound.PlaySound(args.save, winsound.SND_FILENAME)
        except Exception as exc:
            print(f"(Couldn't auto-play: {exc}. Open {args.save} manually.)", file=sys.stderr)


if __name__ == "__main__":
    main()
