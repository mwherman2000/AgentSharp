using System.IO.Compression;
using System.Xml.Linq;
using AgentSharpLib.Agent;
using AgentSharpLib.Transcripts;

namespace AgentSharp.Tests.Ui;

public class ReferralGraphTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "agentsharp-graph-" + Guid.NewGuid().ToString("N"));

    public ReferralGraphTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static readonly string[] Records =
    [
        "Call: Andy Pando -> Donald J. Pando, Ray Pando, Jeff-Ray (RJ) Pando, Cody Pando (4 Pando Intellectuals, in parallel). Prompt: how do I beep?",
        "Handoff: Andy Pando -> Donald J. Pando (called to answer one prompt; control returns to andy by itself afterwards, so do not hand off or return). PI stack: Andy Pando > Donald J. Pando (current)",
        "Handoff: Andy Pando -> Ray Pando (called to answer one prompt; control returns to andy by itself afterwards, so do not hand off or return). PI stack: Andy Pando > Ray Pando (current)",
        "Handoff: Andy Pando -> Jeff-Ray (RJ) Pando (called to answer one prompt; control returns to andy by itself afterwards, so do not hand off or return). PI stack: Andy Pando > Jeff-Ray (RJ) Pando (current)",
        "Handoff: Andy Pando -> Cody Pando (called to answer one prompt; control returns to andy by itself afterwards, so do not hand off or return). PI stack: Andy Pando > Cody Pando (current)",
        "Referral: Donald J. Pando -> Cody Pando (redirect): technical",
        "Handoff: Donald J. Pando -> Cody Pando (called to answer one prompt, delegated by Donald J. Pando; control returns to donald by itself afterwards, so do not hand off or return). PI stack: Andy Pando > Donald J. Pando > Cody Pando (current)",
        "Referral: Ray Pando -> Cody Pando (redirect): technical",
        "Referral: Jeff-Ray (RJ) Pando -> no one (pass): nothing here",
        "Referral: Jeff-Ray (RJ) Pando -> no one (pass): still nothing",
        "Referral: Cody Pando -> Andy Pando (the caller) (deferral): back to you",
    ];

    private static ConversationHistory HistoryOf(IEnumerable<string> records)
    {
        var history = new ConversationHistory();
        history.AddUserMessage("/call donald ray rj cody how do I beep?");
        foreach (var record in records) history.AddHandoffRecord(record);
        history.AddUserMessage("thanks");
        return history;
    }

    [Fact]
    public void Build_ReadsCallsAndReferralsFromTheRecords()
    {
        var graph = ReferralGraph.Build(Records)!;

        Assert.Equal(["Andy Pando", "Donald J. Pando", "Ray Pando", "Jeff-Ray (RJ) Pando", "Cody Pando"], graph.Nodes.Select(n => n.Name));
        Assert.Equal(0, graph.Nodes.Single(n => n.Name == "Andy Pando").Column);
        Assert.Equal(1, graph.Nodes.Single(n => n.Name == "Ray Pando").Column);
        Assert.Equal(2, graph.Nodes.Single(n => n.Name == "Cody Pando").Column);            // called, and referred to: it stands with the referred-to
        Assert.Equal(4, graph.Edges.Count(e => e.Kind == "call"));
        Assert.Contains(graph.Edges, e => e is { From: "Donald J. Pando", To: "Cody Pando", Kind: "redirect", Made: true });    // a conversation was held
        Assert.Contains(graph.Edges, e => e is { From: "Ray Pando", To: "Cody Pando", Kind: "redirect", Made: true });
        Assert.Contains(graph.Edges, e => e is { From: "Cody Pando", To: "Andy Pando", Kind: "deferral" });                     // to the caller, named as the caller
        Assert.Equal([("Jeff-Ray (RJ) Pando", "pass", 2)], graph.ToNoOne);
        // How many times each was activated: once for a direct call, and Cody once more for the delegated conversation. The caller shows its calls made.
        Assert.Equal(["Andy Pando (1 call)", "Donald J. Pando (1)", "Ray Pando (1)", "Jeff-Ray (RJ) Pando (1)", "Cody Pando (2)"], graph.Nodes.Select(n => n.Label));
        Assert.Contains("5 personas", graph.Describe());
    }

    [Fact]
    public void Build_AddsTempAgents_AndMarksWhoProducedFiles()
    {
        var graph = ReferralGraph.Build(
        [
            .. Records,
            "Sub-agent: Ray Pando -> fart-sound-coder #29f56a6b (artifacts) [tcl]",
            "Sub-agent: Cody Pando -> reader #0000abcd",
            "Artifacts: Donald J. Pando [py]",
            "Artifacts: Jeff-Ray (RJ) Pando",
        ])!;

        Assert.Equal(["Andy Pando (1 call)", "Donald J. Pando (1)*py", "Ray Pando (1)*tcl", "Jeff-Ray (RJ) Pando (1)*", "Cody Pando (2)",
            "fart-sound-coder #29f56a6b*tcl", "reader #0000abcd"], graph.Nodes.Select(n => n.Label));
        Assert.Contains(graph.Edges, e => e is { From: "Ray Pando", To: "fart-sound-coder #29f56a6b", Kind: "agent", Made: true });
        Assert.Contains("5 personas", graph.Describe());
        Assert.Contains("2 temp agents", graph.Describe());
        Assert.NotNull(graph.Render().Png);
    }

    [Fact]
    public void Build_DrawsTempAgentsRunOutsideAnyCall()
    {
        var graph = ReferralGraph.Build(["Sub-agent: Andy Pando -> coder #12345678 (artifacts)"])!;

        Assert.Equal(["Andy Pando*", "coder #12345678*"], graph.Nodes.Select(n => n.Label));
        Assert.NotNull(graph.Render().Png);
    }

    [Fact]
    public void Build_IsNullWithoutACall_AndAReferralNeverReachedIsNotMarkedMade()
    {
        Assert.Null(ReferralGraph.Build(["Handoff: Andy Pando -> Ray Pando. PI stack: Andy > Ray (current)"]));
        var graph = ReferralGraph.Build(Records.Where(r => r.StartsWith("Call:") || r.StartsWith("Referral: Donald")))!;
        Assert.False(graph.Edges.Single(e => e.Kind == "redirect").Made);
    }

    [Fact]
    public void ASaveTakenMidCall_SaysItsCountsAreNotFinal_AndAFinishedCallDoesNot()
    {
        var unfinished = ReferralGraph.Build(Records)!;        // a Call: with no "Call complete:"
        Assert.Equal(1, unfinished.UnfinishedCalls);
        Assert.Contains("1 call was not finished", unfinished.Render().Note);

        var finished = ReferralGraph.Build([.. Records, "Call complete: /call donald ray rj cody how do I beep?"])!;
        Assert.Equal(0, finished.UnfinishedCalls);
        Assert.Null(finished.Render().Note);
    }

    [Fact]
    public void TheTranscript_ShowsTheNotFinishedNote_NextToTheGraph()
    {
        var md = File.ReadAllText(ConversationTranscript.Write(HistoryOf(Records), "prompt", _dir, "mid.md", persona: "andy"));
        Assert.Contains("**1 call was not finished when this was saved", md);

        var done = File.ReadAllText(ConversationTranscript.Write(HistoryOf([.. Records, "Call complete: /call x"]), "prompt", _dir, "done.md", persona: "andy"));
        Assert.DoesNotContain("not finished when this was saved", done);
    }

    [Fact]
    public void Render_DrawsAPng()
    {
        var image = ReferralGraph.Build(Records)!.Render();

        Assert.Null(image.Error);
        Assert.NotNull(image.Png);
        Assert.Equal([0x89, 0x50, 0x4E, 0x47], image.Png!.Take(4));   // PNG signature
        Assert.True(image.Width > 400 && image.Height > 200);
    }

    [Fact]
    public void TheDocxTranscript_HasAReferralGraphSection_AfterTheQuestionList_WithThePictureEmbedded()
    {
        var path = ConversationTranscript.Write(HistoryOf(Records), "prompt", _dir, "g.docx", persona: "andy");

        using var archive = ZipFile.OpenRead(path);
        Assert.NotNull(archive.GetEntry("word/media/referral-graph.png"));
        var document = Read(archive, "word/document.xml");
        XDocument.Parse(document);                                             // well-formed
        XDocument.Parse(Read(archive, "word/_rels/document.xml.rels"));
        Assert.Contains("rIdGraph1", Read(archive, "word/_rels/document.xml.rels"));
        Assert.Contains("Extension=\"png\"", Read(archive, "[Content_Types].xml"));
        Assert.Contains("<a:blip r:embed=\"rIdGraph1\"/>", document);
        var headings = new[] { "Question List", "Referral Graph", "Conversation" }.Select(h => document.IndexOf(">" + h + "<", StringComparison.Ordinal)).ToList();
        Assert.True(headings[0] >= 0 && headings[0] < headings[1] && headings[1] < headings[2], string.Join(",", headings));
        Assert.True(document.IndexOf("<w:drawing>", StringComparison.Ordinal) > headings[1] && document.IndexOf("<w:drawing>", StringComparison.Ordinal) < headings[2]);
    }

    [Fact]
    public void TheMarkdownTranscript_LinksAPngWrittenBesideIt()
    {
        var path = ConversationTranscript.Write(HistoryOf(Records), "prompt", _dir, "g.md", persona: "andy");

        var text = File.ReadAllText(path).Replace("\r\n", "\n");
        Assert.Contains("## Referral Graph\n\n![Referral graph:", text);
        Assert.Contains("](g-referral-graph.png)", text);
        Assert.True(File.Exists(Path.Combine(_dir, "g-referral-graph.png")));
        Assert.True(text.IndexOf("## Question List", StringComparison.Ordinal) < text.IndexOf("## Referral Graph", StringComparison.Ordinal));
        Assert.True(text.IndexOf("## Referral Graph", StringComparison.Ordinal) < text.IndexOf("## Conversation", StringComparison.Ordinal));
    }

    [Fact]
    public void ATranscriptWithoutACall_HasNoReferralGraph_AndNoPicture()
    {
        var history = new ConversationHistory();
        history.AddUserMessage("hello");
        history.AddAssistantMessage([new AgentSharpLib.Llm.TextBlock { Text = "hi" }]);

        var docx = ConversationTranscript.Write(history, "prompt", _dir, "n.docx");
        var md = ConversationTranscript.Write(history, "prompt", _dir, "n.md");

        using (var archive = ZipFile.OpenRead(docx)) { Assert.Null(archive.GetEntry("word/media/referral-graph.png")); Assert.DoesNotContain("Referral Graph", Read(archive, "word/document.xml")); }
        Assert.DoesNotContain("Referral Graph", File.ReadAllText(md));
        Assert.False(File.Exists(Path.Combine(_dir, "n-referral-graph.png")));
    }

    private static string Read(ZipArchive archive, string name)
    {
        using var reader = new StreamReader(archive.GetEntry(name)!.Open());
        return reader.ReadToEnd();
    }
}
