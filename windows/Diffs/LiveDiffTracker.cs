using System;
using System.Linq;
using System.Text.Json;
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
    private string? _lastPayload;
    private bool _completed;
    private LiveTurnDiff? _lastVisible;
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

    public void CaptureNow(bool completed = false) => PublishCapture(completed, _stop.Token);

    private async Task LoopAsync()
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
        try { while (await timer.WaitForNextTickAsync(_stop.Token)) PublishCapture(false, _stop.Token); }
        catch (OperationCanceledException) { }
    }

    private void PublishCapture(bool completed, CancellationToken token)
    {
        lock (_captureLock)
        {
            if (_completed) return;
            GitDiffResponse response;
            try { response = _collector.CaptureLive("live", token); }
            catch (OperationCanceledException) when (!completed) { return; }
            catch (OperationCanceledException) { response = new() { status = "unavailable", reason = "Final changes capture timed out." }; }
            catch (Exception) { response = new() { status = "unavailable", reason = "Live changes could not be captured." }; }
            string payload = JsonSerializer.Serialize(response);
            if (!completed && payload == _lastPayload) return;
            _lastPayload = payload;
            var snapshot = LiveTurnDiff.From(_turnId, ++_revision, response, completed);
            if (!snapshot.HasChanges && snapshot.State is LiveDiffState.Error or LiveDiffState.Partial or LiveDiffState.Unavailable && _lastVisible is { HasChanges: true } previous)
                snapshot = snapshot with { State = LiveDiffState.Partial, Repositories = previous.Repositories,
                    Message = "Capture incomplete; showing the last successfully captured changes." };
            if (snapshot.HasChanges) _lastVisible = snapshot;
            _publish(snapshot);
            _completed = completed;
        }
    }

    public async Task CompleteAsync()
    {
        _stop.Cancel();
        if (_loop is not null) await _loop;
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        PublishCapture(true, deadline.Token);
    }

    public async ValueTask DisposeAsync()
    {
        _stop.Cancel();
        if (_loop is not null) await _loop;
        _stop.Dispose();
    }
}
