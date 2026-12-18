using System.Text.RegularExpressions;
using AngleSharp;
using AngleSharp.Dom;

namespace AgentSharpLib.Tools.Implementations;

/// <summary>
/// Replaces each content &lt;iframe&gt; with the body of the frame's own document (recursively), so the text a reader
/// sees inside a frame is not lost, and removes ad/tracking/hidden frames outright. Where the frame's document comes
/// from -- a browser-saved page's local files, or HTTP for a live page -- is a <see cref="FrameSource"/>.
/// A frame is dropped, never silently, only when it is an ad, a tracking pixel, hidden/1x1, empty, or its text is
/// already on the parent page; a content frame that cannot be loaded leaves a visible stub and a note.
/// </summary>
internal static partial class FrameInliner
{
    private const int MaxDepth = 6;
    private const int MaxFrames = 100;

    // Matched against the frame's title/name/id/class/aria-label and the FILE NAME of its src (never its folder).
    [GeneratedRegex(@"\b(ads?|adv|advert\w*|advertisement|promoted|sponsor\w*)\b|aframe|aswift|google_esf|googlesyndication|doubleclick|googletag\w*|adservice|adsystem|pixel|_hj\w*|hotjar|qualaroo|analytics|recaptcha|destination_publishing|id.?sync|cookie|consent|tracking|beacon|zrt_lookup|criteo|taboola|outbrain|audiencemanager",
        RegexOptions.IgnoreCase)]
    private static partial Regex AdOrTrackingPattern();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();

    private sealed class State
    {
        public int Frames;
        public readonly HashSet<string> Active = new(StringComparer.OrdinalIgnoreCase);
    }

    public static Task InlineAsync(IDocument doc, FrameSource source, List<string> notes, CancellationToken ct) =>
        InlineAsync(doc, source, source.RootBase, notes, new State(), 0, ct);

    private static async Task InlineAsync(IDocument doc, FrameSource source, string baseId, List<string> notes, State state, int depth, CancellationToken ct)
    {
        var frames = doc.QuerySelectorAll("iframe, frame").ToList();
        if (frames.Count == 0) return;
        var parentText = Normalize(doc.Body?.TextContent);

        foreach (var frame in frames)
        {
            ct.ThrowIfCancellationRequested();
            var src = frame.GetAttribute("src");

            // Every frame that leaves the page is accounted for. Ads, trackers and hidden frames hold nothing a
            // reader sees, but the classification is a heuristic, so each is listed with its reason: a wrongly
            // dropped content frame shows up by name instead of vanishing.
            string? omit = IsHidden(frame) ? "hidden or 1px" : LooksLikeAdOrTracking(frame, src) ? "ad/tracking" : null;
            if (omit is not null)
            {
                notes.Add($"iframe omitted ({omit}): {Describe(frame, src)}");
                frame.Remove();
                continue;
            }
            if (++state.Frames > MaxFrames)
            {
                Stub(frame, src ?? "(srcdoc)", notes, "frame limit reached, not captured");
                continue;
            }

            string? html = frame.GetAttribute("srcdoc");
            string frameBase = baseId;
            string? key = null;

            if (html is null)
            {
                if (string.IsNullOrWhiteSpace(src) || src.StartsWith("about:", StringComparison.OrdinalIgnoreCase))
                {
                    notes.Add($"iframe omitted (no address to load): {Describe(frame, src)}");
                    frame.Remove();
                    continue;
                }
                if (depth >= MaxDepth)
                {
                    Stub(frame, src, notes, "nested too deep, not captured");
                    continue;
                }

                var load = await source.LoadAsync(baseId, src, ct);
                if (load.Html is null)
                {
                    Stub(frame, src, notes, load.Failure ?? "not captured");
                    continue;
                }
                if (!state.Active.Add(load.Key))
                {
                    Stub(frame, src, notes, "circular, not captured");
                    continue;
                }
                key = load.Key;
                frameBase = load.Base;
                html = load.Html;
            }

            try
            {
                var inner = await doc.Context.OpenAsync(req => req.Content(html), ct);
                await InlineAsync(inner, source, frameBase, notes, state, depth + 1, ct);

                CrawlWebTool.KeepSvgText(inner);
                foreach (var noise in inner.QuerySelectorAll("script, style, noscript, svg, link, meta, template"))
                    noise.Remove();
                foreach (var img in inner.QuerySelectorAll("img"))
                {
                    var isrc = img.GetAttribute("src");
                    if (!string.IsNullOrWhiteSpace(isrc) && source.ResolveImage(frameBase, isrc) is { } resolved)
                        img.SetAttribute("src", resolved);
                }

                var text = Normalize(inner.Body?.TextContent);
                if (text.Length == 0 || parentText.Contains(text, StringComparison.Ordinal))
                {
                    notes.Add(text.Length == 0
                        ? $"iframe omitted (loaded, but no readable text{(source.NoteEmptyFrames ? " -- may be script-rendered" : "")}): {Describe(frame, src)}"
                        : $"iframe omitted (its text is already on the page): {Describe(frame, src)}");
                    frame.Remove();
                    continue;
                }

                var holder = doc.CreateElement("div");
                holder.InnerHtml = inner.Body?.InnerHtml ?? "";
                frame.Replace(holder);
            }
            finally
            {
                if (key is not null) state.Active.Remove(key);
            }
        }
    }

