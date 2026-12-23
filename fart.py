#!/usr/bin/env python3
"""
fart.py - a tiny, dependency-free console app that synthesizes and plays
a farting sound.

Why Python: the built-in `wave` + `array` modules are enough to build a
real WAV file sample-by-sample, no numpy/pyaudio/etc. needed, and on
Windows `winsound` can play it with zero extra installs. That makes this
a single-file script that "just runs" with a stock Python install.

How the sound is made: a fart is basically a short burst of low-frequency,
slightly noisy, amplitude- and pitch-wobbling air pressure. We approximate
that with:
  - a fundamental tone that wanders between ~70-150 Hz (the "buzz")
  - a handful of harmonics for body/timbre
  - mixed-in white noise for the "wet" rasp
  - an amplitude envelope (fast attack, slow uneven decay) so it trails
    off unevenly instead of just stopping
  - a random overall duration and pitch wobble so repeated runs don't
    sound identical

Usage:
    python fart.py            # play one randomized fart, write fart.wav
    python fart.py --count 3  # play three in a row
    python fart.py --no-play  # just write fart.wav, don't try to play it
"""

import argparse
import array
import math
import random
import sys
import wave

SAMPLE_RATE = 44100


def synthesize_fart(duration=None, seed=None):
    """Return an array('h') of 16-bit PCM samples for one fart sound."""
    rng = random.Random(seed)
    duration = duration or rng.uniform(0.6, 1.8)
    n_samples = int(SAMPLE_RATE * duration)

    samples = array.array("h")

    # Base pitch wanders slowly over the duration (a few random control
    # points, linearly interpolated) so the tone "warbles" instead of
    # holding one flat note.
    n_ctrl = max(2, int(duration * rng.uniform(2, 4)))
    ctrl_freqs = [rng.uniform(70, 150) for _ in range(n_ctrl)]

    def base_freq(t_frac):
        pos = t_frac * (n_ctrl - 1)
        i = min(int(pos), n_ctrl - 2) if n_ctrl > 1 else 0
        frac = pos - i
        f0, f1 = ctrl_freqs[i], ctrl_freqs[min(i + 1, n_ctrl - 1)]
        return f0 + (f1 - f0) * frac

    phase = 0.0
    noise_state = 0.0

    for n in range(n_samples):
        t = n / SAMPLE_RATE
        t_frac = n / n_samples

        freq = base_freq(t_frac)
        phase += 2 * math.pi * freq / SAMPLE_RATE

        # Fundamental + a couple of cheap harmonics for a "brassy" buzz.
        tone = (
            math.sin(phase)
            + 0.5 * math.sin(2 * phase)
            + 0.25 * math.sin(3 * phase)
        )

        # Lightly filtered noise (simple leaky integrator) for the "wet" rasp.
        raw_noise = rng.uniform(-1, 1)
        noise_state = noise_state * 0.85 + raw_noise * 0.15
        noise = noise_state

        signal = 0.75 * tone + 0.6 * noise

        # Envelope: quick attack, then a lumpy decay with a couple of
        # little resurgences so it doesn't fade out perfectly smoothly.
        attack = min(1.0, t / 0.03)
        decay = (1 - t_frac) ** 1.5
        wobble = 1 + 0.25 * math.sin(2 * math.pi * 7 * t_frac)
        envelope = attack * decay * wobble

        value = signal * envelope

        # Soft clip to avoid harsh digital clipping, then scale to int16.
        value = max(-1.0, min(1.0, value))
        samples.append(int(value * 32000))

    return samples


def write_wav(path, samples):
    with wave.open(path, "wb") as wf:
        wf.setnchannels(1)
        wf.setsampwidth(2)  # 16-bit
        wf.setframerate(SAMPLE_RATE)
        wf.writeframes(samples.tobytes())


def play_wav(path):
    if sys.platform.startswith("win"):
        try:
            import winsound

            winsound.PlaySound(path, winsound.SND_FILENAME)
            return True
        except Exception as exc:  # pragma: no cover - best effort playback
            print(f"(couldn't play audio via winsound: {exc})")
            return False
    else:
        # Best-effort on macOS/Linux using common command-line players.
        import shutil
        import subprocess

        for player in ("afplay", "aplay", "paplay"):
            if shutil.which(player):
                subprocess.run([player, path])
                return True
        print("(no audio player found; wav file was still written)")
        return False


def main():
    parser = argparse.ArgumentParser(description="Make a farting sound.")
    parser.add_argument("--count", type=int, default=1, help="how many to play")
    parser.add_argument("--out", default="fart.wav", help="output WAV path")
    parser.add_argument("--no-play", action="store_true", help="only write the file")
    parser.add_argument("--seed", type=int, default=None, help="RNG seed")
    args = parser.parse_args()

    for i in range(args.count):
        seed = None if args.seed is None else args.seed + i
        samples = synthesize_fart(seed=seed)
        path = args.out if args.count == 1 else f"{args.out[:-4]}_{i+1}.wav"
        write_wav(path, samples)
        print(f"Wrote {path} ({len(samples) / SAMPLE_RATE:.2f}s)")
        if not args.no_play:
            play_wav(path)


if __name__ == "__main__":
    main()
