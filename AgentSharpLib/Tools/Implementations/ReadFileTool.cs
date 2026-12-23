using System.Text.Json;

namespace AgentSharpLib.Tools.Implementations;

/// <summary>
/// Reads the contents of a file and returns it with line numbers.
/// Supports reading partial files with offset and limit parameters.
/// </summary>
public class ReadFileTool : ToolBase
{
    public override string Name => "read_file";
    public override string Description =>
        "Read the contents of a file at the given path. Returns the file contents with line numbers. " +
        "Use offset and limit to read specific portions of large files.";
    public override ToolRiskLevel RiskLevel => ToolRiskLevel.ReadOnly;

    protected override JsonElement BuildInputSchema() => SchemaFrom(new
    {
        type = "object",
        properties = new
        {
            path = new { type = "string", description = "Absolute or relative path to the file to read" },
            offset = new { type = "integer", description = "Line number to start reading from (0-based). Default: 0" },
            limit = new { type = "integer", description = "Maximum number of lines to read. Default: 2000" },
            raw = new { type = "boolean", description = "Return a browser-saved web page (.html/.htm) as its raw HTML instead of converted Markdown. Default: false" }
        },
        required = new[] { "path" }
    });

    /// <summary>
    /// A browser-saved page as Markdown (the text a reader sees, frames spliced in, images pointed at the local copies),
    /// with whatever could not be captured listed at the end. Shared by read_file and grep so both see the same text.
    /// </summary>
    internal static async Task<string> SavedPageToMarkdownAsync(string path, SavedWebPage.Info saved, CancellationToken ct)
    {
        var html = await File.ReadAllTextAsync(path, ct);
        var baseUri = saved.SourceUrl ?? new Uri(path);
        var (markdown, unresolved) = await CrawlWebTool.ConvertToMarkdownAsync(html, baseUri, ct, Path.GetDirectoryName(path), cleanMarkup: true);
        // The converter reads the body only, so the page's own title (the browser tab) would otherwise be lost.
        var title = System.Text.RegularExpressions.Regex.Match(html, @"<title[^>]*>(.*?)</title>",
            System.Text.RegularExpressions.RegexOptions.Singleline | System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if (title.Success && System.Net.WebUtility.HtmlDecode(title.Groups[1].Value).Trim() is { Length: > 0 } t)
            markdown = $"Title: {t}\n\n" + markdown;
        if (unresolved.Count > 0)
            markdown += "\n\n[NOT CAPTURED -- images or frames left out; flag these, do not drop them silently]\n" +
                        string.Join('\n', unresolved.Select(src => $"- {src}"));
        return markdown;
    }

    public override async Task<ToolResult> ExecuteAsync(JsonElement input, CancellationToken ct = default)
    {
        var requestedPath = GetRequiredString(input, "path");
        var offset = GetOptionalInt(input, "offset", 0);
        var limit = GetOptionalInt(input, "limit", 2000);
        var raw = GetOptionalBool(input, "raw", false);

        var path = ToolWorkingDirectory.ResolveExisting(requestedPath);

        if (!File.Exists(path))
            return ToolResult.Error($"File not found: {path}" + FileNotFoundNote(requestedPath, path));

        try
        {
            // A browser "Save as" page is mostly script/style/JSON noise (a saved LinkedIn page
            // can run to megabytes on a few lines), so it is returned as Markdown, like web_fetch.
            // Ordinary .html source files (a repo's own pages) stay raw: they are code to be read.
            if (!raw && SavedWebPage.Detect(path) is { } saved)
            {
                var markdown = await SavedPageToMarkdownAsync(path, saved, ct);
                var header = $"[Saved web page ({saved.Evidence}), converted to Markdown" +
                             (saved.SourceUrl is null ? "" : $"; source: {saved.SourceUrl}") +
                             "; pass raw=true for the HTML itself]\n\n";
                return ToolResult.Success(header + markdown);
            }

            // Single pass instead of two full File.ReadLines enumerations (one for the
            // requested slice, a separate one just to count total lines) -- the second
            // pass re-reads and re-scans the entire file from disk again purely to
            // print the "[Showing lines X-Y of Z total]" footer, real cost on a large
            // file even when offset/limit already cover the whole thing.
            var selectedLines = new List<string>(Math.Min(limit, 4096));
            var totalLines = 0;

            foreach (var line in File.ReadLines(path))
            {
                if (totalLines >= offset && selectedLines.Count < limit)
                    selectedLines.Add($"{totalLines + 1}\t{line}");
                totalLines++;
            }

            var result = string.Join(Environment.NewLine, selectedLines);
            if (offset + limit < totalLines)
                result += $"\n\n[Showing lines {offset + 1}-{Math.Min(offset + limit, totalLines)} of {totalLines} total]";

            return ToolResult.Success(result);
        }
        catch (Exception ex)
        {
            return ToolResult.Error($"Error reading file: {ex.Message}");
        }
    }
}

/// <summary>
/// Recognises an HTML file a browser saved with "Save as" / "Web page, complete". Any one signal is enough:
/// the "saved from url" comment Chrome and Edge write near the top, SingleFile's banner comment, or a sibling
/// folder named after the page (Name_files, Name.files, Name_fichiers... or just Name) holding its resources.
/// </summary>
internal static partial class SavedWebPage
{
    public sealed record Info(string Evidence, Uri? SourceUrl);

