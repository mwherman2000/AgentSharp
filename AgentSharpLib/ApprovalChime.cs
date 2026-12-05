using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace AgentSharpLib;

/// <summary>The ringtone the console apps play when a turn is waiting for an approval.</summary>
public static class ApprovalChime
{
    // A quick rising E major arpeggio, then a falling-and-rising "your turn?" tail: unlike a system beep.
    private static readonly (int Frequency, int Milliseconds)[] Notes =
        [(659, 90), (831, 90), (988, 90), (1319, 180), (988, 90), (1319, 260)];

    private const int SampleRate = 44100;

    /// <summary>
    /// Starts the ringtone and returns at once, so an answer can be typed while it plays. Silent with redirected
    /// output; off Windows, where tones cannot be chosen, it is the terminal bell. Never throws.
    /// </summary>
    public static void Play()
    {
        if (Console.IsOutputRedirected)
            return;

        if (!OperatingSystem.IsWindows())
        {
            Console.Write('\a');
            return;
        }

        _ = Task.Run(() =>
        {
            try
            {
                if (OperatingSystem.IsWindows()) // repeated for the platform analyzer, which stops at the lambda
                    PlaySound(Render(), IntPtr.Zero, SoundFromMemory | SoundNoDefault);
            }
            catch (Exception)
            {
                // No sound device: the prompt on screen is enough.
            }
        });
    }

    // The notes as one 16-bit mono WAV. A Console.Beep per note opens the sound device each time, which is heard
    // as a pause between the tones.
    private static byte[] Render()
    {
        const double Volume = 0.3 * short.MaxValue;
        const int FadeSamples = SampleRate / 200; // 5 ms, so the start and end do not click

        var total = Notes.Sum(note => SampleRate * note.Milliseconds / 1000);
        var dataBytes = total * sizeof(short);
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);

        writer.Write("RIFF"u8);
        writer.Write(36 + dataBytes);
        writer.Write("WAVEfmt "u8);
        writer.Write(16);                         // size of the format block
        writer.Write((short)1);                   // PCM
        writer.Write((short)1);                   // mono
        writer.Write(SampleRate);
        writer.Write(SampleRate * sizeof(short)); // bytes per second
        writer.Write((short)sizeof(short));       // bytes per sample frame
        writer.Write((short)16);                  // bits per sample
        writer.Write("data"u8);
        writer.Write(dataBytes);

        var phase = 0.0; // carried across notes, so the pitch changes without a click
        var position = 0;
        foreach (var (frequency, milliseconds) in Notes)
        {
            for (var i = 0; i < SampleRate * milliseconds / 1000; i++, position++)
            {
                var fade = Math.Min(1.0, (double)Math.Min(position, total - 1 - position) / FadeSamples);
                writer.Write((short)(Math.Sin(phase) * Volume * fade));
                phase += 2 * Math.PI * frequency / SampleRate;
            }
        }

        return stream.ToArray();
    }

    private const uint SoundNoDefault = 0x0002;
    private const uint SoundFromMemory = 0x0004;

    [SupportedOSPlatform("windows")]
    [DllImport("winmm.dll", EntryPoint = "PlaySoundW")]
    private static extern bool PlaySound(byte[] sound, IntPtr module, uint flags);
}
