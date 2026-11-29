using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using OmniKey.Windows.Diffs;
using Xunit;

namespace OmniKey.Windows.Tests;

public sealed class DiffWorkspaceRegistrationTests
{
    [Fact]
    public async Task FollowupShellContextCapturesBeforeEditingAndDoesNotRebase()
    {
        string root = Path.Combine(Path.GetTempPath(), "diff-context-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var file = Path.Combine(root, "file.txt"); File.WriteAllText(file, "before\n");
            var message = JsonSerializer.Deserialize<AgentRunner.AgentMessage>(JsonSerializer.Serialize(new {
                working_directory = root, git_diff_context = new { candidate_paths = new[] { root } }
            }), AgentRunner.JsonOptions)!;
            var collector = new GitDiffCollector();
            Assert.Equal(LiveDiffState.Unavailable, LiveTurnDiff.From("t", 1, collector.CaptureLive("none", CancellationToken.None)).State);
            collector.BeginLiveTracking(WorkspaceEvidence.BeforeShell("Write-Output 'example'", message.working_directory, message.git_diff_context?.candidate_paths), CancellationToken.None);
            File.WriteAllText(file, "after\n"); File.WriteAllText(Path.Combine(root, "added.txt"), "added\n");
            collector.BeginLiveTracking(new[] { root }, CancellationToken.None);
            var live = LiveTurnDiff.From("t", 2, collector.CaptureLive("live", CancellationToken.None));
            Assert.Equal(2, live.Counts.Files);
            Assert.Contains("-before", string.Join("\n", live.Repositories.Select(r => r.patch)));
            var baseline = await collector.CollectAsync(new() { request_id = "b", phase = "baseline", filesystem = true, candidate_paths = { root } }, CancellationToken.None);
            var final = await collector.CollectAsync(new() { request_id = "f", phase = "final", filesystem = true, candidate_paths = { root }, baselines = baseline.baselines }, CancellationToken.None);
            Assert.Equal(2, DiffLineCounts.From(final.repositories.Select(r => r.patch)).Files);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void LiteralPowerShellAndPathsWithSpacesAreRecognizedWithoutEvaluatingExpressions()
    {
        string root = Path.Combine(Path.GetTempPath(), "diff project (copy)-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            Assert.Contains(root, WorkspaceEvidence.AbsolutePaths("Work in " + root + " and fix the issue."));
            Assert.Contains(root, WorkspaceEvidence.BeforeShell("# comment\nSet-Location -LiteralPath '" + root + "'; Write-Output test", null, null));
            Assert.Empty(WorkspaceEvidence.BeforeShell("Set-Location $project; Write-Output test", null, null));
            Assert.StartsWith("Set-Location -LiteralPath '", WorkspaceEvidence.InWorkingDirectory("Get-Location", root));
            Assert.Throws<InvalidOperationException>(() => WorkspaceEvidence.InWorkingDirectory("Get-Location", "C:relative"));
        }
        finally { Directory.Delete(root); }
    }

    [Fact]
    public void TurnPatchSerializesCamelCaseAndNullHeads()
    {
        var patch = new GitDiffRepositoryPatch { baseline_head = null, head = null, baseline_captured_at = "now", baseline_source = "before_tool" };
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(patch, AgentRunner.JsonOptions));
        Assert.Equal(JsonValueKind.Null, json.RootElement.GetProperty("baselineHead").ValueKind);
        Assert.Equal("now", json.RootElement.GetProperty("baselineCapturedAt").GetString());
        Assert.Equal("before_tool", json.RootElement.GetProperty("baselineSource").GetString());
    }
    [Fact]
    public async Task GitLiveCaptureDoesNotDependOnSmallFilesystemManifest()
    {
        string root = Path.Combine(Path.GetTempPath(), "diff-git-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            void Git(params string[] args)
            {
                var start = new System.Diagnostics.ProcessStartInfo("git") { WorkingDirectory = root, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
                foreach (var arg in args) start.ArgumentList.Add(arg);
                using var process = System.Diagnostics.Process.Start(start)!;
                var stdout = process.StandardOutput.ReadToEndAsync();
                var stderr = process.StandardError.ReadToEndAsync();
                process.WaitForExit();
                System.Threading.Tasks.Task.WhenAll(stdout, stderr).GetAwaiter().GetResult();
                Assert.Equal(0, process.ExitCode);
            }
            Git("init"); Git("config", "user.name", "Tests"); Git("config", "user.email", "test@example.invalid");
            for (int n = 0; n < 310; n++) File.WriteAllText(Path.Combine(root, $"file-{n}.txt"), "before\n");
            Git("add", "."); Git("commit", "-m", "baseline");
            var collector = new GitDiffCollector();
            await collector.CollectAsync(new() { request_id = "b", phase = "baseline", candidate_paths = { root } }, CancellationToken.None);
            File.WriteAllText(Path.Combine(root, "file-0.txt"), "after\n");
            File.Delete(Path.Combine(root, "file-1.txt"));
            File.WriteAllText(Path.Combine(root, "new.txt"), "added\n");
            var response = collector.CaptureLive("live", CancellationToken.None);
            Assert.Equal(3, DiffLineCounts.From(response.repositories.Select(r => r.patch)).Files);
            Assert.All(response.coverage!, c => Assert.Equal("complete", c.status));
        }
        finally
        {
            foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)) File.SetAttributes(file, FileAttributes.Normal);
            Directory.Delete(root, true);
        }
    }
}
