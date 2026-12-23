#!/usr/bin/env bash
# fart.sh — a farting sound, synthesized from scratch in pure Bash + awk.
#
# No audio libraries, no numpy, no third-party anything: this script builds a
# real 16-bit PCM WAV file one sample at a time (sine waves, wobbling pitch,
# harmonics and bursts of noise), writes the raw bytes with awk's printf("%c"),
# and then plays it with whatever player is available on your system.
#
# Usage:
#   ./fart.sh                 # synth + play a fart
#   ./fart.sh --save out.wav  # synth + play, and keep the WAV file
#   ./fart.sh --no-play        # just synth the WAV, don't try to play it

set -euo pipefail

SAVE_PATH=""
DO_PLAY=1
OUT="$(mktemp --suffix=.wav 2>/dev/null || echo "/tmp/fart_$$.wav")"

while [[ $# -gt 0 ]]; do
    case "$1" in
        --save) SAVE_PATH="$2"; shift 2 ;;
        --no-play) DO_PLAY=0; shift ;;
        *) echo "Unknown argument: $1" >&2; exit 1 ;;
    esac
done

RATE=22050          # sample rate (Hz) — modest, keeps the script fast
DURATION=1.4         # seconds
SEED=$RANDOM

echo "Synthesizing a fart (${DURATION}s @ ${RATE}Hz)..."

# --- 1. Generate raw 16-bit PCM samples with awk --------------------------
#
# The "fart" model:
#   - a fundamental frequency that starts low-ish and wobbles/decays
#     (a slide whistle sound is basically what a fart *is*, acoustically)
#   - a couple of harmonics on top for buzziness
#   - amplitude envelope: quick attack, bumpy sustain (several "pulses"),
#     tapering decay
#   - a dash of filtered noise mixed in so it doesn't sound like a pure tone
#
# Everything is integer/float math awk can do natively; LC_ALL=C makes
# printf("%c", n) emit a single raw byte (0-255) instead of a UTF-8 sequence.
NUM_SAMPLES=$(awk -v r="$RATE" -v d="$DURATION" 'BEGIN{printf "%d", r*d}')

LC_ALL=C awk -v rate="$RATE" -v n="$NUM_SAMPLES" -v seed="$SEED" '
    function clamp(x, lo, hi) { return x < lo ? lo : (x > hi ? hi : x) }
    BEGIN {
        srand(seed);
        pi = 3.14159265358979323846;
        phase1 = 0; phase2 = 0; phase3 = 0;

        for (i = 0; i < n; i++) {
            t = i / rate;
            frac = i / n;  # 0..1 progress through the fart

            # Base pitch: starts around 110Hz, wobbles with a slow LFO,
            # and generally droops downward (the classic decaying "honk").
            base = 95 + 55 * (1 - frac) + 18 * sin(2*pi*5.3*t) + 9*sin(2*pi*1.7*t);

            # A few extra "pulses" of pitch/volume to break up the tone,
            # like the gurgly multi-stage nature of the real thing.
            pulse = sin(2*pi*3.1*t) * sin(2*pi*0.9*t);

            f1 = base * (1 + 0.04*pulse);
            f2 = f1 * 2.01;     # slightly detuned harmonic -> buzz
            f3 = f1 * 3.0;

            phase1 += 2*pi*f1/rate;
            phase2 += 2*pi*f2/rate;
            phase3 += 2*pi*f3/rate;

            tone = 0.60*sin(phase1) + 0.25*sin(phase2) + 0.15*sin(phase3);

            # Noise component (raspy texture), low-pass-ish by averaging
            # with the previous noise sample.
            raw_noise = (rand()*2 - 1);
            noise = 0.5*raw_noise + 0.5*prev_noise;
            prev_noise = noise;

            signal = 0.78*tone + 0.30*noise;

            # Envelope: fast attack, bumpy sustain, fade-out tail.
            attack = (frac < 0.03) ? (frac/0.03) : 1.0;
            release = (frac > 0.80) ? (1.0 - (frac-0.80)/0.20) : 1.0;
            bump = 0.85 + 0.15*sin(2*pi*4.0*t + 1.0);
            env = attack * release * bump;

            sample = signal * env * 0.9;
            sample = clamp(sample, -1.0, 1.0);

            ival = int(sample * 32767);
            if (ival < 0) ival += 65536;   # two-s complement in 16 bits

            lo = ival % 256;
            hi = int(ival/256) % 256;
            printf "%c%c", lo, hi;
        }
    }
' > /tmp/fart_pcm_$$.raw

PCM_FILE="/tmp/fart_pcm_$$.raw"
DATA_SIZE=$(wc -c < "$PCM_FILE")
BYTE_RATE=$((RATE*2))
RIFF_SIZE=$((36 + DATA_SIZE))

# --- 2. Prepend a standard 44-byte WAV header -----------------------------
LC_ALL=C awk -v riff_size="$RIFF_SIZE" -v rate="$RATE" -v byte_rate="$BYTE_RATE" -v data_size="$DATA_SIZE" '
    function le16(v,   b0,b1) { b0 = v%256; b1=int(v/256)%256; printf "%c%c", b0, b1 }
    function le32(v,   b0,b1,b2,b3) {
        b0 = v%256; v=int(v/256);
        b1 = v%256; v=int(v/256);
        b2 = v%256; v=int(v/256);
        b3 = v%256;
        printf "%c%c%c%c", b0, b1, b2, b3
    }
    BEGIN {
        printf "RIFF"; le32(riff_size); printf "WAVE"
        printf "fmt "; le32(16)
        le16(1)        # PCM
        le16(1)        # mono
        le32(rate)
        le32(byte_rate)
        le16(2)        # block align (1 channel * 16 bits/8)
        le16(16)       # bits per sample
        printf "data"; le32(data_size)
    }
' > "$OUT"

cat "$PCM_FILE" >> "$OUT"
rm -f "$PCM_FILE"

echo "Done: $(wc -c < "$OUT") bytes of pure, unfiltered artisanal fart."

if [[ -n "$SAVE_PATH" ]]; then
    cp "$OUT" "$SAVE_PATH"
    echo "Saved to $SAVE_PATH"
fi

if [[ "$DO_PLAY" -eq 1 ]]; then
    if command -v ffplay >/dev/null 2>&1; then
        ffplay -nodisp -autoexit -loglevel quiet "$OUT"
    elif command -v aplay >/dev/null 2>&1; then
        aplay -q "$OUT"
    elif command -v paplay >/dev/null 2>&1; then
        paplay "$OUT"
    elif command -v afplay >/dev/null 2>&1; then
        afplay "$OUT"
    elif command -v powershell.exe >/dev/null 2>&1; then
        WIN_PATH="$(cygpath -w "$OUT" 2>/dev/null || echo "$OUT")"
        powershell.exe -NoProfile -Command "(New-Object Media.SoundPlayer '$WIN_PATH').PlaySync();"
    else
        echo "No audio player found (tried ffplay, aplay, paplay, afplay, powershell)." >&2
        echo "The WAV file is at: $OUT" >&2
    fi
fi

if [[ -z "$SAVE_PATH" ]]; then
    rm -f "$OUT"
fi
