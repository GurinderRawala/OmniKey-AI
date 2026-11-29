using System.Collections.Generic;
using System.Linq;
using OmniKey.Windows.Diffs;
using OmniKey.Windows.ViewModels;
using Xunit;

namespace OmniKey.Windows.Tests;

public sealed class ChatProgressAndDiffTests
{
    [Theory]
    [InlineData("Found the cause. The timer was cancelled.")]
    [InlineData("<progress_summary>Found the cause. The timer was cancelled.</progress_summary>")]
    public void LiveAndReplayedReasoningUseSameProgressPresentation(string raw)
    {
        Assert.True(ProgressMilestoneText.TrySanitizeReasoning(raw, out string text));
        Assert.Equal("Found the cause. The timer was cancelled.", text);
    }

    [Theory]
    [InlineData("TERMINAL OUTPUT: command log")]
    [InlineData("COMMAND ERROR: command log")]
    [InlineData("[terminal success] command log")]
    [InlineData("")]
    public void RawCommandContentIsNotProgress(string raw) =>
        Assert.False(ProgressMilestoneText.TrySanitizeReasoning(raw, out _));

    [Theory]
    [InlineData("final_answer")]
    [InlineData("shell_script")]
    public void ControlContentIsNotProgress(string tag)
    {
        string content = "<" + tag + ">body</" + tag + ">";
        Assert.False(ProgressMilestoneText.TrySanitizeReasoning(content, out _));
    }

    [Fact]
    public void PlainProgressIsRedactedAndBoundedLikeTaggedProgress()
    {
        string raw = "Found api_key=private and sk-abcdefghijklmno " + string.Join(" ", Enumerable.Repeat("word", 170));
        Assert.True(ProgressMilestoneText.TrySanitizeReasoning(raw, out var text));
        Assert.DoesNotContain("private", text);
        Assert.DoesNotContain("sk-abcdefghijklmno", text);
        Assert.True(text.Split(' ').Length <= 150);
    }

    [Fact]
    public void ThinkingPersistsThroughProseSkillsAndDiffsButNotToolActivity()
    {
        Assert.True(ChatThinkingPresentation.IsAwaitingTool(System.Array.Empty<ChatBlockKind>(), true));
        var metadata = new[] { ChatBlockKind.AgentReasoning, ChatBlockKind.SessionDiff, ChatBlockKind.LiveDiff };
        Assert.True(ChatThinkingPresentation.IsAwaitingTool(metadata, true));
        Assert.False(ChatThinkingPresentation.IsAwaitingTool(metadata, false));
        foreach (var kind in new[] { ChatBlockKind.ShellCommand, ChatBlockKind.TerminalOutput, ChatBlockKind.WebCall,
            ChatBlockKind.McpCall, ChatBlockKind.ImageRendering, ChatBlockKind.FinalAnswer })
        {
            Assert.False(ChatThinkingPresentation.IsAwaitingTool(metadata.Append(kind), true));
            Assert.False(ChatThinkingPresentation.IsAwaitingTool(metadata.Append(kind).Append(ChatBlockKind.AgentReasoning), true));
        }
    }

    [Fact]
    public void MetadataCannotTurnOffAnActiveToolOrRestartCompletedTool()
    {
        var command = new[] { ChatBlockKind.AgentReasoning, ChatBlockKind.ShellCommand, ChatBlockKind.LiveDiff };
        Assert.Equal(1, ChatThinkingPresentation.ActiveToolIndex(command, true));
        Assert.Equal(-1, ChatThinkingPresentation.ActiveToolIndex(command, false));
        Assert.Equal(-1, ChatThinkingPresentation.ActiveToolIndex(command.Append(ChatBlockKind.TerminalOutput).ToArray(), true));
        Assert.Equal(-1, ChatThinkingPresentation.ActiveToolIndex(command.Append(ChatBlockKind.FinalAnswer).ToArray(), true));
    }

    [Fact]
    public void TimelineKeepsProseAndToolsInOrderWithoutDiffMetadata()
    {
        var input = new[] { ChatBlockKind.AgentReasoning, ChatBlockKind.ShellCommand, ChatBlockKind.LiveDiff,
            ChatBlockKind.TerminalOutput, ChatBlockKind.AgentReasoning, ChatBlockKind.McpCall, ChatBlockKind.FinalAnswer };
        Assert.Equal(new[] { ChatBlockKind.AgentReasoning, ChatBlockKind.ShellCommand, ChatBlockKind.TerminalOutput,
            ChatBlockKind.AgentReasoning, ChatBlockKind.McpCall }, input.Where(ChatThinkingPresentation.IsTimelineActivity));
    }

    [Fact]
    public void ProgressMilestoneIsSanitizedAndCapped()
    {
        string words = string.Join(" ", System.Linq.Enumerable.Repeat("word", 170));
        Assert.True(ProgressMilestoneText.TrySanitize($"<progress_summary>Found root. api_key=secret {words}</progress_summary>", out string text));
        Assert.Contains("api_key=[REDACTED]", text);
        Assert.True(text.Split(' ').Length <= 150);
        Assert.False(ProgressMilestoneText.TrySanitize("COMMAND ERROR: nope", out _));
    }

    [Theory]
    [InlineData(ChatBlockKind.ShellCommand, "echo hi", true, "Shell command - running")]
    [InlineData(ChatBlockKind.TerminalOutput, "[terminal success]\nok", false, "Shell command - completed")]
    [InlineData(ChatBlockKind.TerminalOutput, "[terminal error (exit code: 1)]\nno", false, "Shell command - failed")]
    public void ToolDisclosureTracksLatestToolState(ChatBlockKind kind, string text, bool active, string expected) =>
        Assert.Equal(expected, ToolActivityPresentation.Label(kind, text, active));

    [Fact]
    public void LiveDiffCountsAddedRemovedAndModifiedLines()
    {
        var response = new GitDiffResponse { repositories = new List<GitDiffRepositoryPatch> { new() { patch =
            "diff --git a/a b/a\n--- a/a\n+++ b/a\n@@ -1,2 +1,2 @@\n-old\n+new\n same\n" }, new() { patch =
            "diff --git a/b b/b\n--- /dev/null\n+++ b/b\n@@ -0,0 +1,1 @@\n+added\n" } } };
        LiveTurnDiff live = LiveTurnDiff.From("turn", 1, response);
        Assert.Equal(LiveDiffState.Ready, live.State);
        Assert.Equal(new DiffLineCounts(2, 2, 1), live.Counts);
    }

    [Fact]
    public void LiveDiffRevisionChangesRealizedRowSnapshot()
    {
        var block = new ChatBlock(ChatBlockKind.LiveDiff, "", liveDiff: new("turn", 1, LiveDiffState.Empty, new List<GitDiffRepositoryPatch>(), new List<TurnRootCoverage>()));
        int first = ChatRowRefresh.ContentRevision(new[] { block });
        block = new(ChatBlockKind.LiveDiff, "", liveDiff: new("turn", 2, LiveDiffState.Ready, new List<GitDiffRepositoryPatch>(), new List<TurnRootCoverage>()));
        Assert.NotEqual(first, ChatRowRefresh.ContentRevision(new[] { block }));
    }
    [Fact]
    public void WorkspaceEvidenceFindsWindowsAndUnixRoots()
    {
        Assert.Equal(new[] { @"C:\work\repo", "/tmp/repo" }, WorkspaceEvidence.AbsolutePaths(@"roots C:\work\repo" + "`n/tmp/repo").Select(value => value.TrimEnd()));
    }
}
