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

    [Theory]
    [InlineData("powershell", true)]
    [InlineData("PowerShell", true)]
    [InlineData("pwsh", true)]
    [InlineData("bash", false)]
    [InlineData(null, false)]
    public void WantsPowerShell_ReadsTheShellName(string? name, bool expected) => Assert.Equal(expected, RunShellTool.WantsPowerShell(name));

    [Fact]
    public void GetShellCommand_PowerShell_PassesTheCommandEncoded_SoNothingCanQuoteItWrong()
    {
        if (RunShellTool.FindPowerShell() is null) return;   // no PowerShell on this machine

        const string command = "$b = [byte[]](1,2,3,4); \"$($b[0..1])\"";
        var (shell, args) = RunShellTool.GetShellCommand(command, "powershell");

        Assert.Equal(RunShellTool.FindPowerShell(), shell);
        var encoded = args[(args.IndexOf("-EncodedCommand ", StringComparison.Ordinal) + "-EncodedCommand ".Length)..];
        Assert.Equal(command, System.Text.Encoding.Unicode.GetString(Convert.FromBase64String(encoded)));
        Assert.DoesNotContain("$", args);   // none of the dollar signs a shell could expand
    }

    [Fact]
    public async Task ExecuteAsync_PowerShell_RunsWhatBashWouldHaveMangled()
    {
        if (RunShellTool.FindPowerShell() is null) return;

        // Under bash, "$b" is expanded to nothing before pwsh sees it: the failure Pope PowerShell VII ran into.
        var input = JsonDocument.Parse(JsonSerializer.Serialize(new { command = "$b = [byte[]](65,66,67,68); [System.Text.Encoding]::ASCII.GetString($b[0..1]); $b.Length", shell = "powershell" })).RootElement;

        var result = await new RunShellTool().ExecuteAsync(input);

        Assert.False(result.IsError, result.Output);
        Assert.Contains("AB", result.Output);
        Assert.Contains("4", result.Output);
    }

    [Fact]
    public async Task ExecuteAsync_PowerShell_ReportsErrorsAsText_NotClixml()
    {
        if (RunShellTool.FindPowerShell() is null) return;

        var input = JsonDocument.Parse(JsonSerializer.Serialize(new { command = "Get-ChildItem -la", shell = "powershell" })).RootElement;

        var result = await new RunShellTool().ExecuteAsync(input);

        Assert.True(result.IsError, result.Output);
        Assert.Contains("parameter name 'la'", result.Output);
        Assert.DoesNotContain("CLIXML", result.Output);
    }

    [Theory]
    [InlineData("pwsh -NoProfile -Command \"$p = 1; $p\"", true)]
    [InlineData("cd x && powershell.exe -ExecutionPolicy Bypass -c \"$_.Name\"", true)]
    [InlineData("\"C:/Program Files/PowerShell/7/pwsh.exe\" -command \"'a' + $(Get-Date)\"", true)]
    [InlineData("pwsh -NoProfile -Command '$p = 1; $p'", false)]
    [InlineData("pwsh -Command \"\\$p = 1; \\$p\"", false)]
    [InlineData("pwsh -Command \"Get-Date\"; echo \"$HOME\"", false)]
    [InlineData("pwsh -File ./x.ps1 \"$HOME\"", false)]
    [InlineData("echo \"$HOME\"", false)]
    public void BashWouldExpandPowerShell_SpotsADoubleQuotedScriptWithDollars(string command, bool expected) =>
        Assert.Equal(expected, RunShellTool.BashWouldExpandPowerShell(command));

    [Fact]
    public async Task ExecuteAsync_Bash_RefusesAPowerShellScriptBashWouldMangle()
    {
        var input = JsonDocument.Parse(JsonSerializer.Serialize(new { command = "pwsh -Command \"$p = 1; $p\"" })).RootElement;

        var result = await new RunShellTool().ExecuteAsync(input);

        Assert.True(result.IsError);
        Assert.Contains("shell set to \"powershell\"", result.Output);
    }

    [Fact]
    public void StripAnsi_RemovesColorCodes() => Assert.Equal("ParserError: x", RunShellTool.StripAnsi("\u001b[31;1mParserError: \u001b[0mx"));

    [Fact]
    public void TheSchemaOffersTheShellChoice_AndTheDescriptionSaysWhy()
    {
        var tool = new RunShellTool();

        Assert.Contains("\"powershell\"", tool.InputSchema.GetRawText());
        Assert.Contains("shell to \"powershell\"", tool.Description);
        Assert.Contains("pwsh, not powershell", tool.Description);
        Assert.Contains("do not wrap it in another powershell or pwsh -Command", tool.Description);
        Assert.Contains("$PSScriptRoot", tool.Description);
        Assert.Contains("not ls -la", tool.Description);
        Assert.Equal("PowerShell (", RunShellTool.LabelForSummary("Run (PowerShell): $x")[..12]);
        Assert.StartsWith("Git Bash", RunShellTool.LabelForSummary("Run: echo hi"));
    }

    [Fact]
    public void TheGitBashGuidance_WarnsThatAnUnquotedBackslashIsEaten()
    {
        var guidance = RunShellTool.ShellGuidance(@"C:\Program Files\Git\bin\bash.exe");

        Assert.Contains("unquoted backslash is eaten by bash", guidance);
        Assert.Contains("./x.ps1", guidance);
        Assert.Contains("python, not python3", guidance);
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

    [Theory]
    [InlineData("Python was not found; run without arguments to install from the Microsoft Store, or disable this shortcut", true)]
    [InlineData("ModuleNotFoundError: No module named 'x'", false)]
    public void StorePythonHint_OnlyForTheStorePlaceholder(string output, bool hinted) =>
        Assert.Equal(hinted, RunShellTool.StorePythonHint(output).Contains("in place of python3"));

    [Fact]
    public async Task ExecuteAsync_Timeout_ReturnsPartialOutput()
    {
        var input = JsonSerializer.SerializeToElement(new { command = "echo before-the-stall; sleep 20", timeout_ms = 5_000 });

        var result = await new RunShellTool().ExecuteAsync(input);

        Assert.True(result.IsError);
        Assert.Contains("timed out", result.Output);
        Assert.Contains("before-the-stall", result.Output);
        Assert.Contains("may be waiting for input", result.Output);
    }

    [Theory]
    [InlineData("cd \"call/robin\" && python fart.py", true)]
    [InlineData("cd ./call/robin/; ls", true)]
    [InlineData("cd robin && ls", true)]
    [InlineData("cd call/wren && ls", false)]
    [InlineData("echo cd call/robin", false)]
    public void AlreadyThereHint_OnlyForACdIntoTheStartingFolder(string command, bool expected)
    {
        var workingDir = Path.Combine(Path.GetTempPath(), "call", "robin");

        Assert.Equal(expected, RunShellTool.AlreadyThereHint(command, workingDir).Length > 0);
    }
}
