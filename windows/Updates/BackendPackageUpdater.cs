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

    private static async Task<BackendInstallation> IdentifyAsync(Uri backend, CancellationToken cancellationToken)
    {
        // Resolve the listener, not whichever omnikey shim happens to be first on PATH.
        string script = @"
$ErrorActionPreference = 'Stop'
try { $owners = @(Get-NetTCPConnection -LocalPort PORT_VALUE -State Listen -ErrorAction Stop | Select-Object -ExpandProperty OwningProcess -Unique) } catch { exit 21 }
if ($owners.Count -ne 1) { exit 21 }
try { $process = Get-CimInstance Win32_Process -Filter ('ProcessId=' + $owners[0]) -ErrorAction Stop } catch [System.UnauthorizedAccessException] { exit 20 } catch { exit 24 }
if (-not $process) { exit 21 }
$command = [string]$process.CommandLine
if ([string]::IsNullOrWhiteSpace($command)) { exit 20 }
$match = [regex]::Match($command, '(?:^|\s)(?:""([^""]+\\backend-dist\\index\.js)""|([^\s""]+\\backend-dist\\index\.js))(?:\s|$)')
if (-not $match.Success) { exit 22 }
$entry = if ($match.Groups[1].Success) { $match.Groups[1].Value } else { $match.Groups[2].Value }
try { $root = (& npm.cmd root -g 2>$null | Out-String).Trim() } catch { exit 23 }
if ($LASTEXITCODE -ne 0 -or -not $root) { exit 23 }
$packagePath = Join-Path $root 'omnikey-cli\package.json'
$package = Get-Content -LiteralPath $packagePath -Raw | ConvertFrom-Json
[pscustomobject]@{ entry=$entry; root=$root; installed=$package.version } | ConvertTo-Json -Compress
".Replace("PORT_VALUE", backend.Port.ToString(System.Globalization.CultureInfo.InvariantCulture));
        using var identity = JsonDocument.Parse(await RunPowerShellAsync(script, TimeSpan.FromSeconds(20), cancellationToken));
        var value = identity.RootElement;
        return BackendInstallationPolicy.Validate(value.GetProperty("entry").GetString()!, value.GetProperty("root").GetString()!,
            value.GetProperty("installed").GetString()!, null);
    }
    public static Task UpdateAsync(BackendPackageStatus status, IProgress<string> progress)
    {
        // This guard deliberately blocks writes until side-by-side package activation is implemented
        // and integration-tested. npm install over a live daemon can corrupt lazy module loading.
        throw new InvalidOperationException("Safe side-by-side backend staging is not implemented. No package was changed.");
    }

    private static async Task<string> RunPowerShellAsync(string script, TimeSpan timeout, CancellationToken cancellationToken)
    {
        using var process = new Process { StartInfo = new ProcessStartInfo
        {
            FileName = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0", "powershell.exe"),
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
        }};
        process.StartInfo.ArgumentList.Add("-NoProfile"); process.StartInfo.ArgumentList.Add("-NonInteractive");
        process.StartInfo.ArgumentList.Add("-EncodedCommand");
        process.StartInfo.ArgumentList.Add(Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(script)));
        process.Start();
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(timeout);
        try { await process.WaitForExitAsync(deadline.Token); }
        catch (OperationCanceledException)
        {
            // Only this owned probe process is stopped. It never launches npm install or a daemon.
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
