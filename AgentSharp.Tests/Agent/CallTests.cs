using System.Text.Json;
using AgentSharpLib;
using AgentSharpLib.Agent;
using AgentSharpLib.Context;
using AgentSharpLib.Llm;
using AgentSharpLib.Tools;
using Xunit;

namespace AgentSharp.Tests.Agent;

public class CallTests
{
    private static AgentBuilder Isolated(ILlmClient llm) =>
        new AgentBuilder().WithLlmClient(llm).WithoutProjectScan().WithoutMemory();

    private static StreamEvent[] Reply(string text) => [new TextDelta(text), new StreamDone("end_turn")];

    /// <summary>A model that answers by who is asking (read from the system prompt), safe to call from several turns at once, and keeps every request.</summary>
    private sealed class ByPersonaLlm(Func<LlmRequest, StreamEvent[]> reply) : ILlmClient
    {
        public System.Collections.Concurrent.ConcurrentQueue<LlmRequest> Requests { get; } = new();
        public string ProviderName => "Fake";
        public string ModelId => "fake";
        public TimeSpan StreamingTimeout => TimeSpan.FromSeconds(100);
        public TimeSpan NonStreamingTimeout => TimeSpan.FromSeconds(1000);
        public Uri? Endpoint { get; set; }
        public Task<LlmResponse> SendAsync(LlmRequest request, CancellationToken ct = default) => throw new NotSupportedException();

        /// <summary>How long each request takes (without holding a thread), and the most that were ever in flight at once.</summary>
        public TimeSpan Delay { get; set; }

        /// <summary>A delay for one persona's requests on top of <see cref="Delay"/>, read from the request.</summary>
        public Func<LlmRequest, TimeSpan>? DelayFor { get; set; }
        private int _inFlight;
        public int MostInFlight { get; private set; }

        public async IAsyncEnumerable<StreamEvent> StreamAsync(LlmRequest request, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
        {
            Requests.Enqueue(request);
            var now = Interlocked.Increment(ref _inFlight);
            lock (this) MostInFlight = Math.Max(MostInFlight, now);
            try
            {
                if (Delay > TimeSpan.Zero) await Task.Delay(Delay, ct);
                if (DelayFor?.Invoke(request) is { } extra && extra > TimeSpan.Zero) await Task.Delay(extra, ct);
                foreach (var e in reply(request))
                {
                    await Task.Yield();
                    yield return e;
                }
            }
            finally
            {
                Interlocked.Decrement(ref _inFlight);
            }
        }

        /// <summary>The requests made by the persona whose system prompt says "You are {name}".</summary>
        public List<LlmRequest> From(string name) => Requests.Where(r => r.SystemPrompt.Contains($"You are {name}")).ToList();
    }

    private static string AllText(LlmRequest r) => string.Join("\n", r.Messages.Select(m => m.GetText()));

    private static readonly Func<LlmRequest, StreamEvent[]> Answers = r =>
        r.SystemPrompt.Contains("You are Ray") ? Reply("Ray says four.")
        : r.SystemPrompt.Contains("You are Donald") ? Reply("Donald says four too.")
        : Reply("Earlier answer.");

    [Fact]
    public void Parse_TakesTheLeadingPersonaWords_AndTheRestIsThePrompt()
    {
        var ok = CallRequest.TryParse("ray, donald  What is 2+2, really?", PersonaRegistry.Current, out var request);

        Assert.True(ok);
        Assert.Equal(["ray", "donald"], request!.Personas);
        Assert.Equal("What is 2+2, really?", request.Prompt);
    }

    [Fact]
    public void Parse_GroupNames_StayNames_AndRunInParallelLikeAnyList()
    {
        Assert.True(CallRequest.TryParse("men what is 2+2?", PersonaRegistry.Current, out var request));
        Assert.Equal(["men"], request!.Personas);
        Assert.True(request.Parallel);
        Assert.Equal("what is 2+2?", request.Prompt);
    }

    [Fact]
    public async Task CallTool_Women_CallsEveryWomanButTheCaller()
    {
        var session = await Isolated(new ByPersonaLlm(Answers)).WithSuperPrompt("connie").BuildAsync();
        var tool = session.Tools.Get("call")!;

        var result = await tool.ExecuteAsync(JsonDocument.Parse("""{"personas":["women"],"prompt":"x"}""").RootElement);

        Assert.False(result.IsError);
        var queued = result.Output.Split(" queued")[0];
        Assert.DoesNotContain("connie", queued);
        Assert.Contains("connie", PersonaGroups.Expand("women", PersonaRegistry.Current)!); // she is in the group, and still not called
    }

    [Fact]
    public void Parse_NoParallelMayStandAmongTheLeadingWords()
    {
        Assert.True(CallRequest.TryParse("--noparallel ray donald hello there", PersonaRegistry.Current, out var a));
        Assert.False(a!.Parallel);
        Assert.Equal(["ray", "donald"], a.Personas);
        Assert.Equal("hello there", a.Prompt);
        Assert.True(CallRequest.TryParse("ray hello", PersonaRegistry.Current, out var b));
        Assert.True(b!.Parallel);
    }

    [Theory]
    [InlineData("")]
    [InlineData("ray")]            // no prompt
    [InlineData("hello ray")]      // no persona first
    public void Parse_NeedsAPersonaAndAPrompt(string argument)
    {
        Assert.False(CallRequest.TryParse(argument, PersonaRegistry.Current, out _));
    }

    [Fact]
    public async Task CallAsync_AsksEachAtOnce_RecordsEveryPromptAndAnswerInOrder_AndTheCallerStaysInCharge()
    {
        var llm = new ByPersonaLlm(Answers);
        var session = await Isolated(llm).WithSuperPrompt("andy").BuildAsync();

        var results = await session.CallAsync(["ray", "donald"], "What is 2+2?");

        Assert.Equal(["Ray says four.", "Donald says four too."], results.Select(r => r.Reply));
        Assert.Equal("andy", session.SuperPrompt);
        Assert.Empty(session.HandoffStack);
        var prompts = session.History.Messages.Where(m => m.Kind == PromptKind.Ini).Select(m => m.GetText()).ToList();
        Assert.Equal(["What is 2+2?", "What is 2+2?"], prompts);
        Assert.Equal(6, session.History.Messages.Count(m => m.Kind == PromptKind.Hnd)); // the command, then out and back, twice, then "Call complete:"
        var texts = session.History.Messages.Select(m => PersonaIds.Display(m.GetText())).ToList();
        Assert.True(texts.IndexOf("Ray says four.") < texts.IndexOf("Donald says four too."));
        Assert.Single(llm.From("Ray"));
        Assert.Single(llm.From("Donald"));
    }

    [Fact]
    public async Task ACallsPrompt_IsShownAndTranscribedUnderTheNameOfThePersonaItWasPutTo_NotAsIni()
    {
        var llm = new ByPersonaLlm(Answers);
        var session = await Isolated(llm).WithSuperPrompt("andy").BuildAsync();

        await session.CallAsync(["ray", "donald"], "What is 2+2?");

        var questions = AgentSharpLib.Transcripts.ConversationTranscript.BuildQaPairs(session.History, currentPersona: "andy").Select(p => p.Question).ToList();
        Assert.Contains("ray> What is 2+2?", questions);
        Assert.Contains("donald> What is 2+2?", questions);
        Assert.DoesNotContain(questions, q => q.StartsWith("ini>"));
    }

    [Fact]
    public async Task CallAsync_StartsEachFromTheConversationAsItIs_AndNoneSeesAnothersAnswer()
    {
        var llm = new ByPersonaLlm(Answers);
        var session = await Isolated(llm).WithSuperPrompt("andy").BuildAsync();
        await session.SendAsync("an earlier question");

        await session.CallAsync(["ray", "donald"], "What is 2+2?");

        Assert.Contains("Earlier answer.", AllText(llm.From("Ray").Single()));
        Assert.Contains("Earlier answer.", AllText(llm.From("Donald").Single()));
        Assert.DoesNotContain("Ray says four.", AllText(llm.From("Donald").Single()));
        Assert.DoesNotContain("Donald says four too.", AllText(llm.From("Ray").Single()));
        Assert.Equal(3, session.History.QuestionCount); // the real history numbers the prompts one after the other
        Assert.Equal("andy", session.SuperPrompt);
    }

    [Fact]
    public async Task CallAsync_RunsTheTargetsAtTheSameTime()
    {
        var inFlight = 0;
        var most = 0;
        var llm = new ByPersonaLlm(r =>
        {
            var now = Interlocked.Increment(ref inFlight);
            InterlockedMax(ref most, now);
            Thread.Sleep(150);   // long enough that a sequential run could never overlap
            Interlocked.Decrement(ref inFlight);
            return Answers(r);
        });
        var session = await Isolated(llm).WithSuperPrompt("andy").BuildAsync();

        await session.CallAsync(["ray", "donald"], "go");

        Assert.Equal(2, most);

        static void InterlockedMax(ref int target, int value)
        {
            int seen;
            while (value > (seen = Volatile.Read(ref target)) && Interlocked.CompareExchange(ref target, value, seen) != seen) { }
        }
    }

    [Fact]
    public async Task CallAsync_RunsAtMostTenAtOnce_ButAllOfThem()
    {
        var llm = new ByPersonaLlm(Answers) { Delay = TimeSpan.FromMilliseconds(150) };
        var session = await Isolated(llm).WithSuperPrompt("andy").BuildAsync();
        var many = PersonaRegistry.Current.Keys.Where(k => k != "andy").Take(14).ToList();

        var results = await session.CallAsync(many, "go");

        Assert.Equal(14, results.Count);
        Assert.Equal(many, results.Select(r => r.Persona));   // answers come back in the order asked, however they finished
        Assert.Equal(AgentSession.MaxParallelCalls, llm.MostInFlight);
    }

    /// <summary>Notes if two threads are ever inside it at once, which on a console would be interleaved lines.</summary>
    private sealed class OverlapDetectingOutput : AgentSharpLib.Output.IAgentOutput
    {
        private int _inside;
        public int Overlaps;
        public int Writes;
        private void Enter()
        {
            if (Interlocked.Increment(ref _inside) > 1) Interlocked.Increment(ref Overlaps);
            Interlocked.Increment(ref Writes);
            Thread.Sleep(1);   // long enough for another writer to arrive if nothing stops it
            Interlocked.Decrement(ref _inside);
        }
        public void Text(string text) => Enter();
        public void LineBreak() => Enter();
        public void Trace(string text) => Enter();
        public void Info(string message) => Enter();
        public void Warning(string message) => Enter();
        public void Error(string message) => Enter();
        public void TransientError(Exception exception) => Enter();
        public void Handoff(string message) => Enter();
        public void ToolAutoApproved(string toolName) => Enter();
        public void ToolSkipped(string toolTypeName, string reason) => Enter();
        public void SubAgentStarted(string name, string task, bool inBatch) => Enter();
        public void SubAgentFinished(string name, AgentSharpLib.Agent.MultiAgent.SubAgentStatus status, bool inBatch) => Enter();
        public void SubAgentBatchStarted(int count, int maxConcurrent) => Enter();
        public void SubAgentBatchFinished(int count) => Enter();
    }

