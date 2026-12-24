using System.Text.Json;
using AgentSharpLib.Agent;
using AgentSharpLib.Llm;
using AgentSharpLib.Memory;
using AgentSharpLib.Safety;

namespace AgentSharp.Tests.Memory;

public class ResumeTests
{
    [Fact]
    public async Task ASavedSession_GivesBackItsFolderStateAndUsage()
    {
        var root = Directory.CreateTempSubdirectory("resume-").FullName;
        try
        {
            var usage = new SessionUsage();
            usage.Add(100, 20, 5, 7);
            usage.Stats.RecordTool("run_shell", TimeSpan.FromSeconds(3), failed: true);
            var sessionFolder = Path.Combine(root, "andy-session-1");
            var sessions = new SessionManager(root)
            {
                FolderProvider = () => sessionFolder,
                UsageProvider = usage.Snapshot,
                StateProvider = () => new SessionState { HandoffContext = "returned to you", PersonaFolders = ["andy"], Approvals = new(["run_shell"], []) },
            };
            var history = new ConversationHistory();
            history.AddUserMessage("hello");
            history.AddAssistantMessage([new ToolUseBlock { Id = "1", Name = "think", Input = JsonSerializer.SerializeToElement(new { }), ParseError = "cut off" }]);
            await sessions.SaveAsync(history, "andy-saved-1");
            usage.Add(1, 1, 0, 0);
            Assert.True(sessions.RecordUsage("andy-saved-1"));

            var state = sessions.LoadState("andy-saved-1")!;
            var resumed = new SessionUsage();
            resumed.Add(9999, 0, 0, 0);
            resumed.Restore(state.Usage!);

            Assert.Equal(sessionFolder, state.SessionFolder);
            Assert.Equal("returned to you", state.HandoffContext);
            Assert.Equal(["andy"], state.PersonaFolders);
            Assert.Equal(["run_shell"], state.Approvals!.Tools);
            Assert.Equal((usage.InputTokens, usage.TotalTokens, usage.RunId), (resumed.InputTokens, resumed.TotalTokens, resumed.RunId));
            Assert.True(resumed.Elapsed >= TimeSpan.FromSeconds(state.Usage!.ElapsedSeconds));
            Assert.Equal(usage.Stats.Tools(), resumed.Stats.Tools());
            Assert.Equal("cut off", sessions.Load("andy-saved-1")!.Messages[1].Content.OfType<ToolUseBlock>().Single().ParseError);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void RestoredApprovals_ReplaceTheCurrentOnes_ButNeverCoverAToolThatIsAlwaysAskedAbout()
    {
        var gate = new ApprovalGate();
        gate.Restore(new(["write_file"], []));
        gate.Restore(new(["run_shell", "create_digital"], []));

        Assert.Equal(["run_shell"], gate.Grants!.Tools);
    }
}
