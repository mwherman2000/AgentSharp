using System.Text.RegularExpressions;
using AgentSharpLib.Agent;
using AgentSharpLib.Llm;
using SkiaSharp;

namespace AgentSharpLib.Transcripts;

/// <summary>A drawn <see cref="ReferralGraph"/> (or why it could not be): the PNG, its size in pixels and a sentence for people who cannot see it.</summary>
public sealed record ReferralGraphImage(byte[]? Png, int Width, int Height, string Alt, string? Error = null, string? Note = null);

/// <summary>
/// Who called whom in a conversation: the persona that ran each /call and the personas it put the prompt to, and the referrals those made ("this is
/// not mine, try Ray"), read from the local records the call engine writes (<c>Call:</c>, <c>Referral:</c> and the <c>Handoff:</c> of a delegated or
/// followed conversation), and the sub-agents each ran and who left files (<c>Sub-agent:</c> and <c>Artifacts:</c>). Drawn left to right as boxes and arrows for the transcript's Referral Graph section.
/// </summary>
public sealed class ReferralGraph
{
    /// <summary>A persona in the graph and which column it stands in: 0 a caller, 1 called and never referred to, 2 referred to by another (whether or not it
    /// was also called directly), 3 a temporary sub-agent.</summary>
    /// <param name="Activations">How many times it was activated: conversations it held after being called, delegated to or followed to. For a caller
    /// (column 0) the same count is shown only if it was also called; its own number is the calls it made (<see cref="CallsMade"/>).</param>
    /// <param name="Artifact">It, or a sub-agent it ran, left files: its label ends with "*" and the <paramref name="Language"/>.</param>
    /// <param name="Language">The file suffix of the main source file it left ("py"), or null.</param>
    public sealed record Node(string Name, int Column, int Activations = 0, int CallsMade = 0, bool Artifact = false, string? Language = null)
    {
        /// <summary>The label: the name and, in brackets, how often it was activated (or for a caller, how many calls it made).</summary>
        public string Label => (Column == 3 || (Column == 0 && Activations == 0 && CallsMade == 0) ? Name
            : Column == 0 && Activations == 0 ? $"{Name} ({CallsMade} call{(CallsMade == 1 ? "" : "s")})"
            : $"{Name} ({Activations})") + (Artifact ? "*" + Language : "");
    }

    /// <summary>One call or referral. <see cref="Kind"/> is "call" or a referral kind (deferral, redirect, pass, recusal). <see cref="Made"/>: for a
    /// referral, a conversation with the persona it named was held.</summary>
    public sealed record Edge(string From, string To, string Kind, bool Made, int Count);

    /// <summary>Calls that began but have no <c>Call complete:</c> record: a save taken mid-call (or of a call that was cancelled). Their conversations may be
    /// missing, so the counts are not final.</summary>
    public int UnfinishedCalls { get; private set; }

    public IReadOnlyList<Node> Nodes { get; }
    public IReadOnlyList<Edge> Edges { get; }

    /// <summary>Referrals that named no one, by persona and kind ("Tracey Pando" passed): shown as a word beside the persona.</summary>
    public IReadOnlyList<(string Persona, string Kind, int Count)> ToNoOne { get; }

    private ReferralGraph(IReadOnlyList<Node> nodes, IReadOnlyList<Edge> edges, IReadOnlyList<(string, string, int)> toNoOne)
    {
        Nodes = nodes;
        Edges = edges;
        ToNoOne = toNoOne;
    }

