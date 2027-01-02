using System;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using OmniKey.Windows.Updates;
using Xunit;

namespace OmniKey.Windows.Tests;

public sealed class DesktopUpdateControllerTests
{
    [Fact]
    public async Task OptingOutDuringRestartPreparationDefersApply()
    {
        bool optedIn = true;
        var client = new Client { PendingRelease = new("1.22.11") };
        var controller = Create(client, save: () => { optedIn = false; return Task.CompletedTask; });
        await controller.CheckAsync();
        Assert.Equal(RestartOutcome.Deferred, await controller.RestartAsync(() => optedIn));
        Assert.Equal(UpdatePhase.Ready, controller.State.Phase);
        Assert.Equal(0, client.Applies);
    }

    [Fact]
    public async Task DraftDuringVerificationDefersBeforeSavingAndAllowsRetry()
    {
        var client = new Client { PendingRelease = new("1.22.11") };
        int checks = 0, saves = 0;
        var controller = Create(client, () => Task.FromResult<string?>(++checks == 2 ? "New draft" : null),
            save: () => { saves++; return Task.CompletedTask; });
        await controller.CheckAsync();
        Assert.Equal(RestartOutcome.Deferred, await controller.RestartAsync());
        Assert.Equal(0, saves);
        Assert.Equal(0, client.Applies);
        Assert.Equal(RestartOutcome.Scheduled, await controller.RestartAsync());
        Assert.Equal(1, saves);
        Assert.Equal(1, client.Applies);
    }

    [Fact]
    public async Task FailedIntegrityCheckNeverSchedulesRestart()
    {
        var client = new Client { PendingRelease = new("1.22.11"), VerificationError = new InvalidOperationException() };
        var controller = Create(client);
        await controller.CheckAsync();
        Assert.Equal(RestartOutcome.LaunchFailed, await controller.RestartAsync());
        Assert.Equal(UpdatePhase.Failed, controller.State.Phase);
        Assert.NotNull(UpdateNotification.Key(controller.State, null, false));
        Assert.Equal(0, client.Applies);
        Assert.False(controller.ApplyScheduled);
    }

    private sealed class Client : IDesktopUpdateClient
    {
        public bool IsInstalled { get; set; } = true;
        public DesktopRelease? PendingRelease { get; set; }
        public DesktopRelease? Available { get; set; } = new("1.22.10");
        public Exception? CheckError, DownloadError, ApplyError, VerificationError;
        public Task VerifyPendingAsync(DesktopRelease release) =>
            VerificationError is null ? Task.CompletedTask : Task.FromException(VerificationError);
        public int Checks, Downloads, Applies;
        public TaskCompletionSource? CheckGate;
        public async Task<DesktopRelease?> CheckAsync(CancellationToken token)
        {
            Checks++;
            if (CheckGate is not null) await CheckGate.Task;
            if (CheckError is not null) throw CheckError;
            return Available;
        }
        public Task DownloadAsync(DesktopRelease release, IProgress<int> progress, CancellationToken token)
        {
            Downloads++; progress.Report(35); progress.Report(200);
            if (DownloadError is not null) throw DownloadError;
            PendingRelease = release;
            return Task.CompletedTask;
        }
        public void ScheduleApplyAndRestart() { Applies++; if (ApplyError is not null) throw ApplyError; }
    }

    [Fact]
    public async Task PortableRequiresManualReplacementAndDoesNotCheckFeed()
    {
        var client = new Client { IsInstalled = false };
        var controller = Create(client);
        await controller.CheckAsync();
        Assert.Equal(UpdatePhase.MigrationRequired, controller.State.Phase);
        Assert.Equal(0, client.Checks);
        Assert.Contains("updated manually", controller.State.Message);
        Assert.Contains("send or save drafts and finish active work", controller.State.Message);
        Assert.Contains("Start Menu and Startup shortcuts", controller.State.Message);
        Assert.Equal("https://getomnikey.com/windows/installer", DesktopUpdateController.InstallerUrl);
        controller.ReportMigrationError();
        Assert.Contains(DesktopUpdateController.InstallerUrl, controller.State.Message);
        await controller.CheckAsync();
        Assert.Contains("download the signed installer", controller.State.Message);
        await controller.DownloadAsync(); await controller.RestartAsync();
        Assert.Equal(0, client.Downloads); Assert.Equal(0, client.Applies);
    }

    [Fact]
    public async Task UnavailableFeedIsNotReportedAsCurrentAndRetryRecovers()
    {
        var client = new Client { CheckError = new HttpRequestException("secret URL must not appear") };
        var controller = Create(client);
        await controller.CheckAsync();
        Assert.Equal(UpdatePhase.Failed, controller.State.Phase);
        Assert.DoesNotContain("secret URL", controller.State.Message);
        client.CheckError = null; client.Available = null;
        await controller.CheckAsync();
        Assert.Equal(UpdatePhase.Current, controller.State.Phase);
    }

