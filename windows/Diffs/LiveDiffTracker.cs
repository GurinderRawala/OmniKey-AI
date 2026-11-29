using System;
using System.Threading;
using System.Threading.Tasks;

namespace OmniKey.Windows.Diffs;

internal sealed class LiveDiffTracker : IAsyncDisposable
{
    private readonly GitDiffCollector _collector;
    private readonly string _turnId;
    private readonly Action<LiveTurnDiff> _publish;
    private readonly CancellationTokenSource _stop = new();
    private Task? _loop;
    private int _revision;
    private readonly object _captureLock = new();

    public LiveDiffTracker(GitDiffCollector collector, string turnId, Action<LiveTurnDiff> publish)
    {
        _collector = collector; _turnId = turnId; _publish = publish;
    }

    public void Start()
    {
        if (_loop is not null) return;
        _publish(new(_turnId, ++_revision, LiveDiffState.Loading, Array.Empty<GitDiffRepositoryPatch>(), Array.Empty<TurnRootCoverage>()));
        _loop = LoopAsync();
    }

    public void CaptureNow(bool completed = false) => PublishCapture(completed);

    private async Task LoopAsync()
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
        try { while (await timer.WaitForNextTickAsync(_stop.Token)) PublishCapture(completed: false); }
        catch (OperationCanceledException) { }
    }

    private void PublishCapture(bool completed)
    {
        lock (_captureLock)
        try { _publish(LiveTurnDiff.From(_turnId, ++_revision, _collector.CaptureLive($"live-{_turnId}-{_revision}", _stop.Token), completed)); }
        catch (OperationCanceledException) { }
        catch (Exception) { _publish(new(_turnId, ++_revision, LiveDiffState.Error, Array.Empty<GitDiffRepositoryPatch>(), Array.Empty<TurnRootCoverage>(), "Live changes could not be captured.")); }
    }

    public async ValueTask DisposeAsync()
    {
        _stop.Cancel();
        if (_loop is not null) try { await _loop; } catch { }
        _stop.Dispose();
    }
}
