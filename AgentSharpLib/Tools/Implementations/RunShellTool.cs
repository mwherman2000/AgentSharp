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
            working_directory = new { type = "string", description = "Working directory for the command. Default: current directory" },
            timeout_ms = new { type = "integer", description = "Timeout in milliseconds. Default: 30000 (30 seconds)" }
        },
        required = new[] { "command" }
    });

    public override async Task<ToolResult> ExecuteAsync(JsonElement input, CancellationToken ct = default)
    {
        var command = GetRequiredString(input, "command");
        var workingDir = GetOptionalString(input, "working_directory") ?? Directory.GetCurrentDirectory();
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

        Process? process = null;
        try
        {
            // Determine shell based on OS
            var (shell, shellArgs) = GetShellCommand(command);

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
                    Snapshot(stderrBuffer)));
            }

            await Task.WhenAll(stdoutTask, stderrTask);

            var output = FormatResult(
                workingDirDisplay,
                $"Exit code: {process.ExitCode}",
                Snapshot(stdoutBuffer),
                Snapshot(stderrBuffer));

            return process.ExitCode == 0
                ? ToolResult.Success(output)
                : ToolResult.Error(output);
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
            output.AppendLine(TruncateOutput(stdout));
        }

        if (!string.IsNullOrWhiteSpace(stderr))
        {
            output.AppendLine("\n--- stderr ---");
            output.AppendLine(TruncateOutput(stderr));
        }

        return output.ToString();
    }

    /// <summary>
    /// Tells the model which shell its command will run in. Without this a model
    /// on Windows tends to write cmd.exe syntax, which Git Bash misreads -- e.g.
    /// "find /c" searches the whole C: drive instead of counting lines.
    /// </summary>
    internal static string ShellGuidance(string? shell)
    {
        if (shell is null)
            return NoShellMessage;

        if (IsPowerShell(shell))
            return "The shell is PowerShell 7 (pwsh), not cmd.exe or bash: use PowerShell commands and syntax.";

        if (shell.EndsWith(@"System32\bash.exe", StringComparison.OrdinalIgnoreCase))
            return "The shell is bash under WSL, not cmd.exe or PowerShell: use Unix commands and syntax. " +
                   "Windows drives are mounted as /mnt/c/...";

        if (shell.EndsWith("bash.exe", StringComparison.OrdinalIgnoreCase))
            return "The shell is Git Bash on Windows, not cmd.exe or PowerShell: use Unix commands and syntax, " +
                   "with forward slashes in paths (C:/dir/file). Do not use cmd.exe commands such as " +
                   "dir /b, findstr or find /c (here find is Unix find, and /c is the whole C: drive).";

        return "The shell is bash: use Unix commands and syntax.";
    }

    private const string NoShellMessage =
        "No shell is available: install Git for Windows (for bash) or PowerShell 7 (pwsh).";

    /// <summary>
    /// The shell commands run in, or null if there is none. bash everywhere; on
    /// Windows, PowerShell 7 if no bash is installed. cmd.exe is never used.
    /// </summary>
    internal static string? FindShell() =>
        OperatingSystem.IsWindows() ? FindBashOnWindows() ?? FindPwshOnWindows() : "/bin/bash";

    internal static (string shell, string args) GetShellCommand(string command)
    {
        var shell = FindShell() ?? throw new InvalidOperationException(NoShellMessage);
        return (shell, BuildArguments(shell, command));
    }

    internal static string BuildArguments(string shell, string command)
    {
        var isPowerShell = IsPowerShell(shell);
        var quoted = QuoteArgument(NormalizeNullDevice(command, usesPosixShell: !isPowerShell));
        return isPowerShell
            ? $"-NoLogo -NoProfile -NonInteractive -Command {quoted}"
            : $"-c {quoted}";
    }

    private static bool IsPowerShell(string shell) =>
        shell.EndsWith("pwsh.exe", StringComparison.OrdinalIgnoreCase);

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
    /// Rewrites the null-device target of a redirection (e.g. "&gt; nul" or "&gt; /dev/null")
    /// to match the name understood by the shell that will actually run the command:
    /// /dev/null for bash, $null for PowerShell.
    /// Only touches redirection targets (preceded by '&gt;' or '&amp;'), so a literal file
    /// named "nul" referenced elsewhere in the command (e.g. "rm nul") is left alone.
    /// </summary>
    internal static string NormalizeNullDevice(string command, bool usesPosixShell)
    {
        return usesPosixShell
            ? NulRedirect().Replace(command, "$1/dev/null")
            : AnyNullRedirect().Replace(command, "$1$$null");
    }

    [GeneratedRegex(@"([>&]\s*)nul\b", RegexOptions.IgnoreCase)]
    private static partial Regex NulRedirect();

    [GeneratedRegex(@"(>\s*)(?:nul|/dev/null)\b", RegexOptions.IgnoreCase)]
    private static partial Regex AnyNullRedirect();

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

    private static string? FindPwshOnWindows()
    {
        var onPath = (Environment.GetEnvironmentVariable("PATH") ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(dir => Path.Combine(dir, "pwsh.exe"));

        return onPath
            .Prepend(Environment.ExpandEnvironmentVariables(@"%ProgramFiles%\PowerShell\7\pwsh.exe"))
            .FirstOrDefault(File.Exists);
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
