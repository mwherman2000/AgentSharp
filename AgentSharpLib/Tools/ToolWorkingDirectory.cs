namespace AgentSharpLib.Tools;

/// <summary>
/// The folder the current conversation's tools work in. Normally the process's working directory. A called Pando Intellectual gets an
/// output folder of its own (see <see cref="Use"/>), so those answering at the same time cannot overwrite each other's files: what it
/// writes by a relative path goes there, and its shell commands start there. What it reads or edits by a relative path is taken from
/// its own folder if it is there, else from the project (the process's working directory). Absolute paths are used as they are.
/// A saved conversation also has a temp folder: a relative path starting "temp/" means that folder, and shell commands get it as their temp directory.
/// The settings flow with the async call, so parallel conversations (and their sub-agents) each see their own.
/// </summary>
public static class ToolWorkingDirectory
{
    private static readonly AsyncLocal<string?> Own = new();
    private static readonly AsyncLocal<string?> TempFolder = new();

    /// <summary>This conversation's temp folder, or null when it has none.</summary>
    public static string? Temp => TempFolder.Value;

    /// <summary>Makes <paramref name="folder"/> the temp folder for this async flow until the result is disposed. Null changes nothing.</summary>
    public static IDisposable UseTemp(string? folder)
    {
        var previous = TempFolder.Value;
        if (folder is not null) TempFolder.Value = Path.GetFullPath(folder);
        return new Restore(TempFolder, previous);
    }

    /// <summary>The folder relative paths are written against: this conversation's own, else the process's working directory.</summary>
    public static string Current => Own.Value ?? Directory.GetCurrentDirectory();

    /// <summary>Makes <paramref name="folder"/> the working folder for this async flow until the result is disposed. Null changes nothing.</summary>
    public static IDisposable Use(string? folder)
    {
        var previous = Own.Value;
        if (folder is not null) Own.Value = Path.GetFullPath(folder);
        return new Restore(Own, previous);
    }

    /// <summary>The full path to create or overwrite.</summary>
    public static string ResolveForWrite(string path) => InTemp(path) ?? Path.GetFullPath(path, Path.GetFullPath(Current));

    // "temp" or "temp/..." while there is a temp folder; null for any other path.
    private static string? InTemp(string path)
    {
        if (TempFolder.Value is not { } temp) return null;
        var parts = path.Split(['/', '\\'], 2);
        if (parts[0] == "." && parts.Length == 2) parts = parts[1].Split(['/', '\\'], 2);
        if (!parts[0].Equals("temp", StringComparison.OrdinalIgnoreCase)) return null;
        return parts.Length == 1 ? temp : Path.GetFullPath(parts[1], temp);
    }

    /// <summary>The full path to read, list, search or edit: in this conversation's own folder if it exists there, else in the
    /// project, else (not found) in its own folder. "." is the project, which holds the own folder too.</summary>
    public static string ResolveExisting(string path)
    {
        if (InTemp(path) is { } inTemp && (File.Exists(inTemp) || Directory.Exists(inTemp) || !Path.Exists(Path.GetFullPath(path)))) return inTemp;
        if (Own.Value is null) return Path.GetFullPath(path);
        var own = ResolveForWrite(path);
        if (Path.IsPathRooted(path)) return own;
        var project = Path.GetFullPath(path);
        if (path is "." or "./" or ".\\") return project;
        if (File.Exists(own) || Directory.Exists(own)) return own;
        return File.Exists(project) || Directory.Exists(project) ? project : own;
    }

    private sealed class Restore(AsyncLocal<string?> setting, string? previous) : IDisposable
    {
        public void Dispose() => setting.Value = previous;
    }
}
