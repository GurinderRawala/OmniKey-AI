using System;
using System.Threading;
using System.Threading.Tasks;
using Velopack;

namespace OmniKey.Windows.Updates;

internal sealed class VelopackDesktopUpdateClient : IDesktopUpdateClient
{
    // Dedicated channel: never mix these packages with the npm/macOS release feed.
    internal const string FeedUrl = "https://getomnikey.com/windows/updates";
    private readonly UpdateManager _manager = new(FeedUrl);
    private Velopack.UpdateInfo? _available;
    public bool IsInstalled => _manager.IsInstalled && !_manager.IsPortable;
    public DesktopRelease? PendingRelease => _manager.UpdatePendingRestart is { } pending
        ? new(pending.Version.ToString()) : null;

    public async Task<DesktopRelease?> CheckAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _available = await _manager.CheckForUpdatesAsync();
        cancellationToken.ThrowIfCancellationRequested();
        return _available is null ? null : new(_available.TargetFullRelease.Version.ToString(), _available.TargetFullRelease.NotesMarkdown ?? "");
    }

    public Task DownloadAsync(DesktopRelease release, IProgress<int> progress, CancellationToken cancellationToken)
    {
        if (_available is null || _available.TargetFullRelease.Version.ToString() != release.Version)
            throw new InvalidOperationException("Check for updates again before downloading.");
        // Velopack owns integrity validation, partial downloads, deltas, and full-package fallback.
        return _manager.DownloadUpdatesAsync(_available, progress.Report, cancellationToken);
    }

    public void ScheduleApplyAndRestart()
    {
        var pending = _manager.UpdatePendingRestart ?? throw new InvalidOperationException("No downloaded update is ready.");
        _manager.WaitExitThenApplyUpdates(pending, silent: false, restart: true);
    }
}
