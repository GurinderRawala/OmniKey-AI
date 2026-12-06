using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using OmniKey.Windows.ViewModels;
using Xunit;

namespace OmniKey.Windows.Tests;

public class IndependentReviewTests
{
    [Fact]
    public void TaggedProgressInsidePrivateReasoningIsNotPublic()
    {
        Assert.False(ProgressMilestoneText.TrySanitizeReasoning(
            "<thinking><progress_summary>Private plan</progress_summary></thinking>", out _));
    }

    [Fact]
    public void FlatLegacyIdsDoNotSplitRetriesIntoSeparateAnswers()
    {
        using var doc = JsonDocument.Parse("""
            {"messages":[{"id":"u","role":"user","text":"Fix it"},
            {"id":"a1","role":"assistant","text":"intermediate retry"},
            {"id":"control","role":"user","text":"Agent progress checkpoint: continue"},
            {"id":"a2","role":"assistant","text":"<final_answer>Fixed.</final_answer>"}]}
            """);
        var messages = SessionHistory.HydrateTranscript(SessionHistory.Parse(doc.RootElement));
        Assert.Equal(2, messages.Count);
        Assert.Equal("Fixed.", Assert.Single(messages[1].Blocks).Text);
    }

    [Fact]
    public void RealAssistantErrorTextIsNotMistakenForLocalTransportError()
    {
        var local = new List<ChatMessage> { ChatMessage.User("Fix it"), ChatMessage.Assistant() };
        local[1].Blocks.Add(new(ChatBlockKind.FinalAnswer, "**Error:** Could not fix it"));
        var saved = new List<ChatMessage> { ChatMessage.User("Fix it").WithPersistedId("u"), ChatMessage.Assistant() };
        saved[1].Blocks.Add(new(ChatBlockKind.FinalAnswer, "Old answer"));
        Assert.Same(local, SessionHistory.ReconcileLatest(saved, local));
    }

    [Fact]
    public void LocalTransportErrorDoesNotPermanentlyBlockSavedAnswer()
    {
        var local = new List<ChatMessage> { ChatMessage.User("Fix it"), ChatMessage.Assistant() };
        local[1].Blocks.Add(new(ChatBlockKind.AgentReasoning, "<progress_summary>Checked.</progress_summary>"));
        local[1].Blocks.Add(new(ChatBlockKind.FinalAnswer, "**Error:** Connection closed") { IsLocalError = true });
        var saved = new List<ChatMessage> { ChatMessage.User("Fix it").WithPersistedId("u"), ChatMessage.Assistant().WithPersistedId("a") };
        saved[1].Blocks.Add(new(ChatBlockKind.AgentReasoning, "Checked."));
        saved[1].Blocks.Add(new(ChatBlockKind.FinalAnswer, "Fixed."));
        Assert.Same(saved, SessionHistory.ReconcileLatest(saved, local));
    }
}