    [Fact]
    public async Task DownloadFailureRetainsReleaseForRetryAndReportsProgress()
    {
        var client = new Client { DownloadError = new HttpRequestException() };
        var controller = Create(client);
        int progress = 0;
        controller.Changed += () => { if (controller.State.Phase == UpdatePhase.Downloading) progress = controller.State.Progress; };
        await controller.CheckAsync(); await controller.DownloadAsync();
        Assert.Equal(UpdatePhase.Failed, controller.State.Phase);
        Assert.Equal("1.22.10", controller.State.Release?.Version);
        Assert.Equal(100, progress);
        client.DownloadError = null;
        await controller.DownloadAsync();
        Assert.Equal(UpdatePhase.Ready, controller.State.Phase);
        Assert.Equal(2, client.Downloads);
    }

    [Fact]
    public async Task PendingDownloadSurvivesProcessRestartWithoutNetworkCheck()
    {
        var client = new Client { PendingRelease = new("1.22.10"), CheckError = new HttpRequestException() };
        var controller = Create(client);
        await controller.CheckAsync();
        Assert.Equal(UpdatePhase.Ready, controller.State.Phase);
        Assert.Equal(0, client.Checks);
    }

    [Fact]
    public async Task ConcurrentChecksAreDeduplicated()
    {
        var client = new Client { CheckGate = new() };
        var controller = Create(client);
        var first = controller.CheckAsync(); await controller.CheckAsync();
        Assert.Equal(1, client.Checks);
        client.CheckGate.SetResult(); await first;
    }

    [Fact]
    public async Task ActiveWorkDefersRestartAndKeepsUpdateReady()
    {
        var client = new Client(); int exits = 0;
        var controller = Create(client, () => Task.FromResult<string?>("An agent session is active."), exit: () => exits++);
        await controller.CheckAsync(); await controller.DownloadAsync(); await controller.RestartAsync();
        Assert.Equal(UpdatePhase.Ready, controller.State.Phase);
        Assert.Contains("Restart pending", controller.State.Message);
        Assert.Equal(0, client.Applies); Assert.Equal(0, exits);
    }

    [Fact]
    public async Task RechecksActiveWorkAfterStatePersistence()
    {
        var client = new Client(); bool busy = false;
        var controller = Create(client, () => Task.FromResult<string?>(busy ? "Busy" : null),
            () => { busy = true; return Task.CompletedTask; });
        await controller.CheckAsync(); await controller.DownloadAsync();
        Assert.Equal(RestartOutcome.Deferred, await controller.RestartAsync());
        Assert.Equal(0, client.Applies);
    }

    [Fact]
    public async Task FailedUpdaterLaunchKeepsAppAliveAndAllowsRetry()
    {
        var client = new Client { ApplyError = new InvalidOperationException("private path") }; int exits = 0, saves = 0;
        var controller = Create(client, save: () => { saves++; return Task.CompletedTask; }, exit: () => exits++);
        await controller.CheckAsync(); await controller.DownloadAsync();
        Assert.Equal(RestartOutcome.LaunchFailed, await controller.RestartAsync());
        Assert.Equal(UpdatePhase.Ready, controller.State.Phase);
        Assert.Equal(0, exits); Assert.Equal(1, saves);
        Assert.DoesNotContain("private path", controller.State.Message);
        client.ApplyError = null; await controller.RestartAsync();
        Assert.Equal(UpdatePhase.Applying, controller.State.Phase); Assert.Equal(1, exits);
    }

    [Fact]
    public async Task StateSaveFailureDoesNotScheduleApplyOrExit()
    {
        var client = new Client();
        var controller = Create(client, save: () => throw new System.IO.IOException());
        await controller.CheckAsync(); await controller.DownloadAsync(); await controller.RestartAsync();
        Assert.Equal(0, client.Applies); Assert.Equal(UpdatePhase.Ready, controller.State.Phase);
    }

    [Fact]
    public async Task ExitFailureAfterSchedulingCannotScheduleSecondUpdater()
    {
        var client = new Client();
        var controller = Create(client, exit: () => throw new InvalidOperationException());
        await controller.CheckAsync(); await controller.DownloadAsync(); await controller.RestartAsync();
        Assert.True(controller.ApplyScheduled); Assert.Equal(UpdatePhase.Applying, controller.State.Phase);
        await controller.CheckAsync(); await controller.RestartAsync();
        Assert.Equal(1, client.Applies);
    }
    private static DesktopUpdateController Create(Client client, Func<Task<string?>>? blocker = null,
        Func<Task>? save = null, Action? exit = null) => new(client,
            blocker ?? (() => Task.FromResult<string?>(null)), save ?? (() => Task.CompletedTask), exit ?? (() => { }));
}
