using System;
using System.Threading;
using System.Threading.Tasks;
using Velopack;

namespace OmniKey.Windows.Updates;

internal sealed class VelopackDesktopUpdateClient : IDesktopUpdateClient
{
    // Dedicated channel: never mix these packages with the npm/macOS release feed.
    internal const string FeedUrl = "https://getomnikey.com/windows/updates";
    private sealed class Manager(string url) : UpdateManager(url)
    {
        internal async Task VerifyAsync(VelopackAsset asset)
        {
            if (asset.PackageId != "OmniKeyDesktop" || asset.FileName != $"OmniKeyDesktop-{asset.Version}-full.nupkg" ||
                asset.SHA256?.Length != 64)
                throw new InvalidOperationException("Unexpected package identity.");
            try { await VerifyPackageChecksumAsync(asset); }
            catch (Velopack.Exceptions.ChecksumFailedException ex)
            {
                // The SDK skips existing packages. Move a bad cached copy aside so retry can recover.
                if (System.IO.File.Exists(ex.FilePath))
                    System.IO.File.Move(ex.FilePath, ex.FilePath + ".invalid", overwrite: true);
                throw;
            }
        }
    }

    private readonly Manager _manager;
    internal VelopackDesktopUpdateClient(string feedUrl = FeedUrl) => _manager = new(feedUrl);
    private VelopackAsset? _verified;
    private Velopack.UpdateInfo? _available;
    public bool IsInstalled => _manager.IsInstalled && !_manager.IsPortable;
    private bool _ignoreStalePending;
    public DesktopRelease? PendingRelease => !_ignoreStalePending && _manager.UpdatePendingRestart is { } pending
        ? new(pending.Version.ToString()) : null;

    public async Task<DesktopRelease?> CheckAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _available = await _manager.CheckForUpdatesAsync();
        cancellationToken.ThrowIfCancellationRequested();
        return _available is null ? null : new(_available.TargetFullRelease.Version.ToString(), _available.TargetFullRelease.NotesMarkdown ?? "");
    }

    public async Task DownloadAsync(DesktopRelease release, IProgress<int> progress, CancellationToken cancellationToken)
    {
        if (_available is null || _available.TargetFullRelease.Version.ToString() != release.Version)
            throw new InvalidOperationException("Check for updates again before downloading.");
        // Velopack owns integrity validation, partial downloads, deltas, and full-package fallback.
        await _manager.DownloadUpdatesAsync(_available, progress.Report, cancellationToken);
        _ignoreStalePending = false;
    }

    public async Task VerifyPendingAsync(DesktopRelease release)
    {
        // Recheck cached bytes even when a previous process completed the download.
        _verified = null;
        var info = await _manager.CheckForUpdatesAsync();
        if (info is null || info.TargetFullRelease.Version.ToString() != release.Version)
        {
            _ignoreStalePending = true;
            throw new InvalidOperationException("This release is no longer current.");
        }
        await _manager.VerifyAsync(info.TargetFullRelease);
        _verified = info.TargetFullRelease;
    }

    public void ScheduleApplyAndRestart()
    {
        var pending = _verified ?? throw new InvalidOperationException("No verified update is ready.");
        _manager.WaitExitThenApplyUpdates(pending, silent: false, restart: true);
    }
}
