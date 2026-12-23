using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using AgentSharpLib.Llm;
using Markdig;
using Markdig.Extensions.Tables;
using Markdig.Extensions.TaskLists;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace AgentSharpLib.Transcripts;

/// <summary>
/// A single piece of an assistant's turn in a /transcribe transcript: either a plain
/// reply segment or a recorded "think" tool call, tagged so both renderers below can
/// format thoughts (blockquoted/indented) differently from actual replies. A tool
/// segment (IsTool) carries a pre-formatted Markdown tool call or result.
/// </summary>
internal readonly record struct AnswerSegment(bool IsThought, string Text, bool IsTool = false);

/// <summary>
/// Renders a ReplHost /transcribe Q&amp;A transcript to either Markdown or a Word
/// (.docx) document -- ReplHost.WriteTranscript picks which based on the requested
/// file's extension. The docx path parses each piece of text with Markdig and walks
/// its AST into Open XML so headings, code blocks, lists, tables, links, and inline
/// emphasis all come out as real Word formatting rather than literal Markdown syntax.
/// </summary>
internal static class TranscriptWriter
{
    /// <summary>Tool call and tool result segments are set smaller than the reply text: 9pt, in half-points.</summary>
    private const int ToolTextSize = 18;

    /// <summary>A /status listing is set at 10pt, in half-points.</summary>
    private const int StatusTextSize = 20;

    private static readonly MarkdownPipeline MarkdownPipeline = new MarkdownPipelineBuilder()
        .UsePipeTables()
        .UseTaskLists()
        .UseAutoLinks()
        .UseEmphasisExtras()
        .Build();

