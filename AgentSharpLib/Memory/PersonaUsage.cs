using System.Text.Json;

namespace AgentSharpLib.Memory;

/// <summary>
/// How many prompts each persona has answered, kept in ~/.agentsharp/persona-usage.json across sessions;
/// /personas lists the most used first. Prompts are counted in memory and written to the file when the
/// conversation is saved (/save or an automatic save; see <see cref="Flush"/>). The tally is a convenience, so a file that can't be read or written
/// is never an error: it counts as empty, or the count is not recorded.
/// </summary>
public sealed class PersonaUsage
{
    private readonly string _path;
    private readonly Dictionary<string, int> _pending = Empty();   // counted, not yet in the file
    private readonly object _gate = new();

    public PersonaUsage(string? baseDir = null)
    {
        baseDir ??= Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".agentsharp");
        _path = Path.Combine(baseDir, "persona-usage.json");
    }

    /// <summary>The count for each persona key (case ignored), including what is not yet in the file.</summary>
    public IReadOnlyDictionary<string, int> Counts()
    {
        lock (_gate)
            return AddPending(Read() ?? Empty());
    }

    /// <summary>Add one to the persona's count. The file is not touched until <see cref="Flush"/>.</summary>
    public void Record(string key)
    {
        lock (_gate)
            _pending[key] = _pending.GetValueOrDefault(key) + 1;
    }

    /// <summary>Add what was counted to the file. It is read again each time, so two running apps add up.
    /// If it can't be written the counts are kept for the next try.</summary>
    public void Flush()
    {
        lock (_gate)
        {
            // A damaged file is left as it is rather than overwritten with this run's counts.
            if (_pending.Count == 0 || Read() is not { } saved) return;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
                var temp = $"{_path}.{Environment.ProcessId}.tmp";
                File.WriteAllText(temp, JsonSerializer.Serialize(AddPending(saved), new JsonSerializerOptions { WriteIndented = true }));
                File.Move(temp, _path, overwrite: true);
                _pending.Clear();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    private Dictionary<string, int> AddPending(Dictionary<string, int> counts)
    {
        foreach (var (key, count) in _pending)
            counts[key] = counts.GetValueOrDefault(key) + count;
        return counts;
    }

    /// <summary><paramref name="items"/> with the most used personas first; equal counts keep their order.</summary>
    public IReadOnlyList<T> MostUsedFirst<T>(IEnumerable<T> items, Func<T, string> key)
    {
        var counts = Counts();
        return items.OrderByDescending(i => counts.GetValueOrDefault(key(i))).ToArray();
    }

    private static Dictionary<string, int> Empty() => new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The saved counts, empty if there is no file yet, null if there is one that can't be read.</summary>
    private Dictionary<string, int>? Read()
    {
        try
        {
            if (!File.Exists(_path)) return Empty();
            var saved = JsonSerializer.Deserialize<Dictionary<string, int>>(File.ReadAllText(_path));
            return saved is null ? null : new(saved, StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
        {
            return null;
        }
    }
}