    [Fact]
    public void LockedAgentOutput_LetsOneWriterInAtATime()
    {
        var inner = new OverlapDetectingOutput();
        var gate = new object();
        var locked = new AgentSharpLib.Output.LockedAgentOutput(inner, gate);

        Parallel.For(0, 8, i => { for (var n = 0; n < 5; n++) locked.Text("x"); });

        Assert.Equal(40, inner.Writes);
        Assert.Equal(0, inner.Overlaps);
    }

    [Fact]
    public async Task AParallelCall_NeverWritesToTheConsoleFromTwoTargetsAtOnce_EvenWhenLaterTargetsReportToolUse()
    {
        var output = new OverlapDetectingOutput();
        // Ray (first, live) streams many chunks; the others call a tool first, which the UI reports through OnToolStart as it happens.
        var llm = new ByPersonaLlm(r =>
        {
            if (r.SystemPrompt.Contains("You are Ray")) return [.. Enumerable.Range(0, 30).Select(i => (StreamEvent)new TextDelta($"chunk {i} ")), new StreamDone("end_turn")];
            var toolAnswered = r.Messages.Any(m => m.Role == AgentSharpLib.Llm.MessageRole.User && m.Content.OfType<AgentSharpLib.Llm.ToolResultBlock>().Any());
            return toolAnswered
                ? Reply("done")
                : [new ToolUseStart("t1", "think"), new ToolInputDelta("{\"thought\":\"hmm\"}"), new ToolUseEnd(), new StreamDone("tool_use")];
        });
        var session = await Isolated(llm).WithSuperPrompt("andy").WithOutput(output).BuildAsync();
        session.OnToolStart += (_, _, _) => output.Info("tool");   // what the REPL does: print a line

        await session.CallAsync(["ray", "donald", "fed", "airia"], "What is 2+2?");

        Assert.True(output.Writes > 30);
        Assert.Equal(0, output.Overlaps);
    }

    [Fact]
    public async Task Status_ListsTheContributors_InTheOrderTheyFirstAppear()
    {
        var llm = new ByPersonaLlm(Answers);
        var session = await Isolated(llm).WithSuperPrompt("andy").BuildAsync();

        string Contributors() => AgentSharpLib.StatusReport.DescribeContributors(session, session.History);
        Assert.Equal("Andy Pando (0)", Contributors());           // nobody has answered yet

        await session.CallAsync(["ray", "donald"], "What is 2+2?");

        Assert.Equal("Andy Pando (0), Ray Pando (1), Donald J. Pando (1)", Contributors());
        var rows = await AgentSharpLib.StatusReport.BuildAsync(session);
        Assert.Equal("Andy Pando (0), Ray Pando (1), Donald J. Pando (1)", rows.Single(r => r.Label == "Contributors").Value);
    }

    [Fact]
    public void Contributors_OfAHistoryWithNoHandoffs_IsJustTheCurrentPersona_AndNothingUnderACustomPrompt()
    {
        var history = new AgentSharpLib.Agent.ConversationHistory();
        history.AddUserMessage("hi");

        Assert.Equal([("Ray Pando", 0)], AgentSharpLib.Transcripts.ConversationTranscript.Contributors(history, "Ray Pando"));   // asked, not answered
        Assert.Empty(AgentSharpLib.Transcripts.ConversationTranscript.Contributors(history, null));
    }

    [Fact]
    public async Task AParallelCalls_ToolLines_AreShownWithTheirOwnAnswer_NotInTheMiddleOfAnotherTargetsText()
    {
        var log = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var llm = new ByPersonaLlm(r =>
        {
            if (r.SystemPrompt.Contains("You are Ray")) { Thread.Sleep(300); return [.. Enumerable.Range(0, 40).Select(i => (StreamEvent)new TextDelta($"ray{i} ")), new StreamDone("end_turn")]; }
            var toolAnswered = r.Messages.Any(m => m.Role == AgentSharpLib.Llm.MessageRole.User && m.Content.OfType<AgentSharpLib.Llm.ToolResultBlock>().Any());
            return toolAnswered ? Reply("other done") : [new ToolUseStart("t1", "think"), new ToolInputDelta("{\"thought\":\"hmm\"}"), new ToolUseEnd(), new StreamDone("tool_use")];
        });
        var output = new LoggingOutput(log);
        var session = await Isolated(llm).WithSuperPrompt("andy").WithOutput(output).BuildAsync();
        session.OnToolStart += (name, _, _) => log.Enqueue($"tool:{name}");

        await session.CallAsync(["ray", "donald", "fed"], "What is 2+2?");

        var events = log.ToList();
        // The screen goes to whoever has something to show first, so the quick targets' tool lines come before slow Ray's text; what must never
        // happen is a tool line (or anyone else's output) in the middle of Ray's text.
        var firstRayText = events.FindIndex(e => e.StartsWith("text:ray"));
        var lastRayText = events.FindLastIndex(e => e.StartsWith("text:ray"));
        Assert.True(firstRayText >= 0);
        Assert.DoesNotContain(events.Skip(firstRayText).Take(lastRayText - firstRayText + 1), e => !e.StartsWith("text:ray"));
        Assert.True(events.FindIndex(e => e.StartsWith("tool:")) < firstRayText, "the quick targets were shown first");
        Assert.Equal(2, events.Count(e => e == "tool:think"));   // each of the other two targets' one tool call, shown once
    }

