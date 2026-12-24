namespace AgentSharpLib.Agent.MultiAgent;

/// <summary>One sub-agent that ran, whether it left files in its output folder, and the language of the main one.</summary>
internal sealed record SubAgentRun(string Name, string Id, bool Artifacts, string? Language = null);

/// <summary>What the files a persona or sub-agent left were written in.</summary>
internal static class ArtifactLanguage
{
    // Output, data and build files: not what something was written in. Anything else counts, so an unusual language shows too.
    private static readonly HashSet<string> NotSource = new(StringComparer.OrdinalIgnoreCase)
    {
        "", "bin", "bmp", "cache", "class", "config", "csproj", "csv", "dat", "dll", "exe", "fsproj", "gif", "hi", "jar", "jpg", "json",
        "lock", "log", "md", "mp3", "o", "obj", "ogg", "out", "pcm", "pdb", "png", "props", "pyc", "raw", "sln", "targets", "tmp", "toml",
        "txt", "wav", "xml", "yaml", "yml",
    };

    private static readonly string[] BuildFolders = ["bin", "obj", "target", "dist", "node_modules", "__pycache__"];

    /// <summary>The file suffix ("py", "tcl") of the main source file among <paramref name="files"/> beneath <paramref name="folder"/>:
    /// the one nearest the top of the folder, and of those the largest. Null if none is source.</summary>
    public static string? Of(string folder, IEnumerable<string> files) =>
        files.Select(file => (File: file, Parts: Path.GetRelativePath(folder, file).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)))
            .Where(f => !f.Parts.SkipLast(1).Any(part => BuildFolders.Contains(part, StringComparer.OrdinalIgnoreCase)))
            .Where(f => !NotSource.Contains(Path.GetExtension(f.File).TrimStart('.')))
            .OrderBy(f => f.Parts.Length).ThenByDescending(f => new FileInfo(f.File).Length).ThenBy(f => f.File, StringComparer.OrdinalIgnoreCase)
            .Select(f => Path.GetExtension(f.File).TrimStart('.').ToLowerInvariant())
            .FirstOrDefault();
}

/// <summary>Collects the sub-agents that run within one conversation's turn, so that its history can record them.</summary>
internal static class SubAgentLog
{
    private static readonly AsyncLocal<List<SubAgentRun>?> Current = new();

    /// <summary>A new list that the sub-agents run by this async flow, from here on, are added to.</summary>
    public static List<SubAgentRun> Begin() => Current.Value = [];

    public static void Add(SubAgentRun run)
    {
        if (Current.Value is not { } runs) return;
        lock (runs) runs.Add(run);
    }
}