    private static readonly Regex CallRecord = new(@"^Call: (?<from>.+?) -> (?<to>.+) \(\d+ Pando Intellectuals?, ", RegexOptions.Compiled | RegexOptions.Singleline);
    private static readonly Regex ReferralRecord = new(@"^Referral: (?<from>.+?) -> (?<to>.+?) \((?<kind>deferral|redirect|pass|recusal)\)", RegexOptions.Compiled | RegexOptions.Singleline);
    private static readonly Regex ActivationRecord = new(@"^Handoff: (?<from>.+?) -> (?<to>.+?) \(called to answer one prompt", RegexOptions.Compiled | RegexOptions.Singleline);
    private static readonly Regex HandoffRecord = new(@"^Handoff: (?<from>.+?) -> (?<to>.+?) \(called to answer one prompt, (?:delegated|referred) by ", RegexOptions.Compiled | RegexOptions.Singleline);
    private static readonly Regex SubAgentRecord = new(@"^Sub-agent: (?<from>.+?) -> (?<agent>.+ #[0-9a-f]{8})(?<files> \(artifacts\))?(?: \[(?<language>[^\]]+)\])?$", RegexOptions.Compiled);
    private static readonly Regex ArtifactsRecord = new(@"^Artifacts: (?<who>.+?)(?: \[(?<language>[^\]]+)\])?$", RegexOptions.Compiled);
    private const string TheCaller = " (the caller)";

    /// <summary>The graph of every call and sub-agent in <paramref name="history"/>, or null if there was neither.</summary>
    public static ReferralGraph? Build(ConversationHistory history)
    {
        var records = history.Messages
            .Where(m => m.Role == MessageRole.Assistant && m.Kind == PromptKind.Hnd)
            .Select(m => string.Join("", m.Content.OfType<TextBlock>().Select(b => b.Text)))
            .ToList();
        return Build(records);
    }

    /// <summary>The graph of the <c>Call:</c>, <c>Referral:</c> and <c>Handoff:</c> records in <paramref name="records"/>, or null if there was no call or sub-agent.</summary>
    public static ReferralGraph? Build(IEnumerable<string> records)
    {
        var order = new List<string>();
        var column = new Dictionary<string, int>(StringComparer.Ordinal);
        var counts = new Dictionary<(string From, string To, string Kind), int>();
        var edgeOrder = new List<(string From, string To, string Kind)>();
        var reached = new HashSet<string>(StringComparer.Ordinal);                    // personas a delegated or followed conversation was held with
        var noOne = new Dictionary<(string, string), int>();
        var noOneOrder = new List<(string, string)>();
        var anyCall = false;
        var activations = new Dictionary<string, int>(StringComparer.Ordinal);
        var callsMade = new Dictionary<string, int>(StringComparer.Ordinal);

        var callers = new HashSet<string>(StringComparer.Ordinal);
        var receivers = new HashSet<string>(StringComparer.Ordinal);
        void Touch(string name)
        {
            if (!column.ContainsKey(name)) { order.Add(name); column[name] = 1; }
        }
        void Add(string from, string to, string kind)
        {
            var key = (from, to, kind);
            if (!counts.TryAdd(key, 1)) counts[key]++;
            else edgeOrder.Add(key);
        }

        foreach (var record in records)
        {
            if (CallRecord.Match(record) is { Success: true } call)
            {
                anyCall = true;
                var from = call.Groups["from"].Value;
                Touch(from);
                callers.Add(from);
                callsMade[from] = callsMade.GetValueOrDefault(from) + 1;
                foreach (var to in call.Groups["to"].Value.Split(", ", StringSplitOptions.RemoveEmptyEntries))
                {
                    Touch(to);
                    Add(from, to, "call");
                }
            }
            else if (ActivationRecord.Match(record) is { Success: true } activation)
            {
                var to = activation.Groups["to"].Value;
                activations[to] = activations.GetValueOrDefault(to) + 1;                    // one conversation held: a direct call, a delegated one or a followed one
                if (HandoffRecord.IsMatch(record)) reached.Add(to);
            }
        }
        var all = records as IReadOnlyList<string> ?? records.ToList();
        var subAgents = all.Select(r => SubAgentRecord.Match(r)).Where(m => m.Success).ToList();
        if (!anyCall && subAgents.Count == 0) return null;

        foreach (var record in records)
        {
            if (ReferralRecord.Match(record) is not { Success: true } r) continue;
            var from = r.Groups["from"].Value;
            var kind = r.Groups["kind"].Value;
            var to = r.Groups["to"].Value;
            if (to == "no one")
            {
                if (!noOne.TryAdd((from, kind), 1)) noOne[(from, kind)]++;
                else noOneOrder.Add((from, kind));
                continue;
            }
            if (to.EndsWith(TheCaller, StringComparison.Ordinal)) to = to[..^TheCaller.Length];
            Touch(from);
            Touch(to);
            receivers.Add(to);
            Add(from, to, kind);
        }

        var withFiles = new HashSet<string>(StringComparer.Ordinal);
        var languages = new Dictionary<string, string>(StringComparer.Ordinal);   // the latest record wins
        foreach (var made in all.Select(r => ArtifactsRecord.Match(r)).Where(m => m.Success))
        {
            withFiles.Add(made.Groups["who"].Value);
            if (made.Groups["language"].Success) languages[made.Groups["who"].Value] = made.Groups["language"].Value;
        }
        var agents = new HashSet<string>(StringComparer.Ordinal);
        foreach (var run in subAgents)
        {
            var from = run.Groups["from"].Value;
            var agent = run.Groups["agent"].Value;
            if (!column.ContainsKey(from)) { Touch(from); callers.Add(from); }    // the persona in charge, outside any call
            Touch(agent);
            agents.Add(agent);
            Add(from, agent, "agent");
            if (run.Groups["files"].Success) { withFiles.Add(agent); withFiles.Add(from); }
            if (run.Groups["language"].Success)
            {
                languages[agent] = run.Groups["language"].Value;
                languages.TryAdd(from, run.Groups["language"].Value);   // the persona's own files, when it has any, say otherwise
            }
        }

        var finished = records.Count(r => r.StartsWith("Call complete:", StringComparison.Ordinal));
        var started = records.Count(r => r.StartsWith("Call: ", StringComparison.Ordinal));
        var nodes = order.Select(n => new Node(n, agents.Contains(n) ? 3 : callers.Contains(n) ? 0 : receivers.Contains(n) ? 2 : 1,
            activations.GetValueOrDefault(n), callsMade.GetValueOrDefault(n), withFiles.Contains(n), languages.GetValueOrDefault(n))).ToList();
        var edges = edgeOrder.Select(k => new Edge(k.From, k.To, k.Kind, k.Kind == "agent" || (k.Kind != "call" && reached.Contains(k.To)), counts[k])).ToList();
        return new ReferralGraph(nodes, edges, noOneOrder.Select(k => (k.Item1, k.Item2, noOne[k])).ToList()) { UnfinishedCalls = Math.Max(0, started - finished) };
    }

