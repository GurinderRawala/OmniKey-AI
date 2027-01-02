using System;
using System.IO;

namespace OmniKey.Windows.Updates;

/// <summary>Fail closed unless OS listener identity matches a supported npm global package.
/// A command on PATH is not evidence of ownership. Paths come from the verified local
/// listener command line, never from unauthenticated remote update metadata.</summary>
internal sealed record BackendInstallation(string PackageRoot, string Prefix, string InstalledVersion, string? RunningVersion, bool ManagedService = false);

internal static class BackendInstallationPolicy
{
    public const int DesktopProtocolVersion = 1;
    public static bool IsCompatible(int minimum, int maximum) => minimum > 0 && maximum >= minimum &&
        minimum <= DesktopProtocolVersion && maximum >= DesktopProtocolVersion;

    public static BackendInstallation Validate(string listenerEntryPoint, string npmGlobalRoot,
        string installedVersion, string? runningVersion)
    {
        var entry = Path.GetFullPath(listenerEntryPoint);
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(npmGlobalRoot));
        var package = Path.Combine(root, "omnikey-cli");
        var expected = Path.Combine(package, "backend-dist", "index.js");
        if (!string.Equals(entry, expected, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The running daemon is not owned by this npm installation. Update it using the installation that launched it.");
        if (!string.Equals(Path.GetFileName(root), "node_modules", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Only a verified Windows npm global prefix is supported.");
        if (!IsStableVersion(installedVersion) || (runningVersion is not null && !IsStableVersion(runningVersion)))
            throw new InvalidOperationException("Cannot verify installed/running backend versions.");
        return new(package, Path.GetDirectoryName(root)!, installedVersion, runningVersion);
    }

    public static bool IsStableVersion(string version) => version is not null && Version.TryParse(version, out _) && System.Text.RegularExpressions.Regex.IsMatch(version,
        @"\A(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\z", System.Text.RegularExpressions.RegexOptions.CultureInvariant);
}
