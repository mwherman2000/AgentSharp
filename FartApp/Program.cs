// FartApp - a tiny procedural audio synthesizer that generates a (hopefully
// convincing) farting sound, saves it as a WAV file, and plays it back using
// whatever the OS's default handler for .wav files is.
//
// Run with:  dotnet run
//
// No external dependencies, no NAudio, no System.Media -- just raw PCM math
// and a WAV header, so this works the same on Windows/Linux/macOS (playback
// uses the OS's default app for .wav files via ProcessStartInfo).

using System;
using System.Diagnostics;
using System.IO;

const int SampleRate = 44100;
var rng = new Random();

Console.WriteLine("Synthesizing a fart...");

short[] samples = GenerateFart(rng);

string path = Path.Combine(AppContext.BaseDirectory, "fart.wav");
WriteWav(path, samples, SampleRate);

Console.WriteLine($"Wrote {samples.Length / (double)SampleRate:0.00}s of pure audio artistry to:");
Console.WriteLine(path);

TryPlay(path);

Console.WriteLine("Done. If you didn't hear anything, open fart.wav manually. 💨");

// ---------------------------------------------------------------------

static short[] GenerateFart(Random rng)
{
    // A fart, acoustically, is a short burst (or several) of a buzzy,
    // pitch-sliding tone created by a vibrating "membrane", plus some
    // breathy noise. We model each burst as:
    //   - a fundamental frequency that starts somewhere in the 70-180Hz
    //     range and glides downward (or wobbles) over the burst
    //   - a rich waveform (mix of sawtooth + square) for the "buzz"
    //   - a tremolo (fast amplitude modulation) for the raspy texture
    //   - a dash of low-passed noise for breathiness
    //   - an attack/decay envelope per burst
    // Several bursts are concatenated with tiny gaps to make a sequence,
    // because a single long fart rarely sounds like one.

    int burstCount = rng.Next(2, 5);
    var bursts = new System.Collections.Generic.List<double[]>();

    double lowPassState = 0;

    for (int b = 0; b < burstCount; b++)
    {
        double durationSec = 0.18 + rng.NextDouble() * 0.55;
        int n = (int)(durationSec * SampleRate);
        var buf = new double[n];

        double startFreq = 70 + rng.NextDouble() * 110;   // 70-180 Hz
        double endFreq = startFreq * (0.35 + rng.NextDouble() * 0.35); // glide down
        double tremoloFreq = 25 + rng.NextDouble() * 55;  // 25-80 Hz buzz
        double tremoloDepth = 0.35 + rng.NextDouble() * 0.4;

        double phase = 0.0;
        double tremoloPhase = 0.0;

        for (int i = 0; i < n; i++)
        {
            double t = i / (double)n; // 0..1 across this burst

            // Pitch glide, with a bit of random jitter for organic wobble.
            double freq = startFreq + (endFreq - startFreq) * t;
            freq += Math.Sin(t * Math.PI * (4 + rng.NextDouble() * 4)) * freq * 0.03;

            phase += freq / SampleRate;
            tremoloPhase += tremoloFreq / SampleRate;

            // Core tone: blend of sawtooth and square for a buzzy timbre.
            double sawWave = 2.0 * (phase - Math.Floor(phase + 0.5));
            double squareWave = Math.Sign(Math.Sin(2 * Math.PI * phase));
            double tone = 0.6 * sawWave + 0.4 * squareWave;

            // Tremolo (amplitude buzz).
            double tremolo = 1.0 - tremoloDepth * (0.5 + 0.5 * Math.Sin(2 * Math.PI * tremoloPhase));

            // Breathy noise, low-pass filtered so it's not harsh white noise.
            double whiteNoise = rng.NextDouble() * 2.0 - 1.0;
            lowPassState += (whiteNoise - lowPassState) * 0.15;
            double noise = lowPassState;

            // Envelope: quick attack, long-ish sustain, smooth release.
            double attack = Math.Min(1.0, t / 0.05);
            double release = Math.Min(1.0, (1.0 - t) / 0.25);
            double envelope = Math.Min(attack, release);

            double sample = envelope * (0.78 * tone * tremolo + 0.22 * noise);
            buf[i] = sample;
        }

        bursts.Add(buf);
    }

    // Concatenate bursts with small randomized gaps of near-silence.
    var all = new System.Collections.Generic.List<double>();
    foreach (var burst in bursts)
    {
        all.AddRange(burst);
        int gapSamples = (int)(SampleRate * (0.02 + rng.NextDouble() * 0.08));
        for (int i = 0; i < gapSamples; i++) all.Add(0.0);
    }

    // Normalize and convert to 16-bit PCM.
    double max = 0.0001;
    foreach (var v in all) max = Math.Max(max, Math.Abs(v));
    double gain = 0.9 / max;

    var result = new short[all.Count];
    for (int i = 0; i < all.Count; i++)
    {
        double v = Math.Clamp(all[i] * gain, -1.0, 1.0);
        result[i] = (short)(v * short.MaxValue);
    }
    return result;
}

static void WriteWav(string path, short[] samples, int sampleRate)
{
    const short bitsPerSample = 16;
    const short channels = 1;
    int byteRate = sampleRate * channels * (bitsPerSample / 8);
    short blockAlign = (short)(channels * (bitsPerSample / 8));
    int dataSize = samples.Length * (bitsPerSample / 8);

    using var fs = new FileStream(path, FileMode.Create, FileAccess.Write);
    using var w = new BinaryWriter(fs);

    w.Write(new[] { 'R', 'I', 'F', 'F' });
    w.Write(36 + dataSize);
    w.Write(new[] { 'W', 'A', 'V', 'E' });
    w.Write(new[] { 'f', 'm', 't', ' ' });
    w.Write(16); // fmt chunk size
    w.Write((short)1); // PCM
    w.Write(channels);
    w.Write(sampleRate);
    w.Write(byteRate);
    w.Write(blockAlign);
    w.Write(bitsPerSample);
    w.Write(new[] { 'd', 'a', 't', 'a' });
    w.Write(dataSize);
    foreach (var s in samples) w.Write(s);
}

static void TryPlay(string path)
{
    try
    {
        var psi = new ProcessStartInfo
        {
            FileName = path,
            UseShellExecute = true
        };
        Process.Start(psi);
    }
    catch (Exception ex)
    {
        Console.WriteLine($"(couldn't auto-play: {ex.Message})");
    }
}
