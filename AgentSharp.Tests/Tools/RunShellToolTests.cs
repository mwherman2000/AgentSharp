using System.Diagnostics;
using System.Text.Json;
using AgentSharpLib.Tools.Implementations;

namespace AgentSharp.Tests.Tools;

public class RunShellToolTests
{
    [Theory]
    [InlineData("dotnet build > nul 2>&1", "dotnet build > /dev/null 2>&1")]
    [InlineData("dotnet build >nul", "dotnet build >/dev/null")]
    [InlineData("dotnet build 2>nul", "dotnet build 2>/dev/null")]
    [InlineData("rm nul", "rm nul")]
    public void NormalizeNullDevice_RewritesNulToDevNull_ForPosixShells(string command, string expected)
    {
        var result = RunShellTool.NormalizeNullDevice(command, usesPosixShell: true);

        Assert.Equal(expected, result);
    }

    [Theory]
    [InlineData("dotnet build > /dev/null 2>&1", "dotnet build > $null 2>&1")]
    [InlineData("dotnet build 2>nul", "dotnet build 2>$null")]
    [InlineData("rm /dev/null", "rm /dev/null")]
    public void NormalizeNullDevice_RewritesToDollarNull_ForPowerShell(string command, string expected)
    {
        var result = RunShellTool.NormalizeNullDevice(command, usesPosixShell: false);

        Assert.Equal(expected, result);
    }

    [Fact]
    public void TruncateOutput_ShortOutput_ReturnedUnchanged()
    {
        var s = new string('x', 500);
        Assert.Equal(s, RunShellTool.TruncateOutput(s, maxLength: 1000));
    }

    [Fact]
    public void TruncateOutput_LongOutput_KeepsBothHeadAndTail()
    {
        // The line that explains a build/test failure is at the very end -- a
        // head-only cut drops it and the model can't ask for the rest.
        var body = new string('.', 50_000);
        var output = "START_OF_OUTPUT" + body + "REAL_ERROR_AT_THE_END";

        var truncated = RunShellTool.TruncateOutput(output, maxLength: 10_000);

        Assert.True(truncated.Length < output.Length);
        Assert.Contains("START_OF_OUTPUT", truncated);
        Assert.Contains("REAL_ERROR_AT_THE_END", truncated);
        Assert.Contains("omitted", truncated);
    }

    [Fact]
    public void GetShellCommand_NeverSelectsCmd()
    {
        var (shell, args) = RunShellTool.GetShellCommand("dotnet build > nul 2>&1");

        Assert.DoesNotContain("cmd.exe", shell, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(shell.EndsWith("pwsh.exe", StringComparison.OrdinalIgnoreCase) ? "$null" : "/dev/null", args);
    }

    [Theory]
    [InlineData(@"C:\Program Files\Git\bin\bash.exe", "Git Bash")]
    [InlineData(@"C:\Windows\System32\bash.exe", "WSL")]
    [InlineData(@"C:\Program Files\PowerShell\7\pwsh.exe", "PowerShell 7")]
    [InlineData("/bin/bash", "bash")]
    [InlineData(null, "No shell")]
    public void ShellGuidance_NamesTheShell(string? shell, string expected)
    {
        Assert.Contains(expected, RunShellTool.ShellGuidance(shell));
    }

    [Fact]
    public async Task ExecuteAsync_PassesQuotesAndBackslashesThroughUnchanged()
    {
        if (RunShellTool.FindShell()!.EndsWith("pwsh.exe", StringComparison.OrdinalIgnoreCase)) return;
        var input = JsonSerializer.SerializeToElement(new { command = """printf '%s' 'a \"b\" c\d "e\\" f\'""" });

        var result = await new RunShellTool().ExecuteAsync(input);

        Assert.Contains("""a \"b\" c\d "e\\" f\""", result.Output);
    }

    [Fact]
    public async Task BuildArguments_PowerShell_RunsQuotedCommand()
    {
        const string pwsh = @"C:\Program Files\PowerShell\7\pwsh.exe";
        if (!File.Exists(pwsh)) return;

        var args = RunShellTool.BuildArguments(pwsh, """Write-Output "two  words C:\dir\"; Get-Date > nul""");
        using var process = Process.Start(new ProcessStartInfo(pwsh, args) { RedirectStandardOutput = true })!;
        var output = await process.StandardOutput.ReadToEndAsync();
        await process.WaitForExitAsync();

        Assert.Equal(@"two  words C:\dir\", output.Trim());
        Assert.Equal(0, process.ExitCode);
    }

    [Fact]
    public async Task ExecuteAsync_Timeout_ReturnsPartialOutput()
    {
        var command = RunShellTool.FindShell()!.EndsWith("pwsh.exe", StringComparison.OrdinalIgnoreCase)
            ? "Write-Output before-the-stall; Start-Sleep 20"
            : "echo before-the-stall; sleep 20";
        var input = JsonSerializer.SerializeToElement(new { command, timeout_ms = 5_000 });

        var result = await new RunShellTool().ExecuteAsync(input);

        Assert.True(result.IsError);
        Assert.Contains("timed out", result.Output);
        Assert.Contains("before-the-stall", result.Output);
    }
}
