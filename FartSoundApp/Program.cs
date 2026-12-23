using System;
using System.IO;
using System.Media;

// A tiny console app that synthesizes and plays a farting sound.
// No external assets or libraries needed: it builds a WAV file in memory
// (low-frequency rumble + noise + amplitude wobble) and plays it with
// System.Media.SoundPlayer (Windows).

class Program
{
    static void Main()
    {
        Console.WriteLine("Brace yourself...");

        byte[] wav = MakeFartWav(durationSeconds: 1.4, sampleRate: 44100);

        using var stream = new MemoryStream(wav);
        using var player = new SoundPlayer(stream);
        player.PlaySync(); // blocks until the... moment passes

        Console.WriteLine("...and it's gone. (pbbbbbt)");
    }

    static byte[] MakeFartWav(double durationSeconds, int sampleRate)
    {
        int sampleCount = (int)(durationSeconds * sampleRate);
        var samples = new short[sampleCount];
        var rng = new Random(12345);

        // Base rumble frequency slides down a bit over time, like a real fart tailing off.
        double baseFreqStart = 130.0;
        double baseFreqEnd = 70.0;

        double phase = 0.0;

        for (int i = 0; i < sampleCount; i++)
        {
            double t = i / (double)sampleRate;
            double progress = t / durationSeconds;

            double freq = baseFreqStart + (baseFreqEnd - baseFreqStart) * progress;
            phase += 2 * Math.PI * freq / sampleRate;

            // Core tone: a slightly buzzy waveform (sine + its 2nd/3rd harmonics)
            double tone = Math.Sin(phase)
                        + 0.5 * Math.Sin(2 * phase)
                        + 0.3 * Math.Sin(3 * phase);

            // Noise layer gives it that "wet raspberry" texture.
            double noise = (rng.NextDouble() * 2 - 1);

            // Amplitude wobble: a few irregular "pulses" rather than one smooth tone.
            double wobble = 0.6 + 0.4 * Math.Sin(2 * Math.PI * 7 * t) * Math.Sin(2 * Math.PI * 2.3 * t);

            // Overall envelope: quick attack, sustain, gentle fade out.
            double envelope = Math.Min(1.0, t / 0.05) * Math.Max(0.0, 1.0 - progress * progress);

            double sample = (tone * 0.75 + noise * 0.35) * wobble * envelope;

            // Clamp and convert to 16-bit PCM.
            sample = Math.Max(-1.0, Math.Min(1.0, sample));
            samples[i] = (short)(sample * short.MaxValue * 0.9);
        }

        return BuildWavFile(samples, sampleRate);
    }

    static byte[] BuildWavFile(short[] samples, int sampleRate)
    {
        int byteRate = sampleRate * 2; // 16-bit mono
        int dataSize = samples.Length * 2;

        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);

        // RIFF header
        w.Write(System.Text.Encoding.ASCII.GetBytes("RIFF"));
        w.Write(36 + dataSize);
        w.Write(System.Text.Encoding.ASCII.GetBytes("WAVE"));

        // fmt chunk
        w.Write(System.Text.Encoding.ASCII.GetBytes("fmt "));
        w.Write(16);              // chunk size
        w.Write((short)1);        // PCM
        w.Write((short)1);        // mono
        w.Write(sampleRate);
        w.Write(byteRate);
        w.Write((short)2);        // block align
        w.Write((short)16);       // bits per sample

        // data chunk
        w.Write(System.Text.Encoding.ASCII.GetBytes("data"));
        w.Write(dataSize);
        foreach (short s in samples)
            w.Write(s);

        w.Flush();
        return ms.ToArray();
    }
}
