using System.Collections.Concurrent;
using System.Text.RegularExpressions;

namespace AgentSharpLib.Memory;

/// <summary>
/// Manages persistent memory: MEMORY.md, shared by every persona, and a &lt;persona&gt;/memory/MEMORY.md
/// beneath its folder for what only that persona should see (<see cref="ForPersona"/>).
/// The files are in the project directory unless <see cref="Folder"/> says otherwise (--memory-dir, or a session folder's own memory).
/// This is a simplified version of Claude Code's memory system.
/// Stores key facts, preferences, and context that persist across sessions.
/// </summary>
public class MemoryManager
{
    // Shared by the shared memory and every persona's, so they always move together.
    private sealed class Location(string directory)
    {
        public string Default { get; } = directory;
        public Func<string?, string?>? PathFor { get; set; }
    }

    private readonly Location _location;
    private readonly string? _persona;   // null for the shared memory

    private string _memoryPath => _location.PathFor?.Invoke(_persona)
        ?? PathIn(_location.Default, _persona);

    /// <summary>The name of the shared memory file, and of each file in a layout with a folder per persona.</summary>
    public const string FileName = "MEMORY.md";

    /// <summary>The folder a persona's memory file is in, beneath the persona's own.</summary>
    public const string Subfolder = "memory";

    /// <summary>The memory file in <paramref name="folder"/>: MEMORY.md for the shared one (no persona), &lt;id&gt;/memory/MEMORY.md for a persona's.</summary>
    public static string PathIn(string folder, string? persona) =>
        persona is null ? Path.Combine(folder, FileName) : Path.Combine(folder, persona, Subfolder, FileName);

    /// <summary>The file as messages name it, which says whose it is: "MEMORY.md" or "ray/memory/MEMORY.md".</summary>
    public string DisplayName => _persona is null ? FileName : $"{_persona}/{Subfolder}/{FileName}";

    /// <summary>Asked at each use for the full path of a memory file, given the persona's id (null for the shared one). Null, or a null
    /// answer, is the project directory: MEMORY.md and &lt;id&gt;/memory/MEMORY.md.</summary>
    public Func<string?, string?>? PathFor
    {
        get => _location.PathFor;
        set => _location.PathFor = value;
    }

    private const string Header = "# Agent Memory\n\nPersistent memory for Pando Intellect sessions.\n";

    /// <summary>Create the file, with its heading and no entries, if it is not there.</summary>
    public void EnsureExists()
    {
        _writeLock.Wait();
        try
        {
            var path = _memoryPath;
            if (File.Exists(path)) return;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, Header);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    // One MemoryManager instance is shared by every concurrent sub-agent (they all
    // register the same MemoryTool wrapping the same MemoryManager), so two
    // simultaneous `remember` calls could otherwise race on the File.Exists
    // check-then-write below -- one agent's WriteAllTextAsync (creating the file)
    // could clobber the file the other just created via AppendAllTextAsync, losing
    // an entry. Serializing the whole read-check-write keeps every append intact.
    private readonly SemaphoreSlim _writeLock = new(1, 1);

    // One instance per persona file, so concurrent writers to it share its lock.
    private readonly ConcurrentDictionary<string, MemoryManager> _personas = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The most of one memory file that goes into the system prompt, in characters.</summary>
    public const int PromptBudget = 20_000;

    public MemoryManager(string? projectDir = null)
        : this(new Location(projectDir ?? Directory.GetCurrentDirectory()), persona: null) { }

    private MemoryManager(Location location, string? persona) => (_location, _persona) = (location, persona);

    /// <summary>The persona's own memory. No persona (a custom system prompt) gets this shared one.</summary>
    public MemoryManager ForPersona(string? persona) =>
        string.IsNullOrWhiteSpace(persona)
            ? this
            : _personas.GetOrAdd(persona, key => new MemoryManager(_location, key.ToLowerInvariant()));

    /// <summary>Full path of the MEMORY.md file (which may not exist yet).</summary>
    public string FilePath => _memoryPath;

    /// <summary>
    /// Delete all memory. Returns false if there was nothing to delete.
    /// </summary>
    public bool Clear()
    {
        _writeLock.Wait();
        try
        {
            if (!File.Exists(_memoryPath))
                return false;
            File.Delete(_memoryPath);
            return true;
        }
        finally
        {
            _writeLock.Release();
        }
    }

    /// <summary>
    /// Read the current memory contents.
    /// Returns null if no memory file exists.
    /// </summary>
    public string? Read()
    {
        if (!File.Exists(_memoryPath))
            return null;

        return File.ReadAllText(_memoryPath);
    }

    /// <summary>
    /// Append a memory entry.
    /// </summary>
    public async Task AppendAsync(string entry)
    {
        var timestamp = LocalTime.Format(DateTime.Now, LocalTime.Minutes);
        var formattedEntry = $"\n## [{timestamp}]\n{entry}\n";

        await _writeLock.WaitAsync();
        try
        {
            var path = _memoryPath;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            if (!File.Exists(path))
            {
                await File.WriteAllTextAsync(path,
                    Header + formattedEntry);
            }
            else
            {
                await File.AppendAllTextAsync(path, formattedEntry);
            }
        }
        finally
        {
            _writeLock.Release();
        }
    }

    // The heading AppendAsync writes above each entry. An entry's own "##" headings don't match it.
    private static readonly Regex EntryStart = new(@"(?m)^(?=## \[\d{4}-\d{2}-\d{2} )");

    /// <summary>
    /// Get memory contents formatted for the system prompt: the newest entries that fit in
    /// <see cref="PromptBudget"/>, whole, oldest first. A newest entry too big on its own is cut short.
    /// </summary>
    public string? GetForSystemPrompt()
    {
        var content = Read();
        if (content is null || content.ReplaceLineEndings("\n") == Header) return null;   // nothing remembered yet

        if (content.Length <= PromptBudget)
            return content;

        var entries = EntryStart.Split(content).Where(e => e.Length > 0).ToList();
        var first = entries.Count;
        for (var length = 0; first > 0 && length + entries[first - 1].Length <= PromptBudget; first--)
            length += entries[first - 1].Length;

        var shown = first < entries.Count
            ? string.Concat(entries.Skip(first))
            : entries[^1][..PromptBudget] + "\n\n[Memory truncated...]";
        var omitted = Math.Min(first, entries.Count - 1);
        return omitted == 0 ? shown : $"[Older memory is not shown here; all of it is in {_memoryPath}]\n\n{shown}";
    }
}
