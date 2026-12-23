/*
 * fart-cody.c - Cody Pando's fourth entry in the house fart-sound collection
 * (after fart-cody.py, fart-cody.rs, fart-cody.js), this time in C.
 *
 * No external libraries beyond the C standard library and, on Windows,
 * winmm.dll (for real synchronous playback via PlaySoundA) - everything
 * else, including the PRNG and the WAV writer, is hand-rolled.
 *
 * Where the earlier entries went with chained toots (Python), a single
 * pitch-bent "brraaap" with popcorn crackle (Rust), and a detuned
 * beating-oscillator squelch (JS), this one models a "double-barrel":
 * one short sharp plosive toot immediately followed by a longer,
 * lower, rumbling tail - like someone who really had two things to
 * say and only paused once.
 *
 * Build:
 *     gcc fart-cody.c -o fart-cody.exe -lwinmm -lm        (Windows / MinGW)
 *     gcc fart-cody.c -o fart-cody -lm                     (Linux/macOS, no auto-play)
 *
 * Run:
 *     ./fart-cody.exe                 synthesizes, writes fart-cody-c.wav, plays it
 *     ./fart-cody.exe --no-play       just writes the WAV
 *     ./fart-cody.exe --save x.wav    choose the output path
 */

#include <math.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <time.h>

#ifdef _WIN32
#include <windows.h>
#include <mmsystem.h>
#endif

#define SAMPLE_RATE 44100
#define PI 3.14159265358979323846

/* Small xorshift64* PRNG so we don't depend on libc rand()'s quality. */
static uint64_t rng_state;

static void rng_seed(uint64_t seed) {
    rng_state = seed ? seed : 0x9E3779B97F4A7C15ULL;
}

static uint64_t rng_next(void) {
    uint64_t x = rng_state;
    x ^= x << 13;
    x ^= x >> 7;
    x ^= x << 17;
    rng_state = x;
    return x;
}

/* uniform double in [0, 1) */
static double rng_unit(void) {
    return (double)(rng_next() >> 11) / (double)(1ULL << 53);
}

/* uniform double in [lo, hi) */
static double rng_range(double lo, double hi) {
    return lo + rng_unit() * (hi - lo);
}

typedef struct {
    double *data;
    size_t len;
    size_t cap;
} Samples;

static void samples_init(Samples *s) {
    s->len = 0;
    s->cap = SAMPLE_RATE * 4;
    s->data = (double *)malloc(s->cap * sizeof(double));
}

static void samples_push(Samples *s, double v) {
    if (s->len >= s->cap) {
        s->cap *= 2;
        s->data = (double *)realloc(s->data, s->cap * sizeof(double));
    }
    s->data[s->len++] = v;
}

/* Renders one segment ("toot" or "rumble tail") into the buffer. is_plosive
 * gives it a sharp click attack; otherwise it rises smoothly. */
static void synth_segment(Samples *out, double duration, double base_freq,
                           double freq_droop, int plosive) {
    size_t n = (size_t)(SAMPLE_RATE * duration);
    double phase = 0.0;
    double filt = 0.0;
    double filt_cut = rng_range(0.08, 0.18);

    for (size_t i = 0; i < n; i++) {
        double t = (double)i / SAMPLE_RATE;
        double progress = (double)i / (double)n;

        double freq = base_freq * (1.0 - freq_droop * progress) + rng_range(-3, 3);
        phase += 2.0 * PI * freq / SAMPLE_RATE;

        /* Buzzy tone: fundamental plus a couple of harmonics. */
        double tone = sin(phase) * 0.55 + sin(phase * 2.0) * 0.25 + sin(phase * 3.0) * 0.1;

        /* Low-passed noise for the wet, textured body. */
        double raw_noise = rng_range(-1.0, 1.0);
        filt += (raw_noise - filt) * filt_cut;

        double attack;
        if (plosive) {
            /* Sharp click: near-instant rise, then a quick partial settle. */
            attack = (t < 0.004) ? 1.0 : fmax(0.0, 1.0 - (t - 0.004) / 0.02);
            attack = fmax(attack, fmin(1.0, t / 0.008));
        } else {
            attack = fmin(1.0, t / 0.05);
        }
        double decay = pow(1.0 - progress, 1.3);
        double envelope = attack * decay;

        samples_push(out, (tone * 0.65 + filt * 0.55) * envelope);
    }
}

