"""
Request received:
"create and run a console app or script that makes a random farting sound.
Choose your favorite language. Add comment that includes a copy of the
request you received and a 1-2 sentence abstract of your approach to the
solution including the language you chose."

Abstract of approach:
Using Python (my favorite language for quick scripting), I synthesize a
fart-like sound from scratch with the standard-library `wave` and `random`
modules -- no external assets or packages -- by layering a handful of
randomly pitched, randomly timed low-frequency "pulses" with noise and
amplitude envelopes, write the result to a temporary WAV file, and play it
back with the built-in `winsound` module (Windows) or fall back to opening
it with the default player on other platforms.
"""

import math
import os
import random
import struct
import sys
import tempfile
import wave


SAMPLE_RATE = 44100


def generate_fart_samples():
    """Build a list of float samples (-1.0..1.0) that sound like a random fart."""
    total_duration = random.uniform(0.6, 2.2)
    total_samples = int(SAMPLE_RATE * total_duration)
    samples = [0.0] * total_samples

    # A fart is made of a few overlapping "pulses" of sputtering low-frequency sound.
    num_pulses = random.randint(2, 6)
    cursor = 0.0
    for _ in range(num_pulses):
        pulse_duration = random.uniform(0.15, 0.6)
        start_sample = int(cursor * SAMPLE_RATE)
        pulse_len = int(pulse_duration * SAMPLE_RATE)

        base_freq = random.uniform(60, 180)       # low rumble frequency
        freq_drift = random.uniform(-40, -5)       # frequency sags over the pulse, like a real one
        noise_mix = random.uniform(0.25, 0.55)     # how much raw noise vs tone
        amplitude = random.uniform(0.5, 1.0)

        for i in range(pulse_len):
            idx = start_sample + i
            if idx >= total_samples:
                break
            t = i / SAMPLE_RATE
            progress = i / pulse_len
            freq = base_freq + freq_drift * progress
            tone = math.sin(2 * math.pi * freq * t)
            noise = random.uniform(-1, 1)
            # Envelope: quick attack, slower decay, so each pulse "sputters".
            envelope = math.sin(math.pi * progress) ** 0.5
            value = amplitude * envelope * ((1 - noise_mix) * tone + noise_mix * noise)
            samples[idx] += value

        # Pulses overlap a bit, like a stuttering sequence.
        cursor += pulse_duration * random.uniform(0.5, 0.9)

    # Normalize to avoid clipping.
    peak = max(abs(s) for s in samples) or 1.0
    samples = [s / peak * 0.9 for s in samples]
    return samples


def write_wav(path, samples):
    with wave.open(path, "w") as wav_file:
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
        os.system(f"afplay '{path}'")
    else:
        os.system(f"aplay '{path}' 2>/dev/null || paplay '{path}'")


def main():
    random.seed()  # fresh randomness each run
    samples = generate_fart_samples()
    with tempfile.NamedTemporaryFile(suffix=".wav", delete=False) as tmp:
        wav_path = tmp.name
    write_wav(wav_path, samples)
    print(f"Generated random fart sound: {wav_path}")
    play_wav(wav_path)
    print("Done playing (or attempted to play) the sound.")


if __name__ == "__main__":
    main()
