// fart-cody.cs - Cody Pando's C# entry in the house fart-sound collection.
//
// Why C#: this whole repo (AgentSharp/AgentSharpApp/FartApp/FartSoundApp) is
// a .NET house, so a plain C# console program is the one that fits the
// collection best alongside my Python/Go/C/JS/Rust takes already here. It's
// a single file, BCL only (no NuGet packages): `System.IO` to hand-write a
// WAV file sample-by-sample, and a `winmm.dll` P/Invoke (the same API
// Python's `winsound` wraps) to play it back on Windows with zero
// dependencies. Off Windows it shells out to afplay/aplay/paplay instead.
//
// .NET 10+ can run this directly with no project file:
//     dotnet run fart-cody.cs
// or compile it the old-fashioned way with csc / `dotnet build` once it's
// dropped into a console project.
//
// How the sound is made: like my other takes, a handful of discrete toots
// chained together (2-4 of them), each with a quick plosive attack, a
// pitch that sags over the toot, a buzzy tone plus resonant low-passed
// noise for the "wet" body, and a ragged decay - with small silent gaps
// between toots so it reads as one multi-part fart instead of one flat
// drone.

using System;
using System.IO;
using System.Runtime.InteropServices;

const int SampleRate = 44100;

float[] SynthesizeToot(Random rng, double duration, double baseFreq)
{
    int n = (int)(SampleRate * duration);
    var outp = new float[n];
    double phase = 0.0;
    double filt = 0.0;
    double filtCutoff = 0.08 + rng.NextDouble() * (0.2 - 0.08); // lower = more muffled/resonant

    for (int i = 0; i < n; i++)
    {
        double t = (double)i / SampleRate;
        double progress = (double)i / n;

        // Plosive attack: a very fast click right at the start, then settle.
        double attack = t < 0.004 ? 1.0 : Math.Max(0.0, 1.0 - (t - 0.004) / 0.02);
        attack = Math.Max(attack, Math.Min(1.0, t / 0.01)); // fast rise, no total silence
        double decay = Math.Pow(1.0 - progress, 1.4);
        double envelope = t < 0.01
            ? Math.Min(1.0, attack + 0.4) * decay
            : attack * decay + decay * 0.3;
        envelope = Math.Min(1.0, envelope);

        // Pitch sags over the toot, like a note running out of pressure.
        double freq = baseFreq * (1.0 - 0.35 * progress) + (rng.NextDouble() * 8 - 4);
        phase += 2 * Math.PI * freq / SampleRate;
        double tone = Math.Sin(phase) * 0.55 + Math.Sin(phase * 1.5) * 0.2;

        double rawNoise = rng.NextDouble() * 2 - 1;
        filt += (rawNoise - filt) * filtCutoff;
        double noise = filt * 0.9;

        outp[i] = (float)((tone + noise) * envelope);
    }

    return outp;
}

float[] SynthesizeFart(Random rng)
{
    int nToots = rng.Next(2, 5); // 2-4 inclusive
    var toots = new System.Collections.Generic.List<float>();

    for (int k = 0; k < nToots; k++)
    {
        double baseFreq = 60 + rng.NextDouble() * (130 - 60);
        double dur = 0.25 + rng.NextDouble() * (0.7 - 0.25);
        toots.AddRange(SynthesizeToot(rng, dur, baseFreq));

        if (k < nToots - 1)
        {
            int gap = (int)(SampleRate * (0.03 + rng.NextDouble() * (0.12 - 0.03)));
            toots.AddRange(new float[gap]);
        }
    }

    float peak = 0f;
    foreach (var s in toots) peak = Math.Max(peak, Math.Abs(s));
    if (peak == 0f) peak = 1f;

    var normalized = new float[toots.Count];
    for (int i = 0; i < toots.Count; i++) normalized[i] = toots[i] / peak;
    return normalized;
}

void WriteWav(string path, float[] samples)
{
    const short bitsPerSample = 16;
    const short channels = 1;
    int byteRate = SampleRate * channels * bitsPerSample / 8;
    short blockAlign = (short)(channels * bitsPerSample / 8);
    int dataSize = samples.Length * blockAlign;

    using var fs = new FileStream(path, FileMode.Create, FileAccess.Write);
    using var w = new BinaryWriter(fs);

    w.Write(System.Text.Encoding.ASCII.GetBytes("RIFF"));
    w.Write(36 + dataSize);
    w.Write(System.Text.Encoding.ASCII.GetBytes("WAVE"));

    w.Write(System.Text.Encoding.ASCII.GetBytes("fmt "));
    w.Write(16);
    w.Write((short)1); // PCM
    w.Write(channels);
    w.Write(SampleRate);
    w.Write(byteRate);
    w.Write(blockAlign);
    w.Write(bitsPerSample);

    w.Write(System.Text.Encoding.ASCII.GetBytes("data"));
    w.Write(dataSize);

    foreach (var s in samples)
    {
        double clamped = Math.Max(-1.0, Math.Min(1.0, s));
        w.Write((short)(clamped * 32767));
    }
}

bool Play(string path)
{
    if (OperatingSystem.IsWindows())
    {
        try
        {
            return WinMm.PlaySound(path, IntPtr.Zero, WinMm.SND_FILENAME | WinMm.SND_SYNC);
        }
        catch
        {
            return false;
        }
    }

    foreach (var player in new[] { "afplay", "aplay", "paplay" })
    {
        try
        {
            var psi = new System.Diagnostics.ProcessStartInfo(player, $"\"{path}\"")
            {
                UseShellExecute = false,
            };
            using var p = System.Diagnostics.Process.Start(psi);
            p?.WaitForExit();
            if (p?.ExitCode == 0) return true;
        }
        catch
        {
            // try the next player
        }
    }

    return false;
}

var rng = new Random();
var samples = SynthesizeFart(rng);

var outPath = Path.Combine(Path.GetTempPath(), $"fart_cody_cs_{Guid.NewGuid():N}.wav");
WriteWav(outPath, samples);

Console.WriteLine("*brrrt* ... *toot* (Cody Pando's C# edition) -> " + outPath);
if (!Play(outPath))
{
    Console.WriteLine($"Could not auto-play audio here; the generated sound is saved at: {outPath}");
}

static class WinMm
{
    public const uint SND_SYNC = 0x0000;
    public const uint SND_FILENAME = 0x00020000;

    [DllImport("winmm.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern bool PlaySound(string pszSound, IntPtr hmod, uint fdwSound);
}
