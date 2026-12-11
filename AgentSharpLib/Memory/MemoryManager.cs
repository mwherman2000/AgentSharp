using System.Collections.Concurrent;
using System.Text.RegularExpressions;

namespace AgentSharpLib.Memory;

/// <summary>
/// Manages persistent memory: MEMORY.md, shared by every persona, and one MEMORY.&lt;persona&gt;.md beside it
/// for what only that persona should see (<see cref="ForPersona"/>).
/// This is a simplified version of Claude Code's memory system.
/// Stores key facts, preferences, and context that persist across sessions.
/// </summary>
public class MemoryManager
{
    private readonly string _memoryPath;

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
        : this(projectDir ?? Directory.GetCurrentDirectory(), "MEMORY.md") { }

    private MemoryManager(string directory, string fileName) => _memoryPath = Path.Combine(directory, fileName);

    /// <summary>The persona's own memory. No persona (a custom system prompt) gets this shared one.</summary>
    public MemoryManager ForPersona(string? persona) =>
        string.IsNullOrWhiteSpace(persona)
            ? this
            : _personas.GetOrAdd(persona, key => new MemoryManager(Path.GetDirectoryName(_memoryPath)!, $"MEMORY.{key.ToLowerInvariant()}.md"));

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
            if (!File.Exists(_memoryPath))
            {
                await File.WriteAllTextAsync(_memoryPath,
                    $"# Agent Memory\n\nPersistent memory for Pando Intellect sessions.\n{formattedEntry}");
            }
            else
            {
                await File.AppendAllTextAsync(_memoryPath, formattedEntry);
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
        if (content is null) return null;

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
