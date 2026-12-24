using AgentSharpLib;
using AgentSharpLib.Agent;
using AgentSharpLib.Memory;

namespace AgentSharp.Tests.Memory;

public class SessionManagerTests : IDisposable
{
    private readonly string _tempDir;
    private readonly SessionManager _manager;

    public SessionManagerTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "agentsharp_test_" + Guid.NewGuid().ToString("N")[..8]);
        _manager = new SessionManager(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, true);
    }

    [Fact]
    public async Task SaveAndLoad_RoundTrips()
    {
        var history = new ConversationHistory();
        history.AddUserMessage("hello");
        history.AddAssistantMessage(AgentSharpLib.Llm.ChatMessage.AssistantText("hi there"));
        history.AddUserMessage("how are you?");

        var sessionId = await _manager.SaveAsync(history, "test-session");
        Assert.Equal("test-session", sessionId);

        var loaded = await _manager.LoadAsync("test-session");
        Assert.NotNull(loaded);
        Assert.Equal(3, loaded!.Count);
    }

    [Fact]
    public async Task HandoffState_RoundTrips()
    {
        var history = new ConversationHistory();
        history.AddUserMessage("hello");

        await _manager.SaveAsync(history, "handed", new HandoffState(["andy", "ray"], "donald"));

        var state = await _manager.LoadHandoffAsync("handed");
        Assert.NotNull(state);
        Assert.Equal(["andy", "ray"], state!.Stack);
        Assert.Equal("donald", state.Persona);
    }

    [Fact]
    public async Task HandoffRecord_SurvivesSaveAndLoad()
    {
        var history = new ConversationHistory();
        history.AddUserMessage("hello");
        history.AddAssistantMessage(AgentSharpLib.Llm.ChatMessage.AssistantText("hi there"));
        history.AddHandoffRecord("Handoff: Andy Pando -> Ray Pando. PI stack: andy > ray (current)");

        await _manager.SaveAsync(history, "recorded");
        var loaded = await _manager.LoadAsync("recorded");

        Assert.Equal(AgentSharpLib.Llm.PromptKind.Hnd, loaded!.Messages[^1].Kind);
        Assert.Equal(1, loaded.QuestionCount); // a record is not a prompt
    }

    [Fact]
    public async Task CommandHistory_SavesLastTen_AndLoadsThem()
    {
        var history = new ConversationHistory();
        history.AddUserMessage("hi");
        _manager.CommandHistoryProvider = () => Enumerable.Range(1, 15).Select(i => $"cmd {i}").ToList();
        await _manager.SaveAsync(history, "typed");

        var loaded = _manager.LoadCommandHistory("typed");
        Assert.Equal(10, loaded.Count);
        Assert.Equal("cmd 6", loaded[0]);
        Assert.Equal("cmd 15", loaded[^1]);
        Assert.Empty(_manager.LoadCommandHistory("nonexistent"));
    }

    [Fact]
    public async Task HandoffState_IsNull_WhenNotSaved_OrSessionMissing()
    {
        var history = new ConversationHistory();
        history.AddUserMessage("hello");
        await _manager.SaveAsync(history, "plain");

        Assert.Null(await _manager.LoadHandoffAsync("plain"));
        Assert.Null(await _manager.LoadHandoffAsync("nonexistent"));
    }

    [Fact]
    public async Task Load_ReturnsNull_ForMissingSession()
    {
        var result = await _manager.LoadAsync("nonexistent");
        Assert.Null(result);
    }

    [Fact]
    public async Task Exists_IsFalseBeforeSaving_TrueAfter_AndCleansTheIdLikeSaveDoes()
    {
        Assert.False(_manager.Exists("mine"));

        var history = new ConversationHistory();
        history.AddUserMessage("hello");
        await _manager.SaveAsync(history, "mine");

        Assert.True(_manager.Exists("mine"));
        Assert.True(_manager.Exists("../../mine")); // the same file Save would write
        Assert.False(_manager.Exists("other"));
        Assert.False(_manager.Exists(""));
    }

    [Fact]
    public async Task ListSessions_ReportsQuestions_NotMessages_IncludingOnesDroppedByCompact()
    {
        var history = new ConversationHistory();
        history.AddUserMessage("first");
        history.AddAssistantMessage([new AgentSharpLib.Llm.TextBlock { Text = "a" }]);
        history.AddToolResults([new AgentSharpLib.Llm.ToolResultBlock { ToolUseId = "t", Content = "x" }]); // a user message, but not a question
        history.AddUserMessage("nudge", AgentSharpLib.Llm.PromptKind.Sys);                                  // counts, like any prompt
        history.AddUserMessage("second");
        history.RestoreOffsets(prompts: 10, turns: 10);                                                      // 10 more were compacted away
        await _manager.SaveAsync(history, "counted");

        var info = Assert.Single(_manager.ListSessions());

        Assert.Equal(5, info.MessageCount);
        Assert.Equal(13, info.QuestionCount); // 10 dropped + first + nudge + second
        Assert.Equal(history.QuestionCount, info.QuestionCount); // the same number /load and the prompt show
    }

    [Fact]
    public async Task ListSessions_ReportsEstimatedTokens_MatchingTheHistoryEstimate()
    {
        var history = new ConversationHistory();
        history.AddUserMessage(new string('a', 4000));                                                                  // ~1,000 tokens of prose
        history.AddToolResults([new AgentSharpLib.Llm.ToolResultBlock { ToolUseId = "t", Content = new string('x', 2500) }]); // ~1,000 of tool output
        await _manager.SaveAsync(history, "sized");

        var info = Assert.Single(_manager.ListSessions());

        Assert.Equal(2_000 + SessionManager.EstimatedRequestOverheadTokens, info.Tokens); // messages plus a typical system prompt and tools
        Assert.True(info.TokensEstimated); // no provider count was ever recorded
    }

    [Fact]
    public async Task ListSessions_UsesTheProvidersCount_WhenTheSaveHadAnExactOne()
    {
        var history = new ConversationHistory();
        history.AddUserMessage(new string('a', 4000));
        history.AddAssistantMessage([new AgentSharpLib.Llm.TextBlock { Text = "ok" }]);
        history.RecordPromptUsage(realPromptTokens: 1_264_618);
        await _manager.SaveAsync(history, "counted-by-provider");

        var info = Assert.Single(_manager.ListSessions());

        Assert.Equal(1_264_618, info.Tokens);
        Assert.False(info.TokensEstimated);
    }

    [Fact]
    public async Task ListSessions_ScalesTheProvidersCount_WhenMessagesWereAddedAfterIt()
    {
        var history = new ConversationHistory();
        history.AddUserMessage(new string('a', 4000));
        history.RecordPromptUsage(realPromptTokens: 20_000);
        history.AddUserMessage(new string('b', 4000)); // after the count: no longer exact
        await _manager.SaveAsync(history, "grown");

        var info = Assert.Single(_manager.ListSessions());

        Assert.False(info.TokensEstimated);
        Assert.True(info.TokensCalibrated);
        Assert.Equal(22_000, info.Tokens); // 20,000 counted + 1,000 estimated growth x scale 2.0 (the cap)
    }

    [Fact]
    public async Task RecordProviderTokens_AddsTheExactCountToASavedSession_WhichThenListsAsExact()
    {
        var history = new ConversationHistory();
        history.AddUserMessage(new string('a', 4000));
        var id = await _manager.SaveAsync(history, "later-counted");
        Assert.True(Assert.Single(_manager.ListSessions()).TokensEstimated);

        Assert.True(_manager.RecordProviderTokens(id!, 1_098_968));
        var info = Assert.Single(_manager.ListSessions());

        Assert.Equal(1_098_968, info.Tokens);
        Assert.False(info.TokensEstimated);
        Assert.False(info.TokensCalibrated);
        Assert.Equal(1, _manager.Load(id!)!.Messages.Count);   // the rest of the file is untouched
        Assert.False(_manager.RecordProviderTokens("no-such-session", 5));
    }

    [Theory]
    [InlineData(1_264_618, 1_000_000, false, "red", "1,264,618 tokens (126%)")]
    [InlineData(1_065_345, 1_000_000, true, "red", "1,065,345* tokens (106%)")]
    [InlineData(850_000, 1_000_000, true, "yellow", "850,000* tokens (85%)")]
    [InlineData(40_000, 1_000_000, false, "dim", "40,000 tokens (4%)")]
    public void TokenLabel_ShowsTokensAndPercentOfTheWindow_StarWhenEstimated_RedOnceOver(long tokens, int window, bool estimated, string colour, string text)
        => Assert.Equal($"[{colour}]{text}[/]", AgentSharpApp.Ui.ReplHost.TokenLabel(tokens, window, estimated));

    [Fact]
    public void TokenLabel_MarksAScaledCountWithATilde()
        => Assert.Equal("[red]~1,098,968 tokens (109%)[/]", AgentSharpApp.Ui.ReplHost.TokenLabel(1_098_968, 1_000_000, estimated: false, calibrated: true));

    [Theory]
    [InlineData(null, true, null, null)]
    [InlineData("  ", true, null, null)]
    [InlineData("1", true, 1, null)]
    [InlineData(" 25 ", true, 25, null)]
    [InlineData("0", false, null, null)]
    [InlineData("-3", false, null, null)]
    [InlineData("99999999999", false, null, null)]
    [InlineData(" ray ", true, null, "ray")]
    [InlineData("2026-12", true, null, "2026-12")]
    [InlineData("10 steve", true, 10, "steve")]
    [InlineData(" 10   steve ", true, 10, "steve")]
    [InlineData("3 expert steve", true, 3, "expert steve")]
    [InlineData("steve 10", true, null, "steve 10")]
    [InlineData("0 steve", false, null, null)]
    [InlineData("-", true, null, "-")]
    public void TryParseListArgument_ReadsANumberOrAQuery(string? argument, bool ok, int? expectedLimit, string? expectedQuery)
    {
        Assert.Equal(ok, SessionManager.TryParseListArgument(argument, out var limit, out var query));
        Assert.Equal(expectedLimit, limit);
        Assert.Equal(expectedQuery, query);
    }

    [Theory]
    [InlineData("-chains", true, null, null, true)]
    [InlineData("10 -chains", true, 10, null, true)]
    [InlineData("-chains 10", true, 10, null, true)]
    [InlineData("10 -chain", true, 10, null, true)]
    [InlineData("3 --CHAINS ray", true, 3, "ray", true)]
    [InlineData("ray -chains", true, null, "ray", true)]
    [InlineData("0 -chains", false, null, null, true)]
    [InlineData("10 ray", true, 10, "ray", false)]
    [InlineData(null, true, null, null, false)]
    public void TryParseListArgument_ReadsTheChainsSwitchAnywhere(string? argument, bool ok, int? expectedLimit, string? expectedQuery, bool expectedChains)
    {
        Assert.Equal(ok, SessionManager.TryParseListArgument(argument, out var limit, out var query, out var chains));
        Assert.Equal(expectedLimit, limit);
        Assert.Equal(expectedQuery, query);
        Assert.Equal(expectedChains, chains);
    }

    [Theory]
    [InlineData("lentils", true, 10, "lentils")]
    [InlineData("3 lentils", true, 3, "lentils")]
    [InlineData(" 3   crop rotation ", true, 3, "crop rotation")]
    [InlineData("2026", true, 10, "2026")]            // a lone number is the text
    [InlineData("0 lentils", false, 10, "")]
    [InlineData("", false, 10, "")]
    [InlineData(null, false, 10, "")]
    public void TryParseFindArgument_ReadsAnOptionalCountThenTheText(string? argument, bool ok, int expectedLimit, string expectedText)
    {
        Assert.Equal(ok, SessionManager.TryParseFindArgument(argument, 10, out var limit, out var text, out var wholeWord));
        if (ok) { Assert.Equal(expectedLimit, limit); Assert.Equal(expectedText, text); Assert.False(wholeWord); }
    }

    [Theory]
    [InlineData("\"fart\"", 10, "fart")]
    [InlineData("20 \"fart\"", 20, "fart")]
    [InlineData("3   \"crop rotation\" ", 3, "crop rotation")]
    public void TryParseFindArgument_TextInDoubleQuotesIsAWholeWordSearch(string argument, int expectedLimit, string expectedText)
    {
        Assert.True(SessionManager.TryParseFindArgument(argument, 10, out var limit, out var text, out var wholeWord));
        Assert.Equal(expectedLimit, limit);
        Assert.Equal(expectedText, text);
        Assert.True(wholeWord);
    }

    [Theory]
    [InlineData("\"\"")]
    [InlineData("\" \"")]
    [InlineData("20 \"\"")]
    public void TryParseFindArgument_EmptyQuotesAreNotASearch(string argument) =>
        Assert.False(SessionManager.TryParseFindArgument(argument, 10, out _, out _, out _));

    [Theory]
    [InlineData("fart", "That was a fart. Next.", true)]          // a period ends a word
    [InlineData("fart", "see fart.com today", true)]
    [InlineData("fart.com", "see fart.com today", true)]
    [InlineData("fart.com", "go to fart.com.", true)]
    [InlineData("fart.com", "go to fart.com.au", true)]           // a dotted name may run on after a period
    [InlineData("fart.com", "go to https://www.fart.com/x", true)]
    [InlineData("fart.com", "go to fart.comic", true)]            // a dotted search is bounded at the start only
    [InlineData("fart.com", "go to myfart.com", false)]
    [InlineData("fart.com", "go to fart.com-x", true)]
    [InlineData("3.14", "pi is 3.14.", true)]
    [InlineData("3.14", "pi is 3.14159", true)]                   // a dotted number may run on into more digits
    [InlineData("3.14", "pi is 3.14x", true)]
    [InlineData("3.14", "pi is 13.14", false)]
    [InlineData("3", "pi is 3.14", true)]                         // no dot in the search: only a whole word
    [InlineData("3", "pi is 31", false)]
    [InlineData("e.g.", "words, e.g. these", true)]
    public void WholeWordPattern_LetsADottedSearchRunOnAfterAPeriodOrDigits(string search, string body, bool expected) =>
        Assert.Equal(expected, SessionManager.WholeWordPattern(search).IsMatch(body));

    [Fact]
    public async Task Find_InDoubleQuotes_MatchesOnlyWholeWords()
    {
        var history = new ConversationHistory();
        history.AddUserMessage("a farting noise");        // inside a longer word
        history.AddUserMessage("so FART!");                // special character after
        history.AddUserMessage("(fart) and \"fart\"");     // special characters either side
        history.AddUserMessage("xfart and 9fart and fartx"); // letters/digits next to it
        history.AddUserMessage("a fart");                  // whitespace before, end of text after
        history.AddUserMessage("snake_fart");              // an underscore joins words
        history.AddUserMessage("the fart's smell and the curly fart\u2019s");  // so does an apostrophe, straight or curly
        history.AddUserMessage("fart-knocker and re-fart and AT&fart");        // and a hyphen or ampersand
        history.AddUserMessage("'fart' - then fart- and _fart");               // joiners with no letter beyond them do not
        await _manager.SaveAsync(history, "andy-saved-w");
        var all = _manager.ListSessions();

        Assert.Equal([9, 5, 3, 2], _manager.Find("fart", 10, all, wholeWord: true).Select(h => h.MessageNumber));
        Assert.Equal([9, 8, 7, 6, 5, 4, 3, 2, 1], _manager.Find("fart", 10, all).Select(h => h.MessageNumber)); // unquoted: every occurrence
    }

    [Fact]
    public async Task Find_SearchesTheMostRecentChainFirst_NewestSessionAndMessageFirst_AndStopsAtN()
    {
        // Old chain: "old-a" <- "old-b". Recent chain: "new-a" <- "new-b". Every message mentions Lentils.
        async Task Save(string id, string? previous, params string[] texts)
        {
            var history = new ConversationHistory { PreviousSessionId = previous };
            foreach (var t in texts) history.AddUserMessage(t);
            await _manager.SaveAsync(history, id);
            await Task.Delay(20); // distinct CreatedAt, so ListSessions orders them
        }
        await Save("old-a", null, "old a lentils");
        await Save("old-b", "old-a", "old b lentils one", "nothing here", "old b LENTILS two");
        await Save("new-a", null, "new a lentils");
        await Save("new-b", "new-a", "new b lentils");

        var all = _manager.ListSessions();

        var first = _manager.Find("lentils", 3, all);
        Assert.Equal([("new-b", 1), ("new-a", 1), ("old-b", 3)], first.Select(h => (h.SessionId, h.MessageNumber)));
        Assert.Contains("LENTILS", first[2].Snippet);
        Assert.Equal([1, 1, 3], first.Select(h => h.MessageCount)); // each file's size, for "message 3 of 3"

        Assert.Equal(5, _manager.Find("lentils", 50, all).Count);
        Assert.Empty(_manager.Find("rutabaga", 5, all));
    }

    [Fact]
    public async Task Find_NamesThePersonaThatAnswered_FollowingTheHandoffRecords()
    {
        var history = new ConversationHistory();
        history.AddUserMessage("one");
        history.AddAssistantMessage(AgentSharpLib.Llm.ChatMessage.AssistantText("lentils from Andy"));
        history.AddHandoffRecord("Handoff: Andy Pando -> Lesley Pando (soil question). PI stack: Andy Pando > Lesley Pando (current)");
        history.AddUserMessage("two");
        history.AddAssistantMessage(AgentSharpLib.Llm.ChatMessage.AssistantText("lentils from Lesley"));
        history.AddHandoffRecord("Return: Lesley Pando -> Andy Pando. PI stack: Andy Pando (current)");
        history.AddAssistantMessage(AgentSharpLib.Llm.ChatMessage.AssistantText("lentils again from Andy"));
        await _manager.SaveAsync(history, "andy-saved-x");

        var who = _manager.Find("lentils", 10, _manager.ListSessions()).Select(h => h.Role).ToList();

        // Newest first: Andy (after the return), Lesley, then Andy again before the first handoff.
        Assert.Equal(["Andy Pando", "Lesley Pando", "Andy Pando"], who);
    }

    [Fact]
    public async Task Find_LabelsAToolResultByItsTool_NotAsUserInput()
    {
        var history = new ConversationHistory();
        history.AddUserMessage("lentils please");
        history.AddAssistantMessage(new AgentSharpLib.Llm.ChatMessage
        {
            Role = AgentSharpLib.Llm.MessageRole.Assistant,
            Content = [new AgentSharpLib.Llm.ToolUseBlock { Id = "t1", Name = "ask_answer_engine", Input = System.Text.Json.JsonDocument.Parse("{}").RootElement.Clone() }]
        });
        history.AddRestored(AgentSharpLib.Llm.ChatMessage.ToolResults([new AgentSharpLib.Llm.ToolResultBlock { ToolUseId = "t1", Content = "lentils are pulses" }]));
        await _manager.SaveAsync(history, "andy-saved-y");

        var who = _manager.Find("lentils", 10, _manager.ListSessions()).Select(h => h.Role).ToList();

        Assert.Equal(["ask_answer_engine", "user"], who);
    }

    [Fact]
    public void SelectChainHeads_SkipsSessionsAnotherSessionContinues_AndKeepsNumbers()
    {
        // Newest first, as ListSessions returns them: c continues b, b continues a; d stands alone.
        SessionInfo[] all =
        [
            new() { Id = "d" },
            new() { Id = "c", PreviousSessionId = "b" },
            new() { Id = "b", PreviousSessionId = "a" },
            new() { Id = "a" },
        ];

        Assert.Equal([(1, "d"), (2, "c")], SessionManager.SelectChainHeads(all).Select(h => (h.Number, h.Session.Id)));
        Assert.Equal([(2, "c")], SessionManager.SelectChainHeads(all, "C").Select(h => (h.Number, h.Session.Id)));
    }

    [Fact]
    public void SelectSessions_FiltersById_AndKeepsTheNumberLoadTakes()
    {
        SessionInfo[] all = [new() { Id = "ray-saved-1" }, new() { Id = "andy-saved-2" }, new() { Id = "Ray-saved-3" }];

        Assert.Equal([(1, all[0]), (3, all[2])], SessionManager.SelectSessions(all, query: "RAY"));
        Assert.Equal(3, SessionManager.SelectSessions(all).Count);
        Assert.Empty(SessionManager.SelectSessions(all, query: "lucy"));
    }

    [Fact]
    public async Task ListSessions_ReturnsAllSaved()
    {
        var h1 = new ConversationHistory();
        h1.AddUserMessage("hello");
        await _manager.SaveAsync(h1, "session-a");

        var h2 = new ConversationHistory();
        h2.AddUserMessage("world");
        await _manager.SaveAsync(h2, "session-b");

        var sessions = _manager.ListSessions();
        Assert.Equal(2, sessions.Count);
    }

    [Fact]
    public void ListSessions_SortsMostRecentFirst()
    {
        // Names sort opposite to dates, so a name-based order would fail.
        var sessionsDir = Path.Combine(_tempDir, "a-session", "history");
        Directory.CreateDirectory(sessionsDir);
        WriteSession(sessionsDir, "a-newest", new DateTime(2026, 10, 3, 0, 0, 0, DateTimeKind.Utc));
        WriteSession(sessionsDir, "m-oldest", new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        WriteSession(sessionsDir, "z-middle", new DateTime(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc));

        var ids = _manager.ListSessions().Select(s => s.Id).ToList();

        Assert.Equal(["a-newest", "z-middle", "m-oldest"], ids);
    }

    private static void WriteSession(string dir, string id, DateTime createdAt) =>
        File.WriteAllText(Path.Combine(dir, $"{id}.json"),
            $$"""{"id":"{{id}}","created_at":"{{createdAt:O}}","message_count":0,"messages":[]}""");

    [Fact]
    public async Task Save_GeneratesId_WhenNotProvided()
    {
        var history = new ConversationHistory();
        history.AddUserMessage("test");

        var sessionId = await _manager.SaveAsync(history);
        Assert.NotNull(sessionId);
        Assert.Equal(8, sessionId.Length);
    }

    [Theory]
    [InlineData("../../evil")]
    [InlineData("/evil")]
    [InlineData(@"..\..\evil")]
    public async Task Save_SanitizesId_CannotEscapeSessionsDirectory(string maliciousId)
    {
        var history = new ConversationHistory();
        history.AddUserMessage("hello");

        var sessionId = await _manager.SaveAsync(history, maliciousId);

        Assert.NotNull(sessionId);
        Assert.Equal("evil", sessionId);
        Assert.True(File.Exists(Path.Combine(_tempDir, "evil", "history", "evil.json")));
    }

    [Fact]
    public async Task PathOf_FindsAFullPath_OnlyWhenItIsAHistoryFileUnderTheRoot()
    {
        var history = new ConversationHistory();
        history.AddUserMessage("hello");
        await _manager.SaveAsync(history, "linked");
        var path = _manager.PathOf("linked")!;

        Assert.Equal(path, _manager.PathOf(path));
        // A folder since renamed: the link still finds the file by its name.
        Assert.Equal(path, _manager.PathOf(Path.Combine(_tempDir, "gone", "history", "linked.json")));
        var outside = Path.Combine(Path.GetTempPath(), "history", "elsewhere.json");
        Assert.Null(_manager.PathOf(outside));
    }

    [Theory]
    [InlineData("../../evil")]
    [InlineData("/evil")]
    public async Task Load_SanitizesId_CannotEscapeSessionsDirectory(string maliciousId)
    {
        var history = new ConversationHistory();
        history.AddUserMessage("hello");
        await _manager.SaveAsync(history, "evil");

        var loaded = await _manager.LoadAsync(maliciousId);

        Assert.NotNull(loaded);
    }
}

