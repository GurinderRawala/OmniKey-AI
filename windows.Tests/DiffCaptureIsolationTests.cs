using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using OmniKey.Windows.Diffs;
using Xunit;
namespace OmniKey.Windows.Tests;
public sealed class DiffCaptureIsolationTests
{
    [Fact]
    public async Task UnrelatedWorktreeCannotPoisonCaptureAndRequestedFailuresStayIsolated()
    {
        string parent = Path.Combine(Path.GetTempPath(), "diff-isolation-" + Guid.NewGuid().ToString("N"));
        string root = Path.Combine(parent, "repo"), other = Path.Combine(parent, "installer");
        Directory.CreateDirectory(root);
        try
        {
            void Git(params string[] args)
            {
                var start = new ProcessStartInfo("git") { WorkingDirectory = root, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
                foreach (var arg in args) start.ArgumentList.Add(arg);
                using var p = Process.Start(start)!;
                var stdout = p.StandardOutput.ReadToEndAsync(); var stderr = p.StandardError.ReadToEndAsync();
                p.WaitForExit(); System.Threading.Tasks.Task.WhenAll(stdout, stderr).GetAwaiter().GetResult(); Assert.Equal(0, p.ExitCode);
            }
            Git("init"); Git("config", "user.name", "Tests"); Git("config", "user.email", "test@example.invalid");
            File.WriteAllText(Path.Combine(root, "note.txt"), "before\n"); Git("add", "."); Git("commit", "-m", "baseline");
            Git("worktree", "add", "--detach", other);
            File.WriteAllBytes(Path.Combine(other, "installer.tgz"), new byte[536187]);
            var collector = new GitDiffCollector();
            var baseline = await collector.CollectAsync(new() { request_id = "b", phase = "baseline", filesystem = true, discover_worktrees = true, candidate_paths = { root } }, CancellationToken.None);
            Assert.Single(baseline.baselines!); Assert.Null(baseline.discovered_worktrees);
            File.WriteAllText(Path.Combine(root, "note.txt"), "after\n");
            var live = collector.CaptureLive("live", CancellationToken.None);
            Assert.Contains("+after", Assert.Single(live.repositories).patch);
            var final = await collector.CollectAsync(new() { request_id = "f", phase = "final", filesystem = true, candidate_paths = { root }, baselines = baseline.baselines }, CancellationToken.None);
            Assert.Single(final.repositories); Assert.All(final.coverage!, c => Assert.Equal("complete", c.status));
            // Explicitly requesting the bad worktree must not lose the good root.
            var both = await collector.CollectAsync(new() { request_id = "b2", phase = "baseline", filesystem = true, candidate_paths = { root, other } }, CancellationToken.None);
            var partial = await collector.CollectAsync(new() { request_id = "f2", phase = "final", filesystem = true, candidate_paths = { root, other }, baselines = both.baselines }, CancellationToken.None);
            Assert.Contains("+after", Assert.Single(partial.repositories).patch);
            Assert.Contains(partial.coverage!, c => c.status == "unavailable" && c.root == other);
            Assert.Equal(LiveDiffState.Partial, LiveTurnDiff.From("turn", 1, partial, completed: true).State);
        }
        finally
        {
            foreach (var f in Directory.EnumerateFiles(parent, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
            Directory.Delete(parent, true);
        }
    }
    [Fact]
    public void FailedCaptureDoesNotClaimZeroChanges()
    {
        var partial = LiveTurnDiff.From("t", 1, new() { coverage = new() { new() { status = "unavailable" } } });
        Assert.DoesNotContain("0 files", partial.Detail);
        Assert.Contains("incomplete", partial.Detail);
        var saved = new SavedSessionDiff { coverage = new() { new() { status = "unavailable" } } };
        Assert.Contains("incomplete", saved.Detail);
    }
}
