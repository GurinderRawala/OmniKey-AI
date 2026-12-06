using System.Linq;
using System.Text.Json;
using OmniKey.Windows.Skills;
using Xunit;

namespace OmniKey.Windows.Tests;

public class SessionHistoryTests
{
    [Theory]
    [InlineData("Indexed the relevant files.")] // report_progress result
    [InlineData("Found the missing timeout in the request path.")] // Anthropic fallback
    public void PublicWireProgressReplaysOnceInSavedOrder(string milestone)
    {
        var live = AgentFrameRouter.ForChat(JsonSerializer.Serialize(new { sender = "agent", content = milestone }), new SkillStatusTracker());
        Assert.Equal(AgentFrameKind.AgentText, live.Kind);
        var messages = Replay($$"""
            {"messages":[{"role":"user","text":"Fix it"},{"role":"assistant","id":"assistant-0","blocks":[
              {"kind":"agentReasoning","text":"{{milestone}}"},
              {"kind":"agentReasoning","text":"Tool: inspect\n\nInput:\n{}","activityPhase":"started"},
              {"kind":"finalAnswer","text":"Fixed."}]}]}
            """);
        Assert.Equal(ChatMessageRole.User, messages[0].Role);
        Assert.Equal(ChatMessageRole.Assistant, messages[1].Role);
        Assert.Collection(messages[1].Blocks,
            b => { Assert.Equal(ChatBlockKind.AgentReasoning, b.Kind); Assert.Equal(milestone, b.Text); },
            b => Assert.Equal(ChatBlockKind.TerminalOutput, b.Kind),
            b => { Assert.Equal(ChatBlockKind.FinalAnswer, b.Kind); Assert.Equal("Fixed.", b.Text); });
    }

    private static ChatMessage[] Replay(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return SessionHistory.HydrateTranscript(SessionHistory.Parse(doc.RootElement)).ToArray();
    }
}
