using System.Text;
using System.Text.Json;
using AgentSharpLib.Context;

namespace AgentSharpLib.Tools.Implementations;

/// <summary>
/// Creates a persona (a "digital" with its own prompt) as a file in the user folder or the project folder, and
/// registers it so it can be used in the same session. It has no judgment: it validates, writes and registers
/// what it is given. The Alchemist persona does the designing. It is <see cref="ToolRiskLevel.Destructive"/>, so
/// the user always sees the full persona and approves it before anything is written, and the session
/// "always allow" answer does not skip that (see <c>ApprovalGate</c>).
/// <para>A created persona is a handoff target by default, so the user (<c>/handoff</c>) and the model (the <c>handoff</c>
/// tool) can hand a conversation to it as soon as it exists; <c>handoff: false</c> opts out. It never replaces an
/// existing persona or file.</para>
/// </summary>
public class CreateDigitalTool : ToolBase
{
    /// <summary>Most created (user and project) personas that may exist at once; each handoff target is described in every prompt.</summary>
    public const int MaxCreatedPersonas = 20;
    /// <summary>Longest prompt accepted, in characters.</summary>
    public const int MaxPromptLength = 100_000;

    private readonly string? _userDirectory;
    private readonly string? _projectDirectory;
    private readonly Func<PersonaCatalog> _current;
    private readonly Action<PersonaCatalog> _publish;

    /// <summary>The tool as the registry discovers it: the real user and project folders and the live registry.</summary>
    public CreateDigitalTool() : this(null, null, null, null) { }

    /// <summary>For tests: choose the folders and where the reloaded set goes. Null arguments take the real ones.</summary>
    internal CreateDigitalTool(string? userDirectory, string? projectDirectory,
        Func<PersonaCatalog>? current, Action<PersonaCatalog>? publish)
    {
        _userDirectory = userDirectory;
        _projectDirectory = projectDirectory;
        _current = current ?? (() => PersonaRegistry.Current);
        _publish = publish ?? PersonaRegistry.Set;
    }

    public override string Name => "create_digital";
    public override string Description =>
        "Create a new Pando Intellectual from a finished definition: writes it as a file and makes it available in this session. " +
        "The user is shown the complete Pando Intellectual and must approve it first. Use it only after the user has seen the full " +
        "prompt and agreed to it. The new Pando Intellectual can be handed to straight away (the handoff tool and /handoff accept it) unless handoff is false, and the user can start it with /clear <nickname>. " +
        "It never replaces an existing Pando Intellectual.";
    public override ToolRiskLevel RiskLevel => ToolRiskLevel.Destructive;

    /// <summary>The persona that designs personas. No other persona is offered this tool or may call it.</summary>
    public const string OnlyPersona = "alchemist";
    public override IReadOnlyList<string>? OnlyPersonas { get; } = [OnlyPersona];

    protected override JsonElement BuildInputSchema() => SchemaFrom(new
    {
        type = "object",
        properties = new
        {
            nickname = new { type = "string", description = "Short name used to select the Pando Intellectual: lower case letters, digits, '-' and '_', at most 32 characters. It becomes the file name. Must not be in use." },
            name = new { type = "string", description = "Display name on one line, for example \"Tess Pando\"" },
            role = new { type = "string", description = "One line on what the Pando Intellectual is for. The other Pando Intellectuals read this when deciding whether to hand over to it." },
            prompt = new { type = "string", description = "The full Pando Intellectual prompt, in CONSORT, starting with the role in the second person (\"@ You are ...\")" },
            aliases = new { type = "array", items = new { type = "string" }, description = "Optional other names that select the Pando Intellectual, with the same rules as the nickname" },
            handoff = new { type = "boolean", description = "Whether other Pando Intellectuals (and the handoff tool) may hand a conversation to this Pando Intellectual. Default true; use false for a Pando Intellectual that should only be started by the user." },
            tools = new { type = "array", items = new { type = "string" }, description = "Optional allow-list: the only tools (by name, such as read_file) the Pando Intellectual may use, besides handoff. Omit it for every tool. An empty list means none." },
            deny = new { type = "array", items = new { type = "string" }, description = "Optional tools (by name) the Pando Intellectual may not use, removed from whatever it would otherwise have. A Pando Intellectual can be restricted this way, never given more than the others have." },
            scope = new { type = "string", @enum = new[] { "user", "project" }, description = "\"user\" (default) saves it for this user in every project; \"project\" saves it in this project's .agentsharp/superprompts folder" }
        },
        required = new[] { "nickname", "name", "role", "prompt" }
    });

