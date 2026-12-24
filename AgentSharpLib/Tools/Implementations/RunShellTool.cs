using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AgentSharpLib.Tools.Implementations;

/// <summary>
/// Executes a shell command and returns its output.
/// Always classified as Destructive -- requires user approval.
/// Supports timeout to prevent runaway processes.
/// </summary>
public partial class RunShellTool : ToolBase
{
    public override string Name => "run_shell";
    public override string Description =>
        "Execute a shell command and return its stdout and stderr. " +
        ShellGuidance(FindShell()) + " " +
        "Set shell to \"powershell\" to run the command in PowerShell (pwsh) instead of bash: the command text is passed to it as it is, with no bash quoting in the way " +
        "(in bash, \"$x\" is expanded before pwsh sees it). " +
        "With shell set to powershell, write the PowerShell itself: do not wrap it in another powershell or pwsh -Command \"...\", because the outer PowerShell expands $ inside double quotes and \\\" is not an escape in PowerShell " +
        "(run a script with pwsh -File ./x.ps1 or & ./x.ps1). " +
        "Bash flags do not work there: ls is Get-ChildItem, so use Get-ChildItem -Force, not ls -la. " +
        "Start PowerShell scripts with pwsh, not powershell: powershell is Windows PowerShell 5.1, where $PSScriptRoot is empty in a param() default if the script has [CmdletBinding()] " +
        "(set such a default after the param block instead), and where a [bool] parameter cannot be given through -File (use a [switch]). " +
        "Commands run in the current working directory. " +
        "Use timeout_ms to limit execution time (default: 30 seconds). " +
        "This tool requires user approval before execution.";
    public override ToolRiskLevel RiskLevel => ToolRiskLevel.Destructive;

    protected override JsonElement BuildInputSchema() => SchemaFrom(new
    {
        type = "object",
        properties = new
        {
            command = new { type = "string", description = "The shell command to execute" },
            shell = new { type = "string", @enum = new[] { "bash", "powershell" }, description = "Optional, default bash: powershell runs the command in PowerShell (pwsh), exactly as written" },
            working_directory = new { type = "string", description = "Working directory for the command. Default: current directory" },
            timeout_ms = new { type = "integer", description = "Timeout in milliseconds. Default: 30000 (30 seconds)" }
        },
        required = new[] { "command" }
    });

    public override async Task<ToolResult> ExecuteAsync(JsonElement input, CancellationToken ct = default)
    {
        var command = GetRequiredString(input, "command");
        var workingDir = GetOptionalString(input, "working_directory") is { } asked
            ? ToolWorkingDirectory.ResolveExisting(asked)
            : ToolWorkingDirectory.Current;
        // Reported back in every result so a model can see the shell's actual
        // starting directory. The file tools resolve relative paths against this
        // same directory -- but a `cd` *inside* the command string moves the shell
        // somewhere else for the rest of the command, so a file written by
        // write_file("x") and then looked for by a cd'd script won't line up.
        // Surfacing both halves lets the model spot that instead of concluding the
        // write silently failed and retrying it forever.
        var workingDirDisplay = Path.GetFullPath(workingDir);
        // Clamped to a sane minimum so a bad/negative timeout_ms from the model can't
        // reach CancellationTokenSource.CancelAfter, which throws ArgumentOutOfRangeException
        // for any value < -1 -- previously that exception fell into the generic catch
        // below, which returns an error but never kills the process already started
        // on line below, orphaning it with nothing left tracking it.
        var timeoutMs = Math.Max(GetOptionalInt(input, "timeout_ms", 30_000), 1);

        if (!WantsPowerShell(GetOptionalString(input, "shell")) && BashWouldExpandPowerShell(command))
            return ToolResult.Error(BashExpandsPowerShellMessage);

        Process? process = null;
        try
        {
            // Determine shell based on OS
            var (shell, shellArgs) = GetShellCommand(command, GetOptionalString(input, "shell"));

            process = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = shell,
                    Arguments = shellArgs,
                    WorkingDirectory = workingDir,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                }
            };

