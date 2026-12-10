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
}
