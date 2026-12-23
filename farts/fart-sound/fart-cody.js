#!/usr/bin/env node
// fart-cody.js - Cody Pando's third entry in the house fart-sound collection
// (after fart-cody.py and fart-cody.rs), this time in Node.js.
//
// No npm dependencies: pure Node standard library (Buffer, fs, os, child_process).
// Where the Python entry chains discrete toots and the Rust entry does one
// continuous pitch-bent "brraaap" with crackly popcorn noise, this one leans
// into a wobbling low-frequency buzz (a detuned pair of sawtooth-ish
// oscillators beating against each other) under a low-passed noise layer,
// with a slow random "wet wobble" LFO riding the amplitude - the squelchy,
// uneven kind of fart rather than a clean toot.
//
// Run it with:
//     node fart-cody.js
//     node fart-cody.js --save out.wav --no-play

'use strict';

const fs = require('fs');
const os = require('os');
const path = require('path');
const { spawnSync } = require('child_process');

const SAMPLE_RATE = 44100;

function parseArgs(argv) {
  const opts = { save: null, play: true };
  for (let i = 0; i < argv.length; i++) {
    if (argv[i] === '--save') opts.save = argv[++i];
    else if (argv[i] === '--no-play') opts.play = false;
  }
  return opts;
}

// Small mulberry32 PRNG so results are reproducible if seeded, and we don't
// depend on Math.random's unspecified implementation for anything load-bearing.
function makeRng(seed) {
  let a = seed >>> 0;
  return function next() {
    a |= 0;
    a = (a + 0x6d2b79f5) | 0;
    let t = Math.imul(a ^ (a >>> 15), 1 | a);
    t = (t + Math.imul(t ^ (t >>> 7), 61 | t)) ^ t;
    return ((t ^ (t >>> 14)) >>> 0) / 4294967296;
  };
}

function synthesize(durationSec, seed) {
  const rng = makeRng(seed);
  const n = Math.floor(SAMPLE_RATE * durationSec);
  const samples = new Float64Array(n);

  const baseFreq = 55 + rng() * 40; // low rumble fundamental
  const detune = 1.0 + (rng() * 0.02 - 0.01); // slight detune for beating
  const wobbleFreq = 4 + rng() * 5; // slow amplitude "wetness" wobble, Hz

  let phase1 = 0;
  let phase2 = 0;
  let noiseState = 0;
  const noiseCutoff = 0.12 + rng() * 0.08;

  for (let i = 0; i < n; i++) {
    const t = i / SAMPLE_RATE;
    const progress = i / n;

    // Pitch sags over the whole event, like dwindling pressure.
    const freq = baseFreq * (1 - 0.4 * progress);

    phase1 += (2 * Math.PI * freq) / SAMPLE_RATE;
    phase2 += (2 * Math.PI * freq * detune) / SAMPLE_RATE;

    // Sawtooth-ish buzz (sum of a couple of harmonics) from two
    // slightly-detuned oscillators beating against each other.
    const saw1 = Math.sin(phase1) * 0.6 + Math.sin(phase1 * 2) * 0.25 + Math.sin(phase1 * 3) * 0.1;
    const saw2 = Math.sin(phase2) * 0.6 + Math.sin(phase2 * 2) * 0.25;
    const tone = (saw1 + saw2) * 0.5;

    // Low-passed noise for the wet, textured body.
    const rawNoise = rng() * 2 - 1;
    noiseState += (rawNoise - noiseState) * noiseCutoff;

    // Slow wobble riding on top of the amplitude - uneven, squelchy.
    const wobble = 0.7 + 0.3 * Math.sin(2 * Math.PI * wobbleFreq * t + Math.sin(t * 2));

    // Overall envelope: snappy attack, ragged sustain, long decaying tail.
    const attack = Math.min(1, t / 0.03);
    const decay = Math.pow(1 - progress, 1.2);
    const envelope = attack * decay * wobble;

    samples[i] = (tone * 0.7 + noiseState * 0.5) * envelope;
  }

  let peak = 1e-9;
  for (let i = 0; i < n; i++) peak = Math.max(peak, Math.abs(samples[i]));
  for (let i = 0; i < n; i++) samples[i] = (samples[i] / peak) * 0.92;

  return samples;
}

function writeWav(filePath, samples) {
  const dataSize = samples.length * 2;
  const byteRate = SAMPLE_RATE * 2;
  const buf = Buffer.alloc(44 + dataSize);

  buf.write('RIFF', 0, 'ascii');
  buf.writeUInt32LE(36 + dataSize, 4);
  buf.write('WAVE', 8, 'ascii');

  buf.write('fmt ', 12, 'ascii');
  buf.writeUInt32LE(16, 16); // fmt chunk size
  buf.writeUInt16LE(1, 20); // PCM
  buf.writeUInt16LE(1, 22); // mono
  buf.writeUInt32LE(SAMPLE_RATE, 24);
  buf.writeUInt32LE(byteRate, 28);
  buf.writeUInt16LE(2, 32); // block align
  buf.writeUInt16LE(16, 34); // bits per sample

  buf.write('data', 36, 'ascii');
  buf.writeUInt32LE(dataSize, 40);

  for (let i = 0; i < samples.length; i++) {
    const clamped = Math.max(-1, Math.min(1, samples[i]));
    buf.writeInt16LE(Math.round(clamped * 32767), 44 + i * 2);
  }

  fs.writeFileSync(filePath, buf);
}

function play(filePath) {
  if (process.platform === 'win32') {
    const psCmd = `(New-Object Media.SoundPlayer('${filePath.replace(/'/g, "''")}')).PlaySync();`;
    const result = spawnSync('powershell', ['-NoProfile', '-Command', psCmd], { stdio: 'ignore' });
    return !result.error && result.status === 0;
  }
  for (const player of ['afplay', 'aplay', 'paplay']) {
    const result = spawnSync(player, [filePath], { stdio: 'ignore' });
    if (!result.error && result.status === 0) return true;
  }
  return false;
}

function main() {
  const opts = parseArgs(process.argv.slice(2));
  const savePath = opts.save || path.join(process.cwd(), 'fart-cody-js.wav');
  const seed = Date.now() ^ (process.pid << 16);

  console.log('Synthesizing a wet, wobbly brrrrp in Node.js...');
  const samples = synthesize(1.3, seed);
  writeWav(savePath, samples);
  console.log(`Wrote ${savePath}`);

  if (opts.play) {
    if (!play(savePath)) {
      console.error(`Could not auto-play audio here; open ${savePath} manually.`);
    }
  }
}

main();
