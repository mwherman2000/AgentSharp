using System.Text;
using AgentSharpLib.Output;

namespace AgentSharp.Tests.Agent.MultiAgent;

public class LabeledLineOutputTests
{
    private class Recorder : System.Reflection.DispatchProxy
    {
        public readonly StringBuilder Written = new();

        protected override object? Invoke(System.Reflection.MethodInfo? method, object?[]? args)
        {
            if (method!.Name is "Text") Written.Append((string)args![0]!);
            else Written.Append($"<{method.Name}:{args?.FirstOrDefault()}>");
            return null;
        }
    }

    private static (IAgentOutput Inner, Recorder Log) Record()
    {
        var inner = System.Reflection.DispatchProxy.Create<IAgentOutput, Recorder>();
        return (inner, (Recorder)(object)inner);
    }

    [Fact]
    public void InterleavedDeltas_ComeOutAsWholeLabeledLines()
    {
        var (inner, log) = Record();
        var hold = new OutputHold();
        var a = new LabeledLineOutput(inner, "a", hold);
        var b = new LabeledLineOutput(inner, "b", hold);

        a.Text("flag ever");
        b.Text("Sea");
        a.Text("ything.\n\n\n");
        b.Text("rch failed");
        b.LineBreak();
        b.LineBreak();

        Assert.Equal("[a] flag everything.\n[b] Search failed\n", log.Written.ToString());
    }

    [Fact]
    public void WhileHeld_NothingIsWritten_ThenEverythingInOrder()
    {
        var (inner, log) = Record();
        var hold = new OutputHold();
        var a = new LabeledLineOutput(inner, "a", hold);

        hold.Begin();
        a.Text("one\ntwo\n");
        Assert.Equal("", log.Written.ToString());

        hold.End();
        a.Text("three\n");
        Assert.Equal("[a] one\n[a] two\n[a] three\n", log.Written.ToString());
    }

    [Fact]
    public void AMessage_FollowsTheUnfinishedLine_AndProgressEventsAreDropped()
    {
        var (inner, log) = Record();
        IAgentOutput a = new LabeledLineOutput(inner, "a", new OutputHold());

        a.ModelWaitStarted();
        a.Text("half");
        a.ToolInputStarted("web_search");
        a.Warning("\nretrying");

        Assert.Equal("[a] half\n<Warning:[a] retrying>", log.Written.ToString());
    }
}
