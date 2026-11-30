using OmniKey.Windows.GitHub;
using Xunit;

namespace OmniKey.Windows.Tests;

public sealed class SessionGitHubDiscoveryTests
{
    [Fact]
    public async System.Threading.Tasks.Task DiscoverySkipsUnrelatedPathsAndOversizedPullNumbers()
    {
        string parent = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "omnikey-discovery-" + System.Guid.NewGuid().ToString("N"));
        string repo = System.IO.Path.Combine(parent, "repo with spaces (copy)");
        System.IO.Directory.CreateDirectory(repo);
        try
        {
            void Git(params string[] args)
            {
                var start = new System.Diagnostics.ProcessStartInfo("git") { WorkingDirectory = repo, UseShellExecute = false, CreateNoWindow = true };
                foreach (string arg in args) start.ArgumentList.Add(arg);
                using var process = System.Diagnostics.Process.Start(start)!;
                process.WaitForExit();
                Assert.Equal(0, process.ExitCode);
            }
            Git("init");
            Git("remote", "add", "origin", "https://github.com/owner/repo.git");
            var messages = new[] { new ChatMessage { Text = parent + "\n" + repo + " is the workspace.\nhttps://github.com/owner/repo/pull/99999999999999999 https://github.com/owner/repo/pull/96 https://github.com/owner/repo/pull/97 https://github.com/owner/repo/pull/96 https://github.com/other/repo/pull/98" } };
            var info = await SessionGitHubDiscovery.DiscoverAsync(messages);
            Assert.NotNull(info);
            Assert.Equal("owner/repo", info.Repository);
            Assert.Equal(new[] { 96, 97 }, System.Linq.Enumerable.Select(info.PullRequests, pr => pr.Number));
        }
        finally
        {
            foreach (string path in System.IO.Directory.EnumerateFiles(parent, "*", System.IO.SearchOption.AllDirectories))
                System.IO.File.SetAttributes(path, System.IO.FileAttributes.Normal);
            System.IO.Directory.Delete(parent, true);
        }
    }

    [Theory]
    [InlineData("git@github.com:owner/repo.git", "owner/repo")]
    [InlineData("https://github.com/owner/repo.git", "owner/repo")]
    [InlineData("https://gitlab.com/owner/repo", null)]
    [InlineData("https://github.com/owner/repo/extra", null)]
    public void RepositoryFromRemoteValidatesGitHubRepositoryShape(string remote, string? expected) =>
        Assert.Equal(expected, SessionGitHubDiscovery.RepositoryFromRemote(remote));
}