    public static string BuildMarkdown(
        string title,
        string systemPromptIntro,
        DateTime generatedAt,
        IReadOnlyList<(string Question, List<AnswerSegment> Segments)> qaPairs,
        string sessionStats = "",
        IReadOnlyList<DateTimeOffset?>? askedAt = null,
        IReadOnlyList<PromptKind>? kinds = null,
        int firstNumber = 1,
        string? recalledMemory = null,
        int start = 0,
        TranscriptSummary? summary = null,
        ReferralGraphImage? graph = null,
        string? graphFileName = null)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"# {title}");
        sb.AppendLine();
        if (sessionStats.Length > 0)
        {
            sb.AppendLine($"**{sessionStats}**");
            sb.AppendLine();
        }
        if (systemPromptIntro.Length > 0)
        {
            foreach (var line in systemPromptIntro.Split('\n'))
                sb.AppendLine($"> {line}");
            sb.AppendLine();
        }
        sb.AppendLine($"_Transcript generated {LocalTime.Format(generatedAt, LocalTime.Minutes)}_");
        sb.AppendLine();
        if (recalledMemory is not null)
        {
            sb.AppendLine("**Memories recalled:**");
            sb.AppendLine();
            foreach (var line in recalledMemory.Split('\n'))
                sb.AppendLine($"> {line}");
            sb.AppendLine();
        }
        if (summary is not null)
        {
            sb.AppendLine("## Post-session Analysis");
            sb.AppendLine();
            sb.AppendLine("### Abstract");
            sb.AppendLine();
            sb.AppendLine(summary.Abstract);
            sb.AppendLine();
            sb.AppendLine("### Summary");
            sb.AppendLine();
            sb.AppendLine(summary.Summary);
            sb.AppendLine();
            sb.AppendLine("### Key points");
            sb.AppendLine();
            foreach (var point in summary.KeyPoints)
                sb.AppendLine($"- {point}");
            sb.AppendLine();
            sb.AppendLine($"_Abstract, summary and key points composed by {summary.Source} from the session loaded when this was composed._");
            sb.AppendLine();
        }
        if (KeyQuestions(qaPairs, kinds, firstNumber, start) is { Length: > 0 } keyQuestions)
        {
            sb.AppendLine("## Question List");
            sb.AppendLine();
            sb.AppendLine(keyQuestions);
            sb.AppendLine();
        }
        if (graph is not null)
        {
            sb.AppendLine("## Referral Graph");
            sb.AppendLine();
            if (graph.Png is not null && graphFileName is not null)
            {
                sb.AppendLine($"![{graph.Alt}]({graphFileName.Replace(" ", "%20")})");
                sb.AppendLine();
                if (graph.Note is not null) { sb.AppendLine($"**{graph.Note}**"); sb.AppendLine(); }
                sb.AppendLine("_Grey: a call. Coloured: a referral (a persona saying the prompt is not its own and who it belongs with); solid when that conversation was held, dashed when it was not. A word beside a persona: a referral that named no one._");
            }
            else
                sb.AppendLine($"_The referral graph could not be drawn{(graph.Error is null ? "" : $": {graph.Error}")}._");
            sb.AppendLine();
        }
        if (start < qaPairs.Count)
        {
            // The page break is HTML, which Markdown viewers and converters (pandoc) honour; a plain viewer ignores it.
            sb.AppendLine("<div style=\"page-break-before: always\"></div>");
            sb.AppendLine();
            sb.AppendLine("## Conversation");
            sb.AppendLine();
        }

        // A called conversation is set in as a block quote, one level more for each step of delegation (the .docx indents half an inch a step).
        var calledMarkdown = CalledEntries(qaPairs, kinds, start);
        for (int i = start; i < qaPairs.Count; i++)
        {
            var (question, segments) = qaPairs[i];
            var entry = new StringBuilder();
            entry.AppendLine($"## {PromptLabel(kinds, i, firstNumber)}");
            entry.AppendLine();
            if (FormatAskedAt(askedAt, i) is { } asked)
            {
                entry.AppendLine($"_{asked}_");
                entry.AppendLine();
            }
            entry.AppendLine(question);
            entry.AppendLine();
            if (!IsError(kinds, i) && !IsUnansweredCommand(question, segments))
            {
                entry.AppendLine($"## A{PromptNumber(kinds, i, firstNumber)}");
                entry.AppendLine();
                entry.AppendLine(segments.Count > 0
                    ? string.Join("\n\n", segments.Select(FormatSegmentMarkdown))
                    : "_(no response)_");
                entry.AppendLine();
            }
            sb.Append(calledMarkdown[i] > 0 ? QuoteLines(entry.ToString(), calledMarkdown[i]) : entry.ToString());
        }
        return sb.ToString();
    }

    /// <summary>Words that, on their own, only tell the assistant to carry on or answer it in passing.</summary>
    private static readonly HashSet<string> GoAheadWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "a", "again", "ahead", "and", "approve", "approved", "b", "c", "continue", "cush", "d", "do", "done", "go", "good",
        "great", "it", "keep", "going", "more", "n", "next", "no", "nope", "now", "ok", "okay", "on", "perfect", "please",
        "proceed", "resume", "retry", "stop", "sure", "thank", "thanks", "that", "try", "y", "yeah", "yep", "yes", "you",
    };

    /// <summary>
    /// A Markdown list of the prompts the user typed, from <paramref name="start"/> on, leaving out go-aheads such as
    /// "go", "continue" and "yes"; empty if none are left. A long prompt is listed by its whole first paragraph, with
    /// an ellipsis to say there is more under its own heading.
    /// </summary>
    private static string KeyQuestions(
        IReadOnlyList<(string Question, List<AnswerSegment> Segments)> qaPairs, IReadOnlyList<PromptKind>? kinds, int firstNumber, int start)
    {
        var lines = new List<string>();
        for (var i = start; i < qaPairs.Count; i++)
        {
            if (kinds is not null && i < kinds.Count && kinds[i] != PromptKind.Std) continue;

            // Without the "ray> " that says which persona it was typed to.
            var text = Regex.Replace(qaPairs[i].Question.Replace("\r\n", "\n"), @"^[\w-]+> ", "").Trim();
            var words = Regex.Matches(text, @"[\p{L}\p{N}]+").Select(m => m.Value).ToArray();
            if (words.All(w => GoAheadWords.Contains(w) || w.All(char.IsDigit))) continue;

            var paragraphs = Regex.Split(text, @"\n\s*\n");
            var first = Regex.Replace(paragraphs[0], @"\s*\n\s*", " ");
            lines.Add($"- **{PromptLabel(kinds, i, firstNumber)}** {first}{(paragraphs.Length > 1 ? " \u2026" : "")}");
        }
        return string.Join("\n", lines);
    }

    /// <summary>The index of the entry a transcript that begins at <paramref name="label"/> starts with, or -1 if there is
    /// none. A prompt label (Q, S, C, I) matches by number alone, since those share one sequence; E, M, H and T name
    /// a record, which has to match exactly.</summary>
    internal static int IndexOfLabel(IReadOnlyList<PromptKind> kinds, string label, int firstNumber)
    {
        var number = int.Parse(label.AsSpan(1));
        var isRecord = "EMHT".Contains(label[0]);
        for (var i = 0; i < kinds.Count; i++)
        {
            if (isRecord ? PromptLabel(kinds, i, firstNumber) == label : !IsError(kinds, i) && PromptNumber(kinds, i, firstNumber) == number)
                return i;
        }
        return -1;
    }

    /// <summary>"Q21" for a prompt the user typed, "S21" for a loop-generated one, "C21" for a /save or /load checkpoint, "I21" for a prompt the model queued with the handoff tool.</summary>
    private static string PromptLabel(IReadOnlyList<PromptKind>? kinds, int index, int firstNumber) =>
        (kinds is not null && index < kinds.Count ? kinds[index].ToLabel() : 'Q') + PromptNumber(kinds, index, firstNumber).ToString();

    private static bool IsStatus(IReadOnlyList<PromptKind>? kinds, int index) =>
        kinds is not null && index < kinds.Count && kinds[index] == PromptKind.Sts;

    /// <summary>
    /// A typed command the session recorded as the caller's prompt (/call, /handoff, /return, /compact): what answers it is the records and turns
    /// after it, not a reply of its own, so it gets no answer heading and no "(no response)".
    /// </summary>
    private static bool IsUnansweredCommand(string question, IReadOnlyList<AnswerSegment> segments) =>
        segments.Count == 0 && System.Text.RegularExpressions.Regex.IsMatch(question, @"^\S+> /(call|handoff|return|compact)\b");

    private static bool IsError(IReadOnlyList<PromptKind>? kinds, int index) =>
        kinds is not null && index < kinds.Count && (kinds[index] == PromptKind.Err || kinds[index].IsLocalRecord());

    /// <summary>The prompt number of an entry. An error, compaction, handoff or status entry (E21, M21, H21, T21) shares the number of the prompt whose turn it ended.</summary>
    private static int PromptNumber(IReadOnlyList<PromptKind>? kinds, int index, int firstNumber)
    {
        var number = 0;
        for (var i = 0; i <= index; i++)
            if (!IsError(kinds, i)) number++;
        return firstNumber - 1 + Math.Max(number, 1);
    }

    /// <summary>The local-time stamp shown under a question's heading, or null if it has none.</summary>
    private static string? FormatAskedAt(IReadOnlyList<DateTimeOffset?>? askedAt, int index) =>
        askedAt is not null && index < askedAt.Count && askedAt[index] is { } t
            ? LocalTime.Format(t, LocalTime.Seconds)
            : null;

    private static string FormatSegmentMarkdown(AnswerSegment segment)
    {
        if (!segment.IsThought) return segment.Text;

        var lines = new[] { "***Thinking...***" }.Concat(segment.Text.Split('\n'));
        return string.Join("\n", lines.Select(line => $"> {line}"));
    }

    public static byte[] BuildDocx(
        string title,
        string systemPromptIntro,
        DateTime generatedAt,
        IReadOnlyList<(string Question, List<AnswerSegment> Segments)> qaPairs,
        string sessionStats = "",
        IReadOnlyList<DateTimeOffset?>? askedAt = null,
        IReadOnlyList<PromptKind>? kinds = null,
        int firstNumber = 1,
        string? recalledMemory = null,
        int start = 0,
        TranscriptSummary? summary = null,
        ReferralGraphImage? graph = null)
    {
        var body = new StringBuilder();
        var hyperlinks = new List<(string Id, string Target)>();

        body.Append(HeadingParagraph(title, sizeHalfPoints: 44));
        if (sessionStats.Length > 0)
            body.Append(SimpleParagraph(sessionStats, default(RunState) with { Bold = true }));
        if (systemPromptIntro.Length > 0)
            body.Append(SimpleParagraph(systemPromptIntro, default(RunState) with { Italic = true }, quoteDepth: 1));
        body.Append(SimpleParagraph($"Transcript generated {LocalTime.Format(generatedAt, LocalTime.Minutes)}", default(RunState) with { Italic = true }));
        if (recalledMemory is not null)
        {
            body.Append(SimpleParagraph("Memories recalled:", default(RunState) with { Bold = true }));
            AppendMarkdown(body, recalledMemory, hyperlinks, quoteDepth: 1, size: ToolTextSize);
        }
        if (summary is not null)
        {
            body.Append(HeadingParagraph("Post-session Analysis", sizeHalfPoints: 28));
            body.Append(HeadingParagraph("Abstract", sizeHalfPoints: SubheadingSize));
            AppendMarkdown(body, summary.Abstract, hyperlinks, quoteDepth: 0);
            body.Append(HeadingParagraph("Summary", sizeHalfPoints: SubheadingSize));
            AppendMarkdown(body, summary.Summary, hyperlinks, quoteDepth: 0);
            body.Append(HeadingParagraph("Key points", sizeHalfPoints: SubheadingSize));
            AppendMarkdown(body, string.Join("\n", summary.KeyPoints.Select(p => $"- {p}")), hyperlinks, quoteDepth: 0);
            body.Append(SimpleParagraph($"Abstract, summary and key points composed by {summary.Source} from the session loaded when this was composed.", default(RunState) with { Italic = true }));
        }
        if (KeyQuestions(qaPairs, kinds, firstNumber, start) is { Length: > 0 } keyQuestions)
        {
            body.Append(HeadingParagraph("Question List", sizeHalfPoints: 28));
            AppendMarkdown(body, keyQuestions, hyperlinks, quoteDepth: 0);
        }
        if (graph is not null)
        {
            body.Append(HeadingParagraph("Referral Graph", sizeHalfPoints: 28));
            if (graph.Png is not null)
            {
                if (graph.Note is not null) body.Append(SimpleParagraph(graph.Note, default(RunState) with { Bold = true }));
                body.Append(PictureParagraph(graph));
                body.Append(SimpleParagraph("Grey: a call. Coloured: a referral (a persona saying the prompt is not its own and who it belongs with); solid when that conversation was held, dashed when it was not. A word beside a persona: a referral that named no one.", default(RunState) with { Italic = true, Size = ToolTextSize }));
            }
            else
                body.Append(SimpleParagraph($"The referral graph could not be drawn{(graph.Error is null ? "" : $": {graph.Error}")}.", default(RunState) with { Italic = true }));
        }
        if (start < qaPairs.Count)
            body.Append(HeadingParagraph("Conversation", sizeHalfPoints: 28, pageBreakBefore: true));

        // A /call or call-tool conversation, from the handoff record that sends the prompt to a persona to the record that brings control back, is
        // indented half an inch from the left margin, so each called persona's exchange reads as set apart from the caller's own conversation.
        var calledEntries = CalledEntries(qaPairs, kinds, start);
        for (int i = start; i < qaPairs.Count; i++)
        {
            var entry = new StringBuilder();
            AppendEntry(entry, i);
            var text = entry.ToString();
            for (var step = 0; step < calledEntries[i]; step++) text = IndentHalfInch(text);   // a delegated conversation goes one step further in than the one that started it
            body.Append(text);
        }

        void AppendEntry(StringBuilder entry, int i)
        {
            var (question, segments) = qaPairs[i];
            entry.Append(HeadingParagraph(PromptLabel(kinds, i, firstNumber), sizeHalfPoints: 28));
            if (FormatAskedAt(askedAt, i) is { } asked)
                entry.Append(SimpleParagraph(asked, default(RunState) with { Italic = true }));
            AppendMarkdown(entry, question, hyperlinks, quoteDepth: 0, size: IsStatus(kinds, i) ? StatusTextSize : null);
            if (IsError(kinds, i) || IsUnansweredCommand(question, segments)) return;
            entry.Append(HeadingParagraph($"A{PromptNumber(kinds, i, firstNumber)}", sizeHalfPoints: 28));

            if (segments.Count == 0)
            {
                entry.Append(SimpleParagraph("(no response)", default(RunState) with { Italic = true }));
                return;
            }

            foreach (var segment in segments)
            {
                if (segment.IsThought)
                {
                    entry.Append(SimpleParagraph("Thinking...", default(RunState) with { Bold = true, Italic = true }, quoteDepth: 1));
                    AppendMarkdown(entry, segment.Text, hyperlinks, quoteDepth: 1, forceItalic: true);
                }
                else if (segment.IsTool)
                {
                    AppendMarkdown(entry, segment.Text, hyperlinks, quoteDepth: 0, size: ToolTextSize);
                }
                else
                {
                    AppendMarkdown(entry, segment.Text, hyperlinks, quoteDepth: 0);
                }
            }
        }

        var relationshipsXml = string.Concat(hyperlinks.Select(r =>
            $"<Relationship Id=\"{r.Id}\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/hyperlink\" Target=\"{EscapeAttribute(r.Target)}\" TargetMode=\"External\"/>"));
        var documentRelsXml =
            "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
            "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
            relationshipsXml +
            "<Relationship Id=\"rIdFooter1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/footer\" Target=\"footer1.xml\"/>" +
            (graph?.Png is null ? "" : "<Relationship Id=\"rIdGraph1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/image\" Target=\"media/referral-graph.png\"/>") +
            "</Relationships>";

        var documentXml =
            "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
            "<w:document xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\" " +
            "xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\" " +
            "xmlns:wp=\"http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing\" " +
            "xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\" " +
            "xmlns:pic=\"http://schemas.openxmlformats.org/drawingml/2006/picture\">" +
            "<w:body>" + body + "<w:sectPr><w:footerReference w:type=\"default\" r:id=\"rIdFooter1\"/></w:sectPr></w:body></w:document>";

        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            WriteEntry(archive, "[Content_Types].xml", ContentTypesXml);
            WriteEntry(archive, "_rels/.rels", PackageRelsXml);
            WriteEntry(archive, "word/document.xml", documentXml);
            WriteEntry(archive, "word/_rels/document.xml.rels", documentRelsXml);
            WriteEntry(archive, "word/footer1.xml", FooterXml);
            if (graph?.Png is not null)
            {
                var media = archive.CreateEntry("word/media/referral-graph.png", CompressionLevel.NoCompression);   // a PNG is compressed already
                using var mediaStream = media.Open();
                mediaStream.Write(graph.Png);
            }
        }
        return stream.ToArray();
    }

    /// <summary>A paragraph holding <paramref name="graph"/> as an inline picture, as wide as the page allows (6.5 in) and no taller than 8.5 in, its pixels taken as 2 per point.</summary>
    private static string PictureParagraph(ReferralGraphImage graph)
    {
        const double emuPerInch = 914400, pointsPerInch = 72, pixelsPerPoint = 2;
        var width = graph.Width / pixelsPerPoint / pointsPerInch;
        var height = graph.Height / pixelsPerPoint / pointsPerInch;
        var fit = Math.Min(1.0, Math.Min(6.5 / width, 8.5 / height));
        var cx = (long)(width * fit * emuPerInch);
        var cy = (long)(height * fit * emuPerInch);
        var alt = EscapeAttribute(graph.Alt);
        return "<w:p><w:r><w:drawing><wp:inline distT=\"0\" distB=\"0\" distL=\"0\" distR=\"0\">" +
               $"<wp:extent cx=\"{cx}\" cy=\"{cy}\"/><wp:docPr id=\"1\" name=\"Referral graph\" descr=\"{alt}\"/>" +
               "<a:graphic><a:graphicData uri=\"http://schemas.openxmlformats.org/drawingml/2006/picture\"><pic:pic>" +
               "<pic:nvPicPr><pic:cNvPr id=\"0\" name=\"referral-graph.png\"/><pic:cNvPicPr/></pic:nvPicPr>" +
               "<pic:blipFill><a:blip r:embed=\"rIdGraph1\"/><a:stretch><a:fillRect/></a:stretch></pic:blipFill>" +
               $"<pic:spPr><a:xfrm><a:off x=\"0\" y=\"0\"/><a:ext cx=\"{cx}\" cy=\"{cy}\"/></a:xfrm><a:prstGeom prst=\"rect\"><a:avLst/></a:prstGeom></pic:spPr>" +
               "</pic:pic></a:graphicData></a:graphic></wp:inline></w:drawing></w:r></w:p>";
    }

    /// <summary>Which entries belong to a /call or call-tool conversation: from a handoff record that says the persona was "called to answer one
    /// prompt" to the return record that says it "answered the call" (or to the end, if the call never finished). Those two records, and any other
    /// handoff or return record between them, are not part of it: they stay at the left margin.</summary>
    internal static int[] CalledEntries(IReadOnlyList<(string Question, List<AnswerSegment> Segments)> qaPairs, IReadOnlyList<PromptKind>? kinds, int start)
    {
        // How many steps in each entry goes: 0 at the margin, 1 inside a called conversation, 2 inside one it started by delegating, and so on.
        var called = new int[qaPairs.Count];
        var level = 0;
        for (var i = start; i < qaPairs.Count; i++)
        {
            var isRecord = kinds is not null && i < kinds.Count && kinds[i] == PromptKind.Hnd;
            if (isRecord && qaPairs[i].Question.Contains("called to answer one prompt", StringComparison.Ordinal)) level++;
            called[i] = isRecord ? 0 : level;   // the handoff and return records themselves stay at the margin
            if (isRecord && qaPairs[i].Question.Contains("answered the call", StringComparison.Ordinal) && level > 0) level--;
        }
        return called;
    }

    /// <summary>Every line of <paramref name="text"/> inside <paramref name="levels"/> levels of block quote ("> " each; a blank line keeps the quote going).</summary>
    internal static string QuoteLines(string text, int levels)
    {
        var prefix = string.Concat(Enumerable.Repeat(">", levels));
        var lines = text.Replace("\r\n", "\n").Split('\n');
        var last = lines.Length > 0 && lines[^1].Length == 0 ? lines.Length - 1 : lines.Length;   // the text ends with a newline: no quoted line after it
        return string.Concat(lines.Take(last).Select(l => (l.Length == 0 ? prefix : $"{prefix} {l}") + Environment.NewLine));
    }

    private const int HalfInch = 720;   // twips

    /// <summary>The size of a subheading in the docx (12 pt), a step under the 14 pt headings.</summary>
    private const int SubheadingSize = 24;

    /// <summary>The paragraphs and tables in <paramref name="xml"/> moved half an inch to the right. A paragraph that already has an indent gets
    /// that much more; a table is indented as a whole, and the paragraphs in its cells are left alone.</summary>
    internal static string IndentHalfInch(string xml)
    {
        var parts = System.Text.RegularExpressions.Regex.Split(xml, @"(<w:tbl>.*?</w:tbl>)", System.Text.RegularExpressions.RegexOptions.Singleline);
        for (var n = 0; n < parts.Length; n++)
        {
            if (parts[n].StartsWith("<w:tbl>", StringComparison.Ordinal))
            {
                parts[n] = parts[n].Replace("<w:tblW w:w=\"0\" w:type=\"auto\"/>", $"<w:tblW w:w=\"0\" w:type=\"auto\"/><w:tblInd w:w=\"{HalfInch}\" w:type=\"dxa\"/>");
                continue;
            }
            // A paragraph with an indent already: add to it. One with other properties: put the indent in. One with none: give it some.
            parts[n] = System.Text.RegularExpressions.Regex.Replace(parts[n], @"<w:p><w:pPr>(?:<w:ind w:left=""(\d+)""|(?!<w:ind))|<w:p>(?!<w:pPr>)", m =>
            {
                if (m.Value == "<w:p>") return $"<w:p><w:pPr><w:ind w:left=\"{HalfInch}\"/></w:pPr>";
                return m.Groups[1].Success
                    ? $"<w:p><w:pPr><w:ind w:left=\"{int.Parse(m.Groups[1].Value) + HalfInch}\""
                    : $"<w:p><w:pPr><w:ind w:left=\"{HalfInch}\"/>";
            });
        }
        return string.Concat(parts);
    }

    /// <summary>
    /// Parses <paramref name="markdown"/> with Markdig and renders its block tree
    /// straight into the docx body. <paramref name="quoteDepth"/> is the *base*
    /// indent level (1 for a "think" segment, which reads as one blockquote level
    /// deep even before any Markdown blockquote inside it adds more); QuoteBlock
    /// nesting inside the text adds further levels on top of that.
    /// </summary>
    private static void AppendMarkdown(StringBuilder body, string markdown, List<(string Id, string Target)> hyperlinks, int quoteDepth, bool forceItalic = false, int? size = null)
    {
        var document = Markdown.Parse(markdown, MarkdownPipeline);
        var baseState = (forceItalic ? default(RunState) with { Italic = true } : default(RunState)) with { Size = size };
        RenderBlocks(document, body, hyperlinks, quoteDepth, baseState);
    }

    private static void RenderBlocks(ContainerBlock container, StringBuilder body, List<(string Id, string Target)> hyperlinks, int quoteDepth, RunState baseState)
    {
        // Blockquote nesting (and a "think" segment's own base indent) makes every
        // run underneath italic, in addition to whatever emphasis Markdig applies --
        // matching the "> ***Thinking...***" convention used in the Markdown output.
        var textState = baseState with { Italic = baseState.Italic || quoteDepth > 0 };

        foreach (var block in container)
        {
            switch (block)
            {
                case HeadingBlock heading:
                    body.Append(OpenParagraph(quoteDepth));
                    RenderInline(heading.Inline, textState with { Bold = true, Size = HeadingSize(heading.Level) }, body, hyperlinks);
                    body.Append("</w:p>");
                    break;

                case FencedCodeBlock { Info.Length: > 0 } fenced:
                    body.Append(SimpleParagraph(fenced.Info, default(RunState) with { Mono = true, Size = 16 }, quoteDepth));
                    AppendCodeBlock(body, fenced, quoteDepth, baseState.Size);
                    break;

                case CodeBlock codeBlock:
                    AppendCodeBlock(body, codeBlock, quoteDepth, baseState.Size);
                    break;

                case QuoteBlock quote:
                    RenderBlocks(quote, body, hyperlinks, quoteDepth + 1, baseState);
                    break;

                case ListBlock list:
                    AppendList(body, list, hyperlinks, listDepth: 0, textState);
                    break;

                case Table table:
                    AppendTable(body, table, hyperlinks, textState);
                    break;

                case ThematicBreakBlock:
                    body.Append("<w:p><w:pPr><w:pBdr><w:bottom w:val=\"single\" w:sz=\"6\" w:space=\"1\" w:color=\"999999\"/></w:pBdr></w:pPr></w:p>");
                    break;

                case ParagraphBlock para:
                    body.Append(OpenParagraph(quoteDepth));
                    RenderInline(para.Inline, textState, body, hyperlinks);
                    body.Append("</w:p>");
                    break;

                case ContainerBlock nested:
                    RenderBlocks(nested, body, hyperlinks, quoteDepth, baseState);
                    break;

                case LeafBlock leaf when leaf.Lines.Lines is { } lines:
                    // Catch-all for leaf block types we don't special-case (e.g. raw
                    // HTML) -- render the raw text rather than silently dropping it.
                    var raw = string.Join("\n", lines.Where(l => l.Slice.Text != null).Select(l => l.Slice.ToString()));
                    if (raw.Length > 0)
                        body.Append(SimpleParagraph(raw, textState, quoteDepth));
                    break;
            }
        }
    }

    private static void AppendList(StringBuilder body, ListBlock list, List<(string Id, string Target)> hyperlinks, int listDepth, RunState state)
    {
        var index = list.IsOrdered && int.TryParse(list.OrderedStart, out var start) ? start : 1;
        var indentLeft = 360 + 360 * listDepth;

        foreach (var itemBlock in list)
        {
            if (itemBlock is not ListItemBlock item) continue;
            var marker = list.IsOrdered ? $"{index}. " : "• ";
            index++;

            var isFirstParagraph = true;
            foreach (var child in item)
            {
                switch (child)
                {
                    case ParagraphBlock p:
                        body.Append($"<w:p><w:pPr><w:ind w:left=\"{indentLeft}\" w:hanging=\"360\"/></w:pPr>");
                        var inline = p.Inline?.FirstChild;
                        if (isFirstParagraph)
                        {
                            if (inline is TaskList task)
                            {
                                AppendRun(body, task.Checked ? "☑ " : "☐ ", state);
                                inline = task.NextSibling;
                            }
                            else
                            {
                                AppendRun(body, marker, state);
                            }
                        }
                        RenderInline(inline, state, body, hyperlinks);
                        body.Append("</w:p>");
                        isFirstParagraph = false;
                        break;

                    case ListBlock nestedList:
                        AppendList(body, nestedList, hyperlinks, listDepth + 1, state);
                        break;

                    case ContainerBlock other:
                        RenderBlocks(other, body, hyperlinks, quoteDepth: 0, state);
                        break;
                }
            }
        }
    }

    private static void AppendTable(StringBuilder body, Table table, List<(string Id, string Target)> hyperlinks, RunState state)
    {
        body.Append(
            "<w:tbl><w:tblPr><w:tblW w:w=\"0\" w:type=\"auto\"/><w:tblBorders>" +
            "<w:top w:val=\"single\" w:sz=\"8\" w:color=\"999999\"/>" +
            "<w:left w:val=\"single\" w:sz=\"8\" w:color=\"999999\"/>" +
            "<w:bottom w:val=\"single\" w:sz=\"8\" w:color=\"999999\"/>" +
            "<w:right w:val=\"single\" w:sz=\"8\" w:color=\"999999\"/>" +
            "<w:insideH w:val=\"single\" w:sz=\"4\" w:color=\"CCCCCC\"/>" +
            "<w:insideV w:val=\"single\" w:sz=\"4\" w:color=\"CCCCCC\"/>" +
            "</w:tblBorders>" +
            // Default cell padding -- without this Word packs cell text right up
            // against the borders, which is what made the tables feel cramped.
            "<w:tblCellMar>" +
            "<w:top w:w=\"80\" w:type=\"dxa\"/>" +
            "<w:left w:w=\"150\" w:type=\"dxa\"/>" +
            "<w:bottom w:w=\"80\" w:type=\"dxa\"/>" +
            "<w:right w:w=\"150\" w:type=\"dxa\"/>" +
            "</w:tblCellMar>" +
            "</w:tblPr>");

        foreach (var rowBlock in table)
        {
            if (rowBlock is not TableRow row) continue;
            // tblHeader repeats the header row on every page if the table spans a
            // page break; harmless (and ignored) for a header-less or single-page table.
            body.Append(row.IsHeader ? "<w:tr><w:trPr><w:tblHeader/></w:trPr>" : "<w:tr>");
            foreach (var cellBlock in row)
            {
                if (cellBlock is not TableCell cell) continue;
                body.Append("<w:tc><w:tcPr><w:tcW w:w=\"0\" w:type=\"auto\"/><w:vAlign w:val=\"center\"/>");
                if (row.IsHeader)
                    body.Append("<w:shd w:val=\"clear\" w:color=\"auto\" w:fill=\"F2F2F2\"/>");
                body.Append("</w:tcPr>");
                var wroteParagraph = false;
                foreach (var content in cell)
                {
                    if (content is not ParagraphBlock p) continue;
                    body.Append("<w:p>");
                    RenderInline(p.Inline, row.IsHeader ? state with { Bold = true } : state, body, hyperlinks);
                    body.Append("</w:p>");
                    wroteParagraph = true;
                }
                if (!wroteParagraph) body.Append("<w:p/>");
                body.Append("</w:tc>");
            }
            body.Append("</w:tr>");
        }
        // A table can't be the last thing before </w:body><w:sectPr/> in a valid
        // package, and a trailing paragraph is good spacing either way.
        body.Append("</w:tbl><w:p/>");
    }

    private static void AppendCodeBlock(StringBuilder body, CodeBlock block, int quoteDepth, int? size = null)
    {
        var lines = block.Lines.Lines?.Where(l => l.Slice.Text != null).Select(l => l.Slice.ToString()).ToArray()
            ?? Array.Empty<string>();
        var indentLeft = 200 + 720 * quoteDepth;

        body.Append(
            $"<w:p><w:pPr><w:ind w:left=\"{indentLeft}\" w:right=\"200\"/>" +
            "<w:spacing w:before=\"120\" w:after=\"120\"/>" +
            "<w:shd w:val=\"clear\" w:color=\"auto\" w:fill=\"F2F2F2\"/>" +
            "<w:pBdr>" +
            "<w:top w:val=\"single\" w:sz=\"4\" w:space=\"4\" w:color=\"CCCCCC\"/>" +
            "<w:left w:val=\"single\" w:sz=\"4\" w:space=\"4\" w:color=\"CCCCCC\"/>" +
            "<w:bottom w:val=\"single\" w:sz=\"4\" w:space=\"4\" w:color=\"CCCCCC\"/>" +
            "<w:right w:val=\"single\" w:sz=\"4\" w:space=\"4\" w:color=\"CCCCCC\"/>" +
            "</w:pBdr></w:pPr>");

        for (int i = 0; i < lines.Length; i++)
        {
            if (i > 0) body.Append("<w:r><w:br/></w:r>");
            if (lines[i].Length > 0)
                AppendRun(body, lines[i], default(RunState) with { Mono = true, Size = size });
        }
        if (lines.Length == 0)
            body.Append("<w:r><w:t xml:space=\"preserve\"></w:t></w:r>");
        body.Append("</w:p>");
    }

    private static void RenderInline(Inline? inline, RunState state, StringBuilder body, List<(string Id, string Target)> hyperlinks)
    {
        for (var node = inline; node != null; node = node.NextSibling)
        {
            switch (node)
            {
                case LiteralInline literal:
                    AppendRun(body, literal.Content.ToString(), state);
                    break;

                case CodeInline code:
                    AppendRun(body, code.Content, state with { Mono = true, Shade = true });
                    break;

                case LineBreakInline:
                    body.Append("<w:r><w:br/></w:r>");
                    break;

                case EmphasisInline emphasis:
                    var nested = emphasis.DelimiterChar == '~'
                        ? state with { Strike = true }
                        : emphasis.DelimiterCount >= 3
                            ? state with { Bold = true, Italic = true }
                            : emphasis.DelimiterCount == 2
                                ? state with { Bold = true }
                                : state with { Italic = true };
                    RenderInline(emphasis.FirstChild, nested, body, hyperlinks);
                    break;

                case TaskList task:
                    AppendRun(body, task.Checked ? "☑ " : "☐ ", state);
                    break;

                case LinkInline { IsImage: true } image:
                    AppendRun(body, $"[image: {CollectPlainText(image)}]", state with { Italic = true });
                    break;

                case LinkInline { Url.Length: > 0 } link:
                    var linkId = $"rId{hyperlinks.Count + 1}";
                    hyperlinks.Add((linkId, link.Url!));
                    body.Append($"<w:hyperlink r:id=\"{linkId}\" w:history=\"1\">");
                    RenderInline(link.FirstChild, state with { Underline = true }, body, hyperlinks);
                    body.Append("</w:hyperlink>");
                    break;

                case AutolinkInline autolink:
                    var autoId = $"rId{hyperlinks.Count + 1}";
                    hyperlinks.Add((autoId, autolink.Url));
                    body.Append($"<w:hyperlink r:id=\"{autoId}\" w:history=\"1\">");
                    AppendRun(body, autolink.Url, state with { Underline = true });
                    body.Append("</w:hyperlink>");
                    break;

                case ContainerInline container:
                    RenderInline(container.FirstChild, state, body, hyperlinks);
                    break;
            }
        }
    }

    private static string CollectPlainText(Inline? inline)
    {
        var sb = new StringBuilder();
        for (var node = inline; node != null; node = node.NextSibling)
        {
            switch (node)
            {
                case LiteralInline literal: sb.Append(literal.Content.ToString()); break;
                case CodeInline code: sb.Append(code.Content); break;
                case ContainerInline container: sb.Append(CollectPlainText(container.FirstChild)); break;
            }
        }
        return sb.ToString();
    }

    private static int HeadingSize(int level) => level switch
    {
        1 => 32,
        2 => 28,
        3 => 26,
        4 => 24,
        5 => 22,
        _ => 20,
    };

    private static string OpenParagraph(int quoteDepth) =>
        quoteDepth > 0 ? $"<w:p><w:pPr><w:ind w:left=\"{720 * quoteDepth}\"/></w:pPr>" : "<w:p>";

    private static string HeadingParagraph(string text, int sizeHalfPoints, bool pageBreakBefore = false)
    {
        if (!pageBreakBefore) return SimpleParagraph(text, default(RunState) with { Bold = true, Size = sizeHalfPoints });
        var sb = new StringBuilder("<w:p><w:pPr><w:pageBreakBefore/></w:pPr>");
        AppendRun(sb, text, default(RunState) with { Bold = true, Size = sizeHalfPoints });
        return sb.Append("</w:p>").ToString();
    }

    private static string SimpleParagraph(string text, RunState state, int quoteDepth = 0)
    {
        var sb = new StringBuilder();
        sb.Append(OpenParagraph(quoteDepth));
        AppendRun(sb, text, state);
        sb.Append("</w:p>");
        return sb.ToString();
    }

    // Direct run formatting (bold/italic/size/shading) rather than named styles, so a
    // minimal docx with no styles.xml part is still valid and opens cleanly.
    private static void AppendRun(StringBuilder body, string text, RunState state)
    {
        if (text.Length == 0) return;

        var rPr = new StringBuilder();
        if (state.Bold) rPr.Append("<w:b/>");
        if (state.Italic) rPr.Append("<w:i/>");
        if (state.Strike) rPr.Append("<w:strike/>");
        if (state.Underline) rPr.Append("<w:u w:val=\"single\"/>");
        if (state.Mono) rPr.Append("<w:rFonts w:ascii=\"Consolas\" w:hAnsi=\"Consolas\" w:cs=\"Consolas\"/>");
        if (state.Shade) rPr.Append("<w:shd w:val=\"clear\" w:color=\"auto\" w:fill=\"F2F2F2\"/>");
        if (state.Size is { } sz) rPr.Append($"<w:sz w:val=\"{sz}\"/><w:szCs w:val=\"{sz}\"/>");

        var runProps = rPr.Length > 0 ? $"<w:rPr>{rPr}</w:rPr>" : "";
        body.Append($"<w:r>{runProps}<w:t xml:space=\"preserve\">{Escape(text)}</w:t></w:r>");
    }

    private readonly record struct RunState(bool Bold, bool Italic, bool Strike, bool Underline, bool Mono, bool Shade, int? Size);

    private static void WriteEntry(ZipArchive archive, string entryName, string content)
    {
        var entry = archive.CreateEntry(entryName, CompressionLevel.Optimal);
        using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
        writer.Write(content);
    }

    private static string Escape(string text) =>
        text.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");

    private static string EscapeAttribute(string text) =>
        Escape(text).Replace("\"", "&quot;");

    /// <summary>The footer on every page: "Page 1 of 20", centered, the numbers being live PAGE and NUMPAGES fields.</summary>
    private const string FooterXml =
        "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
        "<w:ftr xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\">" +
        "<w:p><w:pPr><w:jc w:val=\"center\"/></w:pPr>" +
        "<w:r><w:t xml:space=\"preserve\">Page </w:t></w:r>" +
        "<w:r><w:fldChar w:fldCharType=\"begin\"/></w:r><w:r><w:instrText xml:space=\"preserve\"> PAGE </w:instrText></w:r>" +
        "<w:r><w:fldChar w:fldCharType=\"separate\"/></w:r><w:r><w:t>1</w:t></w:r><w:r><w:fldChar w:fldCharType=\"end\"/></w:r>" +
        "<w:r><w:t xml:space=\"preserve\"> of </w:t></w:r>" +
        "<w:r><w:fldChar w:fldCharType=\"begin\"/></w:r><w:r><w:instrText xml:space=\"preserve\"> NUMPAGES </w:instrText></w:r>" +
        "<w:r><w:fldChar w:fldCharType=\"separate\"/></w:r><w:r><w:t>1</w:t></w:r><w:r><w:fldChar w:fldCharType=\"end\"/></w:r>" +
        "</w:p></w:ftr>";

    private const string ContentTypesXml =
        "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
        "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">" +
        "<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>" +
        "<Default Extension=\"png\" ContentType=\"image/png\"/>" +
        "<Default Extension=\"xml\" ContentType=\"application/xml\"/>" +
        "<Override PartName=\"/word/document.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml\"/>" +
        "<Override PartName=\"/word/footer1.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.footer+xml\"/>" +
        "</Types>";

    private const string PackageRelsXml =
        "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
        "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
        "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"word/document.xml\"/>" +
        "</Relationships>";
}
