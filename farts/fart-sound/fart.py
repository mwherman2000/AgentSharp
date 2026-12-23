"""
fart.py - a tiny, dependency-free "fart sound" synthesizer.

Generates a short, rude, low-frequency rumble with random "sputtering"
dips and some noise mixed in, writes it to a WAV file, then plays it
(on Windows, via the standard-library `winsound` module).

Usage:
    python fart.py
    python fart.py --duration 2.0 --out boom.wav
"""

import argparse
import math
import os
import random
import struct
import sys
import wave


def generate_fart(filename: str = "fart.wav", duration: float = 1.2,
                   sample_rate: int = 44100, seed: int | None = None) -> str:
    """Synthesize a farting sound and write it as a 16-bit mono WAV file."""
    if seed is not None:
        random.seed(seed)

    n_samples = int(duration * sample_rate)
    base_freq = 90.0  # low rumble, in Hz

    samples = []
    for i in range(n_samples):
        t = i / sample_rate

        # Wobble the pitch over time so it doesn't sound like a pure tone.
        freq = base_freq + 40 * math.sin(2 * math.pi * 7 * t) + random.uniform(-5, 5)

        # Quick attack, long decaying tail -> classic "brrrt" shape.
        attack = min(1.0, t * 20)
        decay = max(0.0, 1 - (t / duration) ** 1.5)
        envelope = attack * decay

        # Random brief dips/dropouts give it a sputtering, organic feel.
        sputter = 1.0 if random.random() > 0.05 else 0.3

        tone = (
            0.6 * math.sin(2 * math.pi * freq * t)
            + 0.3 * math.sin(2 * math.pi * freq * 2 * t)
            + 0.3 * random.uniform(-1, 1)  # noise component
        )

        sample = max(-1.0, min(1.0, envelope * sputter * tone))
        samples.append(int(sample * 32767))

    with wave.open(filename, "w") as wf:
        wf.setnchannels(1)
        wf.setsampwidth(2)
        wf.setframerate(sample_rate)
        wf.writeframes(b"".join(struct.pack("<h", s) for s in samples))

    return filename


def play(filename: str) -> None:
    if sys.platform.startswith("win"):
        try:
            import winsound
            winsound.PlaySound(filename, winsound.SND_FILENAME)
            return
        except Exception as exc:  # no audio device, etc.
            print(f"(couldn't auto-play: {exc})")
    else:
        # Best-effort on non-Windows platforms; no stdlib player exists,
        # so just tell the user where the file is.
        print("Auto-play is only wired up for Windows (winsound) right now.")
    print(f"Open {os.path.abspath(filename)} to hear it.")


def main() -> None:
    parser = argparse.ArgumentParser(description="Generate (and play) a farting sound.")
    parser.add_argument("--duration", type=float, default=1.2, help="length in seconds")
    parser.add_argument("--out", default="fart.wav", help="output WAV filename")
    parser.add_argument("--seed", type=int, default=None, help="random seed, for reproducibility")
    args = parser.parse_args()

    path = generate_fart(args.out, args.duration, seed=args.seed)
    print(f"Generated {path}")
    play(path)


if __name__ == "__main__":
    main()
