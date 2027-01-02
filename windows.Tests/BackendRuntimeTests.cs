using System;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using OmniKey.Windows.Updates;
using Xunit;
namespace OmniKey.Windows.Tests;
public sealed class BackendRuntimeTests
{
    private static BackendInstallation Installed => new("package", "prefix", "1.8.35", null);
    [Theory]
    [InlineData(true, 1, "1.8.35", true)]
    [InlineData(false, 1, "1.8.35", false)]
    [InlineData(true, 2, "1.8.35", false)]
    [InlineData(true, 1, null, false)]
    [InlineData(true, 1, "1.8.38", false)]
    public async Task StageOnlyNewerCompatibleManagedPackages(bool service, int protocol, string? running, bool eligible)
    {
        var result = await BackendPackageDiscovery.CheckAsync(() => Task.FromResult(Installed with { ManagedService = service }),
            () => Task.FromResult("1.8.37"), () => Task.FromResult(new BackendRuntimeInfo(running, protocol, protocol)));
        Assert.Equal(eligible, result.CanUpdate);
    }

    [Fact]
    public async Task ServiceInspectionFailurePreservesAuthenticatedRuntimeAndDisablesWrites()
    {
        var result = await BackendPackageDiscovery.CheckAsync(
            () => throw new BackendProbeException(BackendProbeFailure.AccessDenied), () => Task.FromResult("1.8.35"),
            () => Task.FromResult(new BackendRuntimeInfo("1.8.34", 1, 1)));
        Assert.Null(result.Installation); Assert.Null(result.InstalledVersion);
        Assert.Equal("1.8.34", result.RunningVersion); Assert.Equal("1.8.35", result.LatestVersion);
        Assert.False(result.CanUpdate); Assert.False(result.RestartRequired);
        Assert.Contains("inspection permission", result.Message); Assert.Contains("compatible", result.Message);
    }
    [Fact]
    public async Task RuntimeFailureDoesNotEraseVerifiedInstallation()
    {
        var result = await BackendPackageDiscovery.CheckAsync(() => Task.FromResult(Installed), () => Task.FromResult("1.8.35"),
            () => throw new HttpRequestException());
        Assert.Equal("1.8.35", result.InstalledVersion); Assert.Null(result.RunningVersion);
        Assert.NotNull(result.Installation); Assert.False(result.CanUpdate);
    }
    [Theory]
    [InlineData(1,1,true)] [InlineData(2,3,false)]
    public async Task ProtocolPolicyAndRestartNoticeAreExplicit(int min, int max, bool compatible)
    {
        var result = await BackendPackageDiscovery.CheckAsync(() => Task.FromResult(Installed), () => Task.FromResult("1.8.35"),
            () => Task.FromResult(new BackendRuntimeInfo("1.8.34", min, max)));
        Assert.Equal(compatible, result.Runtime!.IsCompatible); Assert.True(result.RestartRequired);
        Assert.False(result.CanUpdate); Assert.Contains("idle", result.Message);
        if (!compatible) Assert.Contains("Incompatible backend protocol", result.Message);
    }
    [Theory]
    [InlineData(404,"does not report")] [InlineData(401,"authentication")] [InlineData(403,"authentication")]
    public async Task LegacyAndAuthenticationErrorsAreActionable(int code, string expected)
    {
        var ex = await Assert.ThrowsAsync<BackendRuntimeException>(() => BackendRuntimeClient.FetchAsync(
            () => Task.FromResult(new HttpResponseMessage((HttpStatusCode)code))));
        Assert.Contains(expected, ex.Message);
    }
    [Fact]
    public async Task RuntimeReaderAcceptsValidMetadataButNotPathsAsOwnership()
    {
        var body="{\"schemaVersion\":1,\"packageVersion\":\"1.8.35\",\"desktopProtocol\":{\"minimum\":1,\"maximum\":1},\"packageRoot\":\"untrusted\"}";
        var result=await BackendRuntimeClient.FetchAsync(()=>Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent(body)}));
        Assert.Equal("1.8.35",result.PackageVersion); Assert.True(result.IsCompatible);
    }
    [Theory]
    [InlineData("{}")] [InlineData("[]")]
    [InlineData("{\"schemaVersion\":2,\"packageVersion\":\"1.2.3\"}")]
    [InlineData("{\"schemaVersion\":1,\"packageVersion\":\"bad\"}")]
    [InlineData("{\"schemaVersion\":1,\"packageVersion\":null,\"desktopProtocol\":{\"minimum\":2,\"maximum\":1}}")]
    public void InvalidRuntimeMetadataRejected(string body) => Assert.ThrowsAny<Exception>(()=>BackendRuntimeClient.Parse(Encoding.UTF8.GetBytes(body)));
    [Fact]
    public async Task OversizedRuntimeResponseRejected()
    {
        await Assert.ThrowsAsync<System.IO.InvalidDataException>(()=>BackendRuntimeClient.FetchAsync(()=>Task.FromResult(
            new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent(new string('x',16385))})));
    }
    [Fact]
    public async Task NewerRunningVersionDoesNotRecommendDowngradeRestart()
    {
        var result=await BackendPackageDiscovery.CheckAsync(()=>Task.FromResult(Installed),()=>Task.FromResult("1.8.35"),()=>Task.FromResult(new BackendRuntimeInfo("1.8.36",1,1)));
        Assert.False(result.RestartRequired); Assert.False(result.CanUpdate);
    }
    [Theory]
    [InlineData("[]")] [InlineData("{\"schemaVersion\":\"1\"}")]
    [InlineData("{\"schemaVersion\":1,\"packageVersion\":5}")]
    public async Task MalformedTypesNeverExposeRawParserErrors(string json)
    {
        var result=await BackendPackageDiscovery.CheckAsync(()=>Task.FromResult(Installed),()=>Task.FromResult("1.8.35"),
            ()=>Task.FromResult(BackendRuntimeClient.Parse(Encoding.UTF8.GetBytes(json))));
        Assert.Null(result.RunningVersion); Assert.Contains("metadata is unavailable or invalid", result.Message);
        Assert.DoesNotContain("requires an element",result.Message);
    }
    [Fact]
    public async Task DeadlineBoundsUncancellableAuthenticationAndPreservesOtherSources()
    {
        var pending=new TaskCompletionSource<HttpResponseMessage>();
        var result=await BackendPackageDiscovery.CheckAsync(()=>Task.FromResult(Installed),()=>Task.FromResult("1.8.35"),
            ()=>BackendRuntimeClient.FetchAsync(_=>pending.Task, timeout:TimeSpan.FromMilliseconds(30)));
        var content = new DisposalTrackingContent();
        pending.SetResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        await content.Disposed.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal("1.8.35",result.InstalledVersion); Assert.Equal("1.8.35",result.LatestVersion);Assert.Null(result.RunningVersion);
    }
    [Fact]
    public async Task CancellationStopsDiscovery()
    {
        using var source=new System.Threading.CancellationTokenSource();source.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>BackendPackageDiscovery.CheckAsync(
            ()=>new TaskCompletionSource<BackendInstallation>().Task,()=>Task.FromResult("1.8.35"), cancellationToken:source.Token));
    }
    [Fact]
    public void DifferentRestartVersionsHaveDifferentNotificationKeys()
    {
        var state=new DesktopUpdateState(UpdatePhase.Current,"Current");
        Assert.NotEqual(UpdateNotification.Key(state,null,true,"1.8.35","1.8.34"),UpdateNotification.Key(state,null,true,"1.8.36","1.8.35"));
    }
    [Fact]
    public async Task OverflowingVersionIsInvalidMetadataNotADiscoveryCrash()
    {
        var result = await BackendPackageDiscovery.CheckAsync(() => Task.FromResult(Installed), () => Task.FromResult("999999999999999999.1.1"));
        Assert.Null(result.LatestVersion); Assert.Equal("1.8.35", result.InstalledVersion);
    }
    [Fact]
    public async Task UnavailableRuntimeHasFixedDiagnosticAndKeepsInstalledVersion()
    {
        var result = await BackendPackageDiscovery.CheckAsync(() => Task.FromResult(Installed), () => Task.FromResult("1.8.35"),
            () => BackendRuntimeClient.FetchAsync(() => Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable))));
        Assert.Contains("metadata is unavailable or invalid", result.Message); Assert.Equal("1.8.35", result.InstalledVersion);
    }
    private sealed class DisposalTrackingContent : StringContent
    {
        internal readonly TaskCompletionSource<bool> Disposed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal DisposalTrackingContent() : base("{}") { }
        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (disposing) Disposed.TrySetResult(true);
        }
    }
    [Fact]
    public async Task ShutdownDuringRuntimeFetchPropagatesCancellation()
    {
        using var source = new System.Threading.CancellationTokenSource();
        var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var call = BackendPackageDiscovery.CheckAsync(() => Task.FromResult(Installed),
            () => throw new Exception("Registry must not run after shutdown"),
            () => BackendRuntimeClient.FetchAsync(async token =>
            {
                started.SetResult(true);
                await Task.Delay(System.Threading.Timeout.Infinite, token);
                throw new Exception("Unreachable");
            }, source.Token), source.Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(2));
        source.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => call);
    }}
