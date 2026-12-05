using System.Collections.Generic;

namespace OmniKey.Windows
{
    // ─── Usage metrics (GET /api/usage) ───────────────────────────────
    // Shapes mirror macOS APIClient.Usage*DTO one-for-one. Cost fields were
    // deliberately dropped server-side, so these are token counters only.

    internal sealed class UsageTotalsDto
    {
        public int PromptTokens { get; set; }
        public int CompletionTokens { get; set; }
        public int TotalTokens { get; set; }
        public int Requests { get; set; }
        // Nullable distinguishes older backends from confirmed zero counts.
        public int? CachedPromptTokens { get; set; }
        public int? CacheWritePromptTokens { get; set; }
        public int? UncachedPromptTokens { get; set; }
        public int? ReasoningTokens { get; set; }
        public int? UnavailableUsageRequests { get; set; }

    }

    internal sealed class UsageBucketDto
    {
        public string Key { get; set; } = "";
        public string Label { get; set; } = "";
        public int PromptTokens { get; set; }
        public int CompletionTokens { get; set; }
        public int TotalTokens { get; set; }
        public int Requests { get; set; }
        // Nullable distinguishes older backends from confirmed zero counts.
        public int? CachedPromptTokens { get; set; }
        public int? CacheWritePromptTokens { get; set; }
        public int? UncachedPromptTokens { get; set; }
        public int? ReasoningTokens { get; set; }
        public int? UnavailableUsageRequests { get; set; }

    }

    internal sealed class UsageRangeDto
    {
        public string Label { get; set; } = "";
        public string? From { get; set; }
        public string To { get; set; } = "";
        public int Days { get; set; }
    }

    internal sealed class UsageProviderDto
    {
        public string Provider { get; set; } = "all";
        public string ProviderLabel { get; set; } = "All Providers";
    }

    internal sealed class UsageEstimatesDto
    {
        public double AverageDailyTokens { get; set; }
    }

    internal sealed class UsageSessionDto
    {
        public string Id { get; set; } = "";
        public string Title { get; set; } = "";
        public int Turns { get; set; }
        public int TotalTokens { get; set; }
        public string LastActiveAt { get; set; } = "";
        // Nullable distinguishes older backends from confirmed zero counts.
        public int? CachedPromptTokens { get; set; }
        public int? CacheWritePromptTokens { get; set; }
        public int? UncachedPromptTokens { get; set; }
        public int? ReasoningTokens { get; set; }
        public int? UnavailableUsageRequests { get; set; }

    }

    internal sealed class UsageMetricsResponse
    {
        public bool RecordingEnabled { get; set; }
        public string GeneratedAt { get; set; } = "";
        public UsageRangeDto Range { get; set; } = new();
        public UsageProviderDto Provider { get; set; } = new();
        public UsageTotalsDto Totals { get; set; } = new();
        public UsageEstimatesDto Estimates { get; set; } = new();
        public List<UsageBucketDto> ByProvider { get; set; } = new();
        public List<UsageBucketDto> ByModel { get; set; } = new();
        public List<UsageBucketDto> Daily { get; set; } = new();
        public List<UsageSessionDto> RecentSessions { get; set; } = new();
    }

}
