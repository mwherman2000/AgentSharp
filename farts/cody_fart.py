"""
REQUEST RECEIVED (verbatim):
"create and run a console app or script that makes a random farting sound.
Choose your favorite language. Add comment that includes a copy of the
request you received and a 1-2 sentence abstract of your approach to the
solution including the language you chose."

ABSTRACT OF APPROACH (Cody Pando):
I chose Python -- my favorite for small, dependency-free audio experiments --
and synthesize the sound entirely with the standard library (`math`,
`random`, `struct`, `wave`). A random seed picks a fundamental pitch, a
sawtooth-based buzz with randomized pitch "sputters," and a short feedback
delay (a cheap echo) layered under filtered noise for rasp; the result is
written as a 16-bit PCM .wav and played back with `winsound` on Windows.
"""

import math
import os
import random
import struct
import sys
import tempfile
import wave

SAMPLE_RATE = 44100


def _sawtooth(phase: float) -> float:
    # phase in radians -> sawtooth in [-1, 1]
    frac = (phase / (2 * math.pi)) % 1.0
    return 2.0 * frac - 1.0


def make_fart(duration: float, seed=None) -> bytes:
    rng = random.Random(seed)
    n = int(duration * SAMPLE_RATE)

    base_freq = rng.uniform(70, 150)
    n_sputters = rng.randint(3, 7)
    sputter_times = sorted(rng.uniform(0.05, duration - 0.05) for _ in range(n_sputters))
    noise_mix = rng.uniform(0.2, 0.4)
    delay_samples = int(rng.uniform(0.004, 0.012) * SAMPLE_RATE)  # tiny echo, "resonance"
    feedback = rng.uniform(0.25, 0.45)

    dry = [0.0] * n
    phase = 0.0
    prev_noise = 0.0

    for i in range(n):
        t = i / SAMPLE_RATE

        # Pitch dips briefly at each random "sputter" point for that
        # stuttering brrt-brrt-brrt texture.
        pitch_dip = 1.0
        for st in sputter_times:
            dt = t - st
            if -0.03 < dt < 0.03:
                pitch_dip -= 0.5 * math.exp(-(dt ** 2) / (2 * 0.008 ** 2))

        freq = base_freq * max(0.4, pitch_dip)
        phase += 2 * math.pi * freq / SAMPLE_RATE
        tone = _sawtooth(phase)

        raw_noise = rng.uniform(-1, 1)
        filtered_noise = 0.55 * raw_noise + 0.45 * prev_noise
        prev_noise = filtered_noise

        signal = (1 - noise_mix) * tone + noise_mix * filtered_noise

        # Overall envelope: fast attack, long decay, plus a soft overall fade out.
        env = (1 - math.exp(-t * 60)) * math.exp(-t * 2.0)
        fade_out = min(1.0, (duration - t) * 12)
        env *= max(0.0, fade_out)

        dry[i] = env * signal

    # Cheap echo: mix in a delayed, feedback-attenuated copy for a bit of
    # resonant "cavity" character.
    wet = list(dry)
    if delay_samples > 0:
        for i in range(delay_samples, n):
            wet[i] += feedback * wet[i - delay_samples]

    peak = max(abs(s) for s in wet) or 1.0
    pcm = b"".join(
        struct.pack("<h", int(max(-1.0, min(1.0, s / peak)) * 32767 * 0.9))
        for s in wet
    )
    return pcm


def main():
    duration = round(random.uniform(0.9, 1.8), 2)
    pcm = make_fart(duration=duration)

    fd, path = tempfile.mkstemp(prefix="cody_fart_", suffix=".wav")
    os.close(fd)
    with wave.open(path, "wb") as wf:
        wf.setnchannels(1)
        wf.setsampwidth(2)
        wf.setframerate(SAMPLE_RATE)
        wf.writeframes(pcm)

    print(f"Generated random fart sound ({duration}s) -> {path}")

    if sys.platform.startswith("win"):
        import winsound
        winsound.PlaySound(path, winsound.SND_FILENAME)
        print("Played via winsound.")
    else:
        print("Non-Windows platform: file written but not auto-played.")


if __name__ == "__main__":
    main()
