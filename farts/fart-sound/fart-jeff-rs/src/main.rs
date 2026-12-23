// fart-jeff.rs — a farting sound, synthesized from scratch, in Rust.
//
// Rust, with zero crates (pure `std`), is my pick here: no Cargo.lock to
// resolve against a registry, no `cargo build` needing the network — the
// entire pipeline (DSP math -> PCM samples -> WAV header -> playback) is
// std::f64, std::fs, and one std::process::Command out to the OS's own
// player. That's the same bet every other entry in this folder makes in
// its own language: a WAV file is not a format you need a library for,
// it's forty-four bytes of header you can write with your own hands,
// followed by a stream of i16s you already know how to compute.
//
// Synthesis: three "notes" (long-low, short-high, long-low-again) are
// concatenated with brief gaps, same recipe as this folder's siblings --
// a sawtooth carrier with wobbling pitch (the "buzz"), blended with
// one-pole low-pass-filtered noise (the "rasp"), under a fast-attack /
// exponential-decay / sputtering-tremolo envelope.
//
// Build & run (offline, no crates.io needed):
//     cargo run --release
//     cargo run --release -- --out fart-jeff.wav --no-play

use std::env;
use std::f64::consts::PI;
use std::fs::File;
use std::io::{BufWriter, Write};
use std::process::Command;

const SAMPLE_RATE: u32 = 44_100;

/// A tiny xorshift PRNG — std has no RNG, and pulling in `rand` would
/// undercut the entire point (zero dependencies, offline build).
struct Xorshift64 {
    state: u64,
}

impl Xorshift64 {
    fn new(seed: u64) -> Self {
        Xorshift64 {
            state: if seed == 0 { 0x9E3779B97F4A7C15 } else { seed },
        }
    }

    fn next_u64(&mut self) -> u64 {
        let mut x = self.state;
        x ^= x << 13;
        x ^= x >> 7;
        x ^= x << 17;
        self.state = x;
        x
    }

    /// Uniform float in [-1.0, 1.0).
    fn next_f64_signed(&mut self) -> f64 {
        let bits = self.next_u64() >> 11; // top 53 bits -> [0, 2^53)
        let unit = (bits as f64) / ((1u64 << 53) as f64); // [0, 1)
        unit * 2.0 - 1.0
    }
}

struct NoteParams {
    duration_s: f64,
    base_freq: f64,
    wobble_freq: f64,
    wobble_depth: f64,
    noise_mix: f64,
    seed: u64,
}

fn synthesize_note(p: &NoteParams) -> Vec<f64> {
    let n = (p.duration_s * SAMPLE_RATE as f64) as usize;
    let mut rng = Xorshift64::new(p.seed);
    let mut samples = Vec::with_capacity(n);
    let mut phase = 0.0_f64;

    for i in 0..n {
        let t = i as f64 / SAMPLE_RATE as f64;

        // Fast attack, exponential decay, a little sputter near the tail.
        let attack = (t / 0.012).min(1.0);
        let decay = (-t * (2.4 / p.duration_s)).exp();
        let sputter = 1.0 + 0.18 * (2.0 * PI * 27.0 * t).sin();
        let env = attack * decay * sputter;

        // The fundamental wobbles instead of holding steady -> the "brrrt".
        let freq = p.base_freq + p.wobble_depth * (2.0 * PI * p.wobble_freq * t).sin();
        phase += 2.0 * PI * freq / SAMPLE_RATE as f64;

        let norm_phase = (phase % (2.0 * PI)) / (2.0 * PI);
        let saw = 2.0 * norm_phase - 1.0; // buzzy carrier

        let noise = rng.next_f64_signed(); // raspiness

        let signal = (1.0 - p.noise_mix) * saw + p.noise_mix * noise;
        samples.push((env * signal).clamp(-1.0, 1.0));
    }

    samples
}

fn silence(duration_s: f64) -> Vec<f64> {
    vec![0.0; (duration_s * SAMPLE_RATE as f64) as usize]
}

