"""
Request received:
"create and run a console app or script that makes a random farting sound.
Choose your favorite language. Add comment that includes a copy of the
request you received and a 1-2 sentence abstract of your approach to the
solution including the language you chose."

Abstract: I chose Python for its quick, dependency-free scripting on Windows
via the built-in winsound module -- no compiler needed, just run it. The
"fart" is synthesized by stringing together a random number of short,
low-frequency square-wave beeps (via winsound.Beep) with randomized pitch,
duration, and tiny silent gaps, approximating the sputtering, descending-pitch
character of a raspberry/fart sound, accompanied by a randomly chosen
onomatopoeia printed to the console.
"""

import random
import sys
import time

try:
    import winsound
    HAVE_WINSOUND = True
except ImportError:
    HAVE_WINSOUND = False


ONOMATOPOEIA = [
    "PFFFT!",
    "BRAAAAAP!",
    "PBBBBBT!",
    "FRRRRT!",
    "TOOT!",
    "SQUEEEEZE... PBBBT!",
    "BLORT!",
]


def synthesize_fart():
    """Generate a random sequence of low-frequency beeps that approximate
    a comedic fart sound, with randomized pitch/duration per 'pulse'."""
    num_pulses = random.randint(5, 12)
    pulses = []
    base_freq = random.randint(80, 160)  # low, "brassy" starting pitch
    for i in range(num_pulses):
        # pitch wobbles and generally trends downward, like a deflating noise
        drift = random.randint(-15, 5)
        base_freq = max(37, base_freq + drift)  # 37 Hz is winsound's floor
        duration_ms = random.randint(40, 180)
        pulses.append((base_freq, duration_ms))
    return pulses


def play_fart(pulses):
    if not HAVE_WINSOUND:
        print("(no audio device support detected -- here's the sound in text form)")
        return
    for freq, duration_ms in pulses:
        winsound.Beep(freq, duration_ms)
        # tiny random gap between pulses for that sputtering effect
        time.sleep(random.uniform(0, 0.03))


def main():
    print("=" * 40)
    print(random.choice(ONOMATOPOEIA))
    print("=" * 40)
    pulses = synthesize_fart()
    print(f"Generated {len(pulses)} pulses: {pulses}")
    play_fart(pulses)
    print("...and it's gone. :)")


if __name__ == "__main__":
    sys.exit(main() or 0)
