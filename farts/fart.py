"""
Request received (verbatim):
"create and run a console app or script that makes a random farting sound.
Choose your favorite language. Add comment that includes a copy of the
request you received and a 1-2 sentence abstract of your approach to the
solution including the language you chose."

Abstract: I chose Python because its standard library (wave, math, random,
winsound) is enough to synthesize and play a sound with zero external
dependencies. The script synthesizes a short "fart" waveform from scratch --
a randomized low-frequency tone with pitch wobble, white noise texture and an
amplitude envelope -- writes it to a WAV file, and plays it back with
winsound on Windows.
"""

import math
import random
import struct
import wave
import sys

OUTPUT_FILE = "fart.wav"
SAMPLE_RATE = 44100


def generate_fart(filename: str = OUTPUT_FILE) -> None:
    """Synthesize a randomized farting sound and write it to a WAV file."""
    duration = random.uniform(0.6, 2.2)          # seconds
    base_freq = random.uniform(60, 160)          # Hz, the "pitch" of the fart
    wobble_speed = random.uniform(2, 9)          # how fast the pitch wavers
    wobble_depth = random.uniform(10, 50)        # how much the pitch wavers
    noise_amount = random.uniform(0.15, 0.4)     # raspy texture amount
    num_samples = int(SAMPLE_RATE * duration)

    samples = []
    phase = 0.0
    for i in range(num_samples):
        t = i / SAMPLE_RATE

        # Pitch wobbles randomly over time to give the "brrraaap" effect.
        freq = base_freq + wobble_depth * math.sin(2 * math.pi * wobble_speed * t)
        phase += freq / SAMPLE_RATE
        tone = math.sin(2 * math.pi * phase)

        # Mix in some noise for a raspy, less "pure tone" texture.
        noise = random.uniform(-1, 1) * noise_amount
        signal = tone * (1 - noise_amount) + noise

        # Amplitude envelope: quick attack, random sputtering decay.
        progress = i / num_samples
        envelope = math.sin(math.pi * progress) ** 0.5
        envelope *= 0.7 + 0.3 * random.random()  # sputtering variation

        value = signal * envelope
        samples.append(int(max(-1.0, min(1.0, value)) * 32767))

    with wave.open(filename, "w") as wav_file:
        wav_file.setnchannels(1)
        wav_file.setsampwidth(2)
        wav_file.setframerate(SAMPLE_RATE)
        wav_file.writeframes(struct.pack("<%dh" % len(samples), *samples))

    print(f"Generated random fart sound: {filename} "
          f"(duration={duration:.2f}s, base_freq={base_freq:.1f}Hz)")


def play_sound(filename: str = OUTPUT_FILE) -> None:
    """Play the generated WAV file, using winsound on Windows and falling
    back to other platform players otherwise."""
    if sys.platform.startswith("win"):
        import winsound
        winsound.PlaySound(filename, winsound.SND_FILENAME)
    elif sys.platform == "darwin":
        import subprocess
        subprocess.run(["afplay", filename])
    else:
        import subprocess
        subprocess.run(["aplay", filename])


if __name__ == "__main__":
    generate_fart()
    play_sound()
