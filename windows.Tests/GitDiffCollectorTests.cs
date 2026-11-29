using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using OmniKey.Windows.Diffs;
using Xunit;

namespace OmniKey.Windows.Tests;

public sealed class GitDiffCollectorTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "omnikey-win-diff-" + Guid.NewGuid().ToString("N"));
    public GitDiffCollectorTests() { Directory.CreateDirectory(_root); Git("init"); Git("config", "user.email", "test@example.com"); Git("config", "user.name", "Test"); }
    public void Dispose()
    {
        if (!Directory.Exists(_root)) return;
        foreach (string file in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories))
            File.SetAttributes(file, FileAttributes.Normal);
        Directory.Delete(_root, true);
    }

    [Fact]
    public async Task BaselineThenFinalCapturesTrackedAndUntrackedChanges()
    {
        File.WriteAllText(Path.Combine(_root, "tracked.txt"), "before\n"); Git("add", "."); Git("commit", "-m", "base");
        var collector = new GitDiffCollector();
        var baseline = await collector.CollectAsync(new() { request_id = "r1", phase = "baseline", baseline_source = "turn_start", candidate_paths = { _root } }, CancellationToken.None);
        Assert.Equal("ok", baseline.status); Assert.Single(baseline.baselines!);
        File.WriteAllText(Path.Combine(_root, "tracked.txt"), "after\n"); File.WriteAllText(Path.Combine(_root, "new.txt"), "new\n");
        var final = await collector.CollectAsync(new() { request_id = "r2", phase = "final", candidate_paths = { _root }, baselines = baseline.baselines }, CancellationToken.None);
        string patch = Assert.Single(final.repositories).patch;
        Assert.Contains("tracked.txt", patch); Assert.Contains("new.txt", patch); Assert.Contains("+after", patch);
    }

    [Fact]
    public async Task FilesystemSnapshotSurvivesSourceCleanup()
    {
        File.WriteAllText(Path.Combine(_root, "tracked.txt"), "base\n"); Git("add", "."); Git("commit", "-m", "base");
        string scratch = Path.Combine(_root, "scratch"); Directory.CreateDirectory(scratch);
        File.WriteAllText(Path.Combine(scratch, "note.txt"), "before\n");
        var collector = new GitDiffCollector();
        var baseline = await collector.CollectAsync(new() { request_id = "fs1", phase = "baseline", filesystem = true, candidate_paths = { scratch } }, CancellationToken.None);
        File.WriteAllText(Path.Combine(scratch, "note.txt"), "after\n");
        var final = await collector.CollectAsync(new() { request_id = "fs2", phase = "final", filesystem = true, candidate_paths = { scratch }, baselines = baseline.baselines }, CancellationToken.None);
        string patch = Assert.Single(final.repositories).patch;
        Directory.Delete(scratch, true);
        Assert.Contains("+after", patch);
        Assert.Contains(final.coverage!, x => x.status == "complete");
    }

    [Fact]
    public async Task InvalidOrNonRepositoryRequestsFailClosed()
    {
        var collector = new GitDiffCollector();
        var invalid = await collector.CollectAsync(new() { request_id = "bad", phase = "future", candidate_paths = { _root } }, CancellationToken.None);
        Assert.Equal("unavailable", invalid.status); Assert.Empty(invalid.repositories);
        string plain = Path.Combine(_root, "plain"); Directory.CreateDirectory(plain);
        var missing = await collector.CollectAsync(new() { request_id = "none", candidate_paths = { Path.GetTempPath() } }, CancellationToken.None);
        Assert.Equal("not_repository", missing.status);
    }

    private void Git(params string[] args)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = _root, RedirectStandardError = true, UseShellExecute = false };
        foreach (string arg in args) start.ArgumentList.Add(arg);
        using var p = Process.Start(start)!; p.WaitForExit(); Assert.True(p.ExitCode == 0, p.StandardError.ReadToEnd());
    }
}
