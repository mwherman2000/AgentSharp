// fart-cody.rs - Cody Pando's second entry in the house fart-sound collection,
// this time in Rust (now that rustc is available in this environment).
//
// No external crates: std only. Synthesizes a single continuous "brraaap"
// (as opposed to the discrete multi-toot approach in fart-cody.py) using a
// low fundamental tone with a rising-then-falling pitch bend, "popcorn"
// crackle noise (short randomized impulses instead of smooth white noise,
// for a grittier texture), and an overall amplitude envelope. Writes a
// 16-bit PCM mono WAV by hand, then shells out to PowerShell's
// System.Media.SoundPlayer to play it (Windows).
//
// Build & run:
//     rustc fart-cody.rs -o fart-cody.exe
//     ./fart-cody.exe
//     ./fart-cody.exe --save out.wav --no-play

use std::env;
use std::f64::consts::PI;
use std::fs::File;
use std::io::{BufWriter, Write};
use std::process::Command;

const SAMPLE_RATE: u32 = 44100;

// Small xorshift PRNG so this stays dependency-free (no `rand` crate).
struct Rng(u64);
impl Rng {
    fn new(seed: u64) -> Self {
        Rng(seed ^ 0x9E3779B97F4A7C15)
    }
    fn next_u64(&mut self) -> u64 {
        let mut x = self.0;
        x ^= x << 13;
        x ^= x >> 7;
        x ^= x << 17;
        self.0 = x;
        x
    }
    // uniform float in [-1.0, 1.0]
    fn next_signed(&mut self) -> f64 {
        let v = (self.next_u64() >> 11) as f64 / (1u64 << 53) as f64; // [0,1)
        v * 2.0 - 1.0
    }
    fn next_range(&mut self, lo: f64, hi: f64) -> f64 {
        let v = (self.next_u64() >> 11) as f64 / (1u64 << 53) as f64; // [0,1)
        lo + v * (hi - lo)
    }
}

fn synthesize(duration_secs: f64, seed: u64) -> Vec<f64> {
    let mut rng = Rng::new(seed);
    let n = (SAMPLE_RATE as f64 * duration_secs) as usize;
    let mut samples = vec![0.0f64; n];

    let base_freq = rng.next_range(70.0, 110.0);
    let bend_peak_at = rng.next_range(0.25, 0.45); // where the pitch bend peaks, as a fraction of duration

    let mut phase = 0.0f64;
    // "Popcorn" crackle state: a short randomized impulse that decays
    // quickly, re-triggered at random intervals -- grittier than smooth
    // low-passed white noise.
    let mut crackle = 0.0f64;
    let mut next_pop_at = 0usize;

    for i in 0..n {
        let t = i as f64 / SAMPLE_RATE as f64;
        let progress = i as f64 / n as f64;

        // Pitch bend: rises toward bend_peak_at, then sags back down --
        // like pressure building then releasing.
        let bend = if progress < bend_peak_at {
            progress / bend_peak_at
        } else {
            1.0 - (progress - bend_peak_at) / (1.0 - bend_peak_at)
        };
        let freq = base_freq * (1.0 + 0.6 * bend);

        phase += 2.0 * PI * freq / SAMPLE_RATE as f64;
        let tone = (phase).sin() * 0.6 + (phase * 2.0).sin() * 0.2;

        // Re-trigger a crackle impulse at random short intervals.
        if i >= next_pop_at {
            crackle = rng.next_signed();
            let gap_secs = rng.next_range(0.002, 0.012);
            next_pop_at = i + (gap_secs * SAMPLE_RATE as f64) as usize + 1;
        } else {
            crackle *= 0.80; // fast decay between pops
        }

        // Overall envelope: quick attack, ragged body, decaying tail.
        let attack = (t / 0.02).min(1.0);
        let decay = (1.0 - progress).powf(1.3);
        let envelope = attack * decay;

        samples[i] = (tone * 0.7 + crackle * 0.45) * envelope;
    }

    // normalize to avoid clipping
    let peak = samples.iter().fold(1e-9f64, |m, &s| m.max(s.abs()));
    for s in samples.iter_mut() {
        *s = (*s / peak) * 0.92;
    }

    samples
}

fn write_wav(path: &str, samples: &[f64]) -> std::io::Result<()> {
    let data_len = (samples.len() * 2) as u32;
    let byte_rate = SAMPLE_RATE * 2;
    let block_align: u16 = 2;
    let bits_per_sample: u16 = 16;

    let file = File::create(path)?;
    let mut w = BufWriter::new(file);

    w.write_all(b"RIFF")?;
    w.write_all(&(36 + data_len).to_le_bytes())?;
    w.write_all(b"WAVE")?;

    w.write_all(b"fmt ")?;
    w.write_all(&16u32.to_le_bytes())?; // fmt chunk size
    w.write_all(&1u16.to_le_bytes())?;  // PCM
    w.write_all(&1u16.to_le_bytes())?;  // mono
    w.write_all(&SAMPLE_RATE.to_le_bytes())?;
    w.write_all(&byte_rate.to_le_bytes())?;
    w.write_all(&block_align.to_le_bytes())?;
    w.write_all(&bits_per_sample.to_le_bytes())?;

    w.write_all(b"data")?;
    w.write_all(&data_len.to_le_bytes())?;
    for &s in samples {
        let clamped = s.max(-1.0).min(1.0);
        let v = (clamped * 32767.0) as i16;
        w.write_all(&v.to_le_bytes())?;
    }

    w.flush()
}

fn play(path: &str) -> bool {
    // Shell out to PowerShell's SoundPlayer, same technique the other
    // PowerShell entries in this folder use for playback.
    let ps_cmd = format!(
        "(New-Object Media.SoundPlayer('{}')).PlaySync();",
        path.replace('\'', "''")
    );
    Command::new("powershell")
        .args(["-NoProfile", "-Command", &ps_cmd])
        .status()
        .map(|s| s.success())
        .unwrap_or(false)
}

fn main() {
    let args: Vec<String> = env::args().collect();
    let mut save_path = "fart-cody-rust.wav".to_string();
    let mut no_play = false;
    let mut i = 1;
    while i < args.len() {
        match args[i].as_str() {
            "--save" => {
                i += 1;
                if i < args.len() {
                    save_path = args[i].clone();
                }
            }
            "--no-play" => no_play = true,
            other => eprintln!("Unknown argument: {}", other),
        }
        i += 1;
    }

    let seed = std::time::SystemTime::now()
        .duration_since(std::time::UNIX_EPOCH)
        .map(|d| d.as_nanos() as u64)
        .unwrap_or(12345);

    println!("Synthesizing a brraaap in Rust...");
    let samples = synthesize(1.3, seed);

    if let Err(e) = write_wav(&save_path, &samples) {
        eprintln!("Failed to write WAV: {}", e);
        std::process::exit(1);
    }
    println!("Wrote {}", save_path);

    if !no_play {
        if !play(&save_path) {
            eprintln!("Could not auto-play audio; open {} manually.", save_path);
        }
    }
}