            process.Start();

            // Read stdout and stderr concurrently, into buffers that can still be
            // read if the command times out before either stream closes.
            var stdoutBuffer = new System.Text.StringBuilder();
            var stderrBuffer = new System.Text.StringBuilder();
            var stdoutTask = PumpAsync(process.StandardOutput, stdoutBuffer, ct);
            var stderrTask = PumpAsync(process.StandardError, stderrBuffer, ct);

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(timeoutMs);

            try
            {
                await process.WaitForExitAsync(cts.Token);
            }
            catch (OperationCanceledException)
            {
                try { process.Kill(true); } catch { }

                // Distinguish the caller's cancellation (Ctrl+C) from this method's
                // own timeout (cts.CancelAfter): only the former should abort the
                // turn -- the latter is a normal, reportable tool failure.
                if (ct.IsCancellationRequested)
                    throw;

                // Let the pipes drain, but don't wait forever: a grandchild that
                // survived the kill can hold them open.
                await Task.WhenAny(Task.WhenAll(stdoutTask, stderrTask), Task.Delay(1_000, ct));

                return ToolResult.Error(FormatResult(
                    workingDirDisplay,
                    $"Command timed out after {timeoutMs}ms (any output below is partial)",
                    Snapshot(stdoutBuffer),
                    Snapshot(stderrBuffer)) + TimeoutHint);
            }

            await Task.WhenAll(stdoutTask, stderrTask);

            var output = FormatResult(
                workingDirDisplay,
                $"Exit code: {process.ExitCode}",
                Snapshot(stdoutBuffer),
                Snapshot(stderrBuffer));

