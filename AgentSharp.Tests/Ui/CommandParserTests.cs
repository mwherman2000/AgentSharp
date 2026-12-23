using AgentSharpApp.Ui;
using AgentSharpLib;

namespace AgentSharp.Tests.Ui;

public class CommandParserTests
{
    [Theory]
    [InlineData("/help", CommandType.Help)]
    [InlineData("/h", CommandType.Help)]
    [InlineData("/?", CommandType.Help)]
    [InlineData("/exit", CommandType.Exit)]
    [InlineData("/quit", CommandType.Exit)]
    [InlineData("/q", CommandType.Exit)]
    [InlineData("/abort", CommandType.Abort)]
    [InlineData("/summarize", CommandType.Summarize)]
    [InlineData("/summarise", CommandType.Summarize)]
    [InlineData("/summary", CommandType.Summarize)]
    [InlineData("/clear", CommandType.Clear)]
    [InlineData("/cls", CommandType.Clear)]
    [InlineData("/return", CommandType.Return)]
    [InlineData("/handoff", CommandType.Handoff)]
    [InlineData("/personas", CommandType.Personas)]
    [InlineData("/compact", CommandType.Compact)]
    [InlineData("/save", CommandType.Save)]
    [InlineData("/sessions", CommandType.Sessions)]
    [InlineData("/ls", CommandType.Sessions)]
    [InlineData("/status", CommandType.Status)]
    [InlineData("/abstract", CommandType.Abstract)]
    [InlineData("/model", CommandType.Model)]
    [InlineData("/memory", CommandType.Memory)]
    [InlineData("/mem", CommandType.Memory)]
    [InlineData("/request", CommandType.Request)]
    [InlineData("/sync", CommandType.Sync)]
    [InlineData("/heartbeat", CommandType.Heartbeat)]
    [InlineData("/debug --autosave", CommandType.Debug)]
    [InlineData("/debug --autosave 5", CommandType.Debug)]
    [InlineData("/transcribe", CommandType.Transcript)]
    [InlineData("!Get-Date", CommandType.Shell)]
    [InlineData("!", CommandType.Shell)]
    public void Parse_RecognizesCommands(string input, CommandType expected)
    {
        var result = CommandParser.Parse(input);
        Assert.Equal(expected, result.Type);
    }

    [Fact]
    public void Parse_Bang_TakesTheRestAsTheScript()
    {
        Assert.Equal("Get-ChildItem | Select -First 3", CommandParser.Parse("!  Get-ChildItem | Select -First 3 ").Argument);
        Assert.Null(CommandParser.Parse("!").Argument);
    }

    [Theory]
    [InlineData("/? best agent frameworks", "ask_answer_engine best agent frameworks")]
    [InlineData("  /?   spaced out  ", "ask_answer_engine spaced out")]
    [InlineData("/?", "/?")]
    [InlineData("/?nospace", "/?nospace")]
    [InlineData("/help", "/help")]
    public void ExpandAlias_ExpandsOnlyAQuestionWithAQuery(string input, string expected)
    {
        Assert.Equal(expected, AgentSharpLib.CommandLineParser.ExpandAlias(input));
    }

    [Fact]
    public void Parse_ExtractsArgument()
    {
        var result = CommandParser.Parse("/load abc123");
        Assert.Equal(CommandType.Load, result.Type);
        Assert.Equal("abc123", result.Argument);
    }

    [Theory]
    [InlineData("/sessions 5", "5")]
    [InlineData("/ls 12", "12")]
    [InlineData("/sessions", null)]
    public void Parse_Sessions_KeepsTheCount(string input, string? argument) =>
        Assert.Equal(new ParsedCommand(CommandType.Sessions, argument), CommandParser.Parse(input));

    [Fact]
    public void Parse_ReturnsNone_ForRegularText()
    {
        var result = CommandParser.Parse("hello world");
        Assert.Equal(CommandType.None, result.Type);
    }

    [Fact]
    public void Parse_ReturnsNone_ForEmpty()
    {
        var result = CommandParser.Parse("");
        Assert.Equal(CommandType.None, result.Type);
    }

    [Fact]
    public void Parse_ReturnsUnknown_ForBadCommand()
    {
        var result = CommandParser.Parse("/foobar");
        Assert.Equal(CommandType.Unknown, result.Type);
        Assert.Equal("foobar", result.Argument);
    }

    [Fact]
    public void Parse_MemoryClear_HasArgument()
    {
        var result = CommandParser.Parse("/memory clear");
        Assert.Equal(CommandType.Memory, result.Type);
        Assert.Equal("clear", result.Argument);
    }

    [Fact]
    public void Parse_Transcribe_ExtractsArgument()
    {
        var result = CommandParser.Parse("/transcribe session1");
        Assert.Equal(CommandType.Transcript, result.Type);
        Assert.Equal("session1", result.Argument);
    }

    // Both apps print their --help from CommandLineParser.ReplCommandHelp, so a command added to the
    // main app's parser without a line there would be missing from both help screens.
    [Fact]
    public void EveryCommand_IsListedInTheSharedHelp()
    {
        var listed = CommandLineParser.ReplCommandHelp.Select(c => c.Command.Split(' ')[0]).ToHashSet();

        foreach (var type in Enum.GetValues<CommandType>().Where(t => t is not (CommandType.None or CommandType.Unknown)))
        {
            var name = type == CommandType.Transcript ? "/transcribe" : type == CommandType.Shell ? "!<command>" : "/" + type.ToString().ToLowerInvariant();
            Assert.Contains(name, listed);
        }
    }

    [Theory]
    [InlineData("--autosave", true, null)]
    [InlineData("--autosave 5", true, 5.0)]
    [InlineData("--AUTOSAVE 0", true, 0.0)]
    [InlineData("--autosave -3", true, -3.0)]
    [InlineData("--autosave 0.5", true, 0.5)]
    [InlineData("--autosave 2.25", true, 2.25)]
    [InlineData("--autosave -0.5", true, -0.5)]
    [InlineData("--autosave NaN", false, null)]
    [InlineData("--autosave Infinity", false, null)]
    [InlineData("--autosave abc", false, null)]
    [InlineData("--autosave 1 2", false, null)]
    [InlineData("5", false, null)]
    [InlineData("", false, null)]
    [InlineData(null, false, null)]
    public void DebugAutosaveArgument_ParsesAnOptionalInterval(string? argument, bool valid, double? minutes)
    {
        Assert.Equal(valid, CommandParser.TryParseDebugAutosave(argument, out var parsed));
        Assert.Equal(minutes, parsed);
    }

    [Fact]
    public void Summarize_TakesTheWordsAfterItAsGuidance_AbstractTakesNone()
    {
        var summarize = CommandParser.Parse("/summarize for my manager, in 100 words");
        Assert.Equal(CommandType.Summarize, summarize.Type);
        Assert.Equal("for my manager, in 100 words", summarize.Argument);
        Assert.Null(CommandParser.Parse("/summarize").Argument);
        Assert.Null(CommandParser.Parse("/abstract extra words").Argument);
    }
}
