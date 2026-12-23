using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AgentSharpLib.Tools.Implementations;

/// <summary>
/// Searches file contents for a pattern (.NET regex, one line at a time), in one file or a directory tree.
///
/// Built to be run by an agent with nobody watching, so a result is always (a) complete or resumable, (b) bounded in
/// size, and (c) honest about what it did not cover:
///  - files are read as a stream, not loaded whole;
///  - a line longer than max_line_chars is returned as the verbatim segments that hold a match, labelled with their
///    place in the line, and every match -- or matching segment -- is one step a cursor can resume from;
///  - a binary file (a NUL byte in its first 64 KB) is reported once with its match count instead of printing garbage;
///  - context lines are never printed twice, and non-adjacent groups are separated by "--" like grep;
///  - whatever was not searched, or searched with a caveat, is listed, and the last line is always a
///    machine-readable status.
/// </summary>
public class GrepTool : ToolBase
{
    /// <summary>Matches returned per call, whatever their size.</summary>
    private const int MaxMatchesPerCall = 200;

    /// <summary>Default and allowed range of one call's output size, in characters (context lines after a match may add a little).</summary>
    private const int DefaultMaxChars = 20_000, MinMaxChars = 1_000, MaxMaxChars = 100_000;

    /// <summary>
    /// A line longer than max_line_chars is shown as the segments that hold a match, each at most that long. Lines of a
    /// few thousand characters are ordinary (a long JSON record); megabyte ones are minified CSS/JS or a page on one line.
    /// </summary>
    private const int DefaultLineChars = 4_000, MinLineChars = 200, MaxLineChars = 50_000;

    /// <summary>How much of a file is looked at to decide it is binary (as grep does, a NUL byte means binary).</summary>
    private const int BinaryProbeBytes = 64 * 1024;

