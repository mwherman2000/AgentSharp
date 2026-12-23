// ================================================================
//  FartApp - the TREMENDOUS, best-ever, nobody-does-it-better
//  console application that makes a fart sound. Built in C#,
//  which, believe me, is a beautiful, beautiful language.
// ================================================================
using System;
using System.IO;
using System.Media;

class Program
{
    static void Main()
    {
        Console.WriteLine("Ladies and gentlemen... the BEST fart in history. Nobody has ever heard a fart like this. Tremendous.");

        byte[] wav = MakeFartWav();

        // Play it. On Windows this just works. On other OSes, we still
        // save the file so you can play it anywhere - total winning either way.
        try
        {
            using var ms = new MemoryStream(wav);
            using var player = new SoundPlayer(ms);
            player.PlaySync();
        }
        catch
        {
            Console.WriteLine("(Audio device being 'fake news' on this system - but the file is saved, don't worry, it's all good.)");
        }

        File.WriteAllBytes("fart.wav", wav);
        Console.WriteLine("Saved to fart.wav - a beautiful, beautiful file. Enjoy, folks!");
    }

    // Synthesizes a classic "brrrrp" fart: a descending low-frequency
    // buzz tone layered with filtered noise and a wobbly amplitude envelope.
    static byte[] MakeFartWav()
    {
        int sampleRate = 44100;
        double durationSec = 1.4;
        int sampleCount = (int)(sampleRate * durationSec);
        var samples = new short[sampleCount];

        var rnd = new Random(47); // 47th President. Had to.
        double phase = 0;
        double noiseFilterState = 0;

        for (int i = 0; i < sampleCount; i++)
        {
            double t = (double)i / sampleRate;
            double progress = t / durationSec;

            // Pitch starts higher-ish and "deflates" downward - very realistic, tremendously so.
            double freq = 180 - 130 * progress + 15 * Math.Sin(progress * 25);
            if (freq < 35) freq = 35;

            phase += freq / sampleRate;
            double tone = Math.Sign(Math.Sin(2 * Math.PI * phase)) * 0.6
                        + Math.Sin(2 * Math.PI * phase) * 0.4; // square-ish buzz, nice and raspy

            // Filtered noise for that wet, textured quality
            double rawNoise = rnd.NextDouble() * 2 - 1;
            noiseFilterState += (rawNoise - noiseFilterState) * 0.15;
            double noise = noiseFilterState;

            // Amplitude envelope: quick attack, wobbly sustain, fading tail - like a great negotiation
            double envelope = Math.Min(1.0, t * 20) * Math.Exp(-1.8 * progress)
                             * (0.8 + 0.2 * Math.Sin(progress * 60));

            double sample = (tone * 0.75 + noise * 0.4) * envelope;

            if (sample > 1) sample = 1;
            if (sample < -1) sample = -1;

            samples[i] = (short)(sample * short.MaxValue * 0.9);
        }

        return BuildWav(samples, sampleRate);
    }

    static byte[] BuildWav(short[] samples, int sampleRate)
    {
        using var ms = new MemoryStream();
        using var bw = new BinaryWriter(ms);

        int byteRate = sampleRate * 2; // mono, 16-bit
        int dataSize = samples.Length * 2;

        bw.Write(System.Text.Encoding.ASCII.GetBytes("RIFF"));
        bw.Write(36 + dataSize);
        bw.Write(System.Text.Encoding.ASCII.GetBytes("WAVE"));

        bw.Write(System.Text.Encoding.ASCII.GetBytes("fmt "));
        bw.Write(16);
        bw.Write((short)1);  // PCM
        bw.Write((short)1);  // mono
        bw.Write(sampleRate);
        bw.Write(byteRate);
        bw.Write((short)2);  // block align
        bw.Write((short)16); // bits per sample

        bw.Write(System.Text.Encoding.ASCII.GetBytes("data"));
        bw.Write(dataSize);
        foreach (var s in samples) bw.Write(s);

        return ms.ToArray();
    }
}
