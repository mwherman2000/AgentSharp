using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AgentSharpLib.Tools.Implementations;

/// <summary>
/// Files one GitHub issue, as a chosen account, with the GitHub CLI (<c>gh</c>). It is
/// <see cref="ToolRiskLevel.Destructive"/> and asked about every time (see <c>ApprovalGate</c>): what it posts is public
/// and carries the account's name, so the user sees the account, repository, title and whole body first.
/// <para>The account must already be signed in to <c>gh</c> (<c>gh auth login</c>). Its token is read from gh's own
/// store, handed only to the gh processes this call starts, and never shown or saved.</para>
/// </summary>
public partial class GitHubPostIssueTool : ToolBase
{
    public const string ToolName = "github_post_issue";
    /// <summary>GitHub's limit on an issue body. A longer one is refused, not cut.</summary>
    public const int MaxBodyLength = 65_536;
    /// <summary>GitHub's limit on an issue title.</summary>
    public const int MaxTitleLength = 256;

    private const string Footer =
        "---\n_Declaration: AI-assisted draft, filed by the github_post_issue tool; not yet reviewed by a named person._";

    /// <summary>The last line of every issue: who it is from (the one persona that has this tool) and the sign-off.</summary>
    private const string Byline = "_- UU Pando III - untouched by human hands, unread by human eyes_";

    /// <summary>Runs gh: arguments, standard input, environment changes (a null value removes the variable).</summary>
    internal delegate Task<(int ExitCode, string Stdout, string Stderr)> GhRunner(
        IReadOnlyList<string> args, string? stdin, IReadOnlyDictionary<string, string?> environment, CancellationToken ct);

    private readonly GhRunner _gh;

    public GitHubPostIssueTool() : this(null) { }

    /// <summary>For tests: stand in for gh.</summary>
    internal GitHubPostIssueTool(GhRunner? gh) => _gh = gh ?? RunGhAsync;

    public override string Name => ToolName;
    public override string Description =>
        "Post one new issue to a GitHub repository as the given account. The user is shown the account, repository, title and " +
        "complete body and must approve every call. The first line of text is the issue title; the paragraphs after it are the " +
        "body, in GitHub Markdown. An AI-assistance declaration and a byline are added to the end of the body, so do not write them yourself. An issue whose title already " +
        "exists in the repository (open or closed) is not posted again.";
    public override ToolRiskLevel RiskLevel => ToolRiskLevel.Destructive;
    public override IReadOnlyList<string>? OnlyPersonas { get; } = ["uu3c"];

    protected override JsonElement BuildInputSchema() => SchemaFrom(new
    {
        type = "object",
        properties = new
        {
            account = new { type = "string", description = "GitHub account to post as, for example \"uu3c\". It must already be signed in to the GitHub CLI." },
            repository = new { type = "string", description = "GitHub project to post to, as \"owner/name\", for example \"trustoverip/dtgwg-rahp-tf\"" },
            text = new { type = "string", description = "The issue: the title on the first line, then the body as one or more paragraphs of Markdown" },
            parent_issue = new { type = "integer", description = "Optional number of an issue in the same repository to make the new one a sub-issue of" }
        },
        required = new[] { "account", "repository", "text" }
    });

    /// <summary>One issue as it will be sent.</summary>
    internal sealed record Draft(string Account, string Repository, string Title, string Body, int ParentIssue);

    /// <summary>Reads a call's input into the issue it would post. The approval prompt and the post both use this, so what is approved is what is sent.</summary>
    internal static Draft Read(JsonElement input)
    {
        var account = GetRequiredString(input, "account").Trim().TrimStart('@');
        if (!AccountName().IsMatch(account))
            throw new ArgumentException($"'{account}' is not a GitHub account name.");

        var repository = GetRequiredString(input, "repository").Trim();
        if (!RepositoryName().IsMatch(repository))
            throw new ArgumentException($"'{repository}' is not a repository: give it as owner/name.");

        // Control characters are dropped: in a terminal they could hide part of the text from the person approving it.
        var text = new string(GetRequiredString(input, "text").Replace("\r\n", "\n").Replace('\r', '\n')
            .Where(c => c is '\n' or '\t' || !char.IsControl(c)).ToArray()).Trim('\uFEFF', ' ', '\n', '\t');
        var parts = text.Split('\n', 2);
        var title = TitlePrefix().Replace(parts[0], "").Trim();
        var body = parts.Length > 1 ? parts[1].Trim() : "";
        if (title.Length == 0 || body.Length == 0)
            throw new ArgumentException("text needs a title on the first line and at least one paragraph after it.");
        if (title.Length > MaxTitleLength)
            throw new ArgumentException($"The first line of text is the title and is {title.Length} characters; GitHub allows {MaxTitleLength}.");

        var parent = GetOptionalInt(input, "parent_issue", 0);
        if (parent < 0)
            throw new ArgumentException("parent_issue must be an issue number.");

        body += "\n\n" + Footer;
        if (parent > 0) body += $"\n\nSub-issue of #{parent}.";
        body += "\n" + Byline;   // one newline: GitHub issues show it as the next line, with no gap
        if (body.Length > MaxBodyLength)
            throw new ArgumentException($"The body is {body.Length} characters; GitHub allows {MaxBodyLength}. Nothing was posted.");

        return new Draft(account, repository, title, body, parent);
    }

    /// <summary>The whole issue, readable, for the approval prompt.</summary>
    internal static string Summarize(JsonElement input)
    {
        var d = Read(input);
        return $"Post a GitHub issue as '{d.Account}' to https://github.com/{d.Repository}/issues\n" +
               (d.ParentIssue > 0 ? $"  Sub-issue of: #{d.ParentIssue}\n" : "") +
               $"  Title: {d.Title}\n  Body:\n" +
               string.Join("\n", d.Body.Split('\n').Select(l => "    | " + l));
    }

