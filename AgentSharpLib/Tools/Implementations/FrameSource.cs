using System.Net;

namespace AgentSharpLib.Tools.Implementations;

/// <summary>What loading a frame produced: its HTML, or why it could not be loaded.</summary>
internal sealed record FrameLoad(string? Html, string Base, string Key, string? Failure)
{
    public static FrameLoad Fail(string reason) => new(null, "", "", reason);
}

/// <summary>Where an iframe's own document comes from.</summary>
internal abstract class FrameSource
{
    /// <summary>Identifies the top document's location (a folder, or a URL) for resolving its frames' srcs.</summary>
    public abstract string RootBase { get; }

    public abstract Task<FrameLoad> LoadAsync(string baseId, string src, CancellationToken ct);

    /// <summary>An image src inside a frame, resolved against that frame's location; null to leave it as written.</summary>
    public abstract string? ResolveImage(string baseId, string src);

    /// <summary>Whether a frame that loads but has no readable text is worth a note (a live frame may be script-rendered).</summary>
    public virtual bool NoteEmptyFrames => false;
}

/// <summary>A browser-saved page: its frames are files in the page's resource folder.</summary>
internal sealed class LocalFrameSource(string rootDir) : FrameSource
{
    public override string RootBase => rootDir;

    public override async Task<FrameLoad> LoadAsync(string baseId, string src, CancellationToken ct)
    {
        if (src.StartsWith("//") || Uri.TryCreate(src, UriKind.Absolute, out _))
            return FrameLoad.Fail("external, not captured");
        try
        {
            var rel = Uri.UnescapeDataString(src.Split('?', '#')[0]).Replace('/', Path.DirectorySeparatorChar);
            var full = Path.GetFullPath(Path.Combine(baseId, rel));
            if (!File.Exists(full)) return FrameLoad.Fail("file not found");
            return new FrameLoad(await File.ReadAllTextAsync(full, ct), Path.GetDirectoryName(full) ?? baseId, full, null);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or IOException)
        {
            return FrameLoad.Fail($"unreadable: {ex.Message}");
        }
    }

    public override string? ResolveImage(string baseId, string src) => CrawlWebTool.TryResolveLocalImage(baseId, src);
}

/// <summary>A live page: its frames are fetched over HTTP (through the same private-address-blocking client as web_fetch).</summary>
internal sealed class LiveFrameSource(HttpClient http, Uri root) : FrameSource
{
    private const int MaxBytes = 5 * 1024 * 1024;

    public override string RootBase => root.AbsoluteUri;
    public override bool NoteEmptyFrames => true;

    public override async Task<FrameLoad> LoadAsync(string baseId, string src, CancellationToken ct)
    {
        if (!Uri.TryCreate(new Uri(baseId), src, out var uri) || uri.Scheme is not ("http" or "https"))
            return FrameLoad.Fail("unsupported frame address, not captured");
        try
        {
            using var response = await http.GetAsync(uri, ct);
            if (!response.IsSuccessStatusCode)
                return FrameLoad.Fail($"HTTP {(int)response.StatusCode}, not captured");
            var type = response.Content.Headers.ContentType?.MediaType;
            if (type is not null && !type.Contains("html", StringComparison.OrdinalIgnoreCase))
                return FrameLoad.Fail($"{type}, not captured");
            if (response.Content.Headers.ContentLength > MaxBytes)
                return FrameLoad.Fail("larger than 5 MB, not captured");
            var body = await response.Content.ReadAsStringAsync(ct);
            if (body.Length > MaxBytes)
                return FrameLoad.Fail("larger than 5 MB, not captured");
            return new FrameLoad(body, uri.AbsoluteUri, uri.AbsoluteUri, null);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException)
        {
            return FrameLoad.Fail($"fetch failed: {ex.Message}");
        }
    }

    public override string? ResolveImage(string baseId, string src) =>
        Uri.TryCreate(new Uri(baseId), src, out var u) && u.Scheme is "http" or "https" ? u.AbsoluteUri : null;
}
