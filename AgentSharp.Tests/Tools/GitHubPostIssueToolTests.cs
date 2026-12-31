using System.Text.Json;
using AgentSharpLib.Tools;
using AgentSharpLib.Tools.Implementations;

namespace AgentSharp.Tests.Tools;

public class GitHubPostIssueToolTests
{
    private static JsonElement Input(string text = "## Issue: A title\n\nFirst paragraph.\r\n\r\nSecond \"quoted\" paragraph.",
        string account = "uu3c", string repository = "owner/repo", int parent = 0) =>
        JsonSerializer.SerializeToElement(new { account, repository, text, parent_issue = parent });

    private sealed class FakeGh
    {
        public string Login = "uu3c";
        public string Titles = "Something else\n";
        public int TokenExit, ParentExit;
        public readonly List<(string Args, string? Stdin, string? Token)> Calls = [];

        public GitHubPostIssueTool Tool() => new((args, stdin, env, _) =>
        {
            var line = string.Join(' ', args);
            Calls.Add((line, stdin, env.GetValueOrDefault("GH_TOKEN")));
            var result =
                line.StartsWith("auth token") ? (TokenExit, "secret-token\n", "no account") :
                line.StartsWith("api user") ? (0, Login + "\n", "") :
                line.Contains("--paginate") ? (0, Titles, "") :
                line.Contains("sub_issues") ? (ParentExit, "{}", "Forbidden") :
                (0, """{"number":7,"id":1234,"html_url":"https://github.com/owner/repo/issues/7"}""", "");
            return Task.FromResult(result);
        });

        public bool Posted => Calls.Any(c => c.Args.Contains("--method POST"));
    }

    [Fact]
    public async Task Posts_TitleAndParagraphs_AsTheAccount()
    {
        var gh = new FakeGh();
        var result = await gh.Tool().ExecuteAsync(Input(parent: 88));

        Assert.False(result.IsError, result.Output);
        Assert.Contains("https://github.com/owner/repo/issues/7", result.Output);
        Assert.DoesNotContain("secret-token", result.Output);
        Assert.Contains("--user uu3c", gh.Calls[0].Args);
        var post = gh.Calls.Single(c => c.Args.StartsWith("api --method POST repos/owner/repo/issues --input"));
        Assert.Equal("secret-token", post.Token);
        var sent = JsonSerializer.Deserialize<JsonElement>(post.Stdin!);
        Assert.Equal("A title", sent.GetProperty("title").GetString());
        var body = sent.GetProperty("body").GetString()!;
        Assert.StartsWith("First paragraph.\n\nSecond \"quoted\" paragraph.\n\n---\n_Declaration:", body);
        Assert.EndsWith("Sub-issue of #88.\n_- UU Pando III - untouched by human hands, unread by human eyes_", body);
        Assert.Contains(gh.Calls, c => c.Args.Contains("issues/88/sub_issues") && c.Stdin!.Contains("1234"));
    }

    [Fact]
    public async Task DoesNotPost_ATitleThatExists()
    {
        var gh = new FakeGh { Titles = "a TITLE\r\n" };
        Assert.True((await gh.Tool().ExecuteAsync(Input())).IsError);
        Assert.False(gh.Posted);
    }

    [Theory]
    [InlineData(1, "uu3c")]        // not signed in
    [InlineData(0, "someoneelse")] // token belongs to another account
    public async Task DoesNotPost_WithoutTheRightSignIn(int tokenExit, string login)
    {
        var gh = new FakeGh { TokenExit = tokenExit, Login = login };
        Assert.True((await gh.Tool().ExecuteAsync(Input())).IsError);
        Assert.False(gh.Posted);
    }

    [Fact]
    public async Task ReportsSuccess_WhenOnlyTheSubIssueLinkFails()
    {
        var result = await new FakeGh { ParentExit = 1 }.Tool().ExecuteAsync(Input(parent: 88));
        Assert.False(result.IsError);
        Assert.Contains("could not be made a sub-issue", result.Output);
    }

    [Theory]
    [InlineData("Only a title", "uu3c", "owner/repo")]
    [InlineData("T\n\nBody", "-bad", "owner/repo")]
    [InlineData("T\n\nBody", "uu3c", "owner/repo/issues")]
    [InlineData("T\n\nBody", "uu3c", "owner/..")]
    public void Refuses_BadInput(string text, string account, string repository) =>
        Assert.Throws<ArgumentException>(() => GitHubPostIssueTool.Read(Input(text, account, repository)));

    [Fact]
    public void Summary_ShowsEverythingThatWillBeSent()
    {
        var summary = GitHubPostIssueTool.Summarize(Input("T\n\nSeen\u001b[2K\n" + new string('x', 20_000) + "\nlast line"));
        Assert.Contains("as 'uu3c' to https://github.com/owner/repo/issues", summary);
        Assert.Contains("| last line", summary);
        Assert.Contains(new string('x', 20_000), summary);
        Assert.Contains("Declaration", summary);
        Assert.DoesNotContain("\u001b", summary, StringComparison.Ordinal);
    }

    [Fact]
    public void OnlyUu3c_MayUseIt_AndItNeedsApproval()
    {
        var tool = new GitHubPostIssueTool();
        Assert.Equal(ToolRiskLevel.Destructive, tool.RiskLevel);
        Assert.Null(new ToolScope { Persona = "uu3c" }.Denial(tool));
        Assert.NotNull(new ToolScope { Persona = "connie" }.Denial(tool));
    }
}