    private static string Describe(IElement frame, string? src)
    {
        var label = string.Join(' ', new[] { frame.GetAttribute("title"), frame.GetAttribute("name") }.Where(v => !string.IsNullOrWhiteSpace(v)));
        var where = string.IsNullOrWhiteSpace(src) ? "(srcdoc)" : src.Length > 120 ? src[..120] + "..." : src;
        return label.Length > 0 ? $"\"{label}\" {where}" : where;
    }

    private static void Stub(IElement frame, string src, List<string> notes, string reason)
    {
        notes.Add($"iframe: {src} ({reason})");
        var p = frame.Owner!.CreateElement("p");
        p.TextContent = $"[Embedded frame not captured: {src}]";
        frame.Replace(p);
    }

    private static bool LooksLikeAdOrTracking(IElement f, string? src)
    {
        var name = string.IsNullOrEmpty(src) ? "" : (src.Split('?', '#')[0].Split('/', '\\').LastOrDefault() ?? "");
        // an external (http) src is judged on its host too: googletagmanager.com, doubleclick.net, ...
        var host = Uri.TryCreate(src?.StartsWith("//") == true ? "https:" + src : src, UriKind.Absolute, out var u) ? u.Host : "";
        var hay = string.Join(' ', f.GetAttribute("title"), f.GetAttribute("name"), f.Id, f.GetAttribute("class"),
            f.GetAttribute("aria-label"), name, host);
        return AdOrTrackingPattern().IsMatch(hay);
    }

    private static bool IsHidden(IElement f)
    {
        if (f.HasAttribute("hidden") || string.Equals(f.GetAttribute("aria-hidden"), "true", StringComparison.OrdinalIgnoreCase))
            return true;
        if (Tiny(f.GetAttribute("width")) || Tiny(f.GetAttribute("height")))
            return true;
        var style = f.GetAttribute("style")?.Replace(" ", "") ?? "";
        return style.Contains("display:none", StringComparison.OrdinalIgnoreCase)
            || style.Contains("visibility:hidden", StringComparison.OrdinalIgnoreCase)
            || Regex.IsMatch(style, @"(^|;)opacity:0(\.0+)?(;|$)", RegexOptions.IgnoreCase)
            || Regex.IsMatch(style, @"(^|;)(left|top):-\d{4,}px", RegexOptions.IgnoreCase);

        static bool Tiny(string? v) => int.TryParse(v?.TrimEnd('p', 'x'), out var n) && n <= 1;
    }

    private static string Normalize(string? s) => Whitespace().Replace(s ?? "", " ").Trim();
}
