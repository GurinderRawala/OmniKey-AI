using System;
using System.Threading.Tasks;
using System.Threading;

namespace OmniKey.Windows.Updates;
internal sealed record BackendPackageStatus(string? InstalledVersion, string? RunningVersion, string? LatestVersion,
    bool UpdateAvailable, bool RestartRequired, bool CanUpdate, string Message, BackendInstallation? Installation = null,
    BackendRuntimeInfo? Runtime = null);

internal static class BackendPackageDiscovery
{
    internal static async Task<BackendPackageStatus> CheckAsync(Func<Task<BackendInstallation>> identify, Func<Task<string>> latestVersion,
        Func<Task<BackendRuntimeInfo>>? runtime = null, CancellationToken cancellationToken = default)
    {
        BackendInstallation? installation = null;
        BackendRuntimeInfo? loaded = null;
        string? latest = null;
        var messages = new System.Collections.Generic.List<string>();
        // Each source is independent; never promote daemon-supplied metadata to OS ownership.
        try { installation = await identify().WaitAsync(cancellationToken); }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (BackendProbeException ex) { messages.Add(ex.Message); }
        catch { messages.Add("Cannot verify local package ownership. Package writes stay disabled."); }
        if (runtime is not null)
        {
            try { loaded = await runtime().WaitAsync(cancellationToken); }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (BackendRuntimeException ex) { messages.Add(ex.Message); }
            catch { messages.Add("Running daemon metadata is unavailable or invalid. Check connectivity and retry; installed package identity is independent."); }
        }
        try
        {
            latest = await latestVersion().WaitAsync(cancellationToken);
            if (!BackendInstallationPolicy.IsStableVersion(latest)) { latest = null; throw new InvalidOperationException(); }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch { messages.Add("The npm registry is unavailable or returned invalid metadata. Retry to check the latest version."); }
        bool available = installation is not null && latest is not null && Version.Parse(latest) > Version.Parse(installation.InstalledVersion);
        bool restart = installation is not null && loaded?.PackageVersion is not null && Version.Parse(installation.InstalledVersion) > Version.Parse(loaded.PackageVersion);
        if (loaded is null) messages.Add("Running version and desktop protocol support are unknown; they are not inferred from installed files.");
        else if (!loaded.IsCompatible) messages.Add($"Incompatible backend protocol: desktop requires {BackendInstallationPolicy.DesktopProtocolVersion}, daemon supports {loaded.MinimumProtocol}-{loaded.MaximumProtocol}. Update manually to compatible versions before using new features; package writes stay disabled.");
        else messages.Add($"Daemon reports compatible desktop protocol {loaded.MinimumProtocol}-{loaded.MaximumProtocol}.");
        if (restart) messages.Add("Installed package and running daemon versions differ. Restart the daemon when sessions are idle; no restart was requested.");
        bool eligible = installation?.ManagedService == true && loaded is { IsCompatible: true, PackageVersion: not null }
            && available && Version.Parse(latest!) > Version.Parse(loaded.PackageVersion);
        if (eligible) messages.Add("A newer npm package is available. Installation waits for the service to stop.");
        else if (available) messages.Add("Automatic installation requires a verified local OmnikeyDaemon service and compatible running version.");
        else if (installation is not null && latest is not null) messages.Add("Installed package is current.");
        return new(installation?.InstalledVersion, loaded?.PackageVersion, latest, available, restart, eligible,
            string.Join(" ", messages), installation, loaded);
    }
}
