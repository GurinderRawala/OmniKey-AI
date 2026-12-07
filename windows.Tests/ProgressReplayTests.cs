using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using OmniKey.Windows.Skills;
using Xunit;

namespace OmniKey.Windows.Tests;

public class ProgressReplayTests
{
    [Fact]
    public void LegacyProgressRecoveryAndFinalStayInOneAssistantTurn()
    {
        var messages = Read("""
            {"messages":[{"role":"user","text":"Fix it"},
            {"role":"assistant","text":"<final_answer><progress_summary>Found the cause.</progress_summary></final_answer>"},
            {"role":"user","text":"A command timed out. Its execution outcome may be incomplete. Recover."},
            {"role":"assistant","text":"<final_answer>Fixed.</final_answer>"}]}
            """);
        Assert.Equal(2, messages.Count);
        Assert.Equal(new[] { ChatBlockKind.AgentReasoning, ChatBlockKind.FinalAnswer }, messages[1].Blocks.Select(b => b.Kind));
        Assert.Equal("Fixed.", messages[1].Blocks[1].Text);
    }

    [Fact]
    public void RepeatedSavedSnapshotReplacesLiveProgressWithoutDuplicates()
    {
        var local = new List<ChatMessage> { ChatMessage.User("Fix it"), ChatMessage.Assistant() };
        local[1].Blocks.Add(new(ChatBlockKind.AgentReasoning, "<progress_summary>Found the cause.</progress_summary>"));
        var saved = Read("""
            {"messages":[{"id":"0-user","role":"user","text":"Fix it"},
            {"id":"assistant-0","role":"assistant","blocks":[
            {"kind":"agentReasoning","text":"Found the cause."},
            {"kind":"agentReasoning","text":"Found the cause."},
            {"kind":"finalAnswer","text":"Fixed."}]}]}
            """);
        var reconciled = SessionHistory.ReconcileLatest(saved, local);
        Assert.Same(saved, reconciled);
        Assert.Single(reconciled[1].Blocks, b => b.Kind == ChatBlockKind.AgentReasoning);
        Assert.Same(saved, SessionHistory.ReconcileLatest(saved, reconciled));
        local[1].Blocks.Add(new(ChatBlockKind.AgentReasoning, "<progress_summary>Verified the fix.</progress_summary>"));
        Assert.Same(local, SessionHistory.ReconcileLatest(saved, local));
    }

    [Theory]
    [InlineData("<thinking>private</thinking>")]
    [InlineData("<analysis>private</analysis>")]
    [InlineData("")]
    public void NonPublicOrEmptyFramesDoNotBecomeMilestones(string content)
    {
        var action = AgentFrameRouter.ForChat(JsonSerializer.Serialize(new { sender = "agent", content }), new SkillStatusTracker());
        Assert.Equal(AgentFrameKind.Ignored, action.Kind);
        Assert.Null(action.Display);
    }

    [Fact]
    public void ToolOnlyResponsesDoNotInventProgressOrCompleteTheTurn()
    {
        var action = AgentFrameRouter.ForChat("""{"sender":"agent","content":"<shell_script>echo hi</shell_script>","activity_id":"t","activity_phase":"started"}""", new SkillStatusTracker());
        Assert.Equal(AgentFrameKind.ShellScript, action.Kind);
        Assert.Null(action.Display);
        var history = Read("""{"messages":[{"role":"assistant","blocks":[{"kind":"shellCommand","text":"echo hi"},{"kind":"terminalOutput","text":"hi"}]}]}""");
        Assert.DoesNotContain(history[0].Blocks, b => b.Kind is ChatBlockKind.AgentReasoning or ChatBlockKind.FinalAnswer);
    }

    [Fact]
    public void OverlappingOlderPageKeepsMilestonesOnceAndInOrder()
    {
        var current = Read("""{"messages":[{"id":"a","role":"assistant","blocks":[{"kind":"agentReasoning","text":"Checked."}]}]}""");
        var older = Read("""{"messages":[{"id":"u","role":"user","text":"Check it"},{"id":"a","role":"assistant","blocks":[{"kind":"agentReasoning","text":"Checked."}]}]}""");
        var merged = SessionHistory.PrependOlder(older, current);
        Assert.Equal(new[] { "u", "a" }, merged.Select(m => m.PersistedId));
        Assert.Single(merged.SelectMany(m => m.Blocks));
        Assert.Equal(2, SessionHistory.PrependOlder(older, merged).Count);
    }

    [Fact]
    public void LegacyTerminalErrorsAreAssistantActivityNotHumanInput()
    {
        var messages = Read("""{"messages":[{"role":"user","text":"Check it"},{"role":"user","text":"COMMAND ERROR: timed out"},{"role":"assistant","text":"<final_answer>Needs attention.</final_answer>"}]}""");
        Assert.Equal(2, messages.Count);
        Assert.Equal(ChatMessageRole.Assistant, messages[1].Role);
        Assert.Equal(ChatBlockKind.TerminalOutput, messages[1].Blocks[0].Kind);
        Assert.Equal(ChatBlockKind.FinalAnswer, messages[1].Blocks[1].Kind);
    }

    // Persistence fixtures are strictly disposable; no production API client or provider is constructed.
    private static List<ChatMessage> Read(string json)
    {
        string dir = Path.Combine(Path.GetTempPath(), "windows-progress-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string path = Path.Combine(dir, "history.fixture");
            File.WriteAllText(path, json);
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            return SessionHistory.HydrateTranscript(SessionHistory.Parse(doc.RootElement));
        }
        finally { Directory.Delete(dir, true); }
    }
}
