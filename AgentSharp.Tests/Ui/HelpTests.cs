using AgentSharpApp.Ui;
using Spectre.Console;

namespace AgentSharp.Tests.Ui;

public class HelpTests
{
    [Fact]
    public void PrintHelp_RendersWithoutMarkupErrors()
    {
        var output = new StringWriter();
        var console = AnsiConsole.Create(new AnsiConsoleSettings { Out = new AnsiConsoleOutput(output), Ansi = AnsiSupport.No });
        console.Profile.Width = 200;

        ReplHost.PrintHelp(console);

        Assert.Contains("/transcribe [name] [Qn]", output.ToString());
        Assert.Contains("/debug --autosave [n]", output.ToString());
    }

    [Fact]
    public void PrintHelp_ListsEveryCallGroup()
    {
        var output = new StringWriter();
        var console = AnsiConsole.Create(new AnsiConsoleSettings { Out = new AnsiConsoleOutput(output), Ansi = AnsiSupport.No });
        console.Profile.Width = 400;

        ReplHost.PrintHelp(console);

        // The table wraps its cells and pads them with spaces, so compare the words, not the layout.
        var text = System.Text.RegularExpressions.Regex.Replace(output.ToString(), @"[\s│|]+", " ");
        Assert.Contains("/call", text);
        Assert.Contains("--noparallel", text);
        foreach (var name in AgentSharpLib.Context.PersonaGroups.Names)
            Assert.Contains(name, text);
        Assert.Equal(AgentSharpLib.Context.PersonaGroups.Names, AgentSharpLib.Context.PersonaGroups.Descriptions.Select(d => d.Name));
    }

    [Fact]
    public void TheCommandLineHelp_ListsTheCallGroupsToo()
    {
        var call = AgentSharpLib.CommandLineParser.ReplCommandHelp.Single(c => c.Command.StartsWith("/call"));

        Assert.Contains(AgentSharpLib.Context.PersonaGroups.Summary, call.Description);
    }
}