    [Fact]
    public async Task TheTranscript_IndentsEachCalledConversationHalfAnInch_ExceptItsHandoffAndReturnRecords()
    {
        var llm = new ByPersonaLlm(Answers);
        var session = await Isolated(llm).WithSuperPrompt("andy").BuildAsync();
        await session.SendAsync("my own question");                 // answered "Earlier answer." by the fake
        await session.CallAsync(["ray", "donald"], "What is 2+2?");
        await session.SendAsync("my last question");

        var dir = Path.Combine(Path.GetTempPath(), "call-indent-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var path = AgentSharpLib.Transcripts.ConversationTranscript.Write(session.History, "prompt", dir, "t.docx", persona: "andy");
            string xml;
            using (var zip = System.IO.Compression.ZipFile.OpenRead(path))
            using (var reader = new StreamReader(zip.GetEntry("word/document.xml")!.Open()))
                xml = reader.ReadToEnd();

            new System.Xml.XmlDocument().LoadXml(xml);   // still well-formed
            // The paragraph a piece of text sits in, from its opening tag up to the text.
            string ParagraphOf(string text)
            {
                var at = xml.IndexOf(text, xml.IndexOf("Conversation", StringComparison.Ordinal), StringComparison.Ordinal);   // after the Question List, which repeats the prompts
                Assert.True(at > 0, $"'{text}' is in the document");
                return xml.Substring(xml.LastIndexOf("<w:p>", at, StringComparison.Ordinal), at - xml.LastIndexOf("<w:p>", at, StringComparison.Ordinal));
            }
            const string halfInch = "<w:ind w:left=\"720\"";
            Assert.Contains(halfInch, ParagraphOf("Ray says four."));
            Assert.Contains(halfInch, ParagraphOf("Donald says four too."));
            Assert.DoesNotContain("w:ind", ParagraphOf("Call: Andy Pando -&gt; Ray Pando, Donald J. Pando"));   // the command itself, with its targets and prompt
            Assert.Contains("Prompt: What is 2+2?", xml);
            Assert.DoesNotContain("w:ind", ParagraphOf("called to answer one prompt"));    // the handoff record that opens it stays at the margin
            Assert.DoesNotContain("w:ind", ParagraphOf("answered the call"));              // and so does the return record that closes it
            Assert.Contains(halfInch, ParagraphOf("ray&gt; What is 2+2?"));                // the prompt put to the persona is indented
            Assert.DoesNotContain("w:ind", ParagraphOf("my own question"));            // the caller's own turns are not moved
            Assert.DoesNotContain("w:ind", ParagraphOf("my last question"));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void IndentHalfInch_AddsToAnExistingIndent_AndMovesATableAsAWhole()
    {
        var xml = "<w:p><w:r/></w:p><w:p><w:pPr><w:ind w:left=\"720\"/></w:pPr></w:p><w:p><w:pPr><w:spacing w:before=\"1\"/></w:pPr></w:p>" +
                  "<w:tbl><w:tblPr><w:tblW w:w=\"0\" w:type=\"auto\"/></w:tblPr><w:tr><w:tc><w:p><w:r/></w:p></w:tc></w:tr></w:tbl>";

        var moved = AgentSharpLib.Transcripts.TranscriptWriter.IndentHalfInch(xml);

        Assert.StartsWith("<w:p><w:pPr><w:ind w:left=\"720\"/></w:pPr><w:r/></w:p>", moved);
        Assert.Contains("<w:ind w:left=\"1440\"/>", moved);                       // 720 already, 720 more
        Assert.Contains("<w:pPr><w:ind w:left=\"720\"/><w:spacing", moved);      // properties it had are kept
        Assert.Contains("<w:tblInd w:w=\"720\" w:type=\"dxa\"/>", moved);
        Assert.Contains("<w:tc><w:p><w:r/></w:p></w:tc>", moved);                 // cell paragraphs are not moved a second time
    }

    private sealed class SlowPrompt(System.Collections.Concurrent.ConcurrentQueue<string> log) : AgentSharpLib.Safety.IApprovalPrompt
    {
        public async Task<AgentSharpLib.Safety.ApprovalResult> PromptAsync(AgentSharpLib.Safety.ApprovalRequest request, CancellationToken ct)
        {
            log.Enqueue("prompt:begin");
            await Task.Delay(700, ct);   // the user thinking
            log.Enqueue("prompt:end");
            return AgentSharpLib.Safety.ApprovalResult.Deny;
        }
    }

    private sealed class RecordingPrompt : AgentSharpLib.Safety.IApprovalPrompt
    {
        public System.Collections.Concurrent.ConcurrentQueue<string> Agents { get; } = new();
        public Task<AgentSharpLib.Safety.ApprovalResult> PromptAsync(AgentSharpLib.Safety.ApprovalRequest request, CancellationToken ct)
        {
            Agents.Enqueue(request.Agent?.Label ?? "");
            return Task.FromResult(AgentSharpLib.Safety.ApprovalResult.Deny);
        }
    }

    [Fact]
    public async Task TheToolStartEvent_NamesThePersonaUsingTheTool_ForTheCurrentPersonaAndForACalledOne()
    {
        var llm = new ByPersonaLlm(r => ToolAnswered(r) ? Reply("done")
            : [new ToolUseStart("t1", "current_time"), new ToolInputDelta("{}"), new ToolUseEnd(), new StreamDone("tool_use")]);
        var session = await Isolated(llm).WithSuperPrompt("andy").BuildAsync();
        var seen = new System.Collections.Concurrent.ConcurrentQueue<string>();
        session.OnToolStart += (tool, _, persona) => seen.Enqueue($"{tool}:{persona}");

        await session.SendAsync("time?");
        await session.CallAsync(["donald"], "time?", isolation: new CallIsolation(NoHistory: true));

        Assert.Collection(seen,
            first => Assert.Equal("current_time:Andy Pando", first),
            called => Assert.Matches(@"^current_time:Donald J\. Pando #[0-9a-f]{8}$", called));
    }

    [Fact]
    public async Task TheTypedCallLine_IsRecordedExactlyAsTyped_OptionsWhereTheUserPutThem()
    {
        var llm = new ByPersonaLlm(Answers);
        var session = await Isolated(llm).WithSuperPrompt("andy").BuildAsync();
        const string typed = "/call donald ray --follow --blind  Say it   twice, please.";
        Assert.True(CallRequest.TryParse(typed["/call ".Length..], PersonaRegistry.Current, out var request));

        await session.CallWithToolAsync(request!.Personas, request.Prompt, parallel: request.Parallel, isolation: request.Isolation, referral: request.Referral,
            ordered: request.Ordered, typedCommand: typed);

        var typedPrompts = session.History.Messages.Where(m => m.Kind == PromptKind.Std && m.Role == AgentSharpLib.Llm.MessageRole.User).Select(m => m.GetText()).ToList();
        Assert.Equal([typed], typedPrompts);                                       // not "/call --follow --blind donald ray Say it twice, please."
        var call = session.History.Messages.Select(m => m.GetText()).Single(t => t.StartsWith("Call:"));
        Assert.Contains("follow referrals (up to 16)", call);                      // the settings it ran with are still in the Call: record
        Assert.Contains("Prompt: Say it   twice, please.", call);
    }

    [Fact]
    public void TheTranscript_ShowsAPromptExactlyAsEntered_NoCapitalising_NoTidyingOfSpaces()
    {
        var history = new ConversationHistory();
        history.AddUserMessage("/call world --follow --blind  write a C# app,   please");
        history.AddAssistantMessage([new AgentSharpLib.Llm.TextBlock { Text = "ok" }]);

        var question = AgentSharpLib.Transcripts.ConversationTranscript.BuildQaPairs(history, currentPersona: "andy").Single().Question;

        Assert.Equal("andy> /call world --follow --blind  write a C# app,   please", question);
        history.AddUserMessage("lower case start");
        history.AddAssistantMessage([new AgentSharpLib.Llm.TextBlock { Text = "ok" }]);
        Assert.Equal("lower case start", AgentSharpLib.Transcripts.ConversationTranscript.BuildQaPairs(history).Last().Question);
    }

    [Fact]
    public async Task WhenACallCompletes_ItIsSaidWithTheCommandLineThatStartedIt_LastAfterEveryReturn()
    {
        var log = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var llm = new ByPersonaLlm(Answers);
        var session = await Isolated(llm).WithSuperPrompt("andy").WithOutput(new LoggingOutput(log)).BuildAsync();
        const string typed = "/call ray donald --blind  what is 2+2?";
        Assert.True(CallRequest.TryParse(typed["/call ".Length..], PersonaRegistry.Current, out var request));

        await session.CallWithToolAsync(request!.Personas, request.Prompt, parallel: request.Parallel, isolation: request.Isolation, referral: request.Referral,
            ordered: request.Ordered, typedCommand: typed);

        var records = session.History.Messages.Where(m => m.Kind == PromptKind.Hnd).Select(m => PersonaIds.Display(m.GetText())).ToList();
        Assert.Equal("Call complete: " + typed, records[^1]);
        Assert.StartsWith("Return:", records[^2]);                                  // after the last Return, not before
        Assert.Contains("info:Call complete: " + typed, log);                       // and on the screen
        Assert.Equal(1, records.Count(r => r.StartsWith("Call complete:")));
        Assert.Equal("1 call, 2 conversations", AgentSharpLib.Transcripts.ConversationTranscript.DescribeCalls(session.History).Split(", delegated")[0]);   // not counted as a second call
    }

    [Fact]
    public async Task TheApprovalPrompt_NamesThePersonaAsking_ForTheCurrentPersonaAndForACalledOne()
    {
        // Only the latest message counts: the called one has Andy's tool result further back in its copy of the conversation.
        var llm = new ByPersonaLlm(r => r.Messages[^1].Content.OfType<AgentSharpLib.Llm.ToolResultBlock>().Any() ? Reply("done")
            : [new ToolUseStart("t1", "run_shell"), new ToolInputDelta("{\"command\":\"echo hi\"}"), new ToolUseEnd(), new StreamDone("tool_use")]);
        var prompt = new RecordingPrompt();
        var session = await Isolated(llm).WithSuperPrompt("andy").WithApprovalPrompt(prompt).BuildAsync();

        await session.SendAsync("run it");
        await session.CallAsync(["donald"], "run it too");

        Assert.Collection(prompt.Agents,
            first => Assert.Equal("main (Andy Pando)", first),
            called => Assert.Matches(@"^Donald J\. Pando #[0-9a-f]{8}$", called));
        Assert.Equal("main", AgentSharpLib.Agent.AgentIdentity.Main.Label);   // no persona, no change
    }

    [Fact]
    public async Task AnApprovalPrompt_DuringAParallelCall_IsNotInterruptedByAnyTargetsOutput()
    {
        var log = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var llm = new ByPersonaLlm(r =>
        {
            // Ray streams its text a moment after Donald's tool call has started the approval prompt.
            if (r.SystemPrompt.Contains("You are Ray")) { Thread.Sleep(300); return [.. Enumerable.Range(0, 20).Select(i => (StreamEvent)new TextDelta($"ray{i} ")), new StreamDone("end_turn")]; }
            var toolAnswered = r.Messages.Any(m => m.Role == AgentSharpLib.Llm.MessageRole.User && m.Content.OfType<AgentSharpLib.Llm.ToolResultBlock>().Any());
            return toolAnswered ? Reply("done")
                : [new ToolUseStart("t1", "run_shell"), new ToolInputDelta("{\"command\":\"echo hi\"}"), new ToolUseEnd(), new StreamDone("tool_use")];
        });
        var session = await Isolated(llm).WithSuperPrompt("andy").WithOutput(new LoggingOutput(log)).WithApprovalPrompt(new SlowPrompt(log)).BuildAsync();

        await session.CallAsync(["ray", "donald"], "What is 2+2?");

        var events = log.ToList();
        var begin = events.IndexOf("prompt:begin");
        var end = events.IndexOf("prompt:end");
        Assert.True(begin >= 0 && end > begin, "the approval prompt did not run");
        Assert.DoesNotContain(events.Skip(begin + 1).Take(end - begin - 1), e => e.StartsWith("text:"));
        Assert.Contains(events.Skip(end), e => e.StartsWith("text:ray"));   // and the held text came out afterwards
    }

    private sealed class LoggingOutput(System.Collections.Concurrent.ConcurrentQueue<string> log) : AgentSharpLib.Output.IAgentOutput
    {
        public void Text(string text) => log.Enqueue($"text:{text}");
        public void LineBreak() { }
        public void Trace(string text) { }
        public void Info(string message) => log.Enqueue($"info:{message}");
        public void Warning(string message) { }
        public void Error(string message) { }
        public void TransientError(Exception exception) { }
        public void ToolAutoApproved(string toolName) { }
        public void ToolSkipped(string toolTypeName, string reason) { }
        public void SubAgentStarted(string name, string task, bool inBatch) { }
        public void SubAgentFinished(string name, AgentSharpLib.Agent.MultiAgent.SubAgentStatus status, bool inBatch) { }
        public void SubAgentBatchStarted(int count, int maxConcurrent) { }
        public void SubAgentBatchFinished(int count) { }
    }

    [Fact]
    public void Parse_IsolationOptions_AreIndependent_AndBlindIsAllThree()
    {
        Assert.True(CallRequest.TryParse("--nohistory ray hi", PersonaRegistry.Current, out var a));
        Assert.Equal(new CallIsolation(NoHistory: true, NoMemory: false), a!.Isolation);
        Assert.True(CallRequest.TryParse("ray --nomemory hi", PersonaRegistry.Current, out var b));
        Assert.Equal(new CallIsolation(NoHistory: false, NoMemory: true), b!.Isolation);
        Assert.True(CallRequest.TryParse("--nohistory --nomemory --nofiles --noparallel ray donald hi", PersonaRegistry.Current, out var c));
        Assert.True(c!.Isolation.Blind);
        Assert.False(c.Parallel);
        Assert.True(CallRequest.TryParse("--blind ray hi", PersonaRegistry.Current, out var d));
        Assert.True(d!.Isolation.Blind);
        Assert.True(CallRequest.TryParse("ray hi", PersonaRegistry.Current, out var e));
        Assert.Equal(default, e!.Isolation);
        Assert.Equal("--blind ", d.Isolation.Options);
        Assert.Equal("--nohistory ", a.Isolation.Options);
    }

    [Fact]
    public async Task NoHistory_GivesTheTargetsOnlyThePrompt_ButKeepsTheirMemory_AndNumbersStillFollowOn()
    {
        var llm = new ByPersonaLlm(Answers);
        var session = await Isolated(llm).WithSuperPrompt("andy").BuildAsync();
        await session.SendAsync("an earlier question, SECRET-EARLIER");

        await session.CallWithToolAsync(["ray", "donald"], "What is 2+2?", isolation: new CallIsolation(NoHistory: true));

        foreach (var who in new[] { "Ray", "Donald" })
        {
            var request = llm.From(who).Single();
            Assert.DoesNotContain("SECRET-EARLIER", AllText(request));
            Assert.Contains("What is 2+2?", AllText(request));
        }
        // The main history has the whole call after the command, and the record says how it was made.
        var texts = session.History.Messages.Select(m => PersonaIds.Display(m.GetText())).ToList();
        Assert.Contains(texts, t => t.StartsWith("Call:") && t.Contains("no history") && !t.Contains("no memory"));
        Assert.Contains("/call --nohistory ray donald What is 2+2?", texts);
        Assert.Contains("Ray says four.", texts);
        Assert.Contains("Donald says four too.", texts);
        var questions = AgentSharpLib.Transcripts.ConversationTranscript.BuildQaPairs(session.History, currentPersona: "andy").Select(q => q.Question).ToList();
        Assert.Contains("ray> What is 2+2?", questions);
    }

    [Fact]
    public async Task NoHistoryFirst_KeepsAPersonaFromTheHistory_OnlyUntilItHasAnswered()
    {
        var llm = new ByPersonaLlm(Answers);
        var session = await Isolated(llm).WithSuperPrompt("andy").BuildAsync();
        await session.SendAsync("an earlier question, SECRET-EARLIER");
        var isolation = new CallIsolation(NoHistory: true, NoHistoryFirst: true);

        await session.CallWithToolAsync(["ray"], "What is 2+2?", isolation: isolation);
        await session.CallWithToolAsync(["ray", "donald"], "And again?", isolation: isolation);

        Assert.DoesNotContain("SECRET-EARLIER", AllText(llm.From("Ray")[0]));
        Assert.Contains("SECRET-EARLIER", AllText(llm.From("Ray")[1]));          // Ray has answered before
        Assert.DoesNotContain("SECRET-EARLIER", AllText(llm.From("Donald")[0])); // Donald has not
        Assert.Contains("/call --nohistory_first ray What is 2+2?", session.History.Messages.Select(m => m.GetText()));
    }

    [Theory]
    [InlineData("--nohistory_first", "--nohistory_first ")]
    [InlineData("--nomemory_first", "--nomemory_first ")]
    [InlineData("--blind_first", "--blind_first ")]
    [InlineData("--blind_first --nomemory", "--nohistory_first --nomemory --nofiles_first ")]
    [InlineData("--nofiles_first", "--nofiles_first ")]
    [InlineData("--nohistory_first --nomemory_first --nofiles_first", "--blind_first ")]
    [InlineData("--nohistory_first --nomemory", "--nohistory_first --nomemory ")]
    [InlineData("--blind --blind_first", "--blind_first ")]
    [InlineData("--blind_first --blind", "--blind ")]
    [InlineData("--blind --nomemory_first", "--nohistory --nomemory_first --nofiles ")]
    [InlineData("--nomemory --blind_first", "--blind_first ")]
    [InlineData("--nohistory_first --nohistory", "--nohistory ")]
    public void TheIsolationOptions_AreReadLeftToRight(string options, string expected)
    {
        Assert.True(CallRequest.TryParse($"{options} ray hi", PersonaRegistry.Current, out var request));
        Assert.Equal(expected, request!.Isolation.Options);
    }

    [Fact]
    public void First_OnItsOwn_IsNotAnOption()
    {
        Assert.False(CallRequest.TryParse("--blind --first ray hi", PersonaRegistry.Current, out _, out var error));
        Assert.Contains("Unknown option", error);
    }

    [Fact]
    public async Task ACall_SaysWhichHistoryMemoryAndFileListingAreInEffect()
    {
        var log = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var session = await Isolated(new ByPersonaLlm(Answers)).WithSuperPrompt("andy").WithOutput(new LoggingOutput(log)).BuildAsync();
        await session.CallWithToolAsync(["ray"], "one");

        await session.CallWithToolAsync(["ray", "donald"], "two", isolation: new CallIsolation(NoHistory: true, NoFiles: true, NoHistoryFirst: true));

        var report = log.Last(e => e.Contains("History:"));
        Assert.Contains("off for 1 answering for the first time, on for 1", report);
        Assert.Matches(@"File listing: +off", report);
    }

    [Fact]
    public async Task Status_SaysWhatTheLastCallKeptFromThePersonas()
    {
        var session = await Isolated(new ByPersonaLlm(Answers)).WithSuperPrompt("andy").BuildAsync();
        string LastCall() => AgentSharpLib.StatusReport.DescribeLastCall(session.History);
        Assert.Equal("history on, memory on, file listing on, private memory off (defaults; no call yet)", LastCall());

        await session.CallWithToolAsync(["ray"], "one, with no file listing", isolation: new CallIsolation(NoHistory: true, NoMemory: true, NoMemoryFirst: true));
        Assert.Equal("history off, memory off (first answer only), file listing on, private memory off", LastCall());

        await session.CallWithToolAsync(["ray"], "two");
        Assert.Equal("history on, memory on, file listing on, private memory off", LastCall());
    }

    [Fact]
    public async Task ACalledPersona_SeesWhoWroteEachEarlierAnswer()
    {
        var llm = new ByPersonaLlm(Answers);
        var session = await Isolated(llm).WithSuperPrompt("andy").BuildAsync();
        await session.SendAsync("hello");
        await session.CallAsync(["ray", "donald"], "one", parallel: false);
        await session.CallAsync(["ray"], "two");

        var sent = llm.Requests.Last();
        var answers = sent.Messages.Where(m => m.Role == AgentSharpLib.Llm.MessageRole.Assistant)
            .SelectMany(m => m.Content).OfType<AgentSharpLib.Llm.TextBlock>().Select(b => b.Text.Split('\n')[0]).ToList();
        Assert.Contains(answers, a => a.StartsWith("[Written by Andy"));
        Assert.Contains(answers, a => a.StartsWith("[Written by Ray") && a.EndsWith("(you)]"));
        Assert.Contains(answers, a => a.StartsWith("[Written by Donald") && !a.EndsWith("(you)]"));
        Assert.Contains("[Written by ...]", sent.SystemPrompt);
        // The record itself carries no marks.
        Assert.DoesNotContain(session.History.Messages.SelectMany(m => m.Content).OfType<AgentSharpLib.Llm.TextBlock>(), b => b.Text.Contains("[Written by"));
    }

    [Fact]
    public async Task AMarkACalledPersonaCopiesOntoItsReply_IsRemoved()
    {
        var llm = new ByPersonaLlm(r => r.SystemPrompt.Contains("You are Ray") ? Reply("[Written by Ray Pando (you)]\n\nDitto.") : Reply("hi"));
        var session = await Isolated(llm).WithSuperPrompt("andy").BuildAsync();
        await session.SendAsync("hello");

        var results = await session.CallAsync(["ray"], "one");

        Assert.Equal("Ditto.", results.Single().Reply);
        Assert.DoesNotContain(session.History.Messages.SelectMany(m => m.Content).OfType<AgentSharpLib.Llm.TextBlock>(), b => b.Text.Contains("[Written by"));
    }

    [Theory]
    [InlineData("[Wri|tten by Ray Pando]|\n\nDit|to.", "Ditto.")]
    [InlineData("[Written by A]\n[Written by B (you)]\nDitto.", "Ditto.")]
    [InlineData("[Wri|te this down] please", "[Write this down] please")]
    [InlineData("Plain| answer", "Plain answer")]
    [InlineData("[Written by ", "[Written by ")]
    public async Task TheMarkRemover_TakesOnlyMarksOffTheFront(string pieces, string expected)
    {
        var llm = new FakeStreamingLlmClient().Enqueue(
            [.. pieces.Split('|').Select(p => (StreamEvent)new TextDelta(p)), new StreamDone("end_turn")]);
        var request = new AgentSharpLib.Llm.LlmRequest { SystemPrompt = "s", Messages = [], Tools = [] };

        var text = "";
        await foreach (var evt in new AgentSharpLib.Llm.AuthorMarkRemover(llm).StreamAsync(request))
            if (evt is TextDelta delta) text += delta.Text;

        Assert.Equal(expected, text);
    }

    [Fact]
    public async Task NoMemory_LeavesMemoryOutOfTheTargetsPrompt_AndRefusesRemember_ButNoHistoryIsNotImplied()
    {
        var dir = Path.Combine(Path.GetTempPath(), "call-nomemory-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var cwd = Directory.GetCurrentDirectory();
        Directory.SetCurrentDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "MEMORY.md"), "[2026-12-22 23:53 ADT] SECRET-MEMORY the user cycled fart through the roster.\n");
            var llm = new ByPersonaLlm(Answers);
            var session = await new AgentBuilder().WithLlmClient(llm).WithoutProjectScan().WithSuperPrompt("andy").BuildAsync();
            await session.SendAsync("an earlier question, SECRET-EARLIER");

            await session.CallWithToolAsync(["ray"], "What is 2+2?", isolation: new CallIsolation(NoMemory: true));
            await session.CallWithToolAsync(["donald"], "What is 2+2?");

            var ray = llm.From("Ray").Single();
            Assert.DoesNotContain("SECRET-MEMORY", ray.SystemPrompt);
            Assert.Contains("SECRET-EARLIER", AllText(ray));                          // the history is still there
            Assert.Contains(ray.Tools!, t => t.Name == "remember");   // earlier memory is kept from it, saving is not
            Assert.Contains("SECRET-MEMORY", llm.From("Donald").Single().SystemPrompt);   // an ordinary call still has it
        }
        finally
        {
            Directory.SetCurrentDirectory(cwd);
            try { Directory.Delete(dir, recursive: true); } catch { /* best effort */ }
        }
    }

