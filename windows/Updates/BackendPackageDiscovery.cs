using System;
using System.Threading.Tasks;

namespace OmniKey.Windows.Updates;

internal sealed record BackendPackageStatus(string? InstalledVersion, string? RunningVersion, string? LatestVersion,
    bool UpdateAvailable, bool RestartRequired, bool CanUpdate, string Message, BackendInstallation? Installation = null);

internal static class BackendPackageDiscovery
{
    internal static async Task<BackendPackageStatus> CheckAsync(Func<Task<BackendInstallation>> identify, Func<Task<string>> latestVersion)
    {
        var installation = await identify();
        string latest;
        try
        {
            latest = await latestVersion();
            if (!BackendInstallationPolicy.IsStableVersion(latest)) throw new InvalidOperationException("Invalid registry version.");
        }
        catch
        {
            return new(installation.InstalledVersion, installation.RunningVersion, null, false, false, false,
                "Installed package verified. The npm registry is unavailable or returned invalid metadata. Retry to check the latest version; no package was changed.", installation);
        }
        bool update = Version.Parse(latest) > Version.Parse(installation.InstalledVersion);
        return new(installation.InstalledVersion, installation.RunningVersion, latest, update, false, false,
            update ? "A backend update is available, but safe staging and running-version verification are not yet supported for this daemon. No package was changed. Keep using the running daemon; do not update its files during active work."
            : "Installed package is current. The running daemon version cannot be verified by this older health endpoint.", installation);
    }
}
