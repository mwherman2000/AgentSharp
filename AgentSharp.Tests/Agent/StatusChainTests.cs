using AgentSharpLib;
using AgentSharpLib.Agent;
using AgentSharpLib.Llm;
using AgentSharpLib.Memory;

namespace AgentSharp.Tests.Agent;

/// <summary>/status --chain: each figure is followed, on the same line, by the same figure for the whole chain.</summary>
public class StatusChainTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "agentsharp-statuschain-" + Guid.NewGuid().ToString("N")[..8]);

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, true);
        foreach (var t in Directory.GetFiles(Directory.GetCurrentDirectory(), "*-20??-??-??_??-??-??-*.docx")) File.Delete(t);
    }

    private static StreamEvent[] Reply(string text) => [new TextDelta(text), new StreamDone("end_turn")];

    [Fact]
    public async Task Chain_AddsTheEarlierSessionsToTheSameLines()
    {
        var llm = new FakeStreamingLlmClient();
        for (var i = 0; i < 8; i++) llm.Enqueue(Reply($"answer {i}"));
        var session = await new AgentBuilder().WithLlmClient(llm).WithoutProjectScan().WithoutMemory().WithSuperPrompt("ray")
            .WithSessionManager(new SessionManager(_dir)).BuildAsync();
        for (var i = 0; i < 4; i++) await session.SendAsync($"question {i}");
        session.Compact(50, dropOldest: true);
        for (var i = 4; i < 8; i++) await session.SendAsync($"question {i}");

        var plain = (await StatusReport.BuildAsync(session)).Select(r => r.ToString()).ToList();
        var chained = (await StatusReport.BuildAsync(session, chain: true)).Select(r => r.ToString()).ToList();

        Assert.DoesNotContain(plain, l => l.Contains("chain:"));
        Assert.DoesNotContain(plain, l => l.StartsWith("Chain: "));
        Assert.Contains("Chain length: 2 sessions (this one and 1 earlier)", plain);
        Assert.Contains("Chain length: 2 sessions (this one and 1 earlier)", chained);
        Assert.Contains(chained, l => l.StartsWith("Turns: ") && l.Contains(" (chain: "));
        foreach (var label in new[] { "Messages", "Tokens", "Cache", "Session", "Tool calls", "Model waits", "Evidence gaps" })
            Assert.Contains(chained, l => l.StartsWith(label + ": ") && l.Contains(" (chain: "));
        var chainRow = Assert.Single(chained, l => l.StartsWith("Chain: "));
        Assert.Contains("1 earlier saved session(s)", chainRow);
        Assert.Contains("usage recorded for 2 of 2 (1 app run(s)", chainRow);
    }
}
