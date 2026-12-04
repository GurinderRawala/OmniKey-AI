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
        Assert.Equal(1, patch.Split("diff --git a/scratch/note.txt", StringSplitOptions.None).Length - 1);
        Assert.Contains(final.coverage!, x => x.status == "complete");
    }

    [Fact]
    public async Task NonGitFilesystemRootIsReturnedAndCompared()
    {
        string plain = Path.Combine(Path.GetTempPath(), "omnikey-plain-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(plain);
        try
        {
            File.WriteAllText(Path.Combine(plain, "note.txt"), "before\n");
            var collector = new GitDiffCollector();
            var baseline = await collector.CollectAsync(new() { request_id = "plain1", phase = "baseline", filesystem = true, candidate_paths = { plain } }, CancellationToken.None);
            Assert.Contains(baseline.baselines!, x => string.Equals(x.root, plain, StringComparison.OrdinalIgnoreCase));
            File.WriteAllText(Path.Combine(plain, "note.txt"), "after\n");
            var final = await collector.CollectAsync(new() { request_id = "plain2", phase = "final", filesystem = true, candidate_paths = { plain }, baselines = baseline.baselines }, CancellationToken.None);
            Assert.Contains("+after", Assert.Single(final.repositories).patch);
            Assert.Contains(final.coverage!, x => x.root == plain && x.status == "complete");
        }
        finally { Directory.Delete(plain, true); }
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

    [Fact]
    public async Task UntrackedPatchHasValidHunkAndPreservesBlankLines()
    {
        File.WriteAllText(Path.Combine(_root, "new.txt"), "first\n\nlast");
        var result = await new GitDiffCollector().CollectAsync(new() { request_id = "hunk", candidate_paths = new() { _root } }, CancellationToken.None);
        string patch = Assert.Single(result.repositories).patch;
        Assert.Contains("@@ -0,0 +1,3 @@", patch);
        Assert.Contains("+first\n+\n+last\n", patch);
        Assert.Contains("\\ No newline at end of file", patch);
    }

    [Fact]
    public async Task CleanTreeCapturesExplicitlyEligibleCommit()
    {
        File.WriteAllText(Path.Combine(_root, "committed.txt"), "agent change\n");
        Git("add", "."); Git("commit", "-m", "agent change");
        var start = new ProcessStartInfo("git") { WorkingDirectory = _root, RedirectStandardOutput = true, UseShellExecute = false };
        start.ArgumentList.Add("rev-parse"); start.ArgumentList.Add("HEAD");
        using var process = Process.Start(start)!;
        string commit = (await process.StandardOutput.ReadToEndAsync()).Trim();
        await process.WaitForExitAsync();
        var result = await new GitDiffCollector().CollectAsync(new() { request_id = "commit", candidate_paths = new() { _root },
            eligible_commits = new() { new() { root = _root, commit = commit } } }, CancellationToken.None);
        var patch = Assert.Single(result.repositories);
        Assert.Equal("commit", patch.scope);
        Assert.Equal(commit, patch.commit);
        Assert.Contains("+agent change", patch.patch);
    }

    [Fact]
    public async Task UntrackedCrLfIsNormalizedBeforeTrimming()
    {
        File.WriteAllText(Path.Combine(_root, "crlf.txt"), "a\r\nb\r\n");
        var result = await new GitDiffCollector().CollectAsync(new() { request_id = "crlf", candidate_paths = new() { _root } }, CancellationToken.None);
        string patch = Assert.Single(result.repositories).patch;
        Assert.Contains("@@ -0,0 +1,2 @@\n+a\n+b\n", patch);
        Assert.DoesNotContain("\r", patch);
    }

    [Fact]
    public async Task LiveGitCaptureWorksWithoutFilesystemFlagAndBeyondManifestLimits()
    {
        for (int i = 0; i < 310; i++) File.WriteAllText(Path.Combine(_root, $"file-{i}.txt"), "before\n");
        Git("add", "."); Git("commit", "-m", "base");
        var collector = new GitDiffCollector();
        var baseline = await collector.CollectAsync(new() { request_id = "base", phase = "baseline", candidate_paths = { _root } }, CancellationToken.None);
        File.WriteAllText(Path.Combine(_root, "file-0.txt"), "after\n");
        File.Delete(Path.Combine(_root, "file-1.txt"));
        File.WriteAllText(Path.Combine(_root, "new.txt"), "added\n");
        var live = collector.CaptureLive("live", CancellationToken.None);
        string patch = Assert.Single(live.repositories).patch;
        Assert.Contains("+after", patch); Assert.Contains("+added", patch); Assert.Contains("deleted file mode", patch);
        var final = await collector.CollectAsync(new() { request_id = "final", phase = "final", filesystem = true,
            baselines = baseline.baselines, candidate_paths = { _root } }, CancellationToken.None);
        Assert.Equal(patch, Assert.Single(final.repositories).patch);
        Assert.All(final.coverage!, c => Assert.Equal("complete", c.status));
    }

    [Fact]
    public async Task TrackerSuppressesDuplicateScansAndStopsAtCompletion()
    {
        File.WriteAllText(Path.Combine(_root, "tracked.txt"), "base\n"); Git("add", "."); Git("commit", "-m", "base");
        var collector = new GitDiffCollector();
        await collector.CollectAsync(new() { request_id = "base", phase = "baseline", candidate_paths = { _root } }, CancellationToken.None);
        var snapshots = new System.Collections.Generic.List<LiveTurnDiff>();
        await using var tracker = new LiveDiffTracker(collector, "unique-turn", snapshots.Add);
        tracker.CaptureNow(); tracker.CaptureNow();
        Assert.Single(snapshots);
        File.WriteAllText(Path.Combine(_root, "tracked.txt"), "changed\n");
        tracker.CaptureNow();
        Assert.Equal(2, snapshots.Count);
        await tracker.CompleteAsync();
        Assert.Equal(LiveDiffState.Completed, snapshots.Last().State);
        tracker.CaptureNow();
        Assert.Equal(3, snapshots.Count);
    }

    [Fact]
    public async Task StagedOnlyChangesOverrideEligibleCommitFallback()
    {
        File.WriteAllText(Path.Combine(_root, "staged.txt"), "before\n"); Git("add", "."); Git("commit", "-m", "base");
        File.WriteAllText(Path.Combine(_root, "staged.txt"), "after\n"); Git("add", ".");
        var response = await new GitDiffCollector().CollectAsync(new() { request_id = "staged", candidate_paths = { _root } }, CancellationToken.None);
        Assert.Contains("+after", Assert.Single(response.repositories).patch);
        Assert.Equal("working_tree", response.repositories[0].scope);
    }

    [Fact]
    public async Task OnlyEligibleHeadCanProduceCommitPatch()
    {
        File.WriteAllText(Path.Combine(_root, "committed.txt"), "one\n"); Git("add", "."); Git("commit", "-m", "one");
        var start = new ProcessStartInfo("git") { WorkingDirectory = _root, RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true };
        start.ArgumentList.Add("rev-parse"); start.ArgumentList.Add("HEAD");
        using var process = Process.Start(start)!;
        string oldHead = process.StandardOutput.ReadToEnd().Trim(); process.WaitForExit();
        File.WriteAllText(Path.Combine(_root, "committed.txt"), "two\n"); Git("add", "."); Git("commit", "-m", "two");
        var response = await new GitDiffCollector().CollectAsync(new() { request_id = "old", candidate_paths = { _root }, eligible_commits = new() { new() { root = _root, commit = oldHead } } }, CancellationToken.None);
        Assert.Empty(response.repositories);
    }

    [Fact]
    public async Task FailedFinalScanKeepsLastSuccessfulLivePatch()
    {
        File.WriteAllText(Path.Combine(_root,"a.txt"),"before\n"); Git("add","."); Git("commit","-m","base");
        var collector=new GitDiffCollector();
        await collector.CollectAsync(new(){request_id="b",phase="baseline",candidate_paths={_root}},CancellationToken.None);
        var snapshots=new System.Collections.Generic.List<LiveTurnDiff>();
        await using var tracker=new LiveDiffTracker(collector,"turn",snapshots.Add);
        File.WriteAllText(Path.Combine(_root,"a.txt"),"after\n");tracker.CaptureNow();
        Assert.True(snapshots.Last().HasChanges);
        File.WriteAllBytes(Path.Combine(_root,"oversized.tmp"),new byte[600*1024]);
        await tracker.CompleteAsync();
        Assert.Equal(LiveDiffState.Partial,snapshots.Last().State);
        Assert.True(snapshots.Last().IsFinal);
        Assert.Equal("Completed changes (partial capture)", snapshots.Last().StatusText);
        Assert.Contains("+after",Assert.Single(snapshots.Last().Repositories).patch);
    }

    private void Git(params string[] args)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = _root, RedirectStandardError = true, UseShellExecute = false };
        foreach (string arg in args) start.ArgumentList.Add(arg);
        using var p = Process.Start(start)!;
        var error = p.StandardError.ReadToEndAsync();
        p.WaitForExit(); Assert.True(p.ExitCode == 0, error.GetAwaiter().GetResult());
    }
}
