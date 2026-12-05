namespace AgentSharpLib;

/// <summary>The ringtone the console apps play when a turn is waiting for an approval.</summary>
public static class ApprovalChime
{
    // A quick rising E major arpeggio, then a falling-and-rising "your turn?" tail: unlike a system beep.
    private static readonly (int Frequency, int Milliseconds)[] Notes =
        [(659, 90), (831, 90), (988, 90), (1319, 180), (988, 90), (1319, 260)];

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
                foreach (var (frequency, milliseconds) in Notes)
                    if (OperatingSystem.IsWindows()) // repeated for the platform analyzer, which stops at the lambda
                        Console.Beep(frequency, milliseconds);
            }
            catch (Exception)
            {
                // No sound device: the prompt on screen is enough.
            }
        });
    }
}
