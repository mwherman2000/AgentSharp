using System.Text.Json;
using System.Text.RegularExpressions;

namespace AgentSharpLib.Tools.Implementations;

/// <summary>
/// Searches file contents for a pattern (regex supported).
/// Returns matching lines with file paths and line numbers.
/// </summary>
public class GrepTool : ToolBase
{
    public override string Name => "grep";
    public override string Description =>
        "Search file contents for a pattern (supports regex), in one file or every file under a directory. " +
        "Returns matching lines with file paths and line numbers. Use file_pattern to filter which files " +
        "a directory search reads (e.g., '*.cs').";
    public override ToolRiskLevel RiskLevel => ToolRiskLevel.ReadOnly;

    protected override JsonElement BuildInputSchema() => SchemaFrom(new
    {
        type = "object",
        properties = new
        {
            pattern = new { type = "string", description = "Regex pattern to search for" },
            path = new { type = "string", description = "File or directory to search. Default: current directory" },
            file_pattern = new { type = "string", description = "Glob pattern for files to search (e.g., '*.cs', '*.json'). Default: '*'" },
            case_sensitive = new { type = "boolean", description = "Case-sensitive search. Default: true" },
            context_lines = new { type = "integer", description = "Number of context lines to show around matches. Default: 0" }
        },
        required = new[] { "pattern" }
    });

    public override Task<ToolResult> ExecuteAsync(JsonElement input, CancellationToken ct = default)
    {
        var pattern = GetRequiredString(input, "pattern");
        var searchPath = GetOptionalString(input, "path") ?? ".";
        var filePattern = GetOptionalString(input, "file_pattern") ?? "*";
        var caseSensitive = GetOptionalBool(input, "case_sensitive", true);
        var contextLines = GetOptionalInt(input, "context_lines", 0);

        searchPath = Path.GetFullPath(searchPath);

        var isFile = File.Exists(searchPath);
        if (!isFile && !Directory.Exists(searchPath))
            return Task.FromResult(ToolResult.Error($"File or directory not found: {searchPath}"));

        // A file named outright is the whole search, so file_pattern and the directory skip list don't apply.
        // It still must not report "no matches" for a file that is never read.
        if (isFile && IsBinaryFile(searchPath))
            return Task.FromResult(ToolResult.Error($"Cannot search a binary file: {searchPath}"));

        try
        {
            var regexOptions = RegexOptions.Compiled;
            if (!caseSensitive)
                regexOptions |= RegexOptions.IgnoreCase;

            // pattern is arbitrary text from the model, not a vetted regex -- a
            // catastrophic-backtracking pattern (e.g. something equivalent to
            // (a+)+$) matched against a non-matching line would otherwise hang this
            // synchronous loop indefinitely with no way to cancel it, since neither
            // Regex nor the loop below previously checked ct at all.
            var regex = new Regex(pattern, regexOptions, TimeSpan.FromSeconds(5));
            var results = new List<string>();
            int totalMatches = 0;
            int filesSearched = 0;
            int filesMatched = 0;
            const int maxResults = 200;

            // IgnoreInaccessible (default true on this overload) so one unreadable
            // directory in the tree doesn't throw out of the enumerator and fail
            // the whole search -- the per-file try/catch below only covers files
            // already yielded, not the walk itself. AttributesToSkip cleared to
            // keep searching hidden/system files as before.
            var enumOptions = new EnumerationOptions
            {
                RecurseSubdirectories = true,
                IgnoreInaccessible = true,
                AttributesToSkip = 0
            };

            var files = isFile ? [searchPath] : Directory.EnumerateFiles(searchPath, filePattern, enumOptions);

            foreach (var file in files)
            {
                ct.ThrowIfCancellationRequested();

                if (!isFile && PathFilter.ShouldSkip(file, searchPath))
                    continue;

                if (IsBinaryFile(file))
                    continue;

                filesSearched++;

                try
                {
                    var lines = File.ReadAllLines(file);
                    var fileHasMatch = false;
                    var relativePath = isFile ? Path.GetFileName(file) : Path.GetRelativePath(searchPath, file);

                    for (int i = 0; i < lines.Length && totalMatches < maxResults; i++)
                    {
                        if (regex.IsMatch(lines[i]))
                        {
                            if (!fileHasMatch)
                            {
                                results.Add($"\n{relativePath}:");
                                fileHasMatch = true;
                                filesMatched++;
                            }

                            // Context before
                            for (int j = Math.Max(0, i - contextLines); j < i; j++)
                                results.Add($"  {j + 1}  {lines[j]}");

                            // Match line
                            results.Add($"  {i + 1}: {lines[i]}");

                            // Context after
                            for (int j = i + 1; j <= Math.Min(lines.Length - 1, i + contextLines); j++)
                                results.Add($"  {j + 1}  {lines[j]}");

                            totalMatches++;
                        }
                    }
                }
                catch
                {
                    // Skip files we can't read (binary, locked, etc.)
                }

                if (totalMatches >= maxResults)
                    break;
            }

            if (totalMatches == 0)
                return Task.FromResult(ToolResult.Success(
                    $"No matches found for '{pattern}' in {filesSearched} files."));

            var summary = $"Found {totalMatches} matches in {filesMatched} files (searched {filesSearched} files):";
            if (totalMatches >= maxResults)
                summary += $" [truncated at {maxResults} results]";

            return Task.FromResult(ToolResult.Success(summary + "\n" + string.Join("\n", results)));
        }
        catch (RegexParseException)
        {
            return Task.FromResult(ToolResult.Error($"Invalid regex pattern: {pattern}"));
        }
        catch (RegexMatchTimeoutException)
        {
            return Task.FromResult(ToolResult.Error(
                $"Regex pattern '{pattern}' took too long to match (possible catastrophic backtracking) -- try a simpler or more specific pattern."));
        }
        catch (OperationCanceledException)
        {
            // Let cancellation (e.g. Ctrl+C) propagate to ToolRegistry/AgentLoop
            // instead of being swallowed into a "failed search" error result --
            // the generic catch below would otherwise catch this too, since
            // OperationCanceledException derives from Exception.
            throw;
        }
        catch (Exception ex)
        {
            return Task.FromResult(ToolResult.Error($"Error searching: {ex.Message}"));
        }
    }

    private static bool IsBinaryFile(string path)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        return ext is ".exe" or ".dll" or ".pdb" or ".zip" or ".tar" or ".gz"
            or ".png" or ".jpg" or ".jpeg" or ".gif" or ".bmp" or ".ico"
            or ".pdf" or ".doc" or ".docx" or ".xls" or ".xlsx"
            or ".mp3" or ".mp4" or ".avi" or ".mov"
            or ".woff" or ".woff2" or ".ttf" or ".eot";
    }
}
