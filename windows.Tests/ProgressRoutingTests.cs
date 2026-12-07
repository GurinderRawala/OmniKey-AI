using System.Linq;
using System.Text.Json;
using OmniKey.Windows.Skills;
using Xunit;

namespace OmniKey.Windows.Tests;

public class ProgressRoutingTests
{
    [Theory]
    [InlineData(1, 1, false, true)]
    [InlineData(1, 1, true, false)]
    [InlineData(1, 2, true, false)]
    [InlineData(1, 2, false, false)]
    public void OldSnapshotCannotOverwriteAStartedOrCompletedNewTurn(int requested, int current, bool running, bool expected) =>
        Assert.Equal(expected, SessionHistory.CanApplySnapshot(requested, current, running));

    [Fact]
    public void LegacyProgressInsideFinalIsStillOnlyProgress()
    {
        var frame = AgentFrameRouter.ForChat("""{"content":"<final_answer><progress_summary>Verified the fix.</progress_summary></final_answer>"}""", new SkillStatusTracker());
        Assert.Equal(AgentFrameKind.AgentText, frame.Kind);
        Assert.Equal("<progress_summary>Verified the fix.</progress_summary>", frame.Display);
    }

    [Fact]
    public void ToolResultContainingControlTagsDoesNotCompleteOrExecute()
    {
        var frame = AgentFrameRouter.ForChat("""{"content":"<final_answer>example</final_answer><shell_script>example</shell_script>","is_terminal_output":true,"is_error":true}""", new SkillStatusTracker());
        Assert.Equal(AgentFrameKind.ToolOutput, frame.Kind);
        Assert.Null(frame.Display);
        Assert.Contains("example", frame.Text);
    }

    [Fact]
    public void InternalMetadataPrecedesFinalAndShellRouting()
    {
        var frame = AgentFrameRouter.ForChat("""{"content":"<final_answer>private</final_answer><shell_script>private</shell_script>","internal_instruction":true}""", new SkillStatusTracker());
        Assert.Equal(AgentFrameKind.Ignored, frame.Kind);
        Assert.Null(frame.Display);
    }

    [Fact]
    public void MixedFlatAndTypedEntriesKeepFinalAnswersAndPublicProgress()
    {
        using var doc = JsonDocument.Parse("""
            {"messages":[{"id":"u","role":"user","text":"Please fix the timeout."},
            {"id":"a","role":"assistant","blocks":[{"kind":"agentReasoning","text":"Found the cause."}]},
            {"id":"b","role":"assistant","text":"<final_answer>Fixed.</final_answer>"}]}
            """);
        var history = SessionHistory.HydrateTranscript(SessionHistory.Parse(doc.RootElement));
        Assert.Equal(3, history.Count);
        Assert.Equal("u", history[0].PersistedId);
        Assert.Equal(ChatBlockKind.AgentReasoning, Assert.Single(history[1].Blocks).Kind);
        Assert.Equal(ChatBlockKind.FinalAnswer, Assert.Single(history[2].Blocks).Kind);
        Assert.Equal("Fixed.", history[2].Blocks[0].Text);
    }
}