static Samples synthesize_fart(void) {
    Samples s;
    samples_init(&s);

    /* First: a sharp, higher toot (the "pop"). */
    double pop_freq = rng_range(140.0, 190.0);
    synth_segment(&s, rng_range(0.12, 0.22), pop_freq, 0.3, 1);

    /* A tiny gap, like a breath between the two parts. */
    int gap = (int)(SAMPLE_RATE * rng_range(0.02, 0.05));
    for (int i = 0; i < gap; i++) samples_push(&s, 0.0);

    /* Then: a longer, lower rumbling tail. */
    double tail_freq = rng_range(55.0, 95.0);
    synth_segment(&s, rng_range(0.8, 1.3), tail_freq, 0.45, 0);

    /* Normalize to avoid clipping. */
    double peak = 1e-9;
    for (size_t i = 0; i < s.len; i++) {
        double a = fabs(s.data[i]);
        if (a > peak) peak = a;
    }
    for (size_t i = 0; i < s.len; i++) s.data[i] = (s.data[i] / peak) * 0.92;

    return s;
}

static void write_le16(FILE *f, int16_t v) { fwrite(&v, sizeof(v), 1, f); }
static void write_le32(FILE *f, int32_t v) { fwrite(&v, sizeof(v), 1, f); }

static int write_wav(const char *path, const Samples *s) {
    FILE *f = fopen(path, "wb");
    if (!f) return 0;

    int32_t data_size = (int32_t)(s->len * 2);
    int32_t byte_rate = SAMPLE_RATE * 2;

    fwrite("RIFF", 1, 4, f);
    write_le32(f, 36 + data_size);
    fwrite("WAVE", 1, 4, f);

    fwrite("fmt ", 1, 4, f);
    write_le32(f, 16);
    write_le16(f, 1);  /* PCM */
    write_le16(f, 1);  /* mono */
    write_le32(f, SAMPLE_RATE);
    write_le32(f, byte_rate);
    write_le16(f, 2);  /* block align */
    write_le16(f, 16); /* bits per sample */

    fwrite("data", 1, 4, f);
    write_le32(f, data_size);

    for (size_t i = 0; i < s->len; i++) {
        double clamped = s->data[i];
        if (clamped > 1.0) clamped = 1.0;
        if (clamped < -1.0) clamped = -1.0;
        int16_t v = (int16_t)(clamped * 32767.0);
        write_le16(f, v);
    }

    fclose(f);
    return 1;
}

static int play_wav(const char *path) {
#ifdef _WIN32
    return PlaySoundA(path, NULL, SND_FILENAME | SND_SYNC) ? 1 : 0;
#else
    char cmd[1024];
    const char *players[] = {"afplay", "aplay", "paplay"};
    for (size_t i = 0; i < 3; i++) {
        snprintf(cmd, sizeof(cmd), "%s '%s' >/dev/null 2>&1", players[i], path);
        if (system(cmd) == 0) return 1;
    }
    return 0;
#endif
}

int main(int argc, char **argv) {
    const char *save_path = "fart-cody-c.wav";
    int no_play = 0;

    for (int i = 1; i < argc; i++) {
        if (strcmp(argv[i], "--no-play") == 0) {
            no_play = 1;
        } else if (strcmp(argv[i], "--save") == 0 && i + 1 < argc) {
            save_path = argv[++i];
            i++;
        }
    }

    rng_seed((uint64_t)time(NULL) ^ ((uint64_t)clock() << 16));

    printf("Synthesizing a double-barrel brraaap in C...\n");
    Samples s = synthesize_fart();

    if (!write_wav(save_path, &s)) {
        fprintf(stderr, "Failed to write %s\n", save_path);
        free(s.data);
        return 1;
    }
    printf("Wrote %s\n", save_path);

    if (!no_play) {
        if (!play_wav(save_path)) {
            fprintf(stderr, "Could not auto-play audio here; open %s manually.\n", save_path);
        }
    }

    free(s.data);
    return 0;
}
