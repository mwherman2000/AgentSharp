using AgentSharpLib.Tools;
using System.Text.RegularExpressions;
using AgentSharpLib;
using AgentSharpLib.Agent;
using AgentSharpLib.Context;
using AgentSharpLib.Transcripts;
using AgentSharpLib.Llm;
using AgentSharpLib.Memory;

namespace AgentSharp.Tests.Agent;

/// <summary>The automatic saves: before and after /compact, and before a handoff.</summary>
public class AutoSaveTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "agentsharp_autosave_" + Guid.NewGuid().ToString("N")[..8]);
    private readonly List<string> _transcripts = [];

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, true);
    }

    private static StreamEvent[] Reply(string text) => [new TextDelta(text), new StreamDone("end_turn")];

    private async Task<AgentSession> BuildAsync(FakeStreamingLlmClient llm, string persona = "ray", bool withSessions = true)
    {
        var builder = new AgentBuilder().WithLlmClient(llm).WithoutProjectScan().WithoutMemory().WithSuperPrompt(persona);
        if (withSessions) builder.WithSessionManager(new SessionManager(_dir));
        return await builder.BuildAsync();
    }

    // The saved history files, in the history folders of the session folders under the root.
    private string[] SessionFiles(string pattern) => Directory.Exists(_dir)
        ? Directory.GetFiles(_dir, pattern, SearchOption.AllDirectories)
            .Where(f => f.EndsWith(".json") && Path.GetFileName(Path.GetDirectoryName(f)) == "history")
            .Select(f => Path.GetFileName(f)).Order().ToArray()
        : [];

    private string[] Transcripts(string pattern) =>
        Directory.GetFiles(_dir, pattern, SearchOption.AllDirectories).Select(f => Path.GetFileName(f)).Order().ToArray();

    [Fact]
    public void FileStamp_Is24HourWithTheZone_AndHasNoCharactersAWindowsFileNameCannotHold()
    {
        var stamp = LocalTime.FileStamp(new DateTimeOffset(2026, 10, 29, 15, 4, 5, TimeZoneInfo.Local.GetUtcOffset(new DateTime(2026, 10, 29, 15, 4, 5))));

        Assert.Matches(@"^2026-10-29_15-04-05-[A-Z0-9]{2,5}$", stamp); // 15 = 3 pm on a 24-hour clock
        Assert.DoesNotContain(':', stamp);
        Assert.DoesNotContain(' ', stamp);
    }

    [Fact]
    public async Task SaveName_IsPersonaKindAndStamp_AndFollowsTheHandoffs()
    {
        var session = await BuildAsync(new FakeStreamingLlmClient(), "ray");

        Assert.Matches(@"^ray-saved-\d{4}-\d\d-\d\d_\d\d-\d\d-\d\d-[A-Z0-9]+$", session.SaveName("saved"));
        Assert.Matches(@"^ray-transcript-\d{4}-\d\d-\d\d_\d\d-\d\d-\d\d-[A-Z0-9]+$", session.SaveName("transcript")); // /transcribe with no name

        session.Handoff("donald");
        Assert.Matches(@"^donald-saved-\d{4}-\d\d-\d\d_\d\d-\d\d-\d\d-[A-Z0-9]+$", session.SaveName("saved"));
    }

    [Fact]
    public async Task SaveName_ForACustomSystemPrompt_IsNamedLikeAPersona()
    {
        var session = await new AgentBuilder().WithLlmClient(new FakeStreamingLlmClient())
            .WithoutProjectScan().WithoutMemory().WithSystemPrompt("x").BuildAsync();

        Assert.StartsWith($"{SystemPromptBuilder.ResolveKey(null)}-saved-", session.SaveName("saved"));
    }

    [Fact]
    public async Task Handoff_SavesFirst_AsPersonaHandoffTarget_WithATranscript()
    {
        var llm = new FakeStreamingLlmClient().Enqueue(Reply("one"));
        var session = await BuildAsync(llm);
        await session.SendAsync("hi");

        session.Handoff("donald");

        var saved = SessionFiles("ray-handoff-donald-*.json");
        Assert.Single(saved);
        Assert.Matches(@"^ray-handoff-donald-\d{4}-\d\d-\d\d_\d\d-\d\d-\d\d-[A-Z0-9]+\.json$", saved[0]);
        Assert.Single(Transcripts("ray-handoff-donald-*.docx"));

        // Saved before the switch: the file holds the conversation as it was, still as ray, with no handoff record yet.
        var loaded = await new SessionManager(_dir).LoadAsync(Path.GetFileNameWithoutExtension(saved[0]));
        Assert.Equal(2, loaded!.Count);
        Assert.DoesNotContain(loaded.Messages, m => m.Kind == PromptKind.Hnd);
        Assert.Equal("donald", session.SuperPrompt);
    }

    [Fact]
    public async Task HandoffByTheTool_SavesAConsistentHistory_NotOneEndingInAnUnansweredToolCall()
    {
        var llm = new FakeStreamingLlmClient()
            .Enqueue(new ToolUseStart("h1", "handoff"), new ToolInputDelta("""{"persona":"donald"}"""), new ToolUseEnd(), new StreamDone("tool_use"))
            .Enqueue(Reply("Handing over."));
        var session = await BuildAsync(llm, "andy");

        await session.SendAsync("negotiate this");

        var saved = SessionFiles("andy-handoff-donald-*.json");
        Assert.Single(saved);
        var loaded = await new SessionManager(_dir).LoadAsync(Path.GetFileNameWithoutExtension(saved[0]));
        Assert.Equal(4, loaded!.Count); // user, tool_use, tool_result, final answer
        Assert.Equal("Handing over.", loaded.GetLastAssistantText());
    }

    [Fact]
    public async Task Return_SavesFirst_AsPersonaReturnTarget_WithATranscript()
    {
        var llm = new FakeStreamingLlmClient().Enqueue(Reply("one"));
        var session = await BuildAsync(llm);
        await session.SendAsync("hi");
        session.Handoff("donald");

        session.Return();

        var saved = SessionFiles("donald-return-ray-*.json");
        Assert.Single(saved);
        Assert.Single(Transcripts("donald-return-ray-*.docx"));
        Assert.Equal("ray", session.SuperPrompt);
    }

    [Fact]
    public async Task Transcript_PrefixesTypedPromptsWithTheirPersona_ButNotGeneratedOnes()
    {
        var llm = new FakeStreamingLlmClient().Enqueue(Reply("one")).Enqueue(Reply("two")).Enqueue(Reply("three"));
        var session = await BuildAsync(llm);
        await session.SendAsync("first");
        session.Handoff("donald");
        await session.SendAsync("second");
        session.Return();
        await session.SendAsync("third");

        var pairs = AgentSharpLib.Transcripts.ConversationTranscript.BuildQaPairs(session.History, currentPersona: "ray");
        var questions = pairs.Select(p => p.Question).ToList();

        Assert.Contains("ray> first", questions);
        Assert.Contains("donald> second", questions);
        Assert.Contains("ray> third", questions);
    }

    [Theory]
    [InlineData("ray")]      // already in charge: nothing happens
    [InlineData("nobody")]   // unknown: rejected before anything changes
    public async Task Handoff_ThatDoesNothing_SavesNothing(string target)
    {
        var session = await BuildAsync(new FakeStreamingLlmClient());

        try { session.Handoff(target); } catch (ArgumentException) { }

        Assert.Empty(SessionFiles("*.json"));
        Assert.Empty(Transcripts("*-20??-??-??_??-??-??-*.docx"));
    }

    [Fact]
    public async Task WithoutASessionManager_NothingIsSaved_AndHandoffStillWorks()
    {
        var session = await BuildAsync(new FakeStreamingLlmClient(), withSessions: false);

        session.Handoff("donald");

        Assert.Equal("donald", session.SuperPrompt);
        Assert.Null(session.AutoSave("anything", withTranscript: true));
    }

    [Fact]
    public async Task Compact_SavesBeforeWithATranscript_AndAfterWithout()
    {
        var llm = new FakeStreamingLlmClient();
        for (var i = 0; i < 4; i++) llm.Enqueue(Reply($"answer {i}"));
        var session = await BuildAsync(llm);
        for (var i = 0; i < 4; i++) await session.SendAsync($"question {i}");

        var outcome = session.Compact(50, dropOldest: true);

        Assert.True(outcome.Result!.TurnsDropped > 0);
        Assert.Matches(@"^ray-compact-before-\d{4}-\d\d-\d\d_\d\d-\d\d-\d\d-[A-Z0-9]+$", outcome.Before!.SessionId!);
        Assert.Matches(@"^ray-compact-after-\d{4}-\d\d-\d\d_\d\d-\d\d-\d\d-[A-Z0-9]+$", outcome.After!.SessionId!);
        Assert.NotNull(outcome.Before.TranscriptPath);
        Assert.Null(outcome.After.TranscriptPath);
        Assert.Single(Transcripts("ray-compact-before-*.docx"));
        Assert.Empty(Transcripts("ray-compact-after-*.docx"));

        // Before holds every turn; after holds the shortened conversation and the compaction record.
        var sessions = new SessionManager(_dir);
        var before = await sessions.LoadAsync(outcome.Before.SessionId!);
        var after = await sessions.LoadAsync(outcome.After.SessionId!);
        Assert.Equal(8, before!.Count);
        Assert.True(after!.Count < before.Count + 1);
        Assert.Equal(PromptKind.Cmp, after.Messages[^1].Kind);
    }

    private static List<string> UserTextAndRecords(AgentSession session) =>
        session.History.Messages.Select(m => m.Role == MessageRole.User ? "user: " + m.GetText() : m.Kind.IsLocalRecord() ? "record: " + m.GetText() : "answer").ToList();

    [Fact]
    public async Task Handoff_WithACommandLine_RecordsItAsThePromptAheadOfTheHandoffRecord()
    {
        var session = await BuildAsync(new FakeStreamingLlmClient(), withSessions: false);

        session.Handoff("donald", commandText: "/handoff donald");

        var kinds = UserTextAndRecords(session);
        Assert.Equal("user: /handoff donald", kinds[0]);
        Assert.StartsWith("record: Handoff: Ray Pando -> Donald J. Pando", kinds[1]);
        var pairs = AgentSharpLib.Transcripts.ConversationTranscript.BuildQaPairs(session.History, currentPersona: "donald");
        Assert.Equal("ray> /handoff donald", pairs[0].Question);   // the prompt belongs to the persona that was in charge when it was typed
    }

    [Fact]
    public async Task Handoff_ThatIsRefusedOrDoesNothing_RecordsNoCommand()
    {
        var session = await BuildAsync(new FakeStreamingLlmClient(), withSessions: false);

        Assert.Throws<ArgumentException>(() => session.Handoff("nobody", commandText: "/handoff nobody"));
        session.Handoff("ray", commandText: "/handoff ray");   // already in charge

        Assert.Equal(0, session.History.Count);
        Assert.Equal("ray", session.SuperPrompt);
    }

    [Fact]
    public async Task Return_WithACommandLine_RecordsItAheadOfTheReturnRecord_AndNothingWhenThereIsNothingToReturnTo()
    {
        var session = await BuildAsync(new FakeStreamingLlmClient(), withSessions: false);
        Assert.Throws<InvalidOperationException>(() => session.Return(commandText: "/return"));
        Assert.Equal(0, session.History.Count);

        session.Handoff("donald");
        session.Return("done here", commandText: "/return done here");

        var kinds = UserTextAndRecords(session);
        Assert.Equal("user: /return done here", kinds[^2]);
        Assert.StartsWith("record: Return: Donald J. Pando -> Ray Pando", kinds[^1]);
    }

    [Fact]
    public async Task Compact_WithACommandLine_RecordsItAheadOfTheCompactionRecord_ButNotWhenNothingIsDropped()
    {
        var llm = new FakeStreamingLlmClient();
        for (var i = 0; i < 4; i++) llm.Enqueue(Reply($"answer {i}"));
        var session = await BuildAsync(llm);
        for (var i = 0; i < 4; i++) await session.SendAsync($"question {i}");

        var outcome = session.Compact(50, dropOldest: true, commandText: "/compact -50");

        Assert.True(outcome.Result!.TurnsDropped > 0);
        var kinds = UserTextAndRecords(session);
        Assert.Equal("user: /compact -50", kinds[^2]);
        Assert.StartsWith("record: Conversation compacted", kinds[^1]);

        var before = session.History.Count;
        var nothing = session.Compact(100, dropOldest: false, commandText: "/compact +100");   // keep everything: nothing to drop
        Assert.Equal(0, nothing.Result!.TurnsDropped);
        Assert.Equal(before, session.History.Count);
    }

    [Fact]
    public async Task Compact_Twice_ChainsTheSavedSessionsBackwards()
    {
        var llm = new FakeStreamingLlmClient();
        for (var i = 0; i < 8; i++) llm.Enqueue(Reply($"answer {i}"));
        var session = await BuildAsync(llm);
        for (var i = 0; i < 4; i++) await session.SendAsync($"question {i}");
        var first = session.Compact(50, dropOldest: true);
        for (var i = 4; i < 8; i++) await session.SendAsync($"question {i}");
        var second = session.Compact(50, dropOldest: true); // usually within the same second as the first

        var firstId = first.Before!.SessionId!;
        var secondId = second.Before!.SessionId!;
        Assert.NotEqual(firstId, secondId);
        Assert.Equal(secondId, SessionManager.IdOf(session.History.PreviousSessionId!));
        Assert.True(Path.IsPathFullyQualified(session.History.PreviousSessionId!));

        var sessions = new SessionManager(_dir);
        Assert.Equal(sessions.PathOf(secondId), (await sessions.LoadAsync(second.After!.SessionId!))!.PreviousSessionId);
        Assert.Equal(sessions.PathOf(firstId), (await sessions.LoadAsync(secondId))!.PreviousSessionId);
        Assert.Null((await sessions.LoadAsync(firstId))!.PreviousSessionId);
        Assert.Contains($"Before compacting: session {secondId}.", session.History.Messages[^1].GetText());
    }

    [Fact]
    public async Task Chain_PutsBackEveryDroppedTurn_OnceAndInOrder()
    {
        var llm = new FakeStreamingLlmClient();
        for (var i = 0; i < 8; i++) llm.Enqueue(Reply($"answer {i}"));
        var session = await BuildAsync(llm);
        for (var i = 0; i < 4; i++) await session.SendAsync($"question {i}");
        session.Compact(50, dropOldest: true);
        for (var i = 4; i < 8; i++) await session.SendAsync($"question {i}");
        session.Compact(50, dropOldest: true);
        var count = session.History.Count;

        var chained = HistoryChain.Expand(session.History, new SessionManager(_dir));

        Assert.Null(chained.Gap);
        Assert.Equal(2, chained.SessionsFollowed);
        Assert.Equal(0, chained.History.PromptOffset);
        Assert.Equal(8, chained.History.QuestionCount);
        Assert.Equal(Enumerable.Range(0, 8).Select(i => $"question {i}"),
            chained.History.Messages.Where(m => m.Role == MessageRole.User).Select(m => m.GetText()));
        Assert.Equal(2, chained.History.Messages.Count(m => m.Kind == PromptKind.Cmp));
        Assert.Equal(count, session.History.Count); // the conversation itself is untouched
    }

    [Theory]
    [InlineData(false)] // the earlier session was deleted
    [InlineData(true)]  // or saved over with something else
    public async Task Chain_SaysWhichPromptsAreMissing_WhenAnEarlierSessionIsUnusable(bool overwritten)
    {
        var llm = new FakeStreamingLlmClient();
        for (var i = 0; i < 4; i++) llm.Enqueue(Reply($"answer {i}"));
        var session = await BuildAsync(llm);
        for (var i = 0; i < 4; i++) await session.SendAsync($"question {i}");
        var id = session.Compact(50, dropOldest: true).Before!.SessionId!;
        var sessions = new SessionManager(_dir);
        if (overwritten) sessions.Save(new ConversationHistory(), id);
        else File.Delete(sessions.PathOf(id)!);

        var chained = HistoryChain.Expand(session.History, sessions);

        Assert.Equal(0, chained.SessionsFollowed);
        Assert.StartsWith($"Prompts 1-{session.History.PromptOffset} are missing", chained.Gap);
        Assert.Equal(chained.Gap, chained.History.Messages[0].GetText());
    }

    [Fact]
    public async Task EveryAutoSave_IsANewFile_EvenWithinTheSameSecond()
    {
        var llm = new FakeStreamingLlmClient();
        llm.Enqueue(Reply("hi"));
        var session = await BuildAsync(llm, "ray");
        await session.SendAsync("hello");

        var first = session.AutoSave("load", withTranscript: false)!;
        var second = session.AutoSave("load", withTranscript: false)!;

        Assert.NotEqual(first.SessionId, second.SessionId);
        Assert.Equal(2, SessionFiles("*-load-*").Length);
    }

    [Fact]
    public async Task ACall_IsSavedOnce_WhenItIsDone()
    {
        var llm = new FakeStreamingLlmClient();
        llm.Enqueue(Reply("Ray answers."));
        llm.Enqueue(Reply("Donald answers."));
        var session = await BuildAsync(llm, "andy");

        await session.CallAsync(["ray", "donald"], "go");

        Assert.Single(SessionFiles("*-call-*"));
        Assert.Single(SessionFiles("*-call-delegate-ray-donald-2*"));
    }

    [Fact]
    public async Task ACallToAWholeGroup_IsSavedUnderTheGroupsName()
    {
        var llm = new FakeStreamingLlmClient();
        var others = PersonaRegistry.Current.Keys.Where(k => k != "andy").ToList();
        foreach (var key in others) llm.Enqueue(Reply($"{key} answers."));
        var session = await BuildAsync(llm, "andy");

        await session.CallAsync(others, "go", parallel: false, referral: CallReferral.Off);

        Assert.Single(SessionFiles("*-call-noreferral-world-2*"));
    }

    [Fact]
    public async Task EachPersona_HasAFolderBeneathTheSessions_AndTheCalledNestUnderTheCaller()
    {
        var llm = new FakeStreamingLlmClient();
        llm.Enqueue(Reply("hi"));
        llm.Enqueue(Reply("Ray answers."));
        llm.Enqueue(Reply("Ray answers again."));
        var session = await BuildAsync(llm, "andy");

        await session.SendAsync("hello");
        await session.CallAsync(["ray"], "go");
        await session.CallAsync(["ray"], "go on");

        var andy = Path.Combine(session.SessionFolder!, "andy");
        Assert.StartsWith("andy-session-", Path.GetFileName(session.SessionFolder));
        Assert.True(Directory.Exists(andy));
        Assert.True(Directory.Exists(Path.Combine(andy, "ray")));
        Assert.True(Directory.Exists(Path.Combine(andy, "ray-2")));
    }

    [Fact]
    public async Task EverySave_PutsItsTranscriptAndACopyOfItsHistoryInTheSessionFolder()
    {
        var llm = new FakeStreamingLlmClient();
        llm.Enqueue(Reply("hi"));
        var session = await BuildAsync(llm, "andy");
        await session.SendAsync("hello");

        var first = session.AutoSave("load", withTranscript: true)!;
        var second = session.AutoSave("load", withTranscript: true)!;

        foreach (var id in new[] { first.SessionId!, second.SessionId! })
        {
            Assert.True(File.Exists(Path.Combine(session.SessionFolder!, $"{id}.docx")));
            Assert.True(File.Exists(Path.Combine(session.SessionFolder!, "history", $"{id}.json")));
        }
    }

    [Fact]
    public void ThePersonaInCharge_ChangesAnExistingProjectFileWhereItIs()
    {
        var existing = $"existing-{Guid.NewGuid():N}.txt";
        var folder = Directory.CreateTempSubdirectory("persona-").FullName;
        File.WriteAllText(existing, "x");
        try
        {
            using (ToolWorkingDirectory.Use(folder, editsProject: true))
            {
                Assert.Equal(Path.GetFullPath(existing), ToolWorkingDirectory.ResolveForWrite(existing));
                Assert.Equal(Path.Combine(folder, "new.txt"), ToolWorkingDirectory.ResolveForWrite("new.txt"));
            }
            using (ToolWorkingDirectory.Use(folder, editsProject: false))
                Assert.Equal(Path.Combine(folder, existing), ToolWorkingDirectory.ResolveForWrite(existing));
        }
        finally { File.Delete(existing); Directory.Delete(folder, recursive: true); }
    }

    [Fact]
    public async Task Transcribe_WithChain_IncludesTheDroppedTurns()
    {
        var llm = new FakeStreamingLlmClient();
        for (var i = 0; i < 4; i++) llm.Enqueue(Reply($"answer {i}"));
        var session = await BuildAsync(llm);
        for (var i = 0; i < 4; i++) await session.SendAsync($"question {i}");
        session.Compact(50, dropOldest: true);
        var name = $"chain-{Guid.NewGuid():N}.md";

        var plain = File.ReadAllText(session.WriteTranscript(name));
        var chained = File.ReadAllText(session.WriteTranscript(name, new TranscriptOptions(Chain: true), out var note));
        File.Delete(Path.Combine(session.Project.WorkingDirectory, name));

        Assert.DoesNotContain("question 0", plain);
        Assert.Contains("question 0", chained);
        Assert.Contains("## Q1", chained);
        Assert.StartsWith("Chain: added", note);
    }

    [Fact]
    public async Task PreviousSession_FollowsALoadedConversation_AndIsDroppedByReset()
    {
        var llm = new FakeStreamingLlmClient();
        for (var i = 0; i < 4; i++) llm.Enqueue(Reply($"answer {i}"));
        var session = await BuildAsync(llm);
        for (var i = 0; i < 4; i++) await session.SendAsync($"question {i}");
        var outcome = session.Compact(50, dropOldest: true);
        var sessions = new SessionManager(_dir);

        session.Reset();
        Assert.Null(session.History.PreviousSessionId);

        session.Restore((await sessions.LoadAsync(outcome.After!.SessionId!))!);
        var resaved = session.AutoSave("again", withTranscript: false)!;
        Assert.Equal(sessions.PathOf(outcome.Before!.SessionId!), (await sessions.LoadAsync(resaved.SessionId!))!.PreviousSessionId);
    }

    [Fact]
    public async Task AfterALoad_WorkGoesOnInTheNextVersionOfTheSessionFolder()
    {
        var llm = new FakeStreamingLlmClient();
        llm.Enqueue(Reply("answer"));
        var first = await BuildAsync(llm);
        await first.SendAsync("question");
        var made = Path.Combine(first.SessionFolder!, "ray", "tool", "fart.py");
        Directory.CreateDirectory(Path.GetDirectoryName(made)!);
        File.WriteAllText(made, "original");
        var saved = first.AutoSave("saved", withTranscript: true)!;

        var second = await BuildAsync(new FakeStreamingLlmClient()); // as after a restart
        var sessions = (SessionManager)second.Sessions!;
        var path = sessions.PathOf(saved.SessionId!)!;
        var before = File.ReadAllText(path);
        second.Restore((await sessions.LoadAsync(saved.SessionId!))!, state: sessions.LoadState(saved.SessionId!));
        var again = second.AutoSave("saved", withTranscript: true)!;

        Assert.EndsWith("-v0.1", first.SessionFolder);
        Assert.Equal(first.SessionFolder![..^1] + "2", second.SessionFolder);
        Assert.Equal(Path.Combine(second.SessionFolder!, "history"), Path.GetDirectoryName(sessions.PathOf(again.SessionId!)));
        Assert.Equal(second.SessionFolder, Path.GetDirectoryName(again.TranscriptPath));
        var copy = Path.Combine(second.SessionFolder!, "ray", "tool", "fart.py");
        File.WriteAllText(copy, "changed");
        Assert.Equal("original", File.ReadAllText(made));
        Assert.Equal(before, File.ReadAllText(path));

        // Loading the first version again does not reuse the second.
        second.Restore((await sessions.LoadAsync(saved.SessionId!))!, state: sessions.LoadState(saved.SessionId!));
        Assert.Equal(first.SessionFolder[..^1] + "3", second.SessionFolder);
    }

    [Fact]
    public async Task Status_ShowsThePreCompactSession_AndSaysWhenItsFileIsGone()
    {
        var llm = new FakeStreamingLlmClient();
        for (var i = 0; i < 4; i++) llm.Enqueue(Reply($"answer {i}"));
        var session = await BuildAsync(llm);
        for (var i = 0; i < 4; i++) await session.SendAsync($"question {i}");
        async Task<string> Row() => (await StatusReport.BuildAsync(session)).Single(r => r.Label == "Pre-compact session").ToString();

        Assert.Equal("Pre-compact session: (none)", await Row());

        var id = session.Compact(50, dropOldest: true).Before!.SessionId!;
        Assert.Equal($"Pre-compact session: {id}", await Row());

        File.Delete(new SessionManager(_dir).PathOf(id)!);
        Assert.Equal($"Pre-compact session: {id} (not found)", await Row());
    }

    [Fact]
    public async Task Compact_WithNothingToDrop_SavesNothing()
    {
        var session = await BuildAsync(new FakeStreamingLlmClient());

        var outcome = session.Compact(50, dropOldest: true);

        Assert.Equal(0, outcome.Result!.TurnsDropped);
        Assert.Null(outcome.Before);
        Assert.Null(outcome.After);
        Assert.Empty(SessionFiles("ray-compact-*.json"));
        Assert.Empty(Transcripts("ray-compact-*.docx"));
    }

    [Fact]
    public async Task Compact_WithoutASessionManager_StillCompacts()
    {
        var llm = new FakeStreamingLlmClient();
        for (var i = 0; i < 4; i++) llm.Enqueue(Reply($"answer {i}"));
        var session = await BuildAsync(llm, withSessions: false);
        for (var i = 0; i < 4; i++) await session.SendAsync($"question {i}");

        var outcome = session.Compact(50, dropOldest: true);

        Assert.True(outcome.Result!.TurnsDropped > 0);
        Assert.Null(outcome.Before);
        Assert.Null(outcome.After);
        Assert.Null(session.History.PreviousSessionId); // nothing was saved, so there is nothing to point to
        Assert.DoesNotContain("Before compacting", session.History.Messages[^1].GetText());
    }
}
