"""
Request received:
"create and run a console app or script that makes a random farting sound.
Choose your favorite language. Add comment that includes a copy of the
request you received and a 1-2 sentence abstract of your approach to the
solution including the language you chose."

Abstract: Written in Python (stdlib only: random, struct, math, wave,
winsound) because it lets me synthesize raw PCM samples and play them
back in one self-contained script with no external audio libraries.
Approach: build a short noise-driven waveform whose amplitude envelope is
a randomized multi-"pulse" shape (simulating sputtering) riding on a
low-frequency rumble tone with randomized pitch, duration, and pulse
count, write it to a temp .wav, and play it via winsound.
"""

import math
import random
import struct
import wave
import tempfile
import os
import winsound

SAMPLE_RATE = 44100


def synth_fart(duration=None, base_freq=None, pulses=None):
    duration = duration or random.uniform(0.6, 1.6)
    base_freq = base_freq or random.uniform(60, 150)
    pulses = pulses or random.randint(2, 6)

    n_samples = int(SAMPLE_RATE * duration)
    samples = []

    # Randomized pulse envelope centers/widths to fake sputtering.
    pulse_centers = sorted(random.uniform(0.05, 0.95) for _ in range(pulses))
    pulse_widths = [random.uniform(0.03, 0.12) for _ in range(pulses)]

    rng_state = random.Random()

    for i in range(n_samples):
        t = i / SAMPLE_RATE
        frac = t / duration

        # Overall envelope: quick attack, slow decay.
        overall_env = math.exp(-3.0 * frac) * (1.0 - math.exp(-40.0 * frac))

        # Pulse envelope: sum of gaussian bumps for sputtering effect.
        pulse_env = 0.0
        for c, w in zip(pulse_centers, pulse_widths):
            pulse_env += math.exp(-((frac - c) ** 2) / (2 * w * w))
        pulse_env = min(1.0, 0.4 + 0.6 * pulse_env)

        # Tone: a wobbling low frequency sawtooth-ish rumble.
        wobble = 1.0 + 0.15 * math.sin(2 * math.pi * 7 * t)
        freq = base_freq * wobble * (1.0 - 0.3 * frac)
        phase = (t * freq) % 1.0
        tone = 2.0 * phase - 1.0  # sawtooth

        # Noise layer for the "raspy" texture.
        noise = rng_state.uniform(-1.0, 1.0)

        sample = overall_env * pulse_env * (0.65 * tone + 0.35 * noise)
        samples.append(sample)

    # Normalize and convert to 16-bit PCM.
    peak = max(abs(s) for s in samples) or 1.0
    frames = b"".join(
        struct.pack("<h", int(max(-1.0, min(1.0, s / peak)) * 32767))
        for s in samples
    )
    return frames


def main():
    frames = synth_fart()
    fd, path = tempfile.mkstemp(suffix=".wav")
    os.close(fd)
    try:
        with wave.open(path, "wb") as wf:
            wf.setnchannels(1)
            wf.setsampwidth(2)
            wf.setframerate(SAMPLE_RATE)
            wf.writeframes(frames)
        print(f"Generated fart sound: {path}")
        winsound.PlaySound(path, winsound.SND_FILENAME)
        print("Played.")
    finally:
        pass  # leave the file in place so it can be inspected/replayed


if __name__ == "__main__":
    main()
