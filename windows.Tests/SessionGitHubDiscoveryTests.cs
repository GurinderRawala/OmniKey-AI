using OmniKey.Windows.GitHub;
using Xunit;

namespace OmniKey.Windows.Tests;

public sealed class SessionGitHubDiscoveryTests
{
    [Theory]
    [InlineData("git@github.com:owner/repo.git", "owner/repo")]
    [InlineData("https://github.com/owner/repo.git", "owner/repo")]
    [InlineData("https://gitlab.com/owner/repo", null)]
    [InlineData("https://github.com/owner/repo/extra", null)]
    public void RepositoryFromRemoteValidatesGitHubRepositoryShape(string remote, string? expected) =>
        Assert.Equal(expected, SessionGitHubDiscovery.RepositoryFromRemote(remote));
}