            return process.ExitCode == 0
                ? ToolResult.Success(output)
                : ToolResult.Error(output + AlreadyThereHint(command, workingDirDisplay) + StorePythonHint(output));
        }
        catch (OperationCanceledException)
        {
            // Propagate so the parent agent loop stops the turn instead of
            // reporting cancellation to the LLM as a failed command.
            throw;
        }
        catch (Exception ex)
        {
            // Belt and suspenders alongside the timeout-path Kill() above: any other
            // unexpected failure after Start() (e.g. a stdout/stderr read fault) must
            // not leave the child process running with nothing left tracking it.
            // HasExited itself throws if the process was never started, so the check
            // and the kill both need to be inside the swallowing try.
            if (process is not null)
            {
                try { if (!process.HasExited) process.Kill(true); } catch { }
            }
            return ToolResult.Error($"Error executing command: {ex.Message}");
        }
        finally
        {
            process?.Dispose();
        }
    }

    private static async Task PumpAsync(StreamReader reader, System.Text.StringBuilder buffer, CancellationToken ct)
    {
        var chunk = new char[4096];
        int read;
        while ((read = await reader.ReadAsync(chunk.AsMemory(), ct)) > 0)
        {
            lock (buffer) buffer.Append(chunk, 0, read);
        }
    }

    private static string Snapshot(System.Text.StringBuilder buffer)
    {
        lock (buffer) return buffer.ToString();
    }

    private static string FormatResult(string workingDir, string status, string stdout, string stderr)
    {
        var output = new System.Text.StringBuilder();
        output.AppendLine($"Working directory: {workingDir}");
        output.AppendLine(status);

        if (!string.IsNullOrWhiteSpace(stdout))
        {
            output.AppendLine("\n--- stdout ---");
            output.AppendLine(TruncateOutput(StripAnsi(stdout)));
        }

        if (!string.IsNullOrWhiteSpace(stderr))
        {
            output.AppendLine("\n--- stderr ---");
            output.AppendLine(TruncateOutput(StripAnsi(stderr)));
        }

        return output.ToString();
    }

    /// <summary>Added to the result of a command that ran out of time: a model tends to retry it with a longer limit when it was waiting, not slow.</summary>
    internal const string TimeoutHint =
        "\nHint: the command may be waiting for input or for a window to close. Make it exit on its own " +
        "(in Tcl, end a script that loads Tk with exit), or raise timeout_ms if it is just slow.";

    /// <summary>Added when a command failed on the Microsoft Store's placeholder for Python: the tool's description warns of it, and models still run python3.</summary>
    internal static string StorePythonHint(string output) =>
        output.Contains("Python was not found; run without arguments to install from the Microsoft Store", StringComparison.Ordinal)
            ? "\nHint: python3 here is only the Microsoft Store's placeholder. Run the same command with python in place of python3 (or py -3)."
            : "";

    /// <summary>
    /// A note for a failed command that begins by changing into the folder it already started in, by a relative path such as
    /// "cd out/robin" from .../out/robin: the cd fails there, and what follows it never runs. Empty otherwise.
    /// </summary>
    internal static string AlreadyThereHint(string command, string workingDir)
    {
        var match = LeadingChangeDirectory().Match(command);
        if (!match.Success) return "";
        var target = match.Groups["target"].Value;
        if (Path.IsPathRooted(target) || Directory.Exists(Path.Combine(workingDir, target))) return "";

        var wanted = Segments(target).SkipWhile(s => s == ".").ToArray();
        var actual = Segments(workingDir);
        if (wanted.Length == 0 || !actual.TakeLast(wanted.Length).SequenceEqual(wanted, StringComparer.OrdinalIgnoreCase)) return "";

        return $"\nHint: the command already started in {workingDir}, so changing to \"{target}\" from there looks for a folder that does not exist. " +
               "Run the command again without that cd.";

        static string[] Segments(string path) => path.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
    }

    [GeneratedRegex("""^\s*(?:cd(?:\s+/d)?|pushd|Set-Location)\s+(?:"(?<target>[^"\n]+)"|'(?<target>[^'\n]+)'|(?<target>[^\s;&|"']+))""", RegexOptions.IgnoreCase)]
    private static partial Regex LeadingChangeDirectory();

    private const string BashExpandsPowerShellMessage =
        "Not run: this is bash, and it would expand the $ inside the double-quoted pwsh -Command script before PowerShell saw it. " +
        "Call run_shell again with shell set to \"powershell\" and pass only the PowerShell script as the command.";

    /// <summary>Whether a bash command hands pwsh or powershell a double-quoted -Command script with a $ that bash would expand.</summary>
    internal static bool BashWouldExpandPowerShell(string command) =>
        PowerShellDoubleQuotedScript().Matches(command).Any(match => UnescapedDollar().IsMatch(match.Groups["script"].Value));

    // pwsh or powershell where a command starts, any options, then -c / -Command and a double-quoted script.
    [GeneratedRegex("""(?:^|[;&|(\n])\s*(?:"[^"\n]*[\\/]|[^\s"';&|]*[\\/])?(?:pwsh|powershell)(?:\.exe)?"?(?:\s+[^\s"';&|]+)*?\s+-(?:c|command)\s+"(?<script>(?:\\.|[^"\\])*)["]""", RegexOptions.IgnoreCase)]
    private static partial Regex PowerShellDoubleQuotedScript();

    [GeneratedRegex("""(?<!\\)(?:\\\\)*\$[A-Za-z0-9_{(?]""")]
    private static partial Regex UnescapedDollar();

    /// <summary>Removes terminal color and cursor codes, which PowerShell writes into its error text.</summary>
    internal static string StripAnsi(string text) => AnsiCode().Replace(text, "");

    [GeneratedRegex("""\x1B\[[0-?]*[ -/]*[@-~]""")]
    private static partial Regex AnsiCode();

    /// <summary>
    /// Tells the model which shell its command will run in. Without this a model
    /// on Windows tends to write cmd.exe syntax, which Git Bash misreads -- e.g.
    /// "find /c" searches the whole C: drive instead of counting lines.
    /// </summary>
    internal static string ShellGuidance(string? shell)
    {
        if (shell is null)
            return NoShellMessage;

        if (shell.EndsWith(@"System32\bash.exe", StringComparison.OrdinalIgnoreCase))
            return "The shell is bash under WSL, not cmd.exe or PowerShell: use Unix commands and syntax. " +
                   "Windows drives are mounted as /mnt/c/...";

        if (shell.EndsWith("bash.exe", StringComparison.OrdinalIgnoreCase))
            return "The shell is Git Bash on Windows, not cmd.exe or PowerShell: use Unix commands and syntax, " +
                   "with forward slashes in paths (C:/dir/file); an unquoted backslash is eaten by bash, so .\\x.ps1 reaches the program as .x.ps1 (write ./x.ps1). Do not use cmd.exe commands such as " +
                   "dir /b, findstr or find /c (here find is Unix find, and /c is the whole C: drive). " +
                   "Run Python as python, not python3: on Windows python3 is usually the Microsoft Store stub, which fails with exit code 49 (\"Python was not found\").";

        return "The shell is bash: use Unix commands and syntax.";
    }

    private const string NoShellMessage =
        "No shell is available: install Git for Windows, which provides bash.";

    /// <summary>
    /// The shell commands run in, or null if there is none. Always bash: cmd.exe
    /// and PowerShell are never used.
    /// </summary>
    internal static string? FindShell() =>
        OperatingSystem.IsWindows() ? FindBashOnWindows() : "/bin/bash";

    /// <summary>The shell's name and path, for a host to show beside a run_shell call.</summary>
    public static string ShellLabel => LabelFor(FindShell());

    internal static string LabelFor(string? shell)
    {
        if (shell is null)
            return "none found";

        var name = shell.EndsWith(@"System32\bash.exe", StringComparison.OrdinalIgnoreCase) ? "WSL bash"
            : shell.EndsWith("bash.exe", StringComparison.OrdinalIgnoreCase) ? "Git Bash"
            : "bash";
        return $"{name} ({shell})";
    }

    /// <summary>Whether the call asks for PowerShell ("powershell", "pwsh" or "ps", any case).</summary>
    internal static bool WantsPowerShell(string? shell) =>
        shell is not null && (shell.Trim().Equals("powershell", StringComparison.OrdinalIgnoreCase) || shell.Trim().Equals("pwsh", StringComparison.OrdinalIgnoreCase)
                              || shell.Trim().Equals("ps", StringComparison.OrdinalIgnoreCase));

    /// <summary>PowerShell 7 (pwsh) from the PATH, else Windows PowerShell; null if neither is installed.</summary>
    internal static string? FindPowerShell()
    {
        var names = OperatingSystem.IsWindows() ? new[] { "pwsh.exe", "powershell.exe" } : new[] { "pwsh" };
        foreach (var name in names)
            foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                try { var path = Path.Combine(dir.Trim().Trim('"'), name); if (File.Exists(path)) return path; } catch (ArgumentException) { /* a bad PATH entry */ }
            }
        return null;
    }

    /// <summary>"PowerShell (path)" or "PowerShell (none found)", for a host to show beside a run_shell call that asked for it.</summary>
    public static string PowerShellLabel => $"PowerShell ({FindPowerShell() ?? "none found"})";

    /// <summary>The shell a run_shell call will use, named for people: from the call's own input summary ("Run (PowerShell): ...") or the default.</summary>
    public static string LabelForSummary(string summary) =>
        summary.StartsWith(PowerShellSummaryPrefix, StringComparison.Ordinal) ? PowerShellLabel : ShellLabel;

    /// <summary>What an input summary of a run_shell call that asked for PowerShell starts with (the approval prompt and the tool line show it).</summary>
    public const string PowerShellSummaryPrefix = "Run (PowerShell):";

    internal static (string shell, string args) GetShellCommand(string command, string? shellName)
    {
        if (!WantsPowerShell(shellName)) return GetShellCommand(command);
        var powershell = FindPowerShell() ?? throw new InvalidOperationException("PowerShell is not installed: pwsh (or powershell.exe) was not found on the PATH.");
        // -EncodedCommand takes the script as Base64 of UTF-16LE: nothing in it is touched by any quoting, here or in a shell.
        // -OutputFormat Text: with an encoded command, redirected errors would otherwise come back as CLIXML.
        var encoded = Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(command));
        return (powershell, $"-NoLogo -NoProfile -NonInteractive -OutputFormat Text -EncodedCommand {encoded}");
    }

    /// <summary>
    /// The pwsh (or Windows PowerShell) command line that runs the script as written in a new session of the user's own, for a person typing !command:
    /// the profile is loaded and the session is interactive. The script is passed encoded, so no quoting can change it.
    /// </summary>
    public static (string shell, string args) GetUserPowerShellCommand(string script)
    {
        var powershell = FindPowerShell() ?? throw new InvalidOperationException("PowerShell is not installed: pwsh (or powershell.exe) was not found on the PATH.");
        var encoded = Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(script));
        return (powershell, $"-NoLogo -EncodedCommand {encoded}");
    }

    internal static (string shell, string args) GetShellCommand(string command)
    {
        var shell = FindShell() ?? throw new InvalidOperationException(NoShellMessage);
        return (shell, $"-c {QuoteArgument(NormalizeNullDevice(command))}");
    }

    /// <summary>
    /// Quotes one argument for ProcessStartInfo.Arguments: backslashes are literal
    /// except in front of a quote, where each one has to be doubled.
    /// </summary>
    private static string QuoteArgument(string value)
    {
        var escaped = BackslashesBeforeQuote().Replace(value, "$1$1\\\"");
        escaped = TrailingBackslashes().Replace(escaped, "$1$1");
        return $"\"{escaped}\"";
    }

    [GeneratedRegex("(\\\\*)\"")]
    private static partial Regex BackslashesBeforeQuote();

    [GeneratedRegex(@"(\\+)$")]
    private static partial Regex TrailingBackslashes();

    /// <summary>
    /// Rewrites a redirection to cmd.exe's null device ("&gt; nul") to /dev/null,
    /// so bash doesn't create a literal file named "nul" if the model emits Windows syntax.
    /// Only touches redirection targets (preceded by '&gt;' or '&amp;'), so a literal file
    /// named "nul" referenced elsewhere in the command (e.g. "rm nul") is left alone.
    /// </summary>
    internal static string NormalizeNullDevice(string command) =>
        NulRedirect().Replace(command, "$1/dev/null");

    [GeneratedRegex(@"([>&]\s*)nul\b", RegexOptions.IgnoreCase)]
    private static partial Regex NulRedirect();

    private static string? FindBashOnWindows()
    {
        var candidates = new[]
        {
            @"C:\Program Files\Git\bin\bash.exe",
            @"C:\Program Files (x86)\Git\bin\bash.exe",
            Environment.ExpandEnvironmentVariables(@"%LOCALAPPDATA%\Programs\Git\bin\bash.exe"),
            @"C:\Windows\System32\bash.exe", // WSL
        };

        return candidates.FirstOrDefault(File.Exists);
    }

    /// <summary>
    /// Keeps the head *and* the tail of over-long output rather than just the head.
    /// Build errors, failing test summaries and stack traces put the line that
    /// actually explains the failure at the very end -- a head-only cut hands the
    /// model a wall of progress noise with the real error dropped, and it can't ask
    /// for the rest. Splitting the budget keeps both the start and that trailing
    /// diagnostic.
    /// </summary>
    internal static string TruncateOutput(string output, int maxLength = 10_000)
    {
        if (output.Length <= maxLength)
            return output;

        var headLen = maxLength * 3 / 5;
        var tailLen = maxLength - headLen;
        var omitted = output.Length - headLen - tailLen;
        return output[..headLen]
            + $"\n\n[... {omitted} characters omitted -- showing first {headLen} and last {tailLen} ...]\n\n"
            + output[^tailLen..];
    }
}