    /// <summary>A sentence for the picture's alternative text: how many personas, calls and referrals.</summary>
    public string Describe()
    {
        var referrals = Edges.Where(e => e.Kind is not ("call" or "agent")).Sum(e => e.Count) + ToNoOne.Sum(t => t.Count);
        var agents = Nodes.Count(n => n.Column == 3);
        var calls = Edges.Where(e => e.Kind == "call").Select(e => e.From).Distinct().Count();
        return $"Referral graph: {Nodes.Count - agents} personas, {calls} caller{(calls == 1 ? "" : "s")}, {referrals} referral{(referrals == 1 ? "" : "s")} " +
               $"({Edges.Count(e => e.Kind is not ("call" or "agent") && e.Made)} followed)" +
               (agents > 0 ? $", {agents} temp agent{(agents == 1 ? "" : "s")}." : ".");
    }

    // ---- drawing ----

    private static readonly Dictionary<string, SKColor> KindColors = new()
    {
        ["call"] = new SKColor(0x9A, 0xA0, 0xA6),
        ["redirect"] = new SKColor(0x1F, 0x6F, 0xD6),
        ["deferral"] = new SKColor(0x0E, 0x8A, 0x7B),
        ["pass"] = new SKColor(0x7A, 0x7A, 0x7A),
        ["recusal"] = new SKColor(0xD9, 0x6A, 0x12),
        ["agent"] = new SKColor(0x7E, 0x57, 0xC2),
    };

    private static readonly SKColor[] ColumnFills =
        [new SKColor(0xFF, 0xF3, 0xD6), new SKColor(0xE8, 0xF0, 0xFE), new SKColor(0xE3, 0xF5, 0xEA), new SKColor(0xF1, 0xEA, 0xFB)];

