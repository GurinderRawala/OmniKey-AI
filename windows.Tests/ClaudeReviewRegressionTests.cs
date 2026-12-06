using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;
using OmniKey.Windows.ViewModels;
using Xunit;

namespace OmniKey.Windows.Tests;

public class ClaudeReviewRegressionTests
{
    [Theory]
    [InlineData("Content was truncated in the log, fix it")]
    [InlineData("Your response was plain text — why?")]
    [InlineData("COMMAND ERROR: timed out — what does this mean?")]
    [InlineData("TERMINAL OUTPUT: explain this log")]
    public void NormalizedUserTextIsNotReclassifiedByLegacyHeuristics(string text)
    {
        foreach (bool paginated in new[] { false, true })
        {
            string json = "{\"messages\":[{\"id\":\"u\",\"role\":\"user\",\"text\":" + JsonSerializer.Serialize(text) +
                "},{\"id\":\"a\",\"role\":\"assistant\",\"blocks\":[{\"kind\":\"finalAnswer\",\"text\":\"Answer\"}]}]" +
                (paginated ? ",\"pageInfo\":{}" : "") + "}";
            using var doc = JsonDocument.Parse(json);
            var history = SessionHistory.HydrateTranscript(SessionHistory.Parse(doc.RootElement));
            Assert.Equal(2, history.Count);
            Assert.Equal(ChatMessageRole.User, history[0].Role);
            Assert.Equal(text, history[0].Text);
        }
    }

    [Fact]
    public void UserOnlyNormalizedPageDoesNotNeedAssistantBlocksForAttribution()
    {
        using var doc = JsonDocument.Parse("""{"messages":[{"id":"u","role":"user","text":"Content was truncated in the log"}],"pageInfo":{}}""");
        var user = Assert.Single(SessionHistory.HydrateTranscript(SessionHistory.Parse(doc.RootElement)));
        Assert.Equal(ChatMessageRole.User, user.Role);
        Assert.Equal("Content was truncated in the log", user.Text);
    }

    [Fact]
    public void NormalizedMetadataStillHidesInternalMessages()
    {
        using var doc = JsonDocument.Parse("""{"messages":[{"role":"user","text":"private","internal_instruction":true}],"pageInfo":{}}""");
        Assert.Empty(SessionHistory.Parse(doc.RootElement));
    }

    [Fact]
    public void ExpiredFallbackAdoptsSavedHistoryAfterStopOrUnmatchedLocalTail()
    {
        var local = new List<ChatMessage> { ChatMessage.User("Stopped request"), ChatMessage.Assistant() };
        local[1].Blocks.Add(new(ChatBlockKind.ShellCommand, "echo hi"));
        var saved = new List<ChatMessage> { ChatMessage.User("Remote update").WithPersistedId("u") };
        Assert.Same(local, SessionHistory.ReconcileLatest(saved, local));
        Assert.Same(saved, SessionHistory.ReconcileLatest(saved, local, preserveLocal: false));
    }

    [Fact]
    public void RejectedSteeringAndAtMentionDoNotPreventServerReconciliation()
    {
        var local = new List<ChatMessage> { ChatMessage.User("@omniAgent fix it"), ChatMessage.Assistant(),
            ChatMessage.User("Rejected update", isSteering: true) };
        local[2].SteeringFailureReason = "Not applied";
        var saved = new List<ChatMessage> { ChatMessage.User("fix it").WithPersistedId("u"), ChatMessage.Assistant().WithPersistedId("a") };
        saved[1].Blocks.Add(new(ChatBlockKind.FinalAnswer, "Fixed"));
        Assert.Same(saved, SessionHistory.ReconcileLatest(saved, local));
    }

    [Theory]
    [InlineData("Tool: connect_mcp\n\nConnected", (int)ChatBlockKind.McpCall)]
    [InlineData("Tool: mcp_slack_send\n\nSent", (int)ChatBlockKind.McpCall)]
    [InlineData("Tool: custom_tool\n\nCompleted", (int)ChatBlockKind.GenericTool)]
    public void GenericHistoryToolBlocksUseCorrectToolLabels(string text, int kind)
    {
        var entry = new SessionHistoryEntryDto { Role = "assistant", Blocks = new() { new() {
            Kind = "agentReasoning", Text = text, HasActivity = true } } };
        var block = Assert.Single(Assert.Single(SessionHistory.HydrateTranscript(new() { entry })).Blocks);
        Assert.Equal((ChatBlockKind)kind, block.Kind);
        Assert.DoesNotContain("Shell command", ToolActivityPresentation.Label(block.Kind, block.Text, false));
    }

    [Fact]
    public void SendingInvalidatesLatestSnapshotButNotOlderPageGeneration()
    {
        string root = Path.Combine(Path.GetDirectoryName(SourcePath())!, "..");
        string model = File.ReadAllText(Path.Combine(root, "windows", "ChatModel.cs"));
        Assert.Contains("int generation = state.OlderHistoryGeneration;", model);
        Assert.Contains("if (state.OlderHistoryGeneration != generation)", model);
        Assert.Contains("sessionSt.HistoryGeneration++;", model);
        Assert.DoesNotContain("sessionSt.OlderHistoryGeneration++;", model);
        Assert.Contains("state.HasMoreBefore = page.HasMoreBefore;", model);
        Assert.Contains("if (!keptLocal)", model);
        Assert.Contains("HasMoreHistory = state.HasMoreBefore;", model);
    }

    [Theory]
    [InlineData("Content was truncated in the log")]
    [InlineData("TERMINAL OUTPUT: explain this")]
    public void CompleteUserOnlyNormalizedTranscriptIsNotLegacy(string text)
    {
        using var doc = JsonDocument.Parse("{\"messages\":[{\"id\":\"0-user\",\"role\":\"user\",\"text\":" + JsonSerializer.Serialize(text) + "}]}");
        var user = Assert.Single(SessionHistory.HydrateTranscript(SessionHistory.Parse(doc.RootElement)));
        Assert.Equal(ChatMessageRole.User, user.Role);
        Assert.Equal(text, user.Text);
    }

    [Fact]
    public void LegacyTerminalBlockRetainsShellOutputLabel()
    {
        var entry = new SessionHistoryEntryDto { Role = "assistant", Blocks = new() { new() {
            Kind = "agentReasoning", Text = "[terminal success]\nok", HasActivity = true } } };
        var block = Assert.Single(Assert.Single(SessionHistory.HydrateTranscript(new() { entry })).Blocks);
        Assert.Equal(ChatBlockKind.TerminalOutput, block.Kind);
        Assert.Equal("Shell command - completed", ToolActivityPresentation.Label(block.Kind, block.Text, false));
    }

    private static string SourcePath([CallerFilePath] string path = "") => path;
}