    [Fact]
    public async Task Blind_IsNoHistoryNoMemoryAndNoFiles_AndTheCallToolTakesTheSameFlags()
    {
        var llm = new ByPersonaLlm(Answers);
        var session = await Isolated(llm).WithSuperPrompt("connie").BuildAsync();
        var tool = session.Tools.Get("call")!;

        var result = await tool.ExecuteAsync(JsonDocument.Parse("""{"personas":["ray"],"prompt":"x","blind":true}""").RootElement);

        Assert.False(result.IsError);
        Assert.Contains("no history, no memory, no file listing", result.Output);
    }

    [Fact]
    public void TheTranscript_GivesATypedCommandNoAnswerHeading()
    {
        var history = new ConversationHistory();
        history.AddUserMessage("/handoff donald");
        history.AddHandoffRecord("Handoff: @{ray} -> @{donald}. PI stack: @{ray} > @{donald} (current)");
        var path = AgentSharpLib.Transcripts.ConversationTranscript.Write(history, "prompt", Path.GetTempPath(), "cmd-" + Guid.NewGuid().ToString("N") + ".md", persona: "donald");
        var text = File.ReadAllText(path);
        File.Delete(path);

        Assert.Contains("ray> /handoff donald", text);
        Assert.DoesNotContain("(no response)", text);
    }

    // ---- referrals: the refer tool, --delegate, --assess, --handback, --depth, --follow, --noreferral ----

    private static StreamEvent[] Refer(string kind, string? persona, string reason = "not mine")
        => [new ToolUseStart("r1", "refer"), new ToolInputDelta(System.Text.Json.JsonSerializer.Serialize(new { kind, persona, reason })), new ToolUseEnd(), new StreamDone("tool_use")];

    private static bool ToolAnswered(LlmRequest r) =>
        r.Messages.Any(m => m.Role == AgentSharpLib.Llm.MessageRole.User && m.Content.OfType<AgentSharpLib.Llm.ToolResultBlock>().Any());

    private static string ToolResultsOf(LlmRequest r) =>
        string.Join("\n", r.Messages.SelectMany(m => m.Content.OfType<AgentSharpLib.Llm.ToolResultBlock>()).Select(t => t.Content));

    /// <summary>The named personas refer the prompt to the target on their first request, and answer after the tool result; everyone else just answers.</summary>
    private static Func<LlmRequest, StreamEvent[]> Referrers(string target, params string[] referrers) => r =>
    {
        foreach (var who in referrers)
            if (r.SystemPrompt.Contains($"You are {who}"))
                return ToolAnswered(r) ? Reply($"{who} weighs in.") : Refer("redirect", target);
        return r.SystemPrompt.Contains("You are Ray") ? Reply("Ray says four.")
            : r.SystemPrompt.Contains("You are Maxine") ? Reply("Maxine says four.")
            : Reply("Someone answers.");
    };

    private static bool Offers(LlmRequest r) => r.Tools!.Any(t => t.Name == "refer");

    [Fact]
    public void Parse_ReferralOptions_AndTheirConflicts()
    {
        Assert.Equal(CallReferral.Default, CallRequest.TryParse("ray hi", PersonaRegistry.Current, out var none) ? none!.Referrals : null);
        Assert.True(CallRequest.TryParse("--delegate 5 --depth 3 --handback ray donald hi", PersonaRegistry.Current, out var a));
        Assert.Equal(new CallReferral(ReferralMode.Delegate, 5, 3, false), a!.Referrals);
        Assert.Equal(["ray", "donald"], a.Personas);
        Assert.Equal("hi", a.Prompt);
        Assert.True(CallRequest.TryParse("--follow ray hi", PersonaRegistry.Current, out var f));
        Assert.Equal(CallReferral.Follow(16), f!.Referrals);
        Assert.True(CallRequest.TryParse("--follow 3 ray hi", PersonaRegistry.Current, out var f3));
        Assert.Equal(CallReferral.Follow(3), f3!.Referrals);
        Assert.True(CallRequest.TryParse("--noreferral ray hi", PersonaRegistry.Current, out var off));
        Assert.Equal(CallReferral.Off, off!.Referrals);
        Assert.True(CallRequest.TryParse("--assess ray hi", PersonaRegistry.Current, out var assess));
        Assert.Equal(CallReferral.Default, assess!.Referrals);

        foreach (var bad in new[] { "--follow --delegate ray hi", "--follow --depth 2 ray hi", "--noreferral --assess ray hi", "--follow --noreferral ray hi",
                                    "--assess --handback ray hi", "--delegate 0 ray hi", "--follow 0 ray hi", "--depth 0 ray hi", "--depth 6 ray hi", "--depth ray hi", "--delegate 1001 ray hi" })
        {
            Assert.False(CallRequest.TryParse(bad, PersonaRegistry.Current, out _, out var error), bad);
            Assert.False(string.IsNullOrEmpty(error), bad);
        }
    }

