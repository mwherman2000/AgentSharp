using System.Text.Json;

namespace AgentSharpLib.Memory;

/// <summary>
/// How many prompts each persona has answered, kept in ~/.agentsharp/persona-usage.json across sessions;
/// /personas lists the most used first. The tally is a convenience, so a file that can't be read or written
/// is never an error: it counts as empty, or the count is not recorded.
/// </summary>
public sealed class PersonaUsage
{
    private readonly string _path;

    public PersonaUsage(string? baseDir = null)
    {
        baseDir ??= Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".agentsharp");
        _path = Path.Combine(baseDir, "persona-usage.json");
    }

    /// <summary>The count for each persona key (case ignored).</summary>
    public IReadOnlyDictionary<string, int> Counts() => Read() ?? Empty();

    /// <summary>Add one to the persona's count. The file is read again each time, so two running apps add up.</summary>
    public void Record(string key)
    {
        // A damaged file is left as it is rather than overwritten with a count of one.
        if (Read() is not { } counts) return;
        counts[key] = counts.GetValueOrDefault(key) + 1;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var temp = $"{_path}.{Environment.ProcessId}.tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(counts, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temp, _path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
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
