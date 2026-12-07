using System;
using System.Linq;
using System.Text.Json;
using Xunit;

namespace OmniKey.Windows.Tests;

public class RecoveryHistoryTests
{
    [Theory]
    [InlineData("A command timed out. Its execution outcome may be incomplete.")]
    [InlineData("Agent progress checkpoint:")]
    [InlineData("Progress update delivered.")]
    [InlineData("Progress-only response recovery:")]
    [InlineData("IMPORTANT: The web search tool failed")]
    [InlineData("Web research is complete")]
    [InlineData("Your previous response exceeded the output length limit")]
    [InlineData("Your response was plain text")]
    [InlineData("Content was truncated")]
    public void ExactBackendPrefixesAreHiddenInBothPayloadFormats(string prefix)
    {
        foreach (var field in new[] { "text", "content" })
        {
            string json = "{\"messages\":[{\"role\":\"user\",\"" + field + "\":" + JsonSerializer.Serialize(" \n" + prefix + " Continue.") + "}]}";
            using var doc = JsonDocument.Parse(json);
            Assert.Empty(SessionHistory.Parse(doc.RootElement));
        }
    }

    [Fact]
    public void MetadataHidesNewControlWordingButNotRealUserOrAssistantText()
    {
        using var doc = JsonDocument.Parse("""
            {"messages":[{"role":"user","text":"New recovery wording","internal_instruction":true},
            {"role":"user","text":"Explain: Agent progress checkpoint: is in my log"},
            {"role":"assistant","text":"Your response was plain text"}]}
            """);
        var messages = SessionHistory.HydrateTranscript(SessionHistory.Parse(doc.RootElement));
        Assert.Equal(2, messages.Count);
        Assert.Equal(ChatMessageRole.User, messages[0].Role);
        Assert.Equal("Explain: Agent progress checkpoint: is in my log", messages[0].Text);
        Assert.Equal("Your response was plain text", Assert.Single(messages[1].Blocks).Text);
    }
}