    /// <summary>The graph as a PNG: one box per persona in three columns (the caller, those it called, those only a referral reached) and one per temp
    /// agent in a fourth, a purple arrow to each temp agent, a grey arrow for
    /// each call and a coloured one for each referral (solid if that conversation was held, dashed if not), the referrals that named no one as a word
    /// beside the persona, and a key. <paramref name="scale"/> is pixels per point.</summary>
    public ReferralGraphImage Render(float scale = 2f)
    {
        try { return RenderCore(scale); }
        catch (Exception ex) { return new ReferralGraphImage(null, 0, 0, Describe(), ex.Message); }
    }

    private ReferralGraphImage RenderCore(float scale)
    {
        const float margin = 20, boxHeight = 26, pitch = 38, columnGap = 170, padding = 12;
        using var typeface = SKTypeface.FromFamilyName("Segoe UI") ?? SKTypeface.Default;
        using var font = new SKFont(typeface, 13);
        using var small = new SKFont(typeface, 10.5f);

        // Rows: the callers on their own, the called ones in the order they were given, those a referral reached beside the personas that sent them.
        var rows = new Dictionary<string, float>(StringComparer.Ordinal);
        var column1 = Nodes.Where(n => n.Column == 1).Select(n => n.Name).ToList();
        for (var i = 0; i < column1.Count; i++) rows[column1[i]] = i;
        foreach (var n in Nodes.Where(n => n.Column == 2))
        {
            var sources = Edges.Where(e => e.To == n.Name && e.Kind != "call" && rows.ContainsKey(e.From)).Select(e => rows[e.From]).ToList();
            rows[n.Name] = sources.Count > 0 ? sources.Average() : column1.Count / 2f;
        }
        // Two referred-to personas must not share a row: spread the column apart, in the order of the rows they wanted.
        var placed = Nodes.Where(n => n.Column == 2).OrderBy(n => rows[n.Name]).ToList();
        var floor = float.NegativeInfinity;
        foreach (var n in placed)
        {
            rows[n.Name] = Math.Max(rows[n.Name], floor);
            floor = rows[n.Name] + 1;
        }
        var callers = Nodes.Where(n => n.Column == 0).Select(n => n.Name).ToList();
        var middle = Math.Max(0, (Math.Max(column1.Count, 1) - 1) / 2f);
        for (var i = 0; i < callers.Count; i++) rows[callers[i]] = middle + (i - (callers.Count - 1) / 2f);
        // Temp agents beside the persona that ran them, one to a row.
        var agentFloor = float.NegativeInfinity;
        foreach (var edge in Edges.Where(e => e.Kind == "agent").OrderBy(e => rows[e.From]))
        {
            rows[edge.To] = Math.Max(rows[edge.From], agentFloor);
            agentFloor = rows[edge.To] + 1;
        }

        // Box widths come from the longest name in each column (nothing is cut short).
        var widths = new float[4];
        string NoOneLabel(string persona) => string.Join(", ", ToNoOne.Where(t => t.Persona == persona).Select(t => t.Count > 1 ? $"{t.Kind} ×{t.Count}" : t.Kind));
        foreach (var n in Nodes)
        {
            var label = NoOneLabel(n.Name);
            widths[n.Column] = Math.Max(widths[n.Column], font.MeasureText(n.Label) + 2 * padding + (label.Length > 0 ? 14 + small.MeasureText(label) : 0));
        }

        var left = new float[4];
        left[0] = margin;
        left[1] = left[0] + widths[0] + (widths[0] > 0 ? columnGap : 0);
        left[2] = left[1] + widths[1] + (widths[2] > 0 ? columnGap : 0);
        left[3] = widths[1] + widths[2] > 0 ? left[2] + widths[2] + columnGap : left[1];
        var right = Math.Max(Math.Max(left[2] + widths[2], left[1] + widths[1]), widths[3] > 0 ? left[3] + widths[3] : 0);
        var lastRow = rows.Count > 0 ? rows.Values.Max() : 0;
        var firstRow = rows.Count > 0 ? Math.Min(0, rows.Values.Min()) : 0;
        var sameColumnArc = Edges.Any(e => e.Kind != "call" && Nodes.First(n => n.Name == e.From).Column == Nodes.First(n => n.Name == e.To).Column) ? 90f : 0f;   // room for the curve that bulges out to the right
        var width = Math.Max(right + sameColumnArc + margin + 12, KeyWidth(small) + 2 * margin);
        var top = margin - firstRow * pitch;
        var diagramBottom = top + lastRow * pitch + boxHeight;
        var height = diagramBottom + margin + 50;

        Dictionary<string, SKRect> boxes = [];
        foreach (var n in Nodes)
        {
            var y = top + rows[n.Name] * pitch;
            boxes[n.Name] = new SKRect(left[n.Column], y, left[n.Column] + widths[n.Column], y + boxHeight);
        }

        var info = new SKImageInfo((int)Math.Ceiling(width * scale), (int)Math.Ceiling(height * scale));
        using var surface = SKSurface.Create(info);
        var canvas = surface.Canvas;
        canvas.Scale(scale);
        canvas.Clear(SKColors.White);

        // Calls first (thin, grey), then referrals over them.
        foreach (var edge in Edges.OrderBy(e => e.Kind == "call" ? 0 : 1))
        {
            var from = boxes[edge.From];
            var to = boxes[edge.To];
            var color = KindColors.TryGetValue(edge.Kind, out var kc) ? kc : KindColors["call"];
            using var paint = new SKPaint { Color = color, IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = edge.Kind == "call" ? 1f : 2f };
            if (edge.Kind != "call" && !edge.Made) paint.PathEffect = SKPathEffect.CreateDash([6f, 4f], 0);
            using var path = new SKPath();
            SKPoint tip, tail;
            if (Math.Abs(from.Left - to.Left) < 1)
            {
                // Between two personas in the same column: out to the right and back, on a curve whose depth grows with the distance.
                var start = new SKPoint(from.Right, from.MidY);
                tip = new SKPoint(to.Right, to.MidY);
                var bulge = 24 + Math.Min(60, Math.Abs(from.MidY - to.MidY) / 4);
                path.MoveTo(start);
                path.CubicTo(start.X + bulge, start.Y, tip.X + bulge, tip.Y, tip.X, tip.Y);
                tail = new SKPoint(tip.X + bulge, tip.Y);
            }
            else if (edge.Kind != "call" && Nodes.First(n => n.Name == edge.To).Column == 0)
            {
                // A referral back to the caller: round to the underside of its box, out of the way of the calls.
                var start = new SKPoint(from.Left, from.MidY + 4);
                tip = new SKPoint(to.MidX, to.Bottom);
                path.MoveTo(start);
                path.CubicTo(start.X - 70, start.Y + 30, tip.X, tip.Y + 90, tip.X, tip.Y);
                tail = new SKPoint(tip.X, tip.Y + 40);
            }
            else
            {
                var forward = to.Left > from.Left;
                var start = new SKPoint(forward ? from.Right : from.Left, from.MidY);
                tip = new SKPoint(forward ? to.Left : to.Right, to.MidY);
                var mid = (start.X + tip.X) / 2;
                path.MoveTo(start);
                path.CubicTo(mid, start.Y, mid, tip.Y, tip.X, tip.Y);
                tail = new SKPoint(mid, tip.Y);
            }
            canvas.DrawPath(path, paint);
            DrawArrowHead(canvas, tail, tip, color);
            if (edge.Count > 1)
            {
                using var label = new SKPaint { Color = color, IsAntialias = true };
                var at = new SKPoint((tail.X + tip.X) / 2, tip.Y - 4);
                canvas.DrawText($"×{edge.Count}", at.X, at.Y, SKTextAlign.Center, small, label);
            }
        }

        foreach (var n in Nodes)
        {
            var box = boxes[n.Name];
            using var fill = new SKPaint { Color = ColumnFills[n.Column], IsAntialias = true };
            using var outline = new SKPaint { Color = new SKColor(0x5F, 0x63, 0x68), IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 1 };
            using var text = new SKPaint { Color = new SKColor(0x20, 0x21, 0x24), IsAntialias = true };
            canvas.DrawRoundRect(box, 5, 5, fill);
            canvas.DrawRoundRect(box, 5, 5, outline);
            canvas.DrawText(n.Label, box.Left + padding, box.MidY + 4.5f, SKTextAlign.Left, font, text);
        }

        foreach (var group in ToNoOne.GroupBy(t => t.Persona))
        {
            // Referrals that named no one: the kinds, in their colours, at the right end of the persona's own box.
            var box = boxes[group.Key];
            var cursor = box.Right - 8;
            foreach (var (_, kind, count) in group.Reverse())
            {
                var color = KindColors.TryGetValue(kind, out var kc) ? kc : KindColors["pass"];
                using var paint = new SKPaint { Color = color, IsAntialias = true };
                var label = count > 1 ? $"{kind} ×{count}" : kind;
                canvas.DrawText(label, cursor, box.MidY + 3.5f, SKTextAlign.Right, small, paint);
                cursor -= small.MeasureText(label) + 8;
            }
        }

        DrawKey(canvas, small, margin, diagramBottom + 24);
        using var image = surface.Snapshot();
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return new ReferralGraphImage(data.ToArray(), info.Width, info.Height, Describe(),
            Note: UnfinishedCalls > 0 ? $"{UnfinishedCalls} call{(UnfinishedCalls == 1 ? " was" : "s were")} not finished when this was saved, so the counts and referrals here are not final: the personas' answers are not in this save yet." : null);
    }

