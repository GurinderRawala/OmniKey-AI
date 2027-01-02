using System;
using System.Threading;
using System.Threading.Tasks;

namespace OmniKey.Windows.Updates;

internal enum RestartOutcome { Deferred, LaunchFailed, Scheduled }
internal enum UpdatePhase { Unknown, Checking, Current, Available, Downloading, Ready, Applying, Failed, MigrationRequired }
internal sealed record DesktopRelease(string Version, string Notes = "");
internal sealed record DesktopUpdateState(UpdatePhase Phase, string Message, DesktopRelease? Release = null, int Progress = 0);

internal interface IDesktopUpdateClient
{
    bool IsInstalled { get; }
    DesktopRelease? PendingRelease { get; }
    Task<DesktopRelease?> CheckAsync(CancellationToken cancellationToken);
    Task DownloadAsync(DesktopRelease release, IProgress<int> progress, CancellationToken cancellationToken);
    void ScheduleApplyAndRestart();
}

/// <summary>One shared lifecycle for the notification, Updates page, and background scheduler.
/// Callers marshal Changed onto their UI dispatcher. Errors never mean "up to date".</summary>
internal sealed class DesktopUpdateController
{
    internal const string PortableReleasesUrl = "https://github.com/GurinderRawala/OmniKey-AI/releases?q=windows-v";
    private readonly IDesktopUpdateClient _client;
    private readonly SemaphoreSlim _operation = new(1, 1);
    private readonly Func<Task<string?>> _restartBlocker;
    private readonly Func<Task> _prepareShutdown;
    private readonly Action _exit;
    public DesktopUpdateState State { get; private set; } = new(UpdatePhase.Unknown, "Updates have not been checked.");
    public event Action? Changed;
    public bool ApplyScheduled { get; private set; }
    public void ReportMigrationError() => Set(State with { Message = $"Could not open the Windows releases page. Open {PortableReleasesUrl} manually." });

    public DesktopUpdateController(IDesktopUpdateClient client, Func<Task<string?>> restartBlocker,
        Func<Task> prepareShutdown, Action exit)
    {
        _client = client; _restartBlocker = restartBlocker; _prepareShutdown = prepareShutdown; _exit = exit;
    }

    private void Set(DesktopUpdateState state) { State = state; Changed?.Invoke(); }

    public async Task CheckAsync(CancellationToken cancellationToken = default)
    {
        if (ApplyScheduled || !await _operation.WaitAsync(0, cancellationToken)) return;
        try
        {
            if (!_client.IsInstalled)
            {
                Set(new(UpdatePhase.MigrationRequired, "This portable ZIP is updated manually: download the new bundle, send or save drafts and finish active work, then exit the desktop app from its tray menu. Extract into a new folder, launch OmniKey AI.exe, and update your Start Menu and Startup shortcuts to that new launcher. Settings remain in your user profile. Installer-based updates are not published yet."));
                return;
            }
            if (_client.PendingRelease is { } pending)
            {
                Set(new(UpdatePhase.Ready, "Downloaded. Restart to update.", pending, 100));
                return;
            }
            Set(new(UpdatePhase.Checking, "Checking Windows app updates…"));
            var release = await _client.CheckAsync(cancellationToken);
            Set(release is null ? new(UpdatePhase.Current, "The Windows app is up to date.") :
                new(UpdatePhase.Available, $"Windows app {release.Version} is available.", release));
        }
        catch (Exception ex) { Set(new(UpdatePhase.Failed, "Could not check Windows updates. " + SafeError(ex))); }
        finally { _operation.Release(); }
    }

    public async Task DownloadAsync(CancellationToken cancellationToken = default)
    {
        if (ApplyScheduled || !await _operation.WaitAsync(0, cancellationToken)) return;
        var release = State.Release;
        try
        {
            if (release is null || State.Phase is UpdatePhase.Ready or UpdatePhase.Applying) return;
            Set(new(UpdatePhase.Downloading, "Downloading Windows app update…", release));
            // A synchronous progress adapter prevents callbacks queued after completion from resetting Ready.
            await _client.DownloadAsync(release, new DownloadProgress(value =>
                Set(new(UpdatePhase.Downloading, $"Downloading Windows app update… {Math.Clamp(value, 0, 100)}%", release, Math.Clamp(value, 0, 100)))), cancellationToken);
            Set(new(UpdatePhase.Ready, "Downloaded. Restart to update.", release, 100));
        }
        catch (Exception ex) { Set(new(UpdatePhase.Failed, "Download did not complete. Retry is safe. " + SafeError(ex), release)); }
        finally { _operation.Release(); }
    }

    public async Task<RestartOutcome> RestartAsync()
    {
        if (ApplyScheduled) return RestartOutcome.Scheduled;
        if (!await _operation.WaitAsync(0)) return RestartOutcome.Deferred;
        var release = State.Release;
        try
        {
            if (State.Phase != UpdatePhase.Ready) return RestartOutcome.Deferred;
            var blocker = await _restartBlocker();
            if (blocker is not null) { Set(State with { Message = "Restart pending: " + blocker }); return RestartOutcome.Deferred; }
            // State is saved BEFORE starting Update.exe's bounded exit wait. Never touch the daemon.
            await _prepareShutdown();
            // Recheck after any asynchronous state save to close the active-work race.
            blocker = await _restartBlocker();
            if (blocker is not null) { Set(State with { Message = "Restart pending: " + blocker }); return RestartOutcome.Deferred; }
            _client.ScheduleApplyAndRestart(); // If updater launch fails, keep the current app alive.
            ApplyScheduled = true;
            Set(new(UpdatePhase.Applying, "Restarting to apply the Windows update…", release, 100));
            _exit();
            return RestartOutcome.Scheduled;
        }
        catch (Exception ex)
        {
            Set(ApplyScheduled
                ? new(UpdatePhase.Applying, "Updater is already scheduled. Exit the desktop app from the tray to finish; do not start another update.", release, 100)
                : new(UpdatePhase.Ready, "Could not restart. Retry from Updates. " + SafeError(ex), release, 100));
            return ApplyScheduled ? RestartOutcome.Scheduled : RestartOutcome.LaunchFailed;
        }
        finally { _operation.Release(); }
    }

    private static string SafeError(Exception ex) => ex switch
    {
        OperationCanceledException => "The operation was canceled or timed out.",
        System.Net.Http.HttpRequestException => "Check your connection and the update feed, then retry.",
        _ => "The updater could not complete the operation. Check the local updater log before retrying."
    };
    private sealed class DownloadProgress(Action<int> report) : IProgress<int> { public void Report(int value) => report(value); }
}
