using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using System.Threading;

namespace OmniKey.Windows.Updates;
internal sealed record BackendRuntimeInfo(string? PackageVersion, int MinimumProtocol, int MaximumProtocol)
{
    public bool IsCompatible => BackendInstallationPolicy.IsCompatible(MinimumProtocol, MaximumProtocol);
}
internal sealed class BackendRuntimeException(string message) : Exception(message);
internal static class BackendRuntimeClient
{
    internal static Task<BackendRuntimeInfo> FetchAsync(Func<Task<HttpResponseMessage>> send) => FetchAsync(_ => send());
    internal static async Task<BackendRuntimeInfo> FetchAsync(Func<CancellationToken, Task<HttpResponseMessage>> send, CancellationToken cancellationToken = default, TimeSpan? timeout = null)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(timeout ?? TimeSpan.FromSeconds(15));
        var pending = send(deadline.Token);
        HttpResponseMessage response;
        try { response = await pending.WaitAsync(deadline.Token); }
        catch
        {
            // Authentication may outlive the deadline; dispose any eventual HTTP response.
            _ = pending.ContinueWith(task => { if (task.Status == TaskStatus.RanToCompletion) task.Result.Dispose(); else _ = task.Exception; }, TaskScheduler.Default);
            throw;
        }
        using var ownedResponse = response;
        if (response.StatusCode == HttpStatusCode.NotFound)
            throw new BackendRuntimeException("This daemon does not report runtime metadata. Update it manually and restart when sessions are idle.");
        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            throw new BackendRuntimeException("Runtime metadata authentication failed. Sign in again and retry.");
        response.EnsureSuccessStatusCode();
        // Bound the actual body, including chunked responses without Content-Length.
        using var input = await response.Content.ReadAsStreamAsync(deadline.Token);
        using var buffer = new MemoryStream();
        var bytes = new byte[4096];
        int count;
        while ((count = await input.ReadAsync(bytes.AsMemory(), deadline.Token)) != 0)
        {
            if (buffer.Length + count > 16384) throw new InvalidDataException("Runtime metadata is too large.");
            buffer.Write(bytes, 0, count);
        }
        return Parse(buffer.ToArray());
    }
    internal static BackendRuntimeInfo Parse(byte[] body)
    {
        using var json = JsonDocument.Parse(body);
        var root = json.RootElement;
        if (root.GetProperty("schemaVersion").GetInt32() != 1) throw new InvalidDataException("Unsupported runtime metadata schema.");
        var version = root.GetProperty("packageVersion").GetString();
        if (version is not null && !BackendInstallationPolicy.IsStableVersion(version)) throw new InvalidDataException("Invalid runtime package version.");
        var protocol = root.GetProperty("desktopProtocol");
        int min = protocol.GetProperty("minimum").GetInt32(), max = protocol.GetProperty("maximum").GetInt32();
        if (min <= 0 || max < min) throw new InvalidDataException("Invalid runtime protocol range.");
        return new(version, min, max);
    }
}
internal enum BackendProbeFailure { AccessDenied, ListenerUnavailable, UnsupportedEntryPoint, NpmUnavailable, InspectionFailed }
internal sealed class BackendProbeException(BackendProbeFailure failure) : Exception(Description(failure))
{
    internal static string Description(BackendProbeFailure failure) => failure switch
    {
        BackendProbeFailure.AccessDenied => "Windows does not expose the daemon process command line to this account (for example, a service running as LocalSystem). This is an inspection permission limitation, not evidence the daemon is offline. Package ownership is unverified; package writes stay disabled.",
        BackendProbeFailure.ListenerUnavailable => "Cannot identify one local daemon listener. Check the configured port and retry. No package ownership was assumed.",
        BackendProbeFailure.UnsupportedEntryPoint => "The daemon entry point cannot be verified as this npm installation. Package writes stay disabled.",
        BackendProbeFailure.NpmUnavailable => "Cannot inspect the npm installation from this account. Check npm availability and retry; runtime information is independent.",
        _ => "Windows backend installation inspection failed. Package ownership is unverified; retry after checking local access."
    };
}
