using OmniKey.Windows.ViewModels;
using Xunit;

namespace OmniKey.Windows.Tests;

public sealed class ChatScrollFollowTests
{
    [Fact]
    public void StreamingGrowthDoesNotLookLikeUserScrollingAway()
    {
        var follow = new ChatScrollFollow();
        follow.OnScroll(500, 1000, 500, 0, 0);
        Assert.True(follow.OnScroll(500, 1400, 500, 400, 0));
        Assert.True(follow.FollowsLatest);
        Assert.False(follow.OnScroll(900, 1400, 500, 0, 0));
        Assert.True(follow.FollowsLatest);
    }

    [Fact]
    public void ReaderInHistoryIsNotPulledDownByProgressOrResize()
    {
        var follow = new ChatScrollFollow();
        follow.OnScroll(100, 1000, 500, 0, 0);
        Assert.False(follow.FollowsLatest);
        Assert.False(follow.OnScroll(100, 1400, 500, 400, 0));
        Assert.False(follow.OnScroll(100, 1400, 600, 0, 100));
        follow.JumpToLatest();
        Assert.True(follow.FollowsLatest);
    }

    [Fact]
    public void PaginationPausesAnyQueuedFollow()
    {
        var follow = new ChatScrollFollow();
        follow.Pause();
        Assert.False(follow.OnScroll(500, 2000, 500, 1000, 0));
        follow.OnScroll(1500, 2000, 500, 0, 0);
        Assert.True(follow.FollowsLatest);
    }
}
