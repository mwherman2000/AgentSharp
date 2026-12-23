"""
Original request received:
"create and run a console app or script that makes a random farting sound.
Choose your favorite language. Add comment that includes a copy of the
request you received and a 1-2 sentence abstract of your approach to the
solution including the language you chose."

Approach abstract:
Written in Python (my pick here, mainly because it ships with Windows'
built-in winsound module, so no extra audio libraries are needed). The
script fakes a "fart" by chaining several short, randomized low-frequency
beeps of varying pitch and duration back-to-back through winsound.Beep,
which is a crude but genuinely audible stand-in for a real sampled sound.
"""

import random
import winsound

def fart():
    # A fart isn't one tone -- it's a burst of irregular low rumbles.
    # Simulate that with 6-12 randomized low-frequency beeps in quick succession.
    segments = random.randint(6, 12)
    for _ in range(segments):
        freq = random.randint(80, 220)       # low, "raspy" frequency range
        duration = random.randint(40, 180)   # short, irregular durations (ms)
        winsound.Beep(freq, duration)

if __name__ == "__main__":
    fart()
    print("PBBBBBT. (random fart sound played)")
