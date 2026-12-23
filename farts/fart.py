#!/usr/bin/env python3
"""
fart.py - A console app that makes a farting sound.

On Windows it uses the built-in `winsound` module to synthesize a
sputtering, low-frequency "fart" using a burst of short beeps with
randomized pitch and duration. On other platforms it falls back to
printing an ASCII-art rendition (and tries to beep via the terminal
bell) since there's no standard cross-platform audio synth library
without extra dependencies.

Usage:
    python fart.py
"""

import random
import sys
import time


ASCII_FART = r"""
        .-===-.
       /        \
      |  .-===-. |        ~ PFFFFFRRRRT ~
      | /       \|
      |/  o   o  \
      |    <      |
       \   --'   /
        '-.___.-'
"""


def windows_fart():
    import winsound

    print(ASCII_FART)
    print("Bracing for impact...")
    time.sleep(0.3)

    # A fart is basically a series of short, low, irregular pulses that
    # trail off in pitch and volume (duration here stands in for "volume"
    # since winsound.Beep can't control amplitude).
    num_pulses = random.randint(8, 14)
    base_freq = random.randint(80, 140)

    for i in range(num_pulses):
        # Pitch wobbles downward overall, with randomness per pulse
        trend = int((base_freq * 1.5) * (1 - i / num_pulses))
        freq = max(37, trend + random.randint(-20, 20))
        duration = random.randint(60, 220)
        winsound.Beep(freq, duration)
        time.sleep(random.uniform(0.0, 0.05))

    print("...and relief. ~")


def fallback_fart():
    print(ASCII_FART)
    print("\a")  # terminal bell, best effort on non-Windows
    frames = [
        "p",
        "pf",
        "pfft",
        "pffffrrrt",
        "PFFFFFRRRRRT",
        "...bwaaaaaaap...",
        "*silence*",
    ]
    for f in frames:
        print(f)
        time.sleep(0.25)


def main():
    if sys.platform.startswith("win"):
        try:
            windows_fart()
            return
        except Exception as exc:  # pragma: no cover - defensive fallback
            print(f"(winsound unavailable: {exc}, falling back)")

    fallback_fart()


if __name__ == "__main__":
    main()