    private static void DrawArrowHead(SKCanvas canvas, SKPoint from, SKPoint tip, SKColor color)
    {
        var dx = tip.X - from.X;
        var dy = tip.Y - from.Y;
        var length = MathF.Sqrt(dx * dx + dy * dy);
        if (length < 0.01f) return;
        dx /= length; dy /= length;
        const float size = 7;
        var a = new SKPoint(tip.X - dx * size - dy * size / 2, tip.Y - dy * size + dx * size / 2);
        var b = new SKPoint(tip.X - dx * size + dy * size / 2, tip.Y - dy * size - dx * size / 2);
        using var path = new SKPath();
        path.MoveTo(tip); path.LineTo(a); path.LineTo(b); path.Close();
        using var paint = new SKPaint { Color = color, IsAntialias = true, Style = SKPaintStyle.Fill };
        canvas.DrawPath(path, paint);
    }

    private static readonly (string Label, string Kind, bool Dashed)[] KeyItems =
    [
        ("call", "call", false), ("redirect", "redirect", false), ("deferral", "deferral", false),
        ("pass", "pass", false), ("recusal", "recusal", false), ("dashed: referral not followed", "redirect", true), ("temp agent", "agent", false),
    ];

    private const string ArtifactKey = "* produced files (language)";

    private static float KeyWidth(SKFont font) => KeyItems.Sum(i => 27 + font.MeasureText(i.Label) + 16) + font.MeasureText(ArtifactKey);

    private static void DrawKey(SKCanvas canvas, SKFont font, float x, float y)
    {
        var items = KeyItems;
        var cursor = x;
        foreach (var (label, kind, dashed) in items)
        {
            var color = KindColors[kind];
            using var line = new SKPaint { Color = color, IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = kind == "call" ? 1f : 2f };
            if (dashed) line.PathEffect = SKPathEffect.CreateDash([4f, 3f], 0);
            canvas.DrawLine(cursor, y, cursor + 22, y, line);
            using var text = new SKPaint { Color = new SKColor(0x3C, 0x40, 0x43), IsAntialias = true };
            canvas.DrawText(label, cursor + 27, y + 3.5f, SKTextAlign.Left, font, text);
            cursor += 27 + font.MeasureText(label) + 16;
        }
        using var note = new SKPaint { Color = new SKColor(0x3C, 0x40, 0x43), IsAntialias = true };
        canvas.DrawText(ArtifactKey, cursor, y + 3.5f, SKTextAlign.Left, font, note);
    }
}
