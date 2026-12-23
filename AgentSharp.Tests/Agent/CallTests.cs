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
        Assert.Equal(5, session.History.Messages.Count(m => m.Kind == PromptKind.Hnd)); // the command, then out and back, twice
        var texts = session.History.Messages.Select(m => m.GetText()).ToList();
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
        session.OnToolStart += (_, _) => output.Info("tool");   // what the REPL does: print a line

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
        session.OnToolStart += (name, _) => log.Enqueue($"tool:{name}");

        await session.CallAsync(["ray", "donald", "fed"], "What is 2+2?");

        var events = log.ToList();
        var lastRayText = events.FindLastIndex(e => e.StartsWith("text:ray"));
        var firstTool = events.FindIndex(e => e.StartsWith("tool:"));
        Assert.True(lastRayText >= 0 && firstTool > lastRayText, $"a tool line came before the first target's text ended: {string.Join(" | ", events.Take(firstTool + 1).TakeLast(4))}");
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
            Assert.DoesNotContain("w:ind", ParagraphOf("My own question"));            // the caller's own turns are not moved
            Assert.DoesNotContain("w:ind", ParagraphOf("My last question"));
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
        public void Info(string message) { }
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
    public void Parse_IsolationOptions_AreIndependent_AndBlindIsBoth()
    {
        Assert.True(CallRequest.TryParse("--nohistory ray hi", PersonaRegistry.Current, out var a));
        Assert.Equal(new CallIsolation(NoHistory: true, NoMemory: false), a!.Isolation);
        Assert.True(CallRequest.TryParse("ray --nomemory hi", PersonaRegistry.Current, out var b));
        Assert.Equal(new CallIsolation(NoHistory: false, NoMemory: true), b!.Isolation);
        Assert.True(CallRequest.TryParse("--nohistory --nomemory --noparallel ray donald hi", PersonaRegistry.Current, out var c));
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
        var texts = session.History.Messages.Select(m => m.GetText()).ToList();
        Assert.Contains(texts, t => t.StartsWith("Call:") && t.Contains("no history") && !t.Contains("no memory"));
        Assert.Contains("/call --nohistory ray donald What is 2+2?", texts);
        Assert.Contains("Ray says four.", texts);
        Assert.Contains("Donald says four too.", texts);
        var questions = AgentSharpLib.Transcripts.ConversationTranscript.BuildQaPairs(session.History, currentPersona: "andy").Select(q => q.Question).ToList();
        Assert.Contains("ray> What is 2+2?", questions);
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
            Assert.DoesNotContain(ray.Tools!, t => t.Name == "remember");
            Assert.Contains("SECRET-MEMORY", llm.From("Donald").Single().SystemPrompt);   // an ordinary call still has it
        }
        finally
        {
            Directory.SetCurrentDirectory(cwd);
            try { Directory.Delete(dir, recursive: true); } catch { /* best effort */ }
        }
    }

    [Fact]
    public async Task Blind_IsNoHistoryAndNoMemory_AndTheCallToolTakesTheSameFlags()
    {
        var llm = new ByPersonaLlm(Answers);
        var session = await Isolated(llm).WithSuperPrompt("connie").BuildAsync();
        var tool = session.Tools.Get("call")!;

        var result = await tool.ExecuteAsync(JsonDocument.Parse("""{"personas":["ray"],"prompt":"x","blind":true}""").RootElement);

        Assert.False(result.IsError);
        Assert.Contains("no history, no memory", result.Output);
    }

    [Fact]
    public void TheTranscript_GivesATypedCommandNoAnswerHeading()
    {
        var history = new ConversationHistory();
        history.AddUserMessage("/handoff donald");
        history.AddHandoffRecord("Handoff: Ray Pando -> Donald J. Pando. Handoff stack: Ray > Donald (current)");
        var path = AgentSharpLib.Transcripts.ConversationTranscript.Write(history, "prompt", Path.GetTempPath(), "cmd-" + Guid.NewGuid().ToString("N") + ".md", persona: "donald");
        var text = File.ReadAllText(path);
        File.Delete(path);

        Assert.Contains("ray> /handoff donald", text);
        Assert.DoesNotContain("(no response)", text);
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
        Assert.Equal(5, session.History.Messages.Count(m => m.Kind == PromptKind.Hnd));   // the Call record, then out and back, twice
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
        var texts = session.History.Messages.Select(m => m.GetText()).ToList();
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
