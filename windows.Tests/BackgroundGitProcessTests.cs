using System.IO;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Xunit;

namespace OmniKey.Windows.Tests;

public sealed class BackgroundGitProcessTests
{
    // WPF cannot launch on the cross-platform test host. Guard the actual
    // launch configurations, including both frequently executed Git helpers.
    [Theory]
    [InlineData("Diffs/GitDiffCollector.cs")]
    [InlineData("GitHub/SessionGitHubDiscovery.cs")]
    public void GitProbesNeverCreateAnInteractiveConsole(string relativePath)
    {
        string source = File.ReadAllText(Path.Combine(Root(), "windows", relativePath));
        var initializers = Regex.Matches(source, "new ProcessStartInfo\\(\"git\"\\)\\s*\\{([^}]+)\\}");
        var initializer = Assert.Single(initializers);
        string settings = initializer.Groups[1].Value;
        Assert.Matches(@"\bCreateNoWindow\s*=\s*true\b", settings);
        Assert.Matches(@"\bUseShellExecute\s*=\s*false\b", settings);
        Assert.Matches(@"\bRedirectStandardOutput\s*=\s*true\b", settings);
        Assert.Matches(@"\bRedirectStandardError\s*=\s*true\b", settings);
    }

    private static string Root([CallerFilePath] string here = "") =>
        Path.Combine(Path.GetDirectoryName(here)!, "..");
}