    public override async Task<ToolResult> ExecuteAsync(JsonElement input, CancellationToken ct = default)
    {
        var d = Read(input);

        // Ask gh for this account's stored token, with any token in the environment out of the way.
        var clean = new Dictionary<string, string?> { ["GH_TOKEN"] = null, ["GITHUB_TOKEN"] = null };
        var token = await _gh(["auth", "token", "--hostname", "github.com", "--user", d.Account], null, clean, ct);
        if (token.ExitCode != 0 || token.Stdout.Trim().Length == 0)
            return ToolResult.Error($"The GitHub CLI has no sign-in for '{d.Account}', so nothing was posted. " +
                                    $"The user can add it with: gh auth login. {token.Stderr.Trim()}");

        var env = new Dictionary<string, string?> { ["GH_TOKEN"] = token.Stdout.Trim(), ["GITHUB_TOKEN"] = null, ["GH_HOST"] = "github.com" };

        var user = await _gh(["api", "user", "--jq", ".login"], null, env, ct);
        if (user.ExitCode != 0)
            return ToolResult.Error($"Sign-in as '{d.Account}' failed, so nothing was posted. {user.Stderr.Trim()}");
        if (!user.Stdout.Trim().Equals(d.Account, StringComparison.OrdinalIgnoreCase))
            return ToolResult.Error($"The token is for '{user.Stdout.Trim()}', not '{d.Account}', so nothing was posted.");

        var titles = await _gh(["api", "--paginate", $"repos/{d.Repository}/issues?state=all&per_page=100", "--jq", ".[].title"], null, env, ct);
        if (titles.ExitCode != 0)
            return ToolResult.Error($"Could not list the existing issues of {d.Repository}, so nothing was posted. {titles.Stderr.Trim()}");
        if (titles.Stdout.Split('\n').Any(t => t.TrimEnd('\r').Equals(d.Title, StringComparison.OrdinalIgnoreCase)))
            return ToolResult.Error($"{d.Repository} already has an issue titled \"{d.Title}\", so nothing was posted.");

        // The JSON goes on standard input, which avoids any quoting of the title or body.
        var posted = await _gh(["api", "--method", "POST", $"repos/{d.Repository}/issues", "--input", "-"],
            JsonSerializer.Serialize(new { title = d.Title, body = d.Body }), env, ct);
        if (posted.ExitCode != 0)
            return ToolResult.Error($"Posting failed. {posted.Stderr.Trim()} {posted.Stdout.Trim()}");

        using var issue = JsonDocument.Parse(posted.Stdout);
        var number = issue.RootElement.GetProperty("number").GetInt32();
        var result = $"Posted issue #{number} as {d.Account}: {issue.RootElement.GetProperty("html_url").GetString()}";

        if (d.ParentIssue > 0)
        {
            var linked = await _gh(["api", "--method", "POST", $"repos/{d.Repository}/issues/{d.ParentIssue}/sub_issues", "--input", "-"],
                JsonSerializer.Serialize(new { sub_issue_id = issue.RootElement.GetProperty("id").GetInt64() }), env, ct);
            if (linked.ExitCode != 0)
                result += $"\nThe issue is posted, but it could not be made a sub-issue of #{d.ParentIssue} (this needs repository permission). " +
                          "The text reference in the body is there. Do not post it again.";
        }

        return ToolResult.Success(result);
    }

    private static async Task<(int, string, string)> RunGhAsync(
        IReadOnlyList<string> args, string? stdin, IReadOnlyDictionary<string, string?> environment, CancellationToken ct)
    {
        var utf8 = new UTF8Encoding(false);
        var start = new ProcessStartInfo("gh")
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = utf8,
            StandardOutputEncoding = utf8,
            StandardErrorEncoding = utf8,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        foreach (var arg in args) start.ArgumentList.Add(arg);
        foreach (var (name, value) in environment)
        {
            if (value is null) start.Environment.Remove(name);
            else start.Environment[name] = value;
        }

        Process process;
        try { process = Process.Start(start)!; }
        catch (System.ComponentModel.Win32Exception)
        {
            return (-1, "", "GitHub CLI (gh) was not found. Install it with: winget install --id GitHub.cli");
        }

        using (process)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(120));
            try
            {
                var stdout = process.StandardOutput.ReadToEndAsync(timeout.Token);
                var stderr = process.StandardError.ReadToEndAsync(timeout.Token);
                if (stdin is not null) await process.StandardInput.WriteAsync(stdin.AsMemory(), timeout.Token);
                process.StandardInput.Close();
                await process.WaitForExitAsync(timeout.Token);
                return (process.ExitCode, await stdout, await stderr);
            }
            catch (OperationCanceledException)
            {
                try { process.Kill(true); } catch { }
                if (ct.IsCancellationRequested) throw;
                return (-1, "", "gh did not finish within 120 seconds. If it was posting, check the repository before trying again.");
            }
        }
    }

    [GeneratedRegex(@"^[A-Za-z0-9](?:[A-Za-z0-9_-]{0,38})$")]
    private static partial Regex AccountName();

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9-]*/(?!\.{1,2}$)[A-Za-z0-9._-]+$")]
    private static partial Regex RepositoryName();

    // A leading Markdown heading mark, "Issue:" label, or "Title:" label on the title line.
    [GeneratedRegex(@"^\s*(?:#{1,6}\s+)?(?:(?:Issue|Title):\s*)?", RegexOptions.IgnoreCase)]
    private static partial Regex TitlePrefix();
}
