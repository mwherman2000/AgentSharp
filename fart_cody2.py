"""
Request received (verbatim):
"create and run a console app or script that makes a random farting sound.
Choose your favorite language. Add comment that includes a copy of the
request you received and a 1-2 sentence abstract of your approach to the
solution including the language you chose."

Abstract of approach: I (Cody Pando) chose Python, since its standard
library -- wave, struct, math, random, and winsound on Windows -- is enough
to synthesize a sound from raw samples and play it back with zero external
dependencies or asset files. This script builds a randomized multi-burst
"fart" waveform (a wandering low-frequency tone plus filtered noise under a
per-burst attack/decay envelope, with brief randomized gaps between bursts),
writes it to a WAV file, and plays it immediately.

Run with:
    python fart_cody2.py
"""

import math
import random
import struct
import sys
import wave

SAMPLE_RATE = 44100
OUTPUT_FILE = "fart_cody2.wav"


def synthesize_burst(duration, base_freq):
    """One sputtering burst: wandering low tone + filtered noise, with a
    quick attack and a raggedy decay tail."""
    n = int(SAMPLE_RATE * duration)
    out = []
    phase = 0.0
    noise_state = 0.0
    filt_cutoff = random.uniform(0.1, 0.3)

    for i in range(n):
        progress = i / n
        t = i / SAMPLE_RATE

        # Pitch sags/wobbles a little over the burst.
        freq = base_freq * (1.0 - 0.3 * progress) + math.sin(progress * 11) * 6
        phase += 2 * math.pi * freq / SAMPLE_RATE
        tone = math.sin(phase) + 0.3 * math.sin(phase * 2.0)

        raw_noise = random.uniform(-1, 1)
        noise_state += (raw_noise - noise_state) * filt_cutoff
        noise = noise_state

        # Fast attack, uneven decay so each burst "sputters" out.
        attack = min(1.0, t / 0.015)
        decay = (1.0 - progress) ** 1.3
        envelope = attack * decay

        value = (0.65 * tone + 0.55 * noise) * envelope
        out.append(value)

    return out


def synthesize_fart():
    """Chains a random number of bursts with random gaps into one fart."""
    n_bursts = random.randint(2, 5)
    samples = []
    for k in range(n_bursts):
        base_freq = random.uniform(55, 150)
        duration = random.uniform(0.18, 0.65)
        samples.extend(synthesize_burst(duration, base_freq))
        if k < n_bursts - 1:
            gap_len = int(SAMPLE_RATE * random.uniform(0.02, 0.15))
            samples.extend([0.0] * gap_len)

    peak = max(abs(s) for s in samples) or 1.0
    return [s / peak * 0.92 for s in samples]


def write_wav(path, samples):
    with wave.open(path, "w") as wav_file:
        wav_file.setnchannels(1)
        wav_file.setsampwidth(2)  # 16-bit PCM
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
        import subprocess
        subprocess.run(["afplay", path])
    else:
        import subprocess
        subprocess.run(["aplay", path])


def main():
    random.seed()
    samples = synthesize_fart()
    write_wav(OUTPUT_FILE, samples)
    print(f"Generated random fart sound: {OUTPUT_FILE} "
          f"(duration={len(samples) / SAMPLE_RATE:.2f}s)")
    play_wav(OUTPUT_FILE)
    print("Done.")


if __name__ == "__main__":
    main()
