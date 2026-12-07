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
    public void NormalizeNullDevice_RewritesNulToDevNull(string command, string expected)
    {
        var result = RunShellTool.NormalizeNullDevice(command);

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
    public void GetShellCommand_SelectsBash()
    {
        var (shell, args) = RunShellTool.GetShellCommand("dotnet build > nul 2>&1");

        Assert.Contains("bash", shell);
        Assert.Contains("> /dev/null 2>&1", args);
    }

    [Theory]
    [InlineData(@"C:\Program Files\Git\bin\bash.exe", "Git Bash")]
    [InlineData(@"C:\Windows\System32\bash.exe", "WSL")]
    [InlineData("/bin/bash", "bash")]
    [InlineData(null, "No shell")]
    public void ShellGuidance_NamesTheShell(string? shell, string expected)
    {
        Assert.Contains(expected, RunShellTool.ShellGuidance(shell));
    }

    [Fact]
    public async Task ExecuteAsync_PassesQuotesAndBackslashesThroughUnchanged()
    {
        var input = JsonSerializer.SerializeToElement(new { command = """printf '%s' 'a \"b\" c\d "e\\" f\'""" });

        var result = await new RunShellTool().ExecuteAsync(input);

        Assert.Contains("""a \"b\" c\d "e\\" f\""", result.Output);
    }

    [Theory]
    [InlineData(@"C:\Program Files\Git\bin\bash.exe", @"Git Bash (C:\Program Files\Git\bin\bash.exe)")]
    [InlineData(@"C:\Windows\System32\bash.exe", @"WSL bash (C:\Windows\System32\bash.exe)")]
    [InlineData("/bin/bash", "bash (/bin/bash)")]
    [InlineData(null, "none found")]
    public void LabelFor_GivesNameAndPath(string? shell, string expected)
    {
        Assert.Equal(expected, RunShellTool.LabelFor(shell));
    }

    [Fact]
    public async Task ExecuteAsync_Timeout_ReturnsPartialOutput()
    {
        var input = JsonSerializer.SerializeToElement(new { command = "echo before-the-stall; sleep 20", timeout_ms = 5_000 });

        var result = await new RunShellTool().ExecuteAsync(input);

        Assert.True(result.IsError);
        Assert.Contains("timed out", result.Output);
        Assert.Contains("before-the-stall", result.Output);
    }
}
