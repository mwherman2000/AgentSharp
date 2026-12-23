using System.Text.Json;
using AgentSharpLib.Agent;
using AgentSharpLib.Llm;
using AgentSharpLib.Transcripts;

namespace AgentSharp.Tests.Ui;

public class ConversationTranscriptTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "agentsharp-transcript-" + Guid.NewGuid().ToString("N"));

    public ConversationTranscriptTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static ConversationHistory SampleHistory()
    {
        var history = new ConversationHistory();
        history.AddUserMessage("what is 2+2?");
        history.AddAssistantMessage(new List<ContentBlock>
        {
            new TextBlock { Text = "Let me think." },
            new ToolUseBlock { Id = "t1", Name = "think", Input = JsonSerializer.SerializeToElement(new { thought = "It's 4." }) },
            new ToolUseBlock { Id = "t2", Name = "read_file", Input = JsonSerializer.SerializeToElement(new { path = "x" }) },
        });
        history.AddToolResults([new ToolResultBlock { ToolUseId = "t1", Content = "ok" }, new ToolResultBlock { ToolUseId = "t2", Content = "file" }]);
        history.AddAssistantMessage(new List<ContentBlock> { new TextBlock { Text = "It's 4." } });
        history.AddUserMessage("thanks");
        return history;
    }

    [Fact]
    public void BuildQaPairs_MergesAssistantMessagesAndSkipsToolNoise()
    {
        var pairs = ConversationTranscript.BuildQaPairs(SampleHistory());

        Assert.Equal(2, pairs.Count);
        Assert.Equal("what is 2+2?", pairs[0].Question); // exactly as typed
        Assert.Equal(
            [new AnswerSegment(false, "Let me think."), new AnswerSegment(true, "It's 4."), new AnswerSegment(false, "It's 4.")],
            pairs[0].Segments);
        Assert.Equal("thanks", pairs[1].Question);
        Assert.Empty(pairs[1].Segments);
    }

    [Fact]
    public void BuildQaPairs_NoThinking_OmitsThoughts()
    {
        var pairs = ConversationTranscript.BuildQaPairs(SampleHistory(), new TranscriptOptions(IncludeThinking: false));

        Assert.Equal(
            [new AnswerSegment(false, "Let me think."), new AnswerSegment(false, "It's 4.")],
            pairs[0].Segments);
    }

    [Fact]
    public void BuildQaPairs_IncludeToolCalls_RecordsCallsAndResultsInOrderWithoutThinkNoise()
    {
        var pairs = ConversationTranscript.BuildQaPairs(SampleHistory(), new TranscriptOptions(IncludeToolCalls: true));

        var segments = pairs[0].Segments;
        Assert.Equal(5, segments.Count);
        Assert.Equal(new AnswerSegment(true, "It's 4."), segments[1]);
        Assert.True(segments[2].IsTool);
        Assert.Contains("**Tool call:** `read_file`", segments[2].Text);
        Assert.Contains("{\"path\":\"x\"}", segments[2].Text);
        Assert.True(segments[3].IsTool);
        Assert.Contains("**Tool result:** `read_file`", segments[3].Text);
        Assert.Contains("file", segments[3].Text);
        Assert.DoesNotContain(segments, s => s.Text.Contains("`think`"));
    }

    [Fact]
    public void BuildQaPairs_ToolResult_MarksErrorsAndTruncatesLongOutput()
    {
        var history = new ConversationHistory();
        history.AddUserMessage("go");
        history.AddAssistantMessage(new List<ContentBlock>
        {
            new ToolUseBlock { Id = "t1", Name = "run", Input = JsonSerializer.SerializeToElement(new { }) },
        });
        history.AddToolResults([new ToolResultBlock { ToolUseId = "t1", Content = new string('x', 5000) + "```", IsError = true }]);

        var result = ConversationTranscript.BuildQaPairs(history, new TranscriptOptions(IncludeToolCalls: true))[0].Segments[1];

        Assert.Contains("(error)", result.Text);
        Assert.Contains("truncated, 5,003 characters total", result.Text);
        Assert.True(result.Text.Length < 2300);
    }

    [Theory]
    [InlineData("chat", "chat", true, false)]
    [InlineData("chat --tools", "chat", true, true)]
    [InlineData("--no-thinking chat --TOOLS", "chat", false, true)]
    public void TranscriptOptions_Parse_SplitsNameFromFlags(string argument, string name, bool thinking, bool tools)
    {
        var options = TranscriptOptions.Parse(argument, out var parsedName, out var error);

        Assert.Null(error);
        Assert.Equal(name, parsedName);
        Assert.Equal(new TranscriptOptions(thinking, tools), options);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Write_IncludesMemories_OnlyWithMemoryOption(bool memory)
    {
        var history = new ConversationHistory();
        history.AddUserMessage("my name is Sam");
        history.AddAssistantMessage(new List<ContentBlock>
        {
            new ToolUseBlock { Id = "m1", Name = "remember", Input = JsonSerializer.SerializeToElement(new { entry = "The user is Sam." }) },
        });
        history.AddToolResults([new ToolResultBlock { ToolUseId = "m1", Content = "Saved to memory." }]);

        var options = TranscriptOptions.Parse(memory ? "t --memory --tools" : "t --tools", out var name, out _)!;
        var md = File.ReadAllText(ConversationTranscript.Write(history, "prompt\n\n# Memory\n- Likes tea.", _dir, name, options: options));

        Assert.Equal(memory, md.Contains("The user is Sam."));
        Assert.Equal(memory, md.Contains("Likes tea."));
        Assert.DoesNotContain("Saved to memory.", md);
        Assert.DoesNotContain("`remember`", md);
    }

    [Theory]
    [InlineData("Q2")]
    [InlineData("c2")]
    public void Write_StartAt_BeginsAtThatPromptAndKeepsItsNumber(string label)
    {
        var options = TranscriptOptions.Parse($"t {label}", out var name, out _, allowStart: true)!;
        var md = File.ReadAllText(ConversationTranscript.Write(SampleHistory(), "prompt", _dir, name, options: options));

        Assert.Equal("t", name);
        Assert.Contains("## Q2", md);
        Assert.Contains("thanks", md);
        Assert.DoesNotContain("## Q1", md);
        Assert.DoesNotContain("what is 2+2?", md);
    }

    [Fact]
    public void Write_StartAt_UnknownPrompt_Throws()
    {
        var error = Assert.Throws<ArgumentException>(() =>
            ConversationTranscript.Write(SampleHistory(), "prompt", _dir, "t", options: new TranscriptOptions(StartAt: "Q9")));

        Assert.Contains("There is no Q9", error.Message);
        Assert.False(File.Exists(Path.Combine(_dir, "t.md")));
    }

    [Fact]
    public void TranscriptOptions_Parse_TreatsLabelAsNameUnlessStartIsAllowed()
    {
        Assert.Null(TranscriptOptions.Parse("Q3", out var name, out _)!.StartAt);
        Assert.Equal("Q3", name);
        Assert.Null(TranscriptOptions.Parse("Q1 Q2", out _, out _, allowStart: true));
    }

    [Fact]
    public void TranscriptOptions_Parse_ReadsChain()
    {
        Assert.True(TranscriptOptions.Parse("chat --chain", out var name, out _)!.Chain);
        Assert.Equal("chat", name);
    }

    [Fact]
    public void TranscriptOptions_Parse_RejectsUnknownFlag()
    {
        Assert.Null(TranscriptOptions.Parse("chat --bogus", out _, out var error));
        Assert.Contains("--bogus", error);
    }

    [Fact]
    public void Write_DefaultsToMarkdownAndRecordsFirstLineOfSystemPrompt()
    {
        var path = ConversationTranscript.Write(SampleHistory(), "I am Lucy.\nMore details.", _dir, "chat");

        Assert.Equal(Path.Combine(_dir, "chat.md"), path);
        var text = File.ReadAllText(path);
        Assert.Contains("I am Lucy.", text);
        Assert.DoesNotContain("More details.", text);
        Assert.Contains("what is 2+2?", text);
    }

    [Fact]
    public void Write_DocxExtension_WritesWordDocument()
    {
        var path = ConversationTranscript.Write(SampleHistory(), "prompt", _dir, "chat.docx");

        Assert.Equal(Path.Combine(_dir, "chat.docx"), path);
        Assert.Equal("PK"u8.ToArray(), File.ReadAllBytes(path)[..2]); // zip container
    }

    [Fact]
    public void Write_Docx_HasACenteredPageXOfYFooter()
    {
        var path = ConversationTranscript.Write(SampleHistory(), "prompt", _dir, "footer.docx");
        using var archive = System.IO.Compression.ZipFile.OpenRead(path);
        string Read(string name) { using var r = new StreamReader(archive.GetEntry(name)!.Open()); return r.ReadToEnd(); }

        var footer = Read("word/footer1.xml");
        Assert.Contains("<w:jc w:val=\"center\"/>", footer);
        Assert.Contains("PAGE", footer);
        Assert.Contains("NUMPAGES", footer);
        Assert.Contains("footerReference", Read("word/document.xml"));
        Assert.Contains("footer1.xml", Read("word/_rels/document.xml.rels"));
        Assert.Contains("/word/footer1.xml", Read("[Content_Types].xml"));
    }

    [Fact]
    public void Write_IncludeToolCalls_AppearsInMarkdownAndDocxFiles()
    {
        var options = new TranscriptOptions(IncludeToolCalls: true);

        var md = File.ReadAllText(ConversationTranscript.Write(SampleHistory(), "prompt", _dir, "tools", options: options));
        Assert.Contains("**Tool call:** `read_file`", md);
        Assert.Contains("**Tool result:** `read_file`", md);

        var docxPath = ConversationTranscript.Write(SampleHistory(), "prompt", _dir, "tools.docx", options: options);
        using var archive = System.IO.Compression.ZipFile.OpenRead(docxPath);
        using var reader = new StreamReader(archive.GetEntry("word/document.xml")!.Open());
        var xml = reader.ReadToEnd();
        Assert.Contains("Tool call:", xml);
        Assert.Contains("read_file", xml);
        Assert.Contains("Tool result:", xml);
        Assert.Contains("<w:sz w:val=\"18\"/>", xml); // tool text is 9pt

        var plainDocx = ConversationTranscript.Write(SampleHistory(), "prompt", _dir, "plain.docx");
        using var plainArchive = System.IO.Compression.ZipFile.OpenRead(plainDocx);
        using var plainReader = new StreamReader(plainArchive.GetEntry("word/document.xml")!.Open());
        Assert.DoesNotContain("<w:sz w:val=\"18\"/>", plainReader.ReadToEnd());

        var plain = File.ReadAllText(ConversationTranscript.Write(SampleHistory(), "prompt", _dir, "plain"));
        Assert.DoesNotContain("Tool call:", plain);
    }

    [Fact]
    public void Write_IgnoresDirectoryPortionOfName()
    {
        var path = ConversationTranscript.Write(SampleHistory(), "prompt", _dir, "../escape");

        Assert.Equal(Path.Combine(_dir, "escape.md"), path);
    }

    [Fact]
    public void Write_NameWithNoFileName_Throws()
    {
        Assert.Throws<ArgumentException>(() =>
            ConversationTranscript.Write(SampleHistory(), "prompt", _dir, "somedir/"));
    }

    [Fact]
    public void Write_StartsWithTheKeyQuestions_LeavingOutGoAheads()
    {
        var history = new ConversationHistory();
        foreach (var prompt in new[] { "what is 2+2?", "go", "Yes, please continue.", "2", "why is that?\n\nSome pasted detail.", "resume" })
        {
            history.AddUserMessage(prompt);
            history.AddAssistantMessage([new TextBlock { Text = "Answer." }]);
        }

        var text = File.ReadAllText(ConversationTranscript.Write(history, "prompt", _dir, "keys", persona: "andy")).Replace("\r\n", "\n");

        Assert.Contains("## Question List\n\n- **Q1** what is 2+2?\n- **Q5** why is that? \u2026\n\n"
            + "<div style=\"page-break-before: always\"></div>\n\n## Conversation\n\n## Q1\n", text);
    }

    [Theory]
    [InlineData(@"see C:\Web 7.0\repos\AgentSharp\docs\DGR.docx now", "see ./DGR.docx now")]
    [InlineData(@"""C:\\Users\\me\\notes.md\nnext""", @"""./notes.md\nnext""")]
    [InlineData("C:/Program Files (x86)/App/a b.txt", "./a b.txt")]
    [InlineData("/c/Users/me/x.cs:12 and ~/.claude/settings.json", "./x.cs:12 and ./settings.json")]
    [InlineData("file:///C:/temp/page.html", "./page.html")]
    [InlineData(@"C:\first\one.txt, D:\second\two.txt", "./one.txt, ./two.txt")]
    [InlineData("https://example.com/home/a/b.html and docs/persons.md", "https://example.com/home/a/b.html and docs/persons.md")]
    public void Write_CutsFullPathsToTheFileName(string prompt, string expected)
    {
        var history = new ConversationHistory();
        history.AddUserMessage("Q: " + prompt);
        history.AddAssistantMessage([new TextBlock { Text = prompt }]);

        var text = File.ReadAllText(ConversationTranscript.Write(history, "prompt", _dir, "paths"));

        Assert.Contains("Q: " + expected, text);
        Assert.Contains("## A1", text);
        Assert.DoesNotContain(prompt == expected ? "./b.html" : prompt, text);
    }

    [Fact]
    public void Write_Docx_PutsAbstractSummaryAndKeyPointsAsSubheadingsUnderPostSessionAnalysis()
    {
        var summary = new TranscriptSummary("We worked out what 2+2 is.", "First we asked.", ["The answer is 4."], "Anthropic / test-model");
        var path = ConversationTranscript.Write(SampleHistory(), "prompt", _dir, "post.docx", summary: summary);
        using var archive = System.IO.Compression.ZipFile.OpenRead(path);
        using var reader = new StreamReader(archive.GetEntry("word/document.xml")!.Open());
        var xml = reader.ReadToEnd();

        // The heading size of the paragraph a heading's text is in: 28 half-points (14 pt) for the section, 24 (12 pt) for its parts.
        string SizeOf(string heading)
        {
            var at = xml.IndexOf($">{heading}<", StringComparison.Ordinal);
            Assert.True(at > 0, $"'{heading}' is a heading");
            var run = xml.Substring(xml.LastIndexOf("<w:r>", at, StringComparison.Ordinal), at - xml.LastIndexOf("<w:r>", at, StringComparison.Ordinal));
            return System.Text.RegularExpressions.Regex.Match(run, "<w:sz w:val=\"(\\d+)\"").Groups[1].Value;
        }
        Assert.Equal("28", SizeOf("Post-session Analysis"));
        Assert.Equal("24", SizeOf("Abstract"));
        Assert.Equal("24", SizeOf("Summary"));
        Assert.Equal("24", SizeOf("Key points"));
        Assert.True(xml.IndexOf(">Post-session Analysis<", StringComparison.Ordinal) < xml.IndexOf(">Abstract<", StringComparison.Ordinal));
        Assert.True(xml.IndexOf(">Key points<", StringComparison.Ordinal) < xml.IndexOf(">Question List<", StringComparison.Ordinal));
    }

    [Fact]
    public void Write_PutsTheAbstractAndKeyPointsBeforeTheKeyQuestions()
    {
        var summary = new TranscriptSummary("We worked out what 2+2 is.", "First we asked. Then we answered.", ["The answer is 4.", "No files were changed."], "Anthropic / test-model");

        var text = File.ReadAllText(ConversationTranscript.Write(SampleHistory(), "prompt", _dir, "abstract", summary: summary)).Replace("\r\n", "\n");

        Assert.Contains("## Post-session Analysis\n\n### Abstract\n\nWe worked out what 2+2 is.\n\n### Summary\n\nFirst we asked. Then we answered.\n\n### Key points\n\n- The answer is 4.\n- No files were changed.\n\n"
            + "_Abstract, summary and key points composed by Anthropic / test-model from the session loaded when this was composed._\n\n## Question List\n", text);
        Assert.DoesNotContain("Post-session Analysis", File.ReadAllText(ConversationTranscript.Write(SampleHistory(), "prompt", _dir, "plain2")));
    }

    [Fact]
    public void Summarizer_ParsesTheReply_AndSaysWhyWhenItCannot()
    {
        var (summary, _) = TranscriptSummarizer.Parse("ABSTRACT:\nA short talk.\n\nSUMMARY:\nLonger.\n\nKEY POINTS:\n- First.\n* Second.\nnot a point", "p / m");

        Assert.Equal("A short talk.", summary!.Abstract);
        Assert.Equal("Longer.", summary.Summary);
        Assert.Equal(["First.", "Second."], summary.KeyPoints);
        Assert.NotNull(TranscriptSummarizer.Parse("just chatter", "p / m").Error);
        Assert.NotNull(TranscriptSummarizer.Parse("ABSTRACT:\nx\nSUMMARY:\ny\nKEY POINTS:\n", "p / m").Error);
    }

    [Fact]
    public void Summarizer_SendsThePromptsAndRepliesWhole_NotTheGoAheadsOrToolNoise()
    {
        var text = TranscriptSummarizer.ConversationText(SampleHistory());

        Assert.Contains("Q1: what is 2+2?", text);
        Assert.Contains("A1: Let me think.", text);
        Assert.DoesNotContain("read_file", text);
    }

    private const string SummaryReply = "ABSTRACT:\nA short talk.\n\nSUMMARY:\nLonger.\n\nKEY POINTS:\n- First.";

    [Fact]
    public async Task Summarizer_PutsTheGuidanceAfterTheTranscript_OnlyWhenGiven()
    {
        var llm = new AgentSharp.Tests.Agent.FakeLlmClient()
            .Enqueue(new LlmResponse { Message = ChatMessage.AssistantText(SummaryReply), StopReason = "end_turn" })
            .Enqueue(new LlmResponse { Message = ChatMessage.AssistantText(SummaryReply), StopReason = "end_turn" });

        await TranscriptSummarizer.SummarizeAsync(llm, SampleHistory(), null);
        await TranscriptSummarizer.SummarizeAsync(llm, SampleHistory(), null, guidance: "for my manager, in 100 words");

        Assert.DoesNotContain("<guidance>", llm.Requests[0].Messages[0].GetText());
        var guided = llm.Requests[1].Messages[0].GetText();
        Assert.Contains("<guidance>\nfor my manager, in 100 words\n</guidance>", guided);
        Assert.True(guided.IndexOf("</transcript>") < guided.IndexOf("<guidance>"));
        Assert.Contains("use only what the transcript says", guided);
    }
}
