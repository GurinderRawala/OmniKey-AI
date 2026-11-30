using System.Text.Json;
using OmniKey.Windows.Diffs;
using Xunit;

namespace OmniKey.Windows.Tests;

public sealed class WindowsParityRegressionTests
{
    [Fact]
    public void SavedDiffDecodesServerCamelCaseFields()
    {
        var diff = JsonSerializer.Deserialize<SavedSessionDiff>("""{"id":"sdiff_test","fileCount":2,"repositoryCount":1,"createdAt":"now","scope":"turn"}""");
        Assert.NotNull(diff);
        Assert.Equal(2, diff!.file_count);
        Assert.Equal(1, diff.repository_count);
        Assert.True(diff.IsViewable);
    }

    [Fact]
    public void SavedDiffEncodesLiveSnakeCaseContainerWithCamelCaseSummary()
    {
        var diff = new SavedSessionDiff { id = "sdiff_test", file_count = 1, repository_count = 1, created_at = "now" };
        string json = JsonSerializer.Serialize(diff);
        Assert.Contains("\"fileCount\":1", json);
        Assert.DoesNotContain("file_count", json);
    }
    [Fact]
    public void BaselineTimestampUsesServerContract()
    {
        var baseline = new GitTurnBaseline { captured_at = "2026-11-29T00:00:00Z" };
        string json = JsonSerializer.Serialize(baseline);
        Assert.Contains("\"capturedAt\":", json);
        Assert.DoesNotContain("captured_at", json);
        Assert.Equal(baseline.captured_at, JsonSerializer.Deserialize<GitTurnBaseline>(json)!.captured_at);
    }
    [Fact]
    public void TurnPatchWireNamesMatchServerIncludingUnbornHead()
    {
        var reply = new AgentRunner.AgentMessage { git_diff_response = new() { request_id = "r", repositories = new() {
            new() { root = "root", scope = "turn", baseline_head = null, head = null,
                baseline_captured_at = "2026-11-29T00:00:00Z", baseline_source = "turn_start", patch = "patch" } } } };
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(reply, AgentRunner.JsonOptions));
        var patch = json.RootElement.GetProperty("git_diff_response").GetProperty("repositories")[0];
        Assert.Equal(JsonValueKind.Null, patch.GetProperty("baselineHead").ValueKind);
        Assert.Equal(JsonValueKind.Null, patch.GetProperty("head").ValueKind);
        Assert.Equal("turn_start", patch.GetProperty("baselineSource").GetString());
        Assert.Equal("2026-11-29T00:00:00Z", patch.GetProperty("baselineCapturedAt").GetString());
        Assert.False(patch.TryGetProperty("baseline_head", out _));
    }
}
