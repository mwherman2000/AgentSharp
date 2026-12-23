"""
fart.py - a tiny, dependency-free fart-sound synthesizer.

Generates a .wav file from scratch (sine/harmonic "buzz" + noise + a
decaying envelope) and plays it back. Pure Python standard library only
(wave, struct, math, random, winsound) -- nothing to pip install.

Usage:
    python fart.py
"""

import math
import random
import struct
import sys
import wave


def generate_fart(filename: str = "fart.wav", duration: float = 1.6, sample_rate: int = 44100) -> str:
    n_samples = int(duration * sample_rate)
    amplitude = 32767
    samples = []
    base_freq = 130.0  # starting pitch, Hz

    for i in range(n_samples):
        t = i / sample_rate
        progress = i / n_samples

        # Pitch drifts downward over time -> the classic "dying" tail,
        # with a little jitter so it doesn't sound like a pure tone.
        freq = base_freq * (1 - 0.55 * progress) + random.uniform(-4, 4)

        # Fast tremolo gives it that "brrrt" raspberry buzz texture.
        buzz = 1.0 + 0.5 * math.sin(2 * math.pi * 45 * t)

        # Core tone: a few stacked harmonics instead of a plain sine,
        # for a rougher, less musical timbre.
        phase = 2 * math.pi * freq * t
        tone = (
            math.sin(phase)
            + 0.5 * math.sin(2 * phase)
            + 0.3 * math.sin(3 * phase)
        )

        # A touch of noise for "moist" realism.
        noise = random.uniform(-1, 1) * 0.25

        # Envelope: quick attack, wobbly sustain, fade-out tail.
        if progress < 0.05:
            env = progress / 0.05
        elif progress > 0.8:
            env = max(0.0, 1 - (progress - 0.8) / 0.2)
        else:
            env = 1.0
        env *= 0.85 + 0.15 * math.sin(2 * math.pi * 7 * t)

        sample = env * buzz * (tone * 0.6 + noise)
        sample = max(-1.0, min(1.0, sample))
        samples.append(int(sample * amplitude))

    with wave.open(filename, "w") as wav_file:
        wav_file.setnchannels(1)
        wav_file.setsampwidth(2)
        wav_file.setframerate(sample_rate)
        wav_file.writeframes(b"".join(struct.pack("<h", s) for s in samples))

    return filename


def play(filename: str) -> None:
    if sys.platform.startswith("win"):
        try:
            import winsound
            winsound.PlaySound(filename, winsound.SND_FILENAME)
            return
        except Exception as exc:  # pragma: no cover
            print(f"(couldn't auto-play via winsound: {exc})")
    else:
        # Best-effort on non-Windows platforms.
        import subprocess
        for player in (["afplay"], ["aplay"], ["xdg-open"]):
            try:
                subprocess.run(player + [filename], check=True)
                return
            except Exception:
                continue
    print(f"Auto-play unavailable -- open {filename} manually to hear it.")


if __name__ == "__main__":
    path = generate_fart()
    print(f"Generated {path}")
    play(path)