    public static Info? Detect(string path)
    {
        var ext = Path.GetExtension(path);
        if (!ext.Equals(".html", StringComparison.OrdinalIgnoreCase) && !ext.Equals(".htm", StringComparison.OrdinalIgnoreCase))
            return null;

        var head = ReadHead(path);

        // Chrome/Edge (mark of the web): <!-- saved from url=(0043)https://example.com/page -->
        var motw = MarkOfTheWeb().Match(head);
        if (motw.Success)
            return new Info("'saved from url' comment", Uri.TryCreate(motw.Groups[1].Value, UriKind.Absolute, out var u) ? u : null);

        // SingleFile: <!-- Page saved with SingleFile \n url: https://... -->
        var single = SingleFileBanner().Match(head);
        if (single.Success)
            return new Info("SingleFile banner", Uri.TryCreate(single.Groups[1].Value, UriKind.Absolute, out var s) ? s : null);

        // Resource folder next to the page. Firefox/Chrome/Edge: "Name_files"; localized and older
        // browsers: "Name.files", "Name_fichiers", "Name_archivos"...; or the bare "Name".
        var dir = Path.GetDirectoryName(path);
        var name = Path.GetFileNameWithoutExtension(path);
        if (dir is not null && name.Length > 0)
        {
            try
            {
                foreach (var sub in Directory.EnumerateDirectories(dir))
                {
                    var subName = Path.GetFileName(sub);
                    if (subName.Equals(name, StringComparison.OrdinalIgnoreCase) ||
                        (subName.StartsWith(name, StringComparison.OrdinalIgnoreCase) &&
                         ResourceFolderSuffix().IsMatch(subName[name.Length..])))
                        return new Info($"resource folder '{subName}' beside it", null);
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return null;
    }

    private static string ReadHead(string path)
    {
        using var reader = new StreamReader(path);
        var buffer = new char[4096];
        var n = reader.Read(buffer, 0, buffer.Length);
        return new string(buffer, 0, n);
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"<!--\s*saved from url=\(\d+\)(\S+?)\s*-->", System.Text.RegularExpressions.RegexOptions.IgnoreCase)]
    private static partial System.Text.RegularExpressions.Regex MarkOfTheWeb();

    [System.Text.RegularExpressions.GeneratedRegex(@"Page saved with SingleFile\s+url:\s*(\S+)", System.Text.RegularExpressions.RegexOptions.IgnoreCase)]
    private static partial System.Text.RegularExpressions.Regex SingleFileBanner();

    [System.Text.RegularExpressions.GeneratedRegex(@"^[_. -]\p{L}{3,12}$")]
    private static partial System.Text.RegularExpressions.Regex ResourceFolderSuffix();
}
