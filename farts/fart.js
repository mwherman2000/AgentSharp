#!/usr/bin/env node
/**
 * fart.js -- a tiny, dependency-free flatulence synthesizer.
 *
 * Node.js, chosen because it's the one language in this repo's growing fart
 * museum (C#, PowerShell x2, Python...) that nobody had gotten to yet, it
 * ships with everything needed (fs/os/path/child_process, no npm installs),
 * and `node fart.js` is about as frictionless as a one-liner gets.
 *
 * Synthesis approach (44.1kHz, 16-bit mono PCM, built by hand into a WAV):
 *   - Several "toots" are generated back-to-back, each with its own
 *     duration, pitch and noisiness, separated by short silent gaps --
 *     a single tone sounds like a kazoo, several irregular ones sound like
 *     flatulence.
 *   - Each toot layers a sawtooth carrier (for buzz/grit) with a wobbling
 *     pitch (vibrato) and one-pole low-pass filtered white noise (for the
 *     "wet" texture), shaped by a fast-attack / slow-decay envelope and a
 *     tremolo wobble so the volume sputters instead of droning.
 *
 * Usage:
 *   node fart.js                  # generate + play (temp file, auto-cleaned)
 *   node fart.js out.wav          # generate to a specific path, then play
 *   node fart.js out.wav --no-play
 *   node fart.js --no-play        # generate to a temp file, don't play it
 *   node fart.js --seed 42        # reproducible fart
 */

'use strict';

const fs = require('fs');
const os = require('os');
const path = require('path');
const crypto = require('crypto');
const { spawnSync } = require('child_process');

const SAMPLE_RATE = 44100;

/** Simple seedable PRNG (mulberry32) so --seed is reproducible across platforms. */
function makeRng(seed) {
  let a = seed >>> 0;
  return function rng() {
    a |= 0; a = (a + 0x6D2B79F5) | 0;
    let t = Math.imul(a ^ (a >>> 15), 1 | a);
    t = (t + Math.imul(t ^ (t >>> 7), 61 | t)) ^ t;
    return ((t ^ (t >>> 14)) >>> 0) / 4294967296;
  };
}

function randRange(rng, min, max) {
  return min + rng() * (max - min);
}

/** Synthesizes one "toot" as an array of float samples in [-1, 1]. */
function synthesizeToot(rng, durationSeconds, baseFreq, freqDrop, noiseAmount, amplitude) {
  const n = Math.floor(durationSeconds * SAMPLE_RATE);
  const samples = new Float64Array(n);

  const vibratoRate = randRange(rng, 20, 45);   // fast wobble -> "brrrt" buzz
  const tremoloRate = randRange(rng, 8, 16);
  let noiseLpState = 0;

  for (let i = 0; i < n; i++) {
    const t = i / SAMPLE_RATE;
    const frac = i / n;

    // Pitch glides down across the toot, with vibrato layered on top.
    const freq = baseFreq - freqDrop * frac + 6 * Math.sin(2 * Math.PI * vibratoRate * t);

    // Sawtooth carrier: richer/buzzier harmonics than a plain sine.
    const phase = (freq * t) % 1;
    const saw = 2 * phase - 1;

    // Filtered white noise for the "wet" texture.
    const white = rng() * 2 - 1;
    noiseLpState += (white - noiseLpState) * 0.2;

    const tone = saw * (1 - noiseAmount) + noiseLpState * noiseAmount;

    // Envelope: quick attack, decaying tail.
    const attack = Math.min(1, frac * 14);
    const decay = Math.pow(1 - frac, 0.65);
    const envelope = attack * decay;

    // Tremolo so amplitude sputters rather than droning evenly.
    const tremolo = 0.75 + 0.25 * Math.sin(2 * Math.PI * tremoloRate * t);

    let s = amplitude * envelope * tremolo * tone;
    s = Math.tanh(s * 1.2); // gentle soft-clip
    samples[i] = s;
  }

  return samples;
}

