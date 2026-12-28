using AgentSharpLib.Context;
using AgentSharpLib.Tools;
using AgentSharpLib;
using AgentSharpLib.Llm;
using AgentSharpLib.Memory;

namespace AgentSharp.Tests.Agent;

public class MemoryDirTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("memdir").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private Task<AgentSession> Build(string? memoryDir) =>
        new AgentBuilder().WithOptions(new AgentOptions { MemoryDir = memoryDir }).WithLlmClient(new FakeLlmClient()).WithoutProjectScan()
            .WithSessionManager(new SessionManager(Path.Combine(_root, "out"))).BuildAsync();

    private static string Shared(string session) => Path.Combine(session, "memory", "MEMORY.md");
    private static string Own(string session, string id) => Path.Combine(session, id, "memory", "MEMORY.md");

    // A saved session folder holding one shared entry and one of Ray's.
    private string SessionWithMemory()
    {
        var folder = Path.Combine(_root, "out", "andy-session-x-v0.1");
        Directory.CreateDirectory(Path.GetDirectoryName(Shared(folder))!);
        Directory.CreateDirectory(Path.GetDirectoryName(Own(folder, "ray"))!);
        File.WriteAllText(Shared(folder), "SHARED-ENTRY");
        File.WriteAllText(Own(folder, "ray"), "RAY-ENTRY");
        return folder;
    }

    [Theory]
    [InlineData(null)]
    [InlineData("PANDO")]
    public async Task ByDefault_MemoryIsInTheSessionFolder_AFolderPerPersona(string? option)
    {
        var session = await Build(option);
        var folder = session.SessionFolder!;

        Assert.Equal(Shared(folder), session.Memory!.FilePath);
        Assert.Equal(Own(folder, "ray"), session.Memory.ForPersona("ray").FilePath);
        Assert.Null(session.Memory.Read());

        await session.Memory.ForPersona("ray").AppendAsync("a fact");
        Assert.Contains("a fact", File.ReadAllText(Own(folder, "ray")));

        session.Reset();
        Assert.NotEqual(folder, session.SessionFolder);
        Assert.Null(session.Memory.ForPersona("ray").Read());
    }

    [Fact]
    public async Task APersonasFile_IsCreatedWhenItAnswers_EvenWhenItIsKeptFromEarlierMemory()
    {
        var llm = new FakeStreamingLlmClient().Enqueue(new TextDelta("a"), new StreamDone("end_turn")).Enqueue(new TextDelta("b"), new StreamDone("end_turn"));
        var session = await new AgentBuilder().WithLlmClient(llm).WithoutProjectScan().WithSuperPrompt("andy")
            .WithSessionManager(new SessionManager(Path.Combine(_root, "out"))).BuildAsync();

        await session.CallWithToolAsync(["ray"], "one");
        await session.CallWithToolAsync(["donald"], "two", isolation: new CallIsolation(NoMemory: true));

        var folder = session.SessionFolder!;
        Assert.True(File.Exists(Shared(folder)));
        Assert.True(File.Exists(Own(folder, "andy")));      // the one calling
        Assert.True(File.Exists(Own(folder, "ray")));       // at the session level, though its work is under andy
        Assert.True(File.Exists(Own(folder, "donald")));     // it cannot read earlier memory, but can save
    }

    [Fact]
    public async Task ACalledPersonasOwnMemory_IsItsOwn_NotTheCallers()
    {
        var llm = new FakeStreamingLlmClient()
            .Enqueue(new ToolUseStart("t1", "remember"), new ToolInputDelta("{\"entry\":\"RAY-SAYS\",\"scope\":\"persona\"}"), new ToolUseEnd(), new StreamDone("tool_use"))
            .Enqueue(new TextDelta("done"), new StreamDone("end_turn"));
        var session = await new AgentBuilder().WithLlmClient(llm).WithoutProjectScan().WithSuperPrompt("andy")
            .WithSessionManager(new SessionManager(Path.Combine(_root, "out"))).BuildAsync();

        await session.CallWithToolAsync(["ray"], "one");

        var folder = session.SessionFolder!;
        Assert.Contains("RAY-SAYS", File.ReadAllText(Own(folder, "ray")));
        Assert.DoesNotContain("RAY-SAYS", File.ReadAllText(Own(folder, "andy")));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnAnswerAskedForWithoutMemory_CannotReadItWithItsTools(bool noMemory)
    {
        var llm = new FakeStreamingLlmClient().Enqueue(new TextDelta("ok"), new StreamDone("end_turn"));
        var session = await new AgentBuilder().WithLlmClient(llm).WithoutProjectScan().WithSuperPrompt("andy")
            .WithSessionManager(new SessionManager(Path.Combine(_root, "out"))).BuildAsync();
        await session.CallWithToolAsync(["ray"], "first");

        var shared = Shared(session.SessionFolder!);
        File.AppendAllText(shared, "SECRET-FROM-BEFORE\n");
        var args = System.Text.Json.JsonSerializer.Serialize(new { path = shared });
        llm.Enqueue(new ToolUseStart("t1", "read_file"), new ToolInputDelta(args), new ToolUseEnd(), new StreamDone("tool_use"))
           .Enqueue(new TextDelta("done"), new StreamDone("end_turn"));

        await session.CallWithToolAsync(["ray"], "one", isolation: new CallIsolation(NoMemory: noMemory));

        var seen = string.Join("\n", llm.Requests[^1].Messages.SelectMany(m => m.Content).OfType<ToolResultBlock>().Select(r => r.Content));
        Assert.Equal(!noMemory, seen.Contains("SECRET-FROM-BEFORE"));
        Assert.Equal(noMemory, seen.Contains(ToolWorkingDirectory.WithheldMessage));
        Assert.False(ToolWorkingDirectory.Restricted);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PrivateMemory_KeepsOtherPersonasMemoryFromACalledOne_AndOnlyTheirs(bool namedFolder)
    {
        var llm = new FakeStreamingLlmClient()
            .Enqueue(new ToolUseStart("t1", "remember"), new ToolInputDelta("{\"entry\":\"RAY-SECRET\",\"scope\":\"persona\"}"), new ToolUseEnd(), new StreamDone("tool_use"))
            .Enqueue(new TextDelta("saved"), new StreamDone("end_turn"));
        var session = await new AgentBuilder().WithLlmClient(llm).WithoutProjectScan().WithSuperPrompt("andy")
            .WithSessionManager(new SessionManager(Path.Combine(_root, "out"))).WithOptions(new AgentOptions { MemoryDir = namedFolder ? Path.Combine(_root, "chosen") : null }).BuildAsync();
        await session.CallWithToolAsync(["ray"], "one");
        var folder = namedFolder ? Path.Combine(_root, "chosen") : session.SessionFolder!;
        var sharedFile = namedFolder ? Path.Combine(folder, "MEMORY.md") : Shared(folder);
        File.AppendAllText(sharedFile, "SHARED-FACT\n");
        var id = 1;
        foreach (var path in new[] { Own(folder, "ray"), sharedFile })
            llm.Enqueue(new ToolUseStart($"r{++id}", "read_file"), new ToolInputDelta(System.Text.Json.JsonSerializer.Serialize(new { path })), new ToolUseEnd(), new StreamDone("tool_use"));
        llm.Enqueue(new TextDelta("done"), new StreamDone("end_turn"));

        await session.CallWithToolAsync(["donald"], "two", isolation: new CallIsolation { PrivateMemory = true });

        var sent = Text(llm.Requests[^1].Messages);
        Assert.DoesNotContain("RAY-SECRET", sent);                                  // neither from the file nor from Ray's remember call
        Assert.Contains("(private memory, withheld)", sent);
        Assert.Contains("SHARED-FACT", sent);                                       // shared memory is still read
        Assert.Contains("RAY-SECRET", Text(session.History.Messages));   // the record itself is whole
    }

    // Everything the messages carry: text, tool inputs and tool results.
    private static string Text(IEnumerable<ChatMessage> messages) => string.Join("\n", messages.SelectMany(m => m.Content).Select(b => b switch
    {
        TextBlock t => t.Text,
        ToolUseBlock u => u.Input.GetRawText(),
        ToolResultBlock r => r.Content,
        _ => ""
    }));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ARememberWithNoScope_IsPrivateUnderPrivateMemory_AndSharedOtherwise(bool privateMemory)
    {
        var llm = new FakeStreamingLlmClient()
            .Enqueue(new ToolUseStart("t1", "remember"), new ToolInputDelta("{\"entry\":\"NO-SCOPE\"}"), new ToolUseEnd(), new StreamDone("tool_use"))
            .Enqueue(new TextDelta("done"), new StreamDone("end_turn"));
        var session = await new AgentBuilder().WithLlmClient(llm).WithoutProjectScan().WithSuperPrompt("andy")
            .WithSessionManager(new SessionManager(Path.Combine(_root, "out"))).BuildAsync();

        await session.CallWithToolAsync(["ray"], "one", isolation: new CallIsolation { PrivateMemory = privateMemory });

        var folder = session.SessionFolder!;
        Assert.Equal(privateMemory, File.ReadAllText(Own(folder, "ray")).Contains("NO-SCOPE"));
        Assert.Equal(!privateMemory, File.ReadAllText(Shared(folder)).Contains("NO-SCOPE"));
    }

    [Theory]
    [InlineData("--privatememory ray hi", true, false)]
    [InlineData("--privatememory --blind ray hi", true, true)]
    [InlineData("--blind ray hi", false, true)]
    public void PrivateMemory_IsItsOwnOption(string line, bool privateMemory, bool blind)
    {
        Assert.True(CallRequest.TryParse(line, PersonaRegistry.Current, out var request));
        Assert.Equal(privateMemory, request!.Isolation.PrivateMemory);
        Assert.Equal(blind, request.Isolation.Blind);
    }

    [Fact]
    public void Withheld_LeavesTheOwnFolderReadable()
    {
        var own = Path.Combine(_root, "out", "s", "ray", "1");
        using var folder = ToolWorkingDirectory.Use(own);
        using var withheld = ToolWorkingDirectory.Withhold(p => ToolWorkingDirectory.IsWithin(p, Path.Combine(_root, "out")));

        Assert.False(ToolWorkingDirectory.IsWithheld(Path.Combine(own, "a.txt")));
        Assert.True(ToolWorkingDirectory.IsWithheld(Path.Combine(_root, "out", "s", "memory", "MEMORY.md")));
        Assert.Throws<UnauthorizedAccessException>(() => ToolWorkingDirectory.ResolveExisting(Path.Combine(_root, "out", "s")));
    }

    [Fact]
    public async Task ALoadedSession_ReusesItsMemory_AsACopyInTheNextVersion()
    {
        var session = await Build(null);
        var saved = SessionWithMemory();

        session.Restore(new AgentSharpLib.Agent.ConversationHistory(), state: new SessionState { SessionFolder = saved });

        var next = Path.Combine(_root, "out", "andy-session-x-v0.2");
        Assert.Equal("SHARED-ENTRY", File.ReadAllText(Shared(next)));
        Assert.Equal("RAY-ENTRY", session.Memory!.ForPersona("ray").Read());
        Assert.Contains("SHARED-ENTRY", session.SystemPrompt);
    }

    [Fact]
    public async Task ALoadedSessionWithNoMemory_GetsAnEmptySharedFile_ThatAddsNothingToThePrompt()
    {
        var session = await Build(null);
        var saved = Path.Combine(_root, "out", "andy-session-y-v0.1");
        Directory.CreateDirectory(saved);

        session.Restore(new AgentSharpLib.Agent.ConversationHistory(), state: new SessionState { SessionFolder = saved });

        Assert.True(File.Exists(Shared(Path.Combine(_root, "out", "andy-session-y-v0.2"))));
        Assert.DoesNotContain("# Memory", session.SystemPrompt);
    }

    [Fact]
    public async Task ANamedFolder_IsUsed_EvenForASessionWithItsOwnMemory()
    {
        var chosen = Path.Combine(_root, "chosen");
        var session = await Build(chosen);

        session.Restore(new AgentSharpLib.Agent.ConversationHistory(), state: new SessionState { SessionFolder = SessionWithMemory() });

        Assert.Equal(Path.Combine(chosen, "MEMORY.md"), session.Memory!.FilePath);
        Assert.Equal(Own(chosen, "ray"), session.Memory.ForPersona("ray").FilePath);
        Assert.DoesNotContain("SHARED-ENTRY", session.SystemPrompt);
    }

    [Fact]
    public void TheOption_IsReadFromTheCommandLine()
    {
        var parsed = CommandLineParser.Parse(["--memory-dir", "pando"], _ => null, Path.Combine(_root, "none.json"));

        Assert.Equal("pando", parsed.Options.MemoryDir);
    }
}