    public override string Name => "grep";
    public override string Description =>
        "Search file contents for a .NET regex pattern (matched one line at a time; not POSIX grep), in one file or every " +
        "file under a directory. Returns matching lines with file paths and line numbers; context_lines adds " +
        "surrounding lines, never repeated, with '--' between separate groups. Use file_pattern to filter which files a " +
        "directory search reads (e.g., '*.cs'). A browser-saved web page is searched as the same Markdown read_file " +
        "returns (raw=true searches its HTML). A line longer than max_line_chars is returned as the verbatim segments " +
        "that hold a match, labelled N[start-end/length]; together the segments tile the line exactly. A binary file " +
        "(a NUL byte near its start) is reported once, with its count of matching lines; binary_files=text searches it as " +
        "text, binary_files=skip lists it as not searched. Output is limited to max_chars. The last line is always " +
        "'[grep status: ...]': 'complete', or 'more | cursor=...' -- repeat the same call with that cursor to continue, " +
        "and every match, or matching segment of a long line, is reachable this way. Files that were not searched, or " +
        "searched with a caveat, are listed under '[not fully searched: ...]'.";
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
            context_lines = new { type = "integer", description = "Number of context lines to show before and after each match (for a long line: neighbouring segments). Default: 0" },
            cursor = new { type = "string", description = "The cursor from a previous result whose status was 'more', to continue it. Repeat the other arguments unchanged." },
            max_chars = new { type = "integer", description = $"Most characters of matches to return in one call ({MinMaxChars:N0}-{MaxMaxChars:N0}). Default: {DefaultMaxChars:N0}" },
            max_line_chars = new { type = "integer", description = $"Longest line (and longest segment of a longer line) shown whole ({MinLineChars:N0}-{MaxLineChars:N0}). Default: {DefaultLineChars:N0}" },
            binary_files = new { type = "string", @enum = new[] { "binary", "text", "skip" }, description = "How to treat a file with a NUL byte near its start: 'binary' (default) reports a match count only; 'text' searches it as text; 'skip' does not search it (it is listed)." },
            raw = new { type = "boolean", description = "Search a browser-saved .html page as raw HTML instead of its converted Markdown. Default: false" }
        },
        required = new[] { "pattern" }
    });

    public override async Task<ToolResult> ExecuteAsync(JsonElement input, CancellationToken ct = default)
    {
        var pattern = GetRequiredString(input, "pattern");
        var searchPath = GetOptionalString(input, "path") ?? ".";
        var filePattern = GetOptionalString(input, "file_pattern") ?? "*";
        var caseSensitive = GetOptionalBool(input, "case_sensitive", true);
        var contextLines = Math.Max(0, GetOptionalInt(input, "context_lines", 0));
        var cursorText = GetOptionalString(input, "cursor");
        var maxChars = Math.Clamp(GetOptionalInt(input, "max_chars", DefaultMaxChars), MinMaxChars, MaxMaxChars);
        var lineChars = Math.Clamp(GetOptionalInt(input, "max_line_chars", DefaultLineChars), MinLineChars, MaxLineChars);
        var binaryMode = (GetOptionalString(input, "binary_files") ?? "binary").ToLowerInvariant();
        var raw = GetOptionalBool(input, "raw", false);

        if (binaryMode is not ("binary" or "text" or "skip"))
            return ToolResult.Error($"binary_files must be 'binary', 'text' or 'skip', not '{binaryMode}'.");

        searchPath = ToolWorkingDirectory.ResolveExisting(searchPath);

        var isFile = File.Exists(searchPath);
        if (!isFile && !Directory.Exists(searchPath))
            return ToolResult.Error($"File or directory not found: {searchPath}");

        // A file named outright is the whole search, so file_pattern and the directory skip list don't apply.
        // It still must not report "no matches" for a file that is never read.
        if (isFile && IsBinaryExtension(searchPath))
            return ToolResult.Error($"Cannot search a binary file: {searchPath}");

        var fingerprint = Fingerprint(pattern, searchPath, filePattern, caseSensitive, raw, lineChars, contextLines, binaryMode);
        Cursor? resume = null;
        if (!string.IsNullOrWhiteSpace(cursorText))
        {
            resume = Cursor.Parse(cursorText);
            if (resume is null)
                return ToolResult.Error($"Invalid cursor '{cursorText}': pass the cursor exactly as the previous grep result gave it.");
            if (resume.Fingerprint != fingerprint)
                return ToolResult.Error("This cursor belongs to a different search (the pattern, path, file_pattern, case_sensitive, context_lines, max_line_chars, binary_files or raw changed). " +
                                        "Repeat the call unchanged with the cursor, or drop the cursor to start over.");
        }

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
            var search = new Search(new Regex(pattern, regexOptions, TimeSpan.FromSeconds(5)), contextLines, lineChars, maxChars, fingerprint);

            var filesSearched = 0;
            var skippedFolders = 0;
            var skippedBinaryExt = 0;
            var skippedBinaryContent = new List<string>();
            var unreadable = new List<string>();
            var encodingCaveat = new List<string>();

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

            // A stable order, so a cursor means the same place on the next call.
            IEnumerable<string> files = isFile ? [searchPath] : Directory.EnumerateFiles(searchPath, filePattern, enumOptions).Order(StringComparer.OrdinalIgnoreCase);

            foreach (var file in files)
            {
                ct.ThrowIfCancellationRequested();

                var rel = isFile ? Path.GetFileName(file) : Path.GetRelativePath(searchPath, file);

                // Files before the cursor were covered by an earlier page.
                if (resume is not null && string.Compare(rel, resume.Path, StringComparison.OrdinalIgnoreCase) < 0)
                    continue;

                if (!isFile && PathFilter.ShouldSkip(file, searchPath))
                {
                    skippedFolders++;
                    continue;
                }

                if (IsBinaryExtension(file))
                {
                    skippedBinaryExt++;
                    continue;
                }

                var here = resume is not null && string.Equals(rel, resume.Path, StringComparison.OrdinalIgnoreCase) ? resume : null;

                try
                {
                    var note = "";
                    IEnumerable<string>? lines = null;
                    var asBinary = false;

                    if (!raw && SavedWebPage.Detect(file) is { } saved)
                    {
                        try
                        {
                            lines = (await ReadFileTool.SavedPageToMarkdownAsync(file, saved, ct)).Split('\n');
                            note = " (saved web page, searched as Markdown)";
                        }
                        catch (Exception ex) when (ex is not OperationCanceledException)
                        {
                            // A page the converter cannot handle is still searched, as raw HTML, and the result says so.
                            note = $" (saved web page; conversion to Markdown failed: {ex.Message} -- searched as raw HTML)";
                        }
                    }

                    if (lines is null)
                    {
                        if (binaryMode != "text" && LooksBinary(file))
                        {
                            if (binaryMode == "skip")
                            {
                                skippedBinaryContent.Add(rel);
                                continue;
                            }
                            asBinary = true;
                        }
                        else
                        {
                            lines = File.ReadLines(file);
                        }
                    }

                    filesSearched++;
                    search.BeginFile(rel, note, here);

                    if (asBinary)
                        search.ScanBinary(file);
                    else
                        search.ScanLines(lines!, here);

                    if (search.InvalidUtf8)
                        encodingCaveat.Add(rel);
                }
                catch (Exception ex) when (ex is not OperationCanceledException and not RegexMatchTimeoutException)
                {
                    // Not searched, and said so: a "no matches" result must not hide a file that was never read.
                    unreadable.Add($"{rel} ({ex.GetType().Name}: {ex.Message})");
                }

                if (search.More)
                    break;
            }

            var caveats = NotFullySearched(skippedFolders, skippedBinaryExt, skippedBinaryContent, unreadable, encodingCaveat, out var caveatCount);
            var status = search.More
                ? $"[grep status: more | cursor={search.NextCursor}{(caveatCount > 0 ? $" | not_fully_searched={caveatCount}" : "")}]"
                : $"[grep status: complete{(caveatCount > 0 ? $" | not_fully_searched={caveatCount}" : "")}]";

            if (search.Emitted == 0)
            {
                var none = resume is not null
                    ? $"No more matches for '{pattern}' (searched {filesSearched} files after the cursor)."
                    : $"No matches found for '{pattern}' in {filesSearched} files.";
                return ToolResult.Success(none + caveats + "\n\n" + status);
            }

            var summary = (resume is not null ? "Continuing: " : "") + (search.More ? "showing " : "found ") +
                          $"{search.Emitted} matches in {search.FilesMatched} files (searched {filesSearched} files{(search.More ? " so far" : "")}):";
            var result = summary + "\n" + search.Output.ToString().TrimEnd('\n') + caveats + "\n\n" + status;
            return ToolResult.Success(result);
        }
        catch (RegexParseException)
        {
            return ToolResult.Error($"Invalid regex pattern: {pattern}");
        }
        catch (RegexMatchTimeoutException)
        {
            return ToolResult.Error(
                $"Regex pattern '{pattern}' took too long to match (possible catastrophic backtracking) -- try a simpler or more specific pattern.");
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
            return ToolResult.Error($"Error searching: {ex.Message}");
        }
    }

    /// <summary>
    /// One call's worth of results, written as the files are streamed. A "match" is a matching line, or one matching
    /// segment of a line longer than <see cref="LineChars"/>; each is one step a cursor can stop and resume at.
    /// </summary>
    private sealed class Search(Regex regex, int context, int lineChars, int maxChars, string fingerprint)
    {
        public readonly StringBuilder Output = new();
        public int Emitted, FilesMatched;
        public bool More, InvalidUtf8;
        public string? NextCursor;

        private string _rel = "", _note = "";
        private bool _headerWritten;
        private int _printedUpTo = -1;     // highest line index written for the current file (this call, or the cursor's)
        private bool _printedThisCall;      // anything written for the current file in this call

        public void BeginFile(string rel, string note, Cursor? resume)
        {
            _rel = rel;
            _note = note;
            _headerWritten = false;
            _printedUpTo = resume?.PrintedUpTo ?? -1;
            _printedThisCall = false;
            InvalidUtf8 = false;
        }

        /// <summary>Decides whether the next match fits; if not, stops the search and records where to resume.</summary>
        private bool TryBegin(int line, int item, int size)
        {
            if (Emitted > 0 && (Emitted >= MaxMatchesPerCall || Output.Length + size > maxChars))
            {
                More = true;
                NextCursor = new Cursor(fingerprint, line, item, _printedUpTo, _rel).Format();
                return false;
            }
            if (!_headerWritten)
            {
                Output.Append($"\n{_rel}:{_note}\n");
                _headerWritten = true;
                FilesMatched++;
            }
            return true;
        }

        /// <summary>A binary file: one result, the number of lines that match, read as raw bytes (Latin-1) so nothing fails to decode.</summary>
        public void ScanBinary(string file)
        {
            var count = 0;
            var first = 0;
            var n = 0;
            foreach (var line in File.ReadLines(file, Encoding.Latin1))
            {
                n++;
                if (!regex.IsMatch(line)) continue;
                count++;
                if (first == 0) first = n;
            }
            if (count == 0) return;

            var block = $"  binary file matches ({count} matching lines, first at line {first}; searched as raw bytes -- binary_files=text searches it as text)\n";
            if (!TryBegin(0, 0, block.Length)) return;
            Output.Append(block);
            Emitted++;
        }

        public void ScanLines(IEnumerable<string> lines, Cursor? resume)
        {
            var startLine = resume?.Line ?? 0;
            var startItem = resume?.Item ?? 0;
            var before = new Queue<(int No, string Text)>();
            var pendingAfter = 0;
            var i = -1;

            foreach (var line in lines)
            {
                i++;
                if (!InvalidUtf8 && line.Contains('\uFFFD'))
                    InvalidUtf8 = true;

                if (i >= startLine)
                {
                    if (regex.IsMatch(line))
                    {
                        pendingAfter = 0;
                        if (line.Length <= lineChars)
                        {
                            if (!(i == startLine && startItem > 0))   // else: already written by an earlier page
                            {
                                if (!EmitShort(i, line, before)) return;
                                pendingAfter = context;
                            }
                        }
                        else if (!EmitLong(i, line, i == startLine ? startItem : 0))
                        {
                            return;
                        }
                    }
                    else if (pendingAfter > 0)
                    {
                        AppendContext(Output, i, line);
                        _printedUpTo = i;
                        _printedThisCall = true;
                        pendingAfter--;
                    }
                }

                if (context > 0)
                {
                    before.Enqueue((i, line));
                    if (before.Count > context) before.Dequeue();
                }
            }
        }

        private bool EmitShort(int i, string line, Queue<(int No, string Text)> before)
        {
            var head = new StringBuilder();
            var firstCtx = before.Where(b => b.No > _printedUpTo).Select(b => b.No).DefaultIfEmpty(i).First();
            if (context > 0 && _printedThisCall && firstCtx > _printedUpTo + 1)
                head.Append("--\n");
            foreach (var (no, text) in before)
                if (no > _printedUpTo)
                    AppendContext(head, no, text);
            head.Append($"  {i + 1}: {line}\n");

            if (!TryBegin(i, 0, head.Length)) return false;
            Output.Append(head);
            Emitted++;
            _printedUpTo = i;
            _printedThisCall = true;
            return true;
        }

        /// <summary>A long line: one match per segment that holds a match (a match across a cut is in every segment it touches).</summary>
        private bool EmitLong(int i, string line, int startItem)
        {
            var segments = LongLineBreaker.Break(line, lineChars);
            var matched = new SortedSet<int>();
            foreach (Match m in regex.Matches(line))
            {
                var first = SegmentAt(segments, m.Index);
                var last = SegmentAt(segments, Math.Max(m.Index, m.Index + m.Length - 1));
                for (var k = first; k <= last; k++) matched.Add(k);
            }

            var sb = new StringBuilder();
            var item = -1;
            foreach (var k in matched)
            {
                item++;
                if (item < startItem) continue;

                sb.Clear();
                for (var c = Math.Max(0, k - context); c <= Math.Min(segments.Count - 1, k + context); c++)
                {
                    var (start, end) = segments[c];
                    sb.Append($"  {i + 1}[{start}-{end}/{line.Length}]{(c == k ? ":" : " ")} {line.AsSpan(start, end - start)}\n");
                }

                if (!TryBegin(i, item, sb.Length)) return false;
                Output.Append(sb);
                Emitted++;
                _printedThisCall = true;
            }
            _printedUpTo = i;
            return true;
        }

        /// <summary>A context line: whole when short; when long, its first segment and the count of characters that follow.</summary>
        private void AppendContext(StringBuilder sb, int index, string line)
        {
            if (line.Length <= lineChars)
            {
                sb.Append($"  {index + 1}  {line}\n");
                return;
            }
            var (start, end) = LongLineBreaker.Break(line, lineChars)[0];
            sb.Append($"  {index + 1}[{start}-{end}/{line.Length}]  {line.AsSpan(start, end - start)}  [line continues: {line.Length - end} more characters]\n");
        }
    }

    /// <summary>Where to resume: the first match not yet written, and the last line already written for that file.</summary>
    private sealed record Cursor(string Fingerprint, int Line, int Item, int PrintedUpTo, string Path)
    {
        public string Format() =>
            $"c1.{Fingerprint}.{Line}.{Item}.{PrintedUpTo}.{Convert.ToBase64String(Encoding.UTF8.GetBytes(Path)).TrimEnd('=').Replace('+', '-').Replace('/', '_')}";

        public static Cursor? Parse(string text)
        {
            var parts = text.Trim().Split('.', 6);
            if (parts.Length != 6 || parts[0] != "c1") return null;
            if (!int.TryParse(parts[2], out var line) || !int.TryParse(parts[3], out var item) || !int.TryParse(parts[4], out var printed)) return null;
            try
            {
                var b64 = parts[5].Replace('-', '+').Replace('_', '/');
                b64 = b64.PadRight(b64.Length + (4 - b64.Length % 4) % 4, '=');
                return new Cursor(parts[1], line, item, printed, Encoding.UTF8.GetString(Convert.FromBase64String(b64)));
            }
            catch (FormatException)
            {
                return null;
            }
        }
    }

    private static string Fingerprint(params object[] parts) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', parts))))[..10].ToLowerInvariant();

    /// <summary>Like grep: a NUL byte near the start means binary. A UTF-16/32 byte-order mark means text.</summary>
    private static bool LooksBinary(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var buffer = new byte[BinaryProbeBytes];
        var n = fs.Read(buffer, 0, buffer.Length);
        if (n >= 2 && ((buffer[0] == 0xFF && buffer[1] == 0xFE) || (buffer[0] == 0xFE && buffer[1] == 0xFF)))
            return false;
        return Array.IndexOf(buffer, (byte)0, 0, n) >= 0;
    }

    /// <summary>What a search left out or searched with a caveat, so "no matches" never means more than it says.</summary>
    private static string NotFullySearched(int skippedFolders, int skippedBinaryExt, List<string> skippedBinaryContent,
        List<string> unreadable, List<string> encodingCaveat, out int count)
    {
        var parts = new List<string>();
        count = 0;
        if (skippedFolders > 0) { count += skippedFolders; parts.Add($"{skippedFolders} files in skipped folders (.git, node_modules, bin, obj, .vs, .idea) -- name one of them as path to search it"); }
        if (skippedBinaryExt > 0) { count += skippedBinaryExt; parts.Add($"{skippedBinaryExt} binary files skipped by extension (exe, dll, images, pdf, office, media, fonts, archives)"); }
        if (skippedBinaryContent.Count > 0) { count += skippedBinaryContent.Count; parts.Add($"{skippedBinaryContent.Count} binary files (NUL byte) skipped by binary_files=skip: {List(skippedBinaryContent)}"); }
        if (unreadable.Count > 0) { count += unreadable.Count; parts.Add($"{unreadable.Count} unreadable files: {List(unreadable)}"); }
        if (encodingCaveat.Count > 0) { count += encodingCaveat.Count; parts.Add($"{encodingCaveat.Count} files with bytes that are not valid UTF-8 (a pattern with non-ASCII text may miss matches in them): {List(encodingCaveat)}"); }
        return parts.Count == 0 ? "" : "\n\n[not fully searched: " + string.Join("; ", parts) + "]";

        static string List(List<string> items) =>
            string.Join("; ", items.Take(20)) + (items.Count > 20 ? $"; and {items.Count - 20} more" : "");
    }

    private static int SegmentAt(List<(int Start, int End)> segments, int index)
    {
        var lo = 0;
        var hi = segments.Count - 1;
        while (lo < hi)
        {
            var mid = (lo + hi + 1) / 2;
            if (segments[mid].Start <= index) lo = mid; else hi = mid - 1;
        }
        return lo;
    }

    /// <summary>Known binary containers and media: skipped without being read (and counted), a shortcut for what the NUL probe would find.</summary>
    private static bool IsBinaryExtension(string path)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        return ext is ".exe" or ".dll" or ".pdb" or ".zip" or ".tar" or ".gz"
            or ".png" or ".jpg" or ".jpeg" or ".gif" or ".bmp" or ".ico"
            or ".pdf" or ".doc" or ".docx" or ".xls" or ".xlsx"
            or ".mp3" or ".mp4" or ".avi" or ".mov"
            or ".woff" or ".woff2" or ".ttf" or ".eot";
    }
}
