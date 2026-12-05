using System.Runtime.InteropServices;

namespace AgentSharpLib;

/// <summary>The terminal window the app is running in.</summary>
public static class ConsoleWindow
{
    private const uint GA_ROOTOWNER = 3;
    private const int SW_MAXIMIZE = 3;

    /// <summary>
    /// Maximizes the console window. Does nothing off Windows, with redirected output, or without a console.
    /// </summary>
    public static void Maximize()
    {
        if (!OperatingSystem.IsWindows() || Console.IsOutputRedirected)
            return;

        var console = GetConsoleWindow();
        if (console == IntPtr.Zero)
            return;

        // Under Windows Terminal the console handle is a hidden stand-in; its root owner is the visible window.
        ShowWindow(GetAncestor(console, GA_ROOTOWNER), SW_MAXIMIZE);
    }

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetConsoleWindow();

    [DllImport("user32.dll")]
    private static extern IntPtr GetAncestor(IntPtr window, uint flags);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr window, int command);
}