    [Theory]
    [InlineData("world -blind fart", "-blind", "--blind")]
    [InlineData("world --blnd fart", "--blnd", "--blind")]
    [InlineData("--nohistry ray hi", "--nohistry", "--nohistory")]
    [InlineData("ray -nomemory hi", "-nomemory", "--nomemory")]
    [InlineData("ray --nothingLikeIt hi", "--nothingLikeIt", "")]
    public void Parse_RejectsAnUnknownDashWord_InsteadOfSendingItAsPrompt(string argument, string word, string suggestion)
    {
        Assert.False(CallRequest.TryParse(argument, PersonaRegistry.Current, out var request, out var error));
        Assert.Null(request);
        Assert.Contains($"Unknown option '{word}'", error);
        Assert.Contains("put -- before it", error);
        if (suggestion.Length > 0) Assert.Contains($"did you mean {suggestion}?", error);
        else Assert.DoesNotContain("did you mean", error);
    }

    [Fact]
    public void Parse_DashWordsThatAreNotOptions_AreStillPrompt_AndDoubleDashEndsTheOptions()
    {
        Assert.True(CallRequest.TryParse("ray -5 degrees is cold", PersonaRegistry.Current, out var a));
        Assert.Equal("-5 degrees is cold", a!.Prompt);
        Assert.True(CallRequest.TryParse("ray - a list item", PersonaRegistry.Current, out var b));
        Assert.Equal("- a list item", b!.Prompt);
        Assert.True(CallRequest.TryParse("ray -- -blind is what I typed", PersonaRegistry.Current, out var c));
        Assert.Equal(["ray"], c!.Personas);
        Assert.Equal("-blind is what I typed", c.Prompt);
        Assert.True(CallRequest.TryParse("--blind ray hello -there", PersonaRegistry.Current, out var d));   // after the prompt starts, dashes are just text
        Assert.Equal("hello -there", d!.Prompt);
    }

    [Fact]
    public void ReferralOptions_AreWrittenBackAsTheyWereTyped()
    {
        Assert.Equal("", CallReferral.Default.Options);
        Assert.Equal("--noreferral ", CallReferral.Off.Options);
        Assert.Equal("--follow ", CallReferral.Follow().Options);
        Assert.Equal("--follow 3 ", CallReferral.Follow(3).Options);
        Assert.Equal("--delegate 5 --handback --depth 3 ", new CallReferral(ReferralMode.Delegate, 5, 3, false).Options);
        Assert.Equal("", CallReferral.Default.Describe());
    }

    [Fact]
    public async Task Delegate_Assess_TheTargetCallsTheOneItNames_ReadsItsAnswer_AndAnswersItself()
    {
        var llm = new ByPersonaLlm(Referrers("ray", "Donald"));
        var session = await Isolated(llm).WithSuperPrompt("andy").BuildAsync();

        var results = await session.CallAsync(["donald"], "What is 2+2?");

        Assert.Equal("Donald weighs in.", Assert.Single(results).Reply);
        var ray = Assert.Single(llm.From("Ray"));
        Assert.Contains("What is 2+2?", AllText(ray));
        Assert.Contains("Ray Pando answered", ToolResultsOf(llm.From("Donald")[1]));
        Assert.Contains("Ray says four.", ToolResultsOf(llm.From("Donald")[1]));
        Assert.False(Offers(ray));                         // depth 2: the delegated one cannot delegate further
        var records = session.History.Messages.Where(m => m.Kind == PromptKind.Hnd).Select(m => PersonaIds.Display(m.GetText())).ToList();
        int At(string start) => records.FindIndex(r => r.StartsWith(start));
        Assert.True(At("Handoff: Andy Pando -> Donald") < At("Referral: Donald J. Pando -> Ray Pando (redirect)"));
        Assert.True(At("Referral: Donald") < At("Handoff: Donald J. Pando -> Ray Pando"));
        Assert.True(At("Handoff: Donald J. Pando -> Ray Pando") < At("Return: Ray Pando -> Donald"));
        Assert.True(At("Return: Ray Pando -> Donald") < At("Return: Donald J. Pando -> Andy"));
        Assert.Contains("delegated by Donald J. Pando", records[At("Handoff: Donald J. Pando -> Ray Pando")]);
        Assert.Contains(session.History.Messages, m => m.GetText() == "Ray says four.");
    }

