using System;

namespace OmniKey.Windows.ViewModels;

/// Layout growth is not a request to stop following. Only a scroll offset
/// change with stable content updates reading intent.
internal sealed class ChatScrollFollow
{
    public bool FollowsLatest { get; private set; } = true;

    public bool OnScroll(double offset, double extent, double viewport, double extentChange, double viewportChange)
    {
        if (extentChange != 0 || viewportChange != 0) return FollowsLatest;
        FollowsLatest = offset >= Math.Max(0, extent - viewport) - 48;
        return false;
    }

    public void JumpToLatest() => FollowsLatest = true;
    public void Pause() => FollowsLatest = false;
}
