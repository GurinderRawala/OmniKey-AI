using System;
using Xunit;
namespace OmniKey.Windows.Tests;
public sealed class AgentCompletionPolicyTests
{
    [Theory]
    [InlineData(0, true)]
    [InlineData(119.999, true)]
    [InlineData(120, false)]
    [InlineData(120.001, false)]
    [InlineData(-1, false)]
    public void MatchesMacTimingBoundary(double seconds, bool expected) =>
        Assert.Equal(expected, AgentCompletionPolicy.CanAutoPaste(TimeSpan.FromSeconds(seconds), true, true));
    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public void NeverPastesIntoUnavailableOrChangedTarget(bool available, bool focus) =>
        Assert.False(AgentCompletionPolicy.CanAutoPaste(TimeSpan.FromSeconds(1), available, focus));
    [Theory]
    [InlineData(false, false, "task", "model", false, true)]
    [InlineData(true, false, "task", "model", false, false)]
    [InlineData(false, true, "task", "model", false, false)]
    [InlineData(false, false, "", "model", false, false)]
    [InlineData(false, false, "task", null, false, false)]
    [InlineData(false, false, "task", "model", true, false)]
    public void StartRequiresReadyExplicitSelection(bool running, bool loading, string request, string? model, bool busy, bool expected) =>
        Assert.Equal(expected, AgentCompletionPolicy.CanStart(running, loading, request, model, busy));
}
