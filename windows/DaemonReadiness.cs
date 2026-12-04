using System;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;

namespace OmniKey.Windows
{
    internal static class DaemonReadiness
    {
        internal static async Task<bool> WaitAsync(HttpClient client, Uri endpoint, TimeSpan timeout, TimeSpan retryInterval)
        {
            using var deadline = new System.Threading.CancellationTokenSource(timeout);
            try
            {
                while (true)
                {
                    using var attempt = System.Threading.CancellationTokenSource.CreateLinkedTokenSource(deadline.Token);
                    attempt.CancelAfter(TimeSpan.FromSeconds(1));
                    try
                    {
                        using var response = await client.GetAsync(endpoint, attempt.Token);
                        if (response.IsSuccessStatusCode)
                        {
                            using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(attempt.Token));
                            if (body.RootElement.ValueKind == JsonValueKind.Object &&
                                body.RootElement.TryGetProperty("status", out var status) && status.ValueKind == JsonValueKind.String && status.GetString() == "ok") return true;
                        }
                    }
                    catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException) { }
                    await Task.Delay(retryInterval, deadline.Token);
                }
            }
            catch (OperationCanceledException) { return false; }
        }
    }
}
