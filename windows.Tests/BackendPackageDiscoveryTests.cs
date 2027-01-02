using System;
using System.Net.Http;
using System.Threading.Tasks;
using OmniKey.Windows.Updates;
using Xunit;
namespace OmniKey.Windows.Tests;
public sealed class BackendPackageDiscoveryTests
{
    private static BackendInstallation Installed => new("package", "prefix", "1.8.33", null);
    [Fact]
    public async Task RegistryFailurePreservesVerifiedInstalledVersion()
    {
        var result = await BackendPackageDiscovery.CheckAsync(() => Task.FromResult(Installed), () => throw new HttpRequestException());
        Assert.Equal("1.8.33", result.InstalledVersion); Assert.Null(result.RunningVersion); Assert.Null(result.LatestVersion);
        Assert.False(result.UpdateAvailable); Assert.False(result.CanUpdate); Assert.NotNull(result.Installation);
    }
    [Fact]
    public async Task InvalidRegistryMetadataDoesNotEraseInstalledVersion()
    {
        var result = await BackendPackageDiscovery.CheckAsync(() => Task.FromResult(Installed), () => Task.FromResult("not-a-version"));
        Assert.Equal("1.8.33", result.InstalledVersion); Assert.Null(result.LatestVersion);
    }
    [Fact]
    public async Task SuccessfulRegistryLookupDoesNotInventRunningVersion()
    {
        var result = await BackendPackageDiscovery.CheckAsync(() => Task.FromResult(Installed), () => Task.FromResult("1.8.34"));
        Assert.True(result.UpdateAvailable); Assert.Equal("1.8.34", result.LatestVersion); Assert.Null(result.RunningVersion);
    }
    [Fact]
    public async Task IdentityFailureIsNotReportedAsVerified()
    {
        var result = await BackendPackageDiscovery.CheckAsync(
            () => throw new InvalidOperationException(), () => Task.FromResult("1.8.34"));
        Assert.Null(result.Installation); Assert.Null(result.InstalledVersion); Assert.False(result.CanUpdate);
        Assert.Equal("1.8.34", result.LatestVersion);
    }
}