/** Builds a full fart: a random number of toots separated by small silences. */
function synthesizeFart(rng) {
  const chunks = [];
  const tootCount = Math.floor(randRange(rng, 3, 7));

  for (let k = 0; k < tootCount; k++) {
    const duration = randRange(rng, 0.15, 0.6);
    const baseFreq = randRange(rng, 60, 150);
    const freqDrop = randRange(rng, 10, 50);
    const noiseAmount = randRange(rng, 0.15, 0.4);
    const amplitude = randRange(rng, 0.55, 0.9);

    chunks.push(synthesizeToot(rng, duration, baseFreq, freqDrop, noiseAmount, amplitude));

    const gapSeconds = randRange(rng, 0.03, 0.2);
    chunks.push(new Float64Array(Math.floor(gapSeconds * SAMPLE_RATE))); // silence
  }

  const total = chunks.reduce((sum, c) => sum + c.length, 0);
  const all = new Float64Array(total);
  let offset = 0;
  for (const c of chunks) {
    all.set(c, offset);
    offset += c.length;
  }
  return all;
}

/** Encodes float samples in [-1, 1] as a 16-bit PCM mono WAV file (Buffer). */
function encodeWav(samples, sampleRate) {
  const bitsPerSample = 16;
  const channels = 1;
  const blockAlign = channels * bitsPerSample / 8;
  const byteRate = sampleRate * blockAlign;
  const dataSize = samples.length * blockAlign;

  const buf = Buffer.alloc(44 + dataSize);
  buf.write('RIFF', 0, 'ascii');
  buf.writeInt32LE(36 + dataSize, 4);
  buf.write('WAVE', 8, 'ascii');
  buf.write('fmt ', 12, 'ascii');
  buf.writeInt32LE(16, 16);              // fmt chunk size
  buf.writeInt16LE(1, 20);               // PCM
  buf.writeInt16LE(channels, 22);
  buf.writeInt32LE(sampleRate, 24);
  buf.writeInt32LE(byteRate, 28);
  buf.writeInt16LE(blockAlign, 32);
  buf.writeInt16LE(bitsPerSample, 34);
  buf.write('data', 36, 'ascii');
  buf.writeInt32LE(dataSize, 40);

  let pos = 44;
  for (let i = 0; i < samples.length; i++) {
    const clamped = Math.max(-1, Math.min(1, samples[i]));
    buf.writeInt16LE(Math.round(clamped * 32767), pos);
    pos += 2;
  }
  return buf;
}

/** Best-effort cross-platform playback, matching the approach used by the
 *  repo's PowerShell fart scripts (System.Media.SoundPlayer) on Windows. */
function play(filePath) {
  const plat = os.platform();
  try {
    if (plat === 'win32') {
      const psScript =
        `Add-Type -AssemblyName System.Windows.Forms -ErrorAction SilentlyContinue | Out-Null;` +
        `(New-Object System.Media.SoundPlayer '${filePath}').PlaySync();`;
      const r = spawnSync('powershell', ['-NoProfile', '-NonInteractive', '-Command', psScript], { stdio: 'inherit' });
      return r.status === 0;
    } else if (plat === 'darwin') {
      const r = spawnSync('afplay', [filePath], { stdio: 'inherit' });
      return r.status === 0;
    } else {
      for (const player of ['paplay', 'aplay']) {
        const r = spawnSync(player, [filePath], { stdio: 'inherit' });
        if (r.status === 0) return true;
      }
      return false;
    }
  } catch (err) {
    console.warn(`Couldn't play audio (${err.message}).`);
    return false;
  }
}

function main() {
  const args = process.argv.slice(2);
  const noPlay = args.includes('--no-play');
  const seedIdx = args.indexOf('--seed');
  const seed = seedIdx !== -1 ? parseInt(args[seedIdx + 1], 10) : (Date.now() ^ (Math.random() * 0xffffffff)) >>> 0;
  const positional = args.filter((a, i) => !a.startsWith('--') && (seedIdx === -1 || i !== seedIdx + 1));

  const outputPath = positional[0] || path.join(os.tmpdir(), `fart-${crypto.randomBytes(4).toString('hex')}.wav`);

  const rng = makeRng(seed);
  const samples = synthesizeFart(rng);
  const wav = encodeWav(samples, SAMPLE_RATE);

  fs.writeFileSync(outputPath, wav);
  console.log(`Wrote ${samples.length} samples (${(samples.length / SAMPLE_RATE).toFixed(2)}s, seed ${seed}) to ${outputPath}`);

  if (!noPlay) {
    const ok = play(outputPath);
    if (!ok) {
      console.warn('Playback unavailable in this environment -- the WAV file is still on disk, open it manually.');
    } else {
      console.log('Done. :)');
    }
  }
}

main();
