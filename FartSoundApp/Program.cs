using System;
using System.IO;
using System.Runtime.InteropServices;

namespace FartSoundApp;

/// <summary>
/// A tiny console app that synthesizes and plays a (crude, comedic) fart sound.
/// No external audio files or NuGet packages required -- the waveform is generated
/// in memory as raw 16-bit PCM, wrapped in a WAV header, and played via the
/// Windows winmm.dll PlaySound API (SND_MEMORY), so there's no temp file either.
/// </summary>
internal static class Program
{
    private const int SampleRate = 44100;

    [DllImport("winmm.dll", SetLastError = true)]
    private static extern bool PlaySound(byte[] pszSound, IntPtr hmod, uint fdwSound);

    private const uint SND_SYNC = 0x0000;
    private const uint SND_MEMORY = 0x0004;
    private const uint SND_NODEFAULT = 0x0002;

    private static void Main()
    {
        Console.WriteLine("=== FartSoundApp ===");
        Console.WriteLine("Press ENTER to let one rip, or type 'q' then ENTER to quit.");

        var rng = new Random();

        while (true)
        {
            Console.WriteLine("Brace yourself...");
            byte[] wav = GenerateFartWav(rng);
            bool played = PlaySound(wav, IntPtr.Zero, SND_SYNC | SND_MEMORY | SND_NODEFAULT);
            if (!played)
            {
                Console.WriteLine("...playback failed (PlaySound returned false). " +
                    "Is an audio device available?");
            }
            else
            {
                Console.WriteLine("...done. :)");
            }

            Console.Write("> ");
            string? input = Console.ReadLine();
            if (input is null || string.Equals(input.Trim(), "q", StringComparison.OrdinalIgnoreCase))
            {
                // input is null when stdin is closed/redirected (e.g. piped or
                // running non-interactively) -- treat that as "quit" too, rather
                // than spinning forever re-reading EOF.
                break;
            }
        }

        Console.WriteLine("Goodbye.");
    }

    /// <summary>
    /// Synthesizes a short, randomized "fart" sound and returns it as an in-memory
    /// 16-bit mono PCM WAV file, ready to be handed to PlaySound(SND_MEMORY).
    /// Combines a buzzy low-frequency tone (sawtooth + square), filtered noise for
    /// a "wet" texture, pitch vibrato, and a tremolo/envelope so the volume
    /// sputters and rattles like the real thing.
    /// </summary>
    private static byte[] GenerateFartWav(Random rng)
    {
        double duration = 0.8 + rng.NextDouble() * 1.6; // 0.8s - 2.4s
        int totalSamples = (int)(SampleRate * duration);

        double baseFreq = 55 + rng.NextDouble() * 70; // low buzzy fundamental, 55-125 Hz
        double vibratoRate = 3 + rng.NextDouble() * 4; // slow pitch wobble
        double vibratoDepth = 8 + rng.NextDouble() * 12;

        // A couple of irregular tremolo oscillators layered together give the
        // "sputtering" quality instead of a smooth, boring buzz.
        double tremRate1 = 10 + rng.NextDouble() * 20;
        double tremRate2 = 25 + rng.NextDouble() * 35;
        double tremPhase1 = rng.NextDouble() * Math.PI * 2;
        double tremPhase2 = rng.NextDouble() * Math.PI * 2;

        double attack = 0.01 + rng.NextDouble() * 0.02;       // quick attack
        double release = duration * (0.2 + rng.NextDouble() * 0.2); // tail-off

        double phase = 0.0;
        double noiseFilterState = 0.0;

        short[] samples = new short[totalSamples];

        for (int i = 0; i < totalSamples; i++)
        {
            double t = (double)i / SampleRate;

            // --- pitch (with vibrato) ---
            double freq = baseFreq + vibratoDepth * Math.Sin(2 * Math.PI * vibratoRate * t);
            phase += freq / SampleRate;
            if (phase >= 1.0) phase -= 1.0;

            // Naive sawtooth in [-1, 1] -- a little aliasing actually adds grit,
            // which is exactly the texture a fart benefits from.
            double saw = 2.0 * (phase - Math.Floor(phase + 0.5));

            // A touch of square wave mixed in thickens the buzz.
            double square = phase < 0.5 ? 1.0 : -1.0;
            double tone = saw * 0.7 + square * 0.3;

            // Filtered white noise for the airy/wet texture.
            double whiteNoise = rng.NextDouble() * 2.0 - 1.0;
            noiseFilterState += (whiteNoise - noiseFilterState) * 0.15;
            double noise = noiseFilterState;

            double wave = tone * 0.75 + noise * 0.4;

            // --- amplitude envelope ---
            double env;
            if (t < attack)
            {
                env = t / attack;
            }
            else if (t > duration - release)
            {
                env = Math.Max(0.0, (duration - t) / release);
            }
            else
            {
                env = 1.0;
            }

            double tremolo = 0.65
                + 0.25 * Math.Sin(2 * Math.PI * tremRate1 * t + tremPhase1)
                + 0.10 * Math.Sin(2 * Math.PI * tremRate2 * t + tremPhase2);
            tremolo = Math.Clamp(tremolo, 0.0, 1.3);

            double sample = wave * env * tremolo * 0.8;

            // Soft clip to keep things from sounding too harsh.
            sample = Math.Tanh(sample * 1.3);

            samples[i] = (short)Math.Clamp(sample * short.MaxValue * 0.9, short.MinValue, short.MaxValue);
        }

        return BuildWavFile(samples, SampleRate);
    }

    private static byte[] BuildWavFile(short[] samples, int sampleRate)
    {
        const int bitsPerSample = 16;
        const int channels = 1;
        int byteRate = sampleRate * channels * bitsPerSample / 8;
        int blockAlign = channels * bitsPerSample / 8;
        int dataSize = samples.Length * blockAlign;

        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);

        // RIFF header
        w.Write(System.Text.Encoding.ASCII.GetBytes("RIFF"));
        w.Write(36 + dataSize);
        w.Write(System.Text.Encoding.ASCII.GetBytes("WAVE"));

        // fmt chunk
        w.Write(System.Text.Encoding.ASCII.GetBytes("fmt "));
        w.Write(16); // chunk size
        w.Write((short)1); // PCM
        w.Write((short)channels);
        w.Write(sampleRate);
        w.Write(byteRate);
        w.Write((short)blockAlign);
        w.Write((short)bitsPerSample);

        // data chunk
        w.Write(System.Text.Encoding.ASCII.GetBytes("data"));
        w.Write(dataSize);
        foreach (short s in samples)
        {
            w.Write(s);
        }

        w.Flush();
        return ms.ToArray();
    }
}
