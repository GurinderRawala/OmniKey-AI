using System.Text.Json;
using Xunit;

namespace OmniKey.Windows.Tests;

public class UsageModelsTests
{
    private static readonly JsonSerializerOptions Options = new() { PropertyNameCaseInsensitive = true };

    [Fact]
    public void LegacyBackendKeepsCacheUnavailableRatherThanZero()
    {
        var usage = JsonSerializer.Deserialize<UsageMetricsResponse>("""
            {"totals":{"promptTokens":100,"completionTokens":70,"totalTokens":170,"requests":1},
             "byModel":[{"key":"model","totalTokens":170}],"recentSessions":[{"id":"s","totalTokens":170}]}
            """, Options)!;
        Assert.Null(usage.Totals.CachedPromptTokens);
        Assert.Null(usage.ByModel[0].CacheWritePromptTokens);
        Assert.Null(usage.RecentSessions[0].ReasoningTokens);
        Assert.Equal(170, usage.Totals.TotalTokens);
    }

    [Fact]
    public void CacheAndReasoningAreSubsetsAndConfirmedZeroIsPreserved()
    {
        var usage = JsonSerializer.Deserialize<UsageMetricsResponse>("""
            {"totals":{"promptTokens":100,"completionTokens":70,"totalTokens":170,"requests":1,
             "cachedPromptTokens":60,"cacheWritePromptTokens":20,"uncachedPromptTokens":20,
             "reasoningTokens":50,"unavailableUsageRequests":0}}
            """, Options)!;
        Assert.Equal(60, usage.Totals.CachedPromptTokens);
        Assert.Equal(20, usage.Totals.CacheWritePromptTokens);
        Assert.Equal(20, usage.Totals.UncachedPromptTokens);
        Assert.Equal(50, usage.Totals.ReasoningTokens);
        Assert.Equal(0, usage.Totals.UnavailableUsageRequests);
        Assert.Equal(170, usage.Totals.TotalTokens);
    }
}