    public override async Task<ToolResult> ExecuteAsync(JsonElement input, CancellationToken ct = default)
    {
        var nickname = GetRequiredString(input, "nickname").Trim().ToLowerInvariant();
        var name = GetRequiredString(input, "name").Trim();
        var role = GetRequiredString(input, "role").Trim();
        var prompt = GetRequiredString(input, "prompt");
        var scope = (GetOptionalString(input, "scope") ?? "user").Trim().ToLowerInvariant();
        var handoff = GetOptionalBool(input, "handoff", true);

        var aliases = new List<string>();
        if (input.TryGetProperty("aliases", out var aliasElement) && aliasElement.ValueKind == JsonValueKind.Array)
            foreach (var a in aliasElement.EnumerateArray())
                if (a.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(a.GetString()))
                    aliases.Add(a.GetString()!.Trim().ToLowerInvariant());

        List<string>? allow = null;
        if (input.TryGetProperty("tools", out var toolsElement) && toolsElement.ValueKind == JsonValueKind.Array)
            allow = ReadNames(toolsElement);
        var deny = input.TryGetProperty("deny", out var denyElement) && denyElement.ValueKind == JsonValueKind.Array
            ? ReadNames(denyElement) : [];
        foreach (var toolName in (allow ?? []).Concat(deny))
            if (!PersonaFile.IsValidToolName(toolName))
                return ToolResult.Error($"Invalid tool name '{toolName}': use the tool's name, such as read_file.");

        var problem = Validate(nickname, name, role, prompt, scope, aliases);
        if (problem is not null)
            return ToolResult.Error(problem);

        var directory = scope == "project"
            ? _projectDirectory ?? PersonaRegistry.ProjectDirectory(Directory.GetCurrentDirectory())
            : _userDirectory ?? PersonaRegistry.DefaultUserDirectory;
        var path = Path.Combine(directory, nickname + ".md");
        if (File.Exists(path))
            return ToolResult.Error($"A file already exists at {path}. Choose another nickname; create_digital never overwrites.");

        var header = new StringBuilder()
            .Append("---\n")
            .Append("name: ").Append(name).Append('\n')
            .Append("aliases: ").Append(string.Join(", ", aliases)).Append('\n')
            .Append("role: ").Append(role).Append('\n')
            .Append("handoff: ").Append(handoff ? "true" : "false").Append('\n');
        if (allow is not null) header.Append("tools: ").Append(string.Join(", ", allow)).Append('\n');
        if (deny.Count > 0) header.Append("deny: ").Append(string.Join(", ", deny)).Append('\n');
        var text = header.Append("---\n")
            .Append(prompt.Replace("\r\n", "\n").Replace('\r', '\n'))
            .ToString();

        // Check that the file reads back as a persona before it is written.
        if (!PersonaFile.TryParse(nickname, text, scope == "project" ? PersonaSource.Project : PersonaSource.User, path, out _, out var error))
            return ToolResult.Error($"The Pando Intellectual file would not be valid: {error}");

        var tempPath = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            Directory.CreateDirectory(directory);
            await File.WriteAllTextAsync(tempPath, text, new UTF8Encoding(false), ct);
            File.Move(tempPath, path, overwrite: false);
        }
        catch (OperationCanceledException)
        {
            try { File.Delete(tempPath); } catch { }
            throw;
        }
        catch (Exception ex)
        {
            try { File.Delete(tempPath); } catch { }
            return ToolResult.Error($"Error writing the Pando Intellectual file: {ex.Message}");
        }

        // Register it now rather than waiting for the file watcher.
        var catalog = PersonaCatalog.Load(_userDirectory ?? PersonaRegistry.DefaultUserDirectory,
            _projectDirectory ?? PersonaRegistry.ProjectDirectory(Directory.GetCurrentDirectory()));
        _publish(catalog);

        if (catalog.Find(nickname) is not { } created || created.Path != path)
        {
            var why = catalog.Warnings.FirstOrDefault(w => w.StartsWith(path, StringComparison.Ordinal));
            return ToolResult.Error($"The file was written to {path} but the Pando Intellectual did not load{(why is null ? "." : $": {why}")}");
        }

        return ToolResult.Success(
            $"Created Pando Intellectual '{nickname}' ({name}) at {path}. It is available now: the user starts it with /clear {nickname}. " +
            (handoff
                ? "It is a handoff target: the handoff tool and /handoff accept it now, and the user can start it with /clear."
                : "It is not a handoff target (handoff: false); only the user can start it, with /clear or /handoff."));
    }

    private static List<string> ReadNames(JsonElement array)
    {
        var names = new List<string>();
        foreach (var e in array.EnumerateArray())
            if (e.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(e.GetString())
                && e.GetString()!.Trim().ToLowerInvariant() is var n && !names.Contains(n))
                names.Add(n);
        return names;
    }

    private string? Validate(string nickname, string name, string role, string prompt, string scope, List<string> aliases)
    {
        if (!PersonaFile.IsValidName(nickname))
            return $"Invalid nickname '{nickname}': use lower case letters, digits, '-' and '_', starting with a letter or digit, at most 32 characters.";
        if (scope is not ("user" or "project"))
            return $"Invalid scope '{scope}': use \"user\" or \"project\".";
        if (name.Length == 0 || name.Length > 100 || name.Any(char.IsControl))
            return "The name must be one line of at most 100 characters.";
        if (role.Length == 0 || role.Length > 300 || role.Any(char.IsControl))
            return "The role must be one line of at most 300 characters.";
        if (string.IsNullOrWhiteSpace(prompt))
            return "The prompt is empty.";
        if (prompt.Length > MaxPromptLength)
            return $"The prompt is {prompt.Length} characters; the limit is {MaxPromptLength}.";

        foreach (var alias in aliases)
            if (!PersonaFile.IsValidName(alias))
                return $"Invalid alias '{alias}': use lower case letters, digits, '-' and '_', at most 32 characters.";

        var catalog = _current();
        foreach (var n in aliases.Prepend(nickname))
            if (catalog.Find(n) is { } existing)
                return $"'{n}' is already used by the Pando Intellectual '{existing.Key}'. Choose another name.";

        var created = catalog.Personas.Count(p => p.Source != PersonaSource.BuiltIn);
        if (created >= MaxCreatedPersonas)
            return $"There are already {created} created Pando Intellectuals; the limit is {MaxCreatedPersonas}. Remove one first.";
        return null;
    }
}