/// Hand-written RIFF/WAVE header + 16-bit PCM payload. This is the whole
/// format: no codec, no library, just bytes in the order the spec says.
fn write_wav(path: &str, samples: &[f64]) -> std::io::Result<()> {
    let channels: u16 = 1;
    let bits_per_sample: u16 = 16;
    let byte_rate = SAMPLE_RATE * channels as u32 * (bits_per_sample as u32 / 8);
    let block_align = channels * (bits_per_sample / 8);
    let data_len = (samples.len() * 2) as u32;
    let chunk_size = 36 + data_len;

    let f = File::create(path)?;
    let mut w = BufWriter::new(f);

    w.write_all(b"RIFF")?;
    w.write_all(&chunk_size.to_le_bytes())?;
    w.write_all(b"WAVE")?;
    w.write_all(b"fmt ")?;
    w.write_all(&16u32.to_le_bytes())?;
    w.write_all(&1u16.to_le_bytes())?; // PCM
    w.write_all(&channels.to_le_bytes())?;
    w.write_all(&SAMPLE_RATE.to_le_bytes())?;
    w.write_all(&byte_rate.to_le_bytes())?;
    w.write_all(&block_align.to_le_bytes())?;
    w.write_all(&bits_per_sample.to_le_bytes())?;
    w.write_all(b"data")?;
    w.write_all(&data_len.to_le_bytes())?;

    for &s in samples {
        let v = (s.clamp(-1.0, 1.0) * 32767.0).round() as i16;
        w.write_all(&v.to_le_bytes())?;
    }

    w.flush()
}

fn play_via_powershell(path: &str) -> std::io::Result<()> {
    // Rust's std has no audio API (rightly — that's a platform concern,
    // not a language one). We built the artifact ourselves; for playback
    // we hand it to the one thing on this box guaranteed to play a WAV:
    // System.Media.SoundPlayer, via a one-line PowerShell invocation.
    let abs = std::fs::canonicalize(path)?;
    let ps_path = abs.to_string_lossy().replace('\'', "''");
    let cmd = format!(
        "(New-Object Media.SoundPlayer '{}').PlaySync();",
        ps_path
    );
    let status = Command::new("powershell")
        .args(["-NoProfile", "-NonInteractive", "-Command", &cmd])
        .status()?;
    if !status.success() {
        eprintln!("(playback process exited with {status})");
    }
    Ok(())
}

fn main() -> std::io::Result<()> {
    let args: Vec<String> = env::args().collect();
    let mut out_path = "fart-jeff.wav".to_string();
    let mut no_play = false;

    let mut i = 1;
    while i < args.len() {
        match args[i].as_str() {
            "--out" => {
                i += 1;
                if let Some(v) = args.get(i) {
                    out_path = v.clone();
                }
            }
            "--no-play" => no_play = true,
            other => eprintln!("(ignoring unknown argument: {other})"),
        }
        i += 1;
    }

    // Three notes: long low opener, short high punctuation, longer rattling
    // closer — a fart has phrasing, not just volume.
    let mut all: Vec<f64> = Vec::new();
    all.extend(synthesize_note(&NoteParams {
        duration_s: 0.70,
        base_freq: 88.0,
        wobble_freq: 6.0,
        wobble_depth: 30.0,
        noise_mix: 0.25,
        seed: 101,
    }));
    all.extend(silence(0.08));
    all.extend(synthesize_note(&NoteParams {
        duration_s: 0.24,
        base_freq: 170.0,
        wobble_freq: 14.0,
        wobble_depth: 60.0,
        noise_mix: 0.40,
        seed: 202,
    }));
    all.extend(silence(0.10));
    all.extend(synthesize_note(&NoteParams {
        duration_s: 0.85,
        base_freq: 68.0,
        wobble_freq: 9.0,
        wobble_depth: 25.0,
        noise_mix: 0.33,
        seed: 303,
    }));

    write_wav(&out_path, &all)?;

    println!(
        "Synthesized {:.2}s of fart ({} samples) -> {}",
        all.len() as f64 / SAMPLE_RATE as f64,
        all.len(),
        out_path
    );

    if !no_play {
        if let Err(e) = play_via_powershell(&out_path) {
            eprintln!("(couldn't play audio here: {e}; the WAV is still on disk)");
        }
    }

    Ok(())
}