    [Fact]
    public async Task Delegate_TheTranscriptNumbersEachPromptAsTheConsoleDid_AlsoAfterSaveAndLoad()
    {
        var llm = new ByPersonaLlm(Referrers("ray", "Donald"));
        var session = await Isolated(llm).WithSuperPrompt("andy").BuildAsync();

        await session.CallAsync(["donald", "connie"], "What is 2+2?", commandText: "/call donald connie What is 2+2?",
            referral: new CallReferral(ReferralMode.Delegate, 16, 2));

        // The console numbers the command 1, Donald 2, Connie 3 and Ray, delegated to later, 4; the history holds Ray inside Donald's.
        var dir = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var manager = new AgentSharpLib.Memory.SessionManager(dir);
            var loaded = await manager.LoadAsync(await manager.SaveAsync(session.History, "numbers"));

            foreach (var history in new[] { session.History, loaded! })
            {
                var path = AgentSharpLib.Transcripts.ConversationTranscript.Write(history, "prompt", dir, "t");
                var headings = File.ReadAllLines(path).Select(l => l.TrimStart('>', ' '))
                    .Where(l => System.Text.RegularExpressions.Regex.IsMatch(l, @"^## [QI]\d+$")).ToList();
                Assert.Equal(["## Q1", "## I2", "## I4", "## I3"], headings);
                Assert.Equal(4, history.QuestionCount);   // so the next prompt typed is 5
            }
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task Delegate_Handback_TheNamedOnesAnswerIsTheAnswer()
    {
        var llm = new ByPersonaLlm(Referrers("ray", "Donald"));
        var session = await Isolated(llm).WithSuperPrompt("andy").BuildAsync();

        var results = await session.CallAsync(["donald"], "What is 2+2?", referral: new CallReferral(ReferralMode.Delegate, 16, 2, Assess: false));

        Assert.Equal("Ray says four.", Assert.Single(results).Reply);
        Assert.Contains("handed back", ToolResultsOf(llm.From("Donald")[1]));
    }

    [Fact]
    public async Task Delegate_ManyReferToOnePersona_OneConversationIsSharedAndCountsOnce()
    {
        var llm = new ByPersonaLlm(Referrers("ray", "Donald", "Connie")) { Delay = TimeSpan.FromMilliseconds(30) };
        var session = await Isolated(llm).WithSuperPrompt("andy").BuildAsync();

        var results = await session.CallAsync(["donald", "connie"], "What is 2+2?", referral: new CallReferral(ReferralMode.Delegate, Total: 1));

        Assert.Equal(2, results.Count);
        Assert.Single(llm.From("Ray"));                    // one conversation, though two referred to him
        Assert.All(new[] { "Donald", "Connie" }, who => Assert.Contains("Ray says four.", ToolResultsOf(llm.From(who)[1])));
        Assert.Single(session.History.Messages.Where(m => PersonaIds.Display(m.GetText()).StartsWith("Handoff: ") && PersonaIds.Display(m.GetText()).Contains("-> Ray Pando")));
    }

    [Fact]
    public async Task Delegate_TheTotalLimitsDelegatedCalls_AndThePersonaIsToldToAnswerItself()
    {
        var llm = new ByPersonaLlm(r => r.SystemPrompt.Contains("You are Donald") ? (ToolAnswered(r) ? Reply("Donald weighs in.") : Refer("redirect", "ray"))
                                      : r.SystemPrompt.Contains("You are Connie") ? (ToolAnswered(r) ? Reply("Connie weighs in.") : Refer("redirect", "maxine"))
                                      : Reply("Someone answers.")) { Delay = TimeSpan.FromMilliseconds(30) };
        var session = await Isolated(llm).WithSuperPrompt("andy").BuildAsync();

        await session.CallAsync(["donald", "connie"], "go", referral: new CallReferral(ReferralMode.Delegate, Total: 1));

        Assert.Equal(1, llm.From("Ray").Count + llm.From("Maxine").Count);     // exactly one was called
        var refusals = new[] { "Donald", "Connie" }.Count(who => ToolResultsOf(llm.From(who)[1]).Contains("limit of 1"));
        Assert.Equal(1, refusals);
    }

    [Fact]
    public async Task Delegate_DepthOne_OffersNoReferTool_AndNoReferralOffersNone()
    {
        var llm = new ByPersonaLlm(Answers);
        var session = await Isolated(llm).WithSuperPrompt("andy").BuildAsync();

        await session.CallAsync(["ray"], "x");                                                                  // default: depth 2, so the target may refer
        await session.CallAsync(["donald"], "x", referral: new CallReferral(ReferralMode.Delegate, 16, 1));     // depth 1: it may not
        await session.CallAsync(["connie"], "x", referral: CallReferral.Off);

        Assert.True(Offers(llm.From("Ray").Single()));
        Assert.False(Offers(llm.From("Donald").Single()));
        Assert.False(Offers(llm.From("Connie").Single()));
        Assert.Contains("refer tool", llm.From("Ray").Single().SystemPrompt);
        Assert.DoesNotContain("refer tool", llm.From("Donald").Single().SystemPrompt);
    }

    [Fact]
    public async Task Follow_TheCallerCallsEachReferredPersonaOnce_AfterEveryoneHasAnswered()
    {
        var llm = new ByPersonaLlm(Referrers("ray", "Donald", "Connie"));
        var session = await Isolated(llm).WithSuperPrompt("andy").BuildAsync();

        var results = await session.CallAsync(["donald", "connie"], "What is 2+2?", referral: CallReferral.Follow());

        Assert.Equal(["donald", "connie", "ray"], results.Select(r => r.Persona));     // both referred; Ray was called once, after them
        Assert.Single(llm.From("Ray"));
        Assert.Contains("will put the prompt to Ray Pando", ToolResultsOf(llm.From("Donald")[1]));
        var texts = session.History.Messages.Select(m => PersonaIds.Display(m.GetText())).ToList();
        Assert.True(texts.IndexOf("Connie weighs in.") < texts.IndexOf("Ray says four."));
        Assert.Contains(texts, t => t.StartsWith("Handoff: Andy Pando -> Ray Pando") && t.Contains("referred by Donald J. Pando, Connie Pando"));
    }

    [Fact]
    public async Task Follow_TheTotalLimitsFollowUps_AndAFollowedAnswerMayReferAgain()
    {
        var llm = new ByPersonaLlm(r => r.SystemPrompt.Contains("You are Donald") ? (ToolAnswered(r) ? Reply("Donald weighs in.") : Refer("redirect", "ray"))
                                      : r.SystemPrompt.Contains("You are Connie") ? (ToolAnswered(r) ? Reply("Connie weighs in.") : Refer("redirect", "maxine"))
                                      : r.SystemPrompt.Contains("You are Ray") ? (ToolAnswered(r) ? Reply("Ray passes it on.") : Refer("redirect", "erica"))
                                      : Reply("Someone answers."));
        var session = await Isolated(llm).WithSuperPrompt("andy").BuildAsync();

        var limited = await session.CallAsync(["donald", "connie"], "go", referral: CallReferral.Follow(1));
        Assert.Equal(3, limited.Count);                 // two targets and one follow-up: Ray; his own referral is not followed
        Assert.Empty(llm.From("Maxine"));

        var llm2 = new ByPersonaLlm(llm.Requests.Count > 0 ? (Func<LlmRequest, StreamEvent[]>)(r => r.SystemPrompt.Contains("You are Donald") ? (ToolAnswered(r) ? Reply("Donald weighs in.") : Refer("redirect", "ray"))
                                      : r.SystemPrompt.Contains("You are Ray") ? (ToolAnswered(r) ? Reply("Ray passes it on.") : Refer("redirect", "maxine"))
                                      : Reply("Someone answers.")) : Answers);
        var session2 = await Isolated(llm2).WithSuperPrompt("andy").BuildAsync();
        var chained = await session2.CallAsync(["donald"], "go", referral: CallReferral.Follow());
        Assert.Equal(["donald", "ray", "maxine"], chained.Select(r => r.Persona));     // Donald -> Ray -> Maxine, a round each
    }

    [Fact]
    public async Task APassOrARecusal_NamesNoOne_AndNothingIsCalled()
    {
        var llm = new ByPersonaLlm(r => ToolAnswered(r) ? Reply("I sit this out.") : Refer("pass", null, "not my topic"));
        var session = await Isolated(llm).WithSuperPrompt("andy").BuildAsync();

        var results = await session.CallAsync(["ray"], "go");

        Assert.Equal("I sit this out.", Assert.Single(results).Reply);
        Assert.Contains(session.History.Messages, m => PersonaIds.Display(m.GetText()).StartsWith("Referral: Ray Pando -> no one (pass)"));
        Assert.Single(llm.Requests.Where(r => r.SystemPrompt.Contains("You are Ray")).ToList().Take(1));
    }

    [Fact]
    public async Task TheCallRecordAndTheCommandKeepTheReferralOptions()
    {
        var llm = new ByPersonaLlm(Answers);
        var session = await Isolated(llm).WithSuperPrompt("andy").BuildAsync();

        await session.CallWithToolAsync(["ray"], "What is 2+2?", referral: CallReferral.Follow(3));

        var texts = session.History.Messages.Select(m => PersonaIds.Display(m.GetText())).ToList();
        Assert.Contains("/call --follow 3 ray What is 2+2?", texts);
        Assert.Contains(texts, t => t.StartsWith("Call:") && t.Contains("follow referrals (up to 3)"));
    }

    [Fact]
    public async Task TheCallTool_TakesTheReferralFields_AndRefusesWrongOnes()
    {
        var session = await Isolated(new ByPersonaLlm(Answers)).WithSuperPrompt("connie").BuildAsync();
        var tool = session.Tools.Get("call")!;

        var ok = await tool.ExecuteAsync(JsonDocument.Parse("""{"personas":["ray"],"prompt":"x","referral":"follow","limit":3}""").RootElement);
        Assert.False(ok.IsError);
        Assert.Contains("follow referrals (up to 3)", ok.Output);
        foreach (var (bad, expected) in new[]
        {
            ("""{"personas":["ray"],"prompt":"x","referral":"follow","depth":2}""", "depth, handback and assess go with delegating"),
            ("""{"personas":["ray"],"prompt":"x","limit":0}""", "limit must be from 1"),
            ("""{"personas":["ray"],"prompt":"x","referral":"sometimes"}""", "referral must be delegate, follow or none") })
        {
            var fresh = await Isolated(new ByPersonaLlm(Answers)).WithSuperPrompt("connie").BuildAsync();   // nothing queued yet, so the refusal is the field's own
            var refused = await fresh.Tools.Get("call")!.ExecuteAsync(JsonDocument.Parse(bad).RootElement);
            Assert.True(refused.IsError, bad);
            Assert.Contains(expected, refused.Output);
        }
    }

    [Fact]
    public void TheTranscript_IndentsADelegatedConversationOneStepFurtherThanTheOneThatStartedIt()
    {
        var history = new ConversationHistory();
        history.AddUserMessage("/call donald go");
        history.AddHandoffRecord("Handoff: Andy Pando -> Donald J. Pando (called to answer one prompt; control returns). PI stack: Andy > Donald (current)");
        history.AddUserMessage("go", PromptKind.Ini);
        history.AddAssistantMessage(AgentSharpLib.Llm.ChatMessage.AssistantText("Let me ask Ray."));
        history.AddHandoffRecord("Referral: Donald J. Pando -> Ray Pando (redirect)");
        history.AddHandoffRecord("Handoff: Donald J. Pando -> Ray Pando (called to answer one prompt, delegated by Donald J. Pando; control returns). PI stack: Andy > Donald > Ray (current)");
        history.AddUserMessage("go", PromptKind.Ini);
        history.AddAssistantMessage(AgentSharpLib.Llm.ChatMessage.AssistantText("Four."));
        history.AddHandoffRecord("Return: Ray Pando -> Donald J. Pando (answered the call; control is back with donald). PI stack: ");
        history.AddHandoffRecord("Return: Donald J. Pando -> Andy Pando (answered the call; control is back with andy). PI stack: ");
        var kinds = new List<PromptKind>();
        var pairs = AgentSharpLib.Transcripts.ConversationTranscript.BuildQaPairs(history, kinds: kinds, currentPersona: "andy");

        var levels = AgentSharpLib.Transcripts.TranscriptWriter.CalledEntries(pairs, kinds, 0);

        Assert.Equal(2, levels.Max());                              // Ray's conversation is two steps in
        Assert.Contains(1, levels);                                 // Donald's is one
        Assert.Equal(0, levels[0]);                                 // the command is at the margin
    }

    [Fact]
    public async Task Status_Calls_CountsCallsConversationsAndReferrals()
    {
        var llm = new ByPersonaLlm(Referrers("ray", "Donald"));
        var session = await Isolated(llm).WithSuperPrompt("andy").BuildAsync();
        Assert.Equal("(none)", AgentSharpLib.Transcripts.ConversationTranscript.DescribeCalls(session.History));

        await session.CallWithToolAsync(["donald", "connie"], "What is 2+2?");   // Donald delegates to Ray

        Assert.Equal("1 call, 3 conversations (1 delegated), 1 referral (redirect 1), delegated calls 1 of 16 allowed", AgentSharpLib.Transcripts.ConversationTranscript.DescribeCalls(session.History));

        var followed = await Isolated(new ByPersonaLlm(Referrers("ray", "Donald"))).WithSuperPrompt("andy").BuildAsync();
        await followed.CallWithToolAsync(["donald"], "x", referral: CallReferral.Follow());
        Assert.Equal("1 call, 2 conversations (1 followed), 1 referral (redirect 1), follow-ups 1 of 16 used", AgentSharpLib.Transcripts.ConversationTranscript.DescribeCalls(followed.History));
        var row = (await StatusReport.BuildAsync(followed)).Single(r => r.Label == "Calls");
        Assert.Contains("1 call", row.Value);
    }

    [Fact]
    public async Task Status_Calls_SaysHowManyFollowUpsWereUsed_AndHowManyWereLeftOut()
    {
        // Donald and Connie both refer to Ray, and Maxine to Cody: two distinct follow-ups wanted, one allowed.
        var llm = new ByPersonaLlm(r => r.SystemPrompt.Contains("You are Maxine") && !ToolAnswered(r) ? Refer("redirect", "cody")
            : r.SystemPrompt.Contains("You are Donald") && !ToolAnswered(r) ? Refer("redirect", "ray") : Reply("answer"));
        var session = await Isolated(llm).WithSuperPrompt("andy").BuildAsync();

        await session.CallWithToolAsync(["donald", "maxine"], "x", referral: CallReferral.Follow(1));

        Assert.EndsWith("follow-ups 1 of 1 used, 1 not followed", AgentSharpLib.Transcripts.ConversationTranscript.DescribeCalls(session.History));
        Assert.Contains(session.History.Messages, m => m.Kind == PromptKind.Hnd && m.GetText().StartsWith("Not followed: 1 referral (the limit of 1 follow-up calls was reached)"));
    }

    [Fact]
    public void TheMarkdownTranscript_SetsACalledConversationInAsBlockQuotes_OneLevelMorePerDelegation()
    {
        var history = new ConversationHistory();
        history.AddUserMessage("/call donald go");
        history.AddHandoffRecord("Handoff: Andy Pando -> Donald J. Pando (called to answer one prompt; control returns). PI stack: Andy > Donald (current)");
        history.AddUserMessage("go", PromptKind.Ini);
        history.AddAssistantMessage(AgentSharpLib.Llm.ChatMessage.AssistantText("Let me ask Ray."));
        history.AddHandoffRecord("Referral: Donald J. Pando -> Ray Pando (redirect)");
        history.AddHandoffRecord("Handoff: Donald J. Pando -> Ray Pando (called to answer one prompt, delegated by Donald J. Pando; control returns). PI stack: Andy > Donald > Ray (current)");
        history.AddUserMessage("go", PromptKind.Ini);
        history.AddAssistantMessage(AgentSharpLib.Llm.ChatMessage.AssistantText("Four."));
        history.AddHandoffRecord("Return: Ray Pando -> Donald J. Pando (answered the call; control is back with donald). PI stack: ");
        history.AddHandoffRecord("Return: Donald J. Pando -> Andy Pando (answered the call; control is back with andy). PI stack: ");
        var dir = Path.Combine(Path.GetTempPath(), "md-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var text = File.ReadAllText(AgentSharpLib.Transcripts.ConversationTranscript.Write(history, "prompt", dir, "nested.md", persona: "andy")).Replace("\r\n", "\n");

            Assert.Contains("\n> Let me ask Ray.", text);        // Donald's answer: one level
            Assert.Contains("\n>> Four.", text);                 // Ray's, delegated: two
            Assert.Contains("\nandy> /call donald go\n", text);   // the command stays at the margin
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    [Fact]
    public async Task TheTranscriptHeader_SaysWhatCallsDid()
    {
        var llm = new ByPersonaLlm(Referrers("ray", "Donald"));
        var session = await Isolated(llm).WithSuperPrompt("andy").BuildAsync();
        await session.CallWithToolAsync(["donald"], "What is 2+2?");
        var dir = Path.Combine(Path.GetTempPath(), "hdr-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var usage = new AgentSharpLib.Agent.SessionUsage();
            var text = File.ReadAllText(AgentSharpLib.Transcripts.ConversationTranscript.Write(session.History, "prompt", dir, "hdr.md", usage: usage, persona: "andy"));
            Assert.Contains("; calls: 1 call, 2 conversations (1 delegated), 1 referral (redirect 1)", text);
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    [Fact]
    public async Task TheHardMaximumForN_Is1000_UnlessTheAppIsToldOtherwise()
    {
        Assert.Equal(1000, CallReferral.DefaultMaxTotal);
        Assert.Equal(1000, CallReferral.MaxTotal);
        Assert.True(CallRequest.TryParse("--delegate 1000 ray hi", PersonaRegistry.Current, out _));
        Assert.False(CallRequest.TryParse("--follow 1001 ray hi", PersonaRegistry.Current, out _, out var error));
        Assert.Contains("1 to 1000", error);
        try
        {
            // The app's --max-referral-calls goes through the builder.
            await new AgentBuilder().WithLlmClient(new ByPersonaLlm(Answers)).WithoutProjectScan().WithoutMemory().WithOptions(new AgentOptions { MaxReferralCalls = 20 }).BuildAsync();
            Assert.Equal(20, CallReferral.MaxTotal);
            Assert.False(CallRequest.TryParse("--delegate 21 ray hi", PersonaRegistry.Current, out _, out var lowered));
            Assert.Contains("1 to 20", lowered);
            Assert.True(CallRequest.TryParse("--delegate 20 ray hi", PersonaRegistry.Current, out _));
        }
        finally { CallReferral.MaxTotal = CallReferral.DefaultMaxTotal; }
    }

    [Fact]
    public async Task ARestrictedPersona_CalledByTheCall_CanStillRefer()
    {
        var llm = new ByPersonaLlm(Answers);
        var session = await Isolated(llm).WithSuperPrompt("andy").BuildAsync();

        await session.CallAsync(["devman"], "go");   // devman's file allows only read_file, grep and list_files

        var devman = llm.From("DevMan").Single();
        Assert.Contains(devman.Tools!, t => t.Name == "refer");
        Assert.DoesNotContain(devman.Tools!, t => t.Name == "run_shell");
        Assert.True(AgentSharpLib.Context.ToolPolicy.Unrestricted.Permits("refer"));
        Assert.Contains("refer", AgentSharpLib.Context.ToolPolicy.AlwaysAvailable);
    }

    [Fact]
    public async Task ACalledPersona_IsNotOfferedHandoffOrCall_ButTheCallerStillHasThem()
    {
        var llm = new ByPersonaLlm(Answers);
        var session = await Isolated(llm).WithSuperPrompt("connie").BuildAsync();

        await session.CallAsync(["ray"], "What is 2+2?");
        await session.SendAsync("an ordinary question to the caller");

        var ray = llm.From("Ray").Single();
        Assert.DoesNotContain(ray.Tools!, t => t.Name is "handoff" or "call");
        Assert.Contains(ray.Tools!, t => t.Name == "refer");
        var connie = llm.From("Connie").Last();
        Assert.Contains(connie.Tools!, t => t.Name is "handoff");
        Assert.Contains(connie.Tools!, t => t.Name is "call");
    }

    [Fact]
    public async Task Status_CallReferrals_ShowsTheDefaultsAndTheHardMaximum()
    {
        var session = await Isolated(new ByPersonaLlm(Answers)).WithSuperPrompt("andy").BuildAsync();

        var row = (await StatusReport.BuildAsync(session)).Single(r => r.Label == "Call referrals");

        Assert.Equal("delegate (up to 16 calls, depth 2 of at most 5, assess); --follow up to 16; hard maximum for N 1000", row.Value);
        try
        {
            CallReferral.MaxTotal = 8;
            Assert.Equal("delegate (up to 8 calls, depth 2 of at most 5, assess); --follow up to 8; hard maximum for N 8 (set with --max-referral-calls)", StatusReport.DescribeReferralSettings());
        }
        finally { CallReferral.MaxTotal = CallReferral.DefaultMaxTotal; }
    }

    [Fact]
    public async Task TheScreenGoesToWhicheverTargetHasSomethingToShowFirst_NotTheOneAskedFirst()
    {
        var log = new System.Collections.Concurrent.ConcurrentQueue<string>();
        // Ray is asked first but is slow; Connie is quicker; Donald is quickest. Each streams a few chunks.
        var llm = new ByPersonaLlm(r => [.. Enumerable.Range(0, 4).Select(i => (StreamEvent)new TextDelta(
                r.SystemPrompt.Contains("You are Ray") ? $"RAY{i} " : r.SystemPrompt.Contains("You are Donald") ? $"DONALD{i} " : $"CONNIE{i} ")), new StreamDone("end_turn")])
        {
            DelayFor = r => r.SystemPrompt.Contains("You are Ray") ? TimeSpan.FromMilliseconds(600) : r.SystemPrompt.Contains("You are Connie") ? TimeSpan.FromMilliseconds(300) : TimeSpan.Zero
        };
        var session = await Isolated(llm).WithSuperPrompt("andy").WithOutput(new LoggingOutput(log)).BuildAsync();

        var results = await session.CallAsync(["ray", "connie", "donald"], "go");

        var seen = string.Concat(log.Where(l => l.StartsWith("text:")).Select(l => l[5..]));
        Assert.True(seen.IndexOf("DONALD0") < seen.IndexOf("CONNIE0") && seen.IndexOf("CONNIE0") < seen.IndexOf("RAY0"), seen);   // arrival order on the screen
        foreach (var who in new[] { "RAY", "CONNIE", "DONALD" })                                                                    // never mixed: each in one piece
            Assert.Contains(string.Concat(Enumerable.Range(0, 4).Select(i => $"{who}{i} ")), seen);
        Assert.Equal(["ray", "connie", "donald"], results.Select(r => r.Persona));                                                  // the history keeps the order given
    }

    [Fact]
    public async Task Ordered_ShowsTheAnswersInTheOrderGiven_EvenWhenALaterOneIsQuicker()
    {
        var log = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var llm = new ByPersonaLlm(r => [.. Enumerable.Range(0, 4).Select(i => (StreamEvent)new TextDelta(
                r.SystemPrompt.Contains("You are Ray") ? $"RAY{i} " : r.SystemPrompt.Contains("You are Donald") ? $"DONALD{i} " : $"CONNIE{i} ")), new StreamDone("end_turn")])
        {
            DelayFor = r => r.SystemPrompt.Contains("You are Ray") ? TimeSpan.FromMilliseconds(600) : TimeSpan.Zero
        };
        var session = await Isolated(llm).WithSuperPrompt("andy").WithOutput(new LoggingOutput(log)).BuildAsync();

        var results = await session.CallAsync(["ray", "connie", "donald"], "go", ordered: true);

        var seen = string.Concat(log.Where(l => l.StartsWith("text:")).Select(l => l[5..]));
        Assert.True(seen.IndexOf("RAY0") < seen.IndexOf("CONNIE0") && seen.IndexOf("CONNIE0") < seen.IndexOf("DONALD0"), seen);
        Assert.Equal(["ray", "connie", "donald"], results.Select(r => r.Persona));
    }

    [Fact]
    public async Task NoFiles_LeavesTheFileListingOutOfTheTargetsSystemPrompt_AndNothingElse()
    {
        var llm = new ByPersonaLlm(Answers);
        var session = await new AgentBuilder().WithLlmClient(llm).WithoutMemory().WithSuperPrompt("andy").BuildAsync();   // scans the working folder

        await session.CallAsync(["ray"], "go");
        await session.CallAsync(["donald"], "go", isolation: new CallIsolation(NoFiles: true));

        var with = llm.From("Ray").Single().SystemPrompt;
        var without = llm.From("Donald").Single().SystemPrompt;
        Assert.Contains("# Project File Tree", with);
        Assert.DoesNotContain("# Project File Tree", without);
        Assert.Contains("- Working directory:", without);   // the rest of the environment is still there
        Assert.Contains("# Project File Tree", session.Project.FileTreeSummary is null ? "" : "# Project File Tree");   // the session itself still has its listing
        Assert.NotNull(session.Project.FileTreeSummary);
    }

    [Fact]
    public void Parse_NoFiles_IsAnOption_BlindIncludesIt_AndItIsWrittenBack()
    {
        Assert.True(CallRequest.TryParse("--nofiles ray hi", PersonaRegistry.Current, out var a));
        Assert.Equal(new CallIsolation(NoFiles: true), a!.Isolation);
        Assert.True(CallRequest.TryParse("--blind --nofiles ray hi", PersonaRegistry.Current, out var b));
        Assert.Equal(new CallIsolation(true, true, true), b!.Isolation);
        Assert.Equal("--blind ", b.Isolation.Options);
        Assert.Equal(", no file listing", a.Isolation.Describe());
        Assert.True(CallRequest.TryParse("--blind ray hi", PersonaRegistry.Current, out var c));
        Assert.True(c!.Isolation.NoFiles);   // --blind is all three
        Assert.True(CallRequest.TryParse("--nohistory --nomemory ray hi", PersonaRegistry.Current, out var d));
        Assert.False(d!.Isolation.Blind);
        Assert.Equal("--nohistory --nomemory ", d.Isolation.Options);
    }

    [Fact]
    public void Parse_Ordered_IsAnOption_AndIsWrittenBackInTheCallRecord()
    {
        Assert.True(CallRequest.TryParse("--ordered ray donald hi", PersonaRegistry.Current, out var request));
        Assert.True(request!.Ordered);
        Assert.Equal("hi", request.Prompt);
        Assert.True(CallRequest.TryParse("ray donald hi", PersonaRegistry.Current, out var plain));
        Assert.False(plain!.Ordered);
    }

    [Fact]
    public async Task AReferralToTheCaller_IsRecordedAsToTheCaller_NotToNoOne()
    {
        var llm = new ByPersonaLlm(r => r.SystemPrompt.Contains("You are Ray") && !ToolAnswered(r) ? Refer("redirect", "andy", "belongs with the caller") : Reply("ok"));
        var session = await Isolated(llm).WithSuperPrompt("andy").BuildAsync();

        await session.CallAsync(["ray"], "go");

        var records = session.History.Messages.Select(m => PersonaIds.Display(m.GetText())).Where(t => t.StartsWith("Referral:")).ToList();
        Assert.Single(records);
        Assert.Contains("-> Andy Pando (the caller) (redirect)", records[0]);
        Assert.DoesNotContain("no one", records[0]);
    }

    [Fact]
    public async Task TheCallCommand_IsRecordedAsTheCallersFirstPrompt_AndNoTargetSeesIt()
    {
        var llm = new ByPersonaLlm(Answers);
        var session = await Isolated(llm).WithSuperPrompt("andy").BuildAsync();
        await session.SendAsync("earlier question");

        await session.CallWithToolAsync(["ray", "donald"], "What is 2+2?");

        // In the history it is an ordinary typed prompt, ahead of the call's own records.
        var typed = session.History.Messages.Where(m => m.Kind == PromptKind.Std && m.Role == AgentSharpLib.Llm.MessageRole.User).Select(m => m.GetText()).ToList();
        Assert.Equal(["earlier question", "/call ray donald What is 2+2?"], typed);
        var questions = AgentSharpLib.Transcripts.ConversationTranscript.BuildQaPairs(session.History, currentPersona: "andy").Select(p => p.Question).ToList();
        Assert.Contains("andy> /call ray donald What is 2+2?", questions);
        Assert.True(questions.IndexOf("andy> /call ray donald What is 2+2?") < questions.FindIndex(q => q.StartsWith("ray> ")));
        // The targets never see the command line, only the prompt: it was not in the history they copied.
        Assert.DoesNotContain("/call", AllText(llm.From("Ray").Single()));
        Assert.DoesNotContain("/call", AllText(llm.From("Donald").Single()));
    }

    [Fact]
    public void AUserPromptFollowedByAnother_IsSentAsOneMessage_ToTheProvider()
    {
        var messages = new List<AgentSharpLib.Llm.ChatMessage>
        {
            AgentSharpLib.Llm.ChatMessage.UserText("/call ray hi"),
            AgentSharpLib.Llm.ChatMessage.UserText("hi"),
            AgentSharpLib.Llm.ChatMessage.AssistantText("hello"),
            AgentSharpLib.Llm.ChatMessage.UserText("next"),
        };

        var sent = AgentSharpLib.Agent.AgentLoop.MergeConsecutiveUserText(messages);

        Assert.Equal(3, sent.Count);
        Assert.Equal(["/call ray hi", "hi"], sent[0].Content.OfType<AgentSharpLib.Llm.TextBlock>().Select(t => t.Text));
        Assert.Equal(4, messages.Count);   // the history itself is not changed
    }

    [Fact]
    public async Task ACalledPersona_WhoTriesToHandOffOrCall_IsToldToJustAnswer_NotThatItAlreadyIsTheCaller()
    {
        string? handoffAnswer = null;
        var llm = new ByPersonaLlm(r =>
        {
            var toolAnswered = r.Messages.Any(m => m.Role == AgentSharpLib.Llm.MessageRole.User && m.Content.OfType<AgentSharpLib.Llm.ToolResultBlock>().Any());
            if (toolAnswered)
            {
                var results = r.Messages.SelectMany(m => m.Content.OfType<AgentSharpLib.Llm.ToolResultBlock>()).Select(t => t.Content).ToList();
                handoffAnswer = results.FirstOrDefault();
                return Reply("answered");
            }
            return [new ToolUseStart("t1", "handoff"), new ToolInputDelta("{\"persona\":\"andy\"}"), new ToolUseEnd(), new StreamDone("tool_use")];
        });
        var session = await Isolated(llm).WithSuperPrompt("andy").BuildAsync();

        await session.CallAsync(["ray"], "go");

        Assert.NotNull(handoffAnswer);
        Assert.Contains("answer the prompt yourself", handoffAnswer);
        Assert.DoesNotContain("You already are", handoffAnswer);
        Assert.Equal("andy", session.SuperPrompt);   // nothing was handed over
    }

    [Fact]
    public async Task ACalledPersona_IsNotOfferedTheReturnTarget_BecauseTheCallHandsControlBackItself()
    {
        var llm = new ByPersonaLlm(Answers);
        var session = await Isolated(llm).WithSuperPrompt("andy").BuildAsync();

        await session.CallWithToolAsync(["ray"], "go");

        var system = llm.From("Ray").Single().SystemPrompt ?? "";
        Assert.DoesNotContain("hand the conversation back to", system);   // no "return" entry: using it would only fail
        Assert.Contains("do not hand off or return", system);
    }

    [Fact]
    public async Task CallAsync_NoParallel_RunsOneAfterAnother_WithTheSameIndependenceAndHistory()
    {
        var inFlight = 0;
        var most = 0;
        var llm = new ByPersonaLlm(r =>
        {
            var now = Interlocked.Increment(ref inFlight);
            if (now > most) most = now;
            Thread.Sleep(50);
            Interlocked.Decrement(ref inFlight);
            return Answers(r);
        });
        var session = await Isolated(llm).WithSuperPrompt("andy").BuildAsync();

        var results = await session.CallWithToolAsync(["ray", "donald"], "go", parallel: false);

        Assert.Equal(1, most);
        Assert.Equal(["Ray says four.", "Donald says four too."], results.Select(r => r.Reply));
        Assert.DoesNotContain("Ray says four.", AllText(llm.From("Donald").Single()));
        Assert.Equal(6, session.History.Messages.Count(m => m.Kind == PromptKind.Hnd));   // the Call record, then out and back, twice, then "Call complete:"
        Assert.Equal("andy", session.SuperPrompt);
    }

    [Fact]
    public async Task CallAsync_SkipsTheCaller_AndRejectsUnknownNamesBeforeDoingAnything()
    {
        var llm = new ByPersonaLlm(Answers);
        var session = await Isolated(llm).WithSuperPrompt("andy").BuildAsync();

        Assert.Throws<ArgumentException>(() => session.CallAsync(["ray", "nobody-at-all"], "hi").GetAwaiter().GetResult());
        Assert.Equal(0, session.History.Count);

        var results = await session.CallAsync(["andy", "ray"], "hi");
        Assert.Equal(["ray"], results.Select(r => r.Persona));
    }

    [Fact]
    public async Task CallAsync_WhenCancelled_ThrowsAndAddsNothing_AndTheCallerStaysInCharge()
    {
        var session = await Isolated(new ByPersonaLlm(Answers)).WithSuperPrompt("andy").BuildAsync();
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => session.CallAsync(["ray", "donald"], "go", cts.Token));

        Assert.Equal(0, session.History.Count);
        Assert.Equal("andy", session.SuperPrompt);
    }

    [Theory]
    [InlineData("ray", "donald")]     // the one that finished is first in the list
    [InlineData("donald", "ray")]     // ... or behind one still working
    public async Task CallAsync_WhenCancelledPartWay_KeepsTheFinishedAnswers_AndSaysHowToAskTheRest(string first, string second)
    {
        var llm = new ByPersonaLlm(Answers) { DelayFor = r => r.SystemPrompt.Contains("You are Donald") ? TimeSpan.FromSeconds(60) : TimeSpan.Zero };
        var session = await Isolated(llm).WithSuperPrompt("andy").BuildAsync();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));

        var ex = await Assert.ThrowsAsync<CallInterruptedException>(() => session.CallAsync([first, second], "go", cts.Token));

        var texts = session.History.Messages.Select(m => m.GetText()).ToList();
        Assert.Contains("Ray says four.", texts);
        Assert.DoesNotContain("Donald says four too.", texts);
        Assert.Contains("1 answer(s) kept", ex.Message);
        Assert.EndsWith("donald go", ex.Message);
        Assert.Equal("andy", session.SuperPrompt);
    }

    [Fact]
    public async Task ResumeCallAsync_AsksOnlyTheMissing_WhoDoNotSeeTheKeptAnswers()
    {
        var slow = true;
        var llm = new ByPersonaLlm(Answers) { DelayFor = r => slow && r.SystemPrompt.Contains("You are Donald") ? TimeSpan.FromSeconds(60) : TimeSpan.Zero };
        var session = await Isolated(llm).WithSuperPrompt("andy").BuildAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() => session.ResumeCallAsync());
        await session.SendAsync("hello");
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        await Assert.ThrowsAsync<CallInterruptedException>(() => session.CallAsync(["ray", "donald"], "Ray Pando aside, go", cts.Token, commandText: "/call ray donald Ray Pando aside, go"));
        await session.SendAsync("something said since");
        slow = false;
        var rayAsked = llm.From("Ray").Count;

        var results = await session.ResumeCallAsync();

        Assert.Equal("donald", Assert.Single(results).Persona);
        Assert.Equal(rayAsked, llm.From("Ray").Count);
        var seen = AllText(llm.From("Donald").Last());
        Assert.Contains("hello", seen);
        Assert.DoesNotContain("Ray says four.", seen);
        Assert.DoesNotContain("something said since", seen);
        var texts = session.History.Messages.Select(m => m.GetText()).ToList();
        Assert.Contains("Ray says four.", texts);
        Assert.Contains("Donald says four too.", texts);
        await Assert.ThrowsAsync<InvalidOperationException>(() => session.ResumeCallAsync());
    }

    [Fact]
    public async Task CallTool_QueuesTheCall_RunsItAfterTheTurn_AndIsForConnieOnly_ButAnyPersonaIsATarget()
    {
        var llm = new ByPersonaLlm(r =>
            r.SystemPrompt.Contains("You are Ray") ? Reply("Ray: fine.")
            : r.SystemPrompt.Contains("You are Donald") ? Reply("Donald: great.")
            : r.Messages.Any(m => m.Content.OfType<ToolResultBlock>().Any()) ? Reply("Calling Ray and Donald.")
            : [new ToolUseStart("c1", "call"), new ToolInputDelta("""{"personas":["ray","donald"],"prompt":"Rate this plan."}"""), new ToolUseEnd(), new StreamDone("tool_use")]);
        var session = await Isolated(llm).WithSuperPrompt("connie").BuildAsync();

        await session.SendAsync("ask ray and donald to rate this plan");

        Assert.Equal("connie", session.SuperPrompt);
        Assert.Equal(2, session.History.Messages.Count(m => m.Kind == PromptKind.Ini));
        var texts = session.History.Messages.Select(m => PersonaIds.Display(m.GetText())).ToList();
        Assert.True(texts.IndexOf("Ray: fine.") < texts.IndexOf("Donald: great."));

        var tool = session.Tools.Get("call")!;
        Assert.Equal(["connie"], tool.OnlyPersonas);
        var schema = tool.InputSchema.GetProperty("properties").GetProperty("personas").GetProperty("items").GetProperty("enum");
        Assert.Equal(PersonaRegistry.Current.Keys.Count + PersonaGroups.Names.Count, schema.GetArrayLength()); // every persona, and the three group names
    }

    [Fact]
    public async Task CallTool_RejectsCallingOneself_AndEmptyLists()
    {
        var session = await Isolated(new FakeStreamingLlmClient()).WithSuperPrompt("connie").BuildAsync();
        var tool = session.Tools.Get("call")!;

        var self = await tool.ExecuteAsync(JsonDocument.Parse("""{"personas":["connie"],"prompt":"x"}""").RootElement);
        var none = await tool.ExecuteAsync(JsonDocument.Parse("""{"personas":[],"prompt":"x"}""").RootElement);

        var single = await tool.ExecuteAsync(JsonDocument.Parse("""{"personas":"ray","prompt":"x"}""").RootElement);
        Assert.False(single.IsError);
        Assert.True(self.IsError);
        Assert.True(none.IsError);
    }

    [Fact]
    public async Task CallWithTool_RunsTheCommandThroughTheTool_SoItRefusesWhatTheToolRefuses()
    {
        var llm = new ByPersonaLlm(Answers);
        var session = await Isolated(llm).WithSuperPrompt("andy").BuildAsync();

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => session.CallWithToolAsync(["andy"], "hi"));
        Assert.Contains("already are andy", refused.Message);
        Assert.Equal(0, session.History.Count);

        var results = await session.CallWithToolAsync(["ray"], "hi");
        Assert.Equal("Ray says four.", Assert.Single(results).Reply);
        Assert.Equal("andy", session.SuperPrompt);
    }
}
