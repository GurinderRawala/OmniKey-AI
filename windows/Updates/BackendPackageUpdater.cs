using System;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace OmniKey.Windows.Updates;

internal static class BackendPackageUpdater
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };

    public static async Task<BackendPackageStatus> CheckAsync(CancellationToken cancellationToken = default)
    {
        if (!Uri.TryCreate(ApiClient.BaseUrl, UriKind.Absolute, out var backend) || !backend.IsLoopback)
            return new(null, null, null, false, false, false, "Remote backends must be updated by their administrator.");
        return await BackendPackageDiscovery.CheckAsync(() => IdentifyAsync(backend, cancellationToken), async () =>
        {
            using var metadata = JsonDocument.Parse(await Http.GetStringAsync("https://registry.npmjs.org/omnikey-cli/latest", cancellationToken));
            return metadata.RootElement.GetProperty("version").GetString()!;
        }, () => BackendRuntimeClient.FetchAsync(token => AgentSessionService.SendWithReauthAsync(Http, HttpMethod.Get, "/api/runtime", token: token, completion: HttpCompletionOption.ResponseHeadersRead), cancellationToken), cancellationToken);
    }

    internal static async Task<BackendInstallation> IdentifyAsync(Uri backend, CancellationToken cancellationToken)
    {
        // Resolve the listener, not whichever omnikey shim happens to be first on PATH.
        string script = @"
$ErrorActionPreference = 'Stop'
try { $owners = @(Get-NetTCPConnection -LocalPort PORT_VALUE -State Listen -ErrorAction Stop | Select-Object -ExpandProperty OwningProcess -Unique) } catch { exit 21 }
if ($owners.Count -ne 1) { exit 21 }
try { $process = Get-CimInstance Win32_Process -Filter ('ProcessId=' + $owners[0]) -ErrorAction Stop } catch [System.UnauthorizedAccessException] { exit 20 } catch { exit 24 }
if (-not $process) { exit 21 }
$service = Get-CimInstance Win32_Service -Filter ""Name='OmnikeyDaemon'""
$managed = $service -and $service.State -eq 'Running' -and $service.ProcessId -eq $process.ParentProcessId -and $process.Name -eq 'node.exe'
if ($managed) {
    $params = Get-ItemProperty 'HKLM:\SYSTEM\CurrentControlSet\Services\OmnikeyDaemon\Parameters'
    if ([IO.Path]::GetFileName($params.Application) -ne 'node.exe') { exit 22 }
    $entry = ([string]$params.AppParameters).Trim().Trim('""')
} else {
$command = [string]$process.CommandLine
if ([string]::IsNullOrWhiteSpace($command)) { exit 20 }
$match = [regex]::Match($command, '(?:^|\s)(?:""([^""]+\\backend-dist\\index\.js)""|([^\s""]+\\backend-dist\\index\.js))(?:\s|$)')
if (-not $match.Success) { exit 22 }
$entry = if ($match.Groups[1].Success) { $match.Groups[1].Value } else { $match.Groups[2].Value }
}
try { $root = (& npm.cmd root -g 2>$null | Out-String).Trim() } catch { exit 23 }
if ($LASTEXITCODE -ne 0 -or -not $root) { exit 23 }
$packagePath = Join-Path $root 'omnikey-cli\package.json'
$package = Get-Content -LiteralPath $packagePath -Raw | ConvertFrom-Json
[pscustomobject]@{ entry=$entry; root=$root; installed=$package.version; managed=[bool]$managed } | ConvertTo-Json -Compress
".Replace("PORT_VALUE", backend.Port.ToString(System.Globalization.CultureInfo.InvariantCulture));
        using var identity = JsonDocument.Parse(await RunPowerShellAsync(script, TimeSpan.FromSeconds(20), cancellationToken));
        var value = identity.RootElement;
        return BackendInstallationPolicy.Validate(value.GetProperty("entry").GetString()!, value.GetProperty("root").GetString()!,
            value.GetProperty("installed").GetString()!, null) with { ManagedService = value.GetProperty("managed").GetBoolean() };
    }
    internal static async Task<BackendStage> StageAsync(BackendPackageStatus status, CancellationToken token)
    {
        if (!status.CanUpdate || status.Installation is not { ManagedService: true } installation ||
            !ApiClient.IsSelfHosted || !BackendInstallationPolicy.IsStableVersion(status.LatestVersion!) ||
            await IdentifyAsync(new Uri(ApiClient.BaseUrl), token) != installation)
            throw new InvalidOperationException("The installation changed.");
        return await InstallIsolatedAsync(installation, status.LatestVersion!, token);
    }

    internal static async Task<BackendStage> InstallIsolatedAsync(BackendInstallation installation, string version, CancellationToken token)
    {
        if (!BackendInstallationPolicy.IsStableVersion(version) || Version.Parse(version) <= Version.Parse(installation.InstalledVersion))
            throw new InvalidDataException();
        var prefix = Path.Combine(installation.Prefix, ".omnikey-stage-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(prefix);
        try
        {
            // Supply paths as environment values, never as executable PowerShell text.
            await RunPowerShellAsync(@"
$ErrorActionPreference = 'Stop'
Set-Location -LiteralPath $env:OMNI_STAGE
& npm.cmd install --global --prefix $env:OMNI_STAGE --registry=https://registry.npmjs.org --no-audit --no-fund --no-update-notifier ('omnikey-cli@' + $env:OMNI_VERSION)
if ($LASTEXITCODE) { exit 25 }
Set-Location -LiteralPath (Join-Path $env:OMNI_STAGE 'node_modules\omnikey-cli')
& node.exe -e ""require('sqlite3'); require.resolve('./backend-dist/index.js'); require.resolve('./dist/index.js')""
if ($LASTEXITCODE) { exit 26 }
", TimeSpan.FromMinutes(8), token, prefix, version);
            return await Task.Run(() => BackendStage.Create(installation, prefix, version), token);
        }
        catch { BackendStage.Cleanup(prefix); throw; }
    }

    internal static async Task<bool> TryActivateAsync(BackendStage stage, Uri backend, CancellationToken token)
    {
        if (!backend.IsLoopback || !ApiClient.IsSelfHosted) return false;
        return await Task.Run(() => stage.TryActivate(() =>
        {
            using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\OmnikeyDaemon\Parameters");
            var entry = (key?.GetValue("AppParameters") as string)?.Trim().Trim('"');
            if (!string.Equals(entry, Path.Combine(stage.Installation.PackageRoot, @"backend-dist\index.js"), StringComparison.OrdinalIgnoreCase))
                return false;
            // NSSM also runs the Telegram client from this npm package. Its
            // working directory stays locked until that service is stopped.
            using var telegram = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\OmnikeyTelegram");
            if (telegram is not null)
            {
                using var client = new System.ServiceProcess.ServiceController("OmnikeyTelegram");
                if (client.Status != System.ServiceProcess.ServiceControllerStatus.Stopped) return false;
            }
            using var service = new System.ServiceProcess.ServiceController("OmnikeyDaemon");
            return !token.IsCancellationRequested && service.Status == System.ServiceProcess.ServiceControllerStatus.Stopped &&
                !Array.Exists(System.Net.NetworkInformation.IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners(), ep => ep.Port == backend.Port);
        }), token);
    }

    private static async Task<string> RunPowerShellAsync(string script, TimeSpan timeout, CancellationToken cancellationToken, string? prefix = null, string? version = null)
    {
        using var process = new Process { StartInfo = new ProcessStartInfo
        {
            FileName = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0", "powershell.exe"),
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
        }};
        process.StartInfo.ArgumentList.Add("-NoProfile"); process.StartInfo.ArgumentList.Add("-NonInteractive");
        process.StartInfo.ArgumentList.Add("-EncodedCommand");
        process.StartInfo.ArgumentList.Add(Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(script)));
        if (prefix is not null)
        {
            process.StartInfo.Environment["OMNI_STAGE"] = prefix;
            process.StartInfo.Environment["OMNI_VERSION"] = version;
        }
        process.Start();
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(timeout);
        try { await process.WaitForExitAsync(deadline.Token); }
        catch (OperationCanceledException)
        {
            // Only stop our probe or isolated install, never the daemon.
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync();
            throw;
        }
        await error; // Drain diagnostics but do not expose command lines or profile paths in UI.
        if (process.ExitCode != 0) throw new BackendProbeException(process.ExitCode switch
        {
            20 => BackendProbeFailure.AccessDenied,
            21 => BackendProbeFailure.ListenerUnavailable,
            22 => BackendProbeFailure.UnsupportedEntryPoint,
            23 => BackendProbeFailure.NpmUnavailable,
            _ => BackendProbeFailure.InspectionFailed
        });
        return await output;
    }
}
