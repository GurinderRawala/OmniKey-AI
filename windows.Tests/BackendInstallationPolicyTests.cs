using System;
using System.IO;
using OmniKey.Windows.Updates;
using Xunit;

namespace OmniKey.Windows.Tests;

public sealed class BackendInstallationPolicyTests
{
    [Fact]
    public void ListenerMustBelongToExactPackageNotAnotherGlobalInstallation()
    {
        var prefix = Path.Combine(Path.GetTempPath(), "actual-npm-prefix");
        var root = Path.Combine(prefix, "node_modules");
        var entry = Path.Combine(root, "omnikey-cli", "backend-dist", "index.js");
        var installation = BackendInstallationPolicy.Validate(entry, root, "1.8.34", "1.8.33");
        Assert.Equal(prefix, installation.Prefix);
        Assert.Equal("1.8.34", installation.InstalledVersion);
        Assert.Equal("1.8.33", installation.RunningVersion);
        Assert.Throws<InvalidOperationException>(() => BackendInstallationPolicy.Validate(entry,
            Path.Combine(Path.GetTempPath(), "unrelated-prefix", "node_modules"), "1.8.34", "1.8.33"));
    }

    [Fact]
    public void SourceCheckoutsAndNonGlobalBundlesAreNotBlindlyUpdated()
    {
        var root = Path.Combine(Path.GetTempPath(), "node_modules");
        Assert.Throws<InvalidOperationException>(() => BackendInstallationPolicy.Validate(
            Path.Combine(Path.GetTempPath(), "source", "api", "dist", "index.js"), root, "1.8.34", null));
    }

    [Theory]
    [InlineData("1.8.34", true)]
    [InlineData("1.8.34; injected", false)]
    [InlineData("latest", false)]
    [InlineData("01.8.34", false)]
    [InlineData("1.8.34-beta.1", false)]
    [InlineData("1.8.34\n", false)]
    public void OnlyExactStablePackageVersionsAreAccepted(string value, bool accepted) =>
        Assert.Equal(accepted, BackendInstallationPolicy.IsStableVersion(value));

    [Theory]
    [InlineData(1, 1, true)]
    [InlineData(1, 2, true)]
    [InlineData(2, 2, false)]
    [InlineData(0, 1, false)]
    [InlineData(2, 1, false)]
    public void CompatibilityUsesAnExplicitProtocolRange(int minimum, int maximum, bool compatible) =>
        Assert.Equal(compatible, BackendInstallationPolicy.IsCompatible(minimum, maximum));
}