public class SessionEnvironmentTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "agentsharp_env_" + Guid.NewGuid().ToString("N")[..8]);

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, true);
    }

    [Fact]
    public async Task Save_RecordsTheEnvironment_AndLoadReadsItBack()
    {
        var manager = new SessionManager(_tempDir)
        {
            EnvironmentProvider = () => new SessionEnvironment { Provider = "anthropic", Model = "m1", SyncMode = true, MaxTokens = 123 }
        };
        var history = new ConversationHistory();
        history.AddUserMessage("hello");
        await manager.SaveAsync(history, "env1");

        var env = manager.LoadEnvironment("env1");
        Assert.NotNull(env);
        Assert.Equal("anthropic", env.Provider);
        Assert.Equal("m1", env.Model);
        Assert.True(env.SyncMode);
        Assert.Equal(123, env.MaxTokens);
    }

    [Fact]
    public async Task SessionWithoutAnEnvironment_LoadsAsNull()
    {
        var manager = new SessionManager(_tempDir);
        var history = new ConversationHistory();
        history.AddUserMessage("hello");
        await manager.SaveAsync(history, "old1");
        Assert.Null(manager.LoadEnvironment("old1"));
        Assert.Null(manager.LoadEnvironment("missing"));
    }

    [Fact]
    public void ProviderModelDifference_NamesBoth_OnlyWhenTheyDiffer()
    {
        var saved = new SessionEnvironment { Provider = "anthropic", Model = "a" };
        Assert.Null(saved.ProviderModelDifference(new SessionEnvironment { Provider = "anthropic", Model = "a" }));
        Assert.Contains("saved with anthropic / a, running openai / b",
            saved.ProviderModelDifference(new SessionEnvironment { Provider = "openai", Model = "b" }));
        Assert.Null(new SessionEnvironment().ProviderModelDifference(new SessionEnvironment { Provider = "openai", Model = "b" }));
    }

    [Fact]
    public void RestoreFlags_PutsSwitchesBack_AndReportsOnlyChanges()
    {
        var (sync, heart, hist, tools, req, dbg) = (AgentFlags.SyncMode, AgentFlags.Heartbeat, AgentFlags.HistoryTrace,
            AgentFlags.ToolsTrace, AgentFlags.RequestTrace, AgentFlags.DebugAutosave);
        try
        {
            AgentFlags.SyncMode = false; AgentFlags.Heartbeat = true; AgentFlags.HistoryTrace = false;
            AgentFlags.ToolsTrace = false; AgentFlags.RequestTrace = false; AgentFlags.DebugAutosave = true;
            var changed = new SessionEnvironment { SyncMode = true, Heartbeat = true, DebugAutosave = false }.RestoreFlags();
            Assert.Equal(["sync mode on", "debug autosave off"], changed);
            Assert.True(AgentFlags.SyncMode);
            Assert.False(AgentFlags.DebugAutosave);
        }
        finally
        {
            (AgentFlags.SyncMode, AgentFlags.Heartbeat, AgentFlags.HistoryTrace, AgentFlags.ToolsTrace, AgentFlags.RequestTrace, AgentFlags.DebugAutosave)
                = (sync, heart, hist, tools, req, dbg);
        }
    }

    [Fact]
    public void OtherDifferences_ListsFixedSettingsThatChanged()
    {
        var saved = new SessionEnvironment { MaxTokens = 100, MaxIterations = 5, Directory = @"C:\a", Tools = ["x", "y"] };
        var now = new SessionEnvironment { MaxTokens = 200, MaxIterations = 5, Directory = @"C:\b", Tools = ["x", "z"] };
        var diffs = saved.OtherDifferences(now);
        Assert.Equal(4, diffs.Count);
        Assert.Contains(diffs, d => d.StartsWith("max tokens 100"));
        Assert.Contains(diffs, d => d.StartsWith("directory"));
        Assert.Contains(diffs, d => d.Contains("missing now: y"));
        Assert.Contains(diffs, d => d.Contains("added since: z"));
        Assert.Empty(saved.OtherDifferences(saved));
    }
}
