using System;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace OmniKey.Windows.Diffs
{
    internal sealed record SessionDiffDocument(string Id, string Html, int Added, int Deleted);
    internal sealed class SessionDiffException(string message) : Exception(message);

    internal sealed class SessionDiffService
    {
        private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };

        public async Task<SessionDiffDocument> FetchAsync(string sessionId, string diffId, string theme, string layout, CancellationToken token = default)
        {
            if (!Guid.TryParse(sessionId, out _) || !diffId.StartsWith("sdiff_", StringComparison.Ordinal) ||
                theme is not ("dark" or "light") || layout is not ("unified" or "split"))
                throw new SessionDiffException("This saved change reference is invalid.");
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromSeconds(20));
            token = deadline.Token;
            string url = $"{ApiClient.BaseUrl.TrimEnd('/')}/api/agent/sessions/{Uri.EscapeDataString(sessionId)}/diffs/{Uri.EscapeDataString(diffId)}?theme={theme}&layout={layout}";
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            string? tokenValue = SubscriptionManager.Instance.JwtToken;
            if (string.IsNullOrWhiteSpace(tokenValue)) throw new SessionDiffException("Sign in to view saved changes.");
            request.Headers.Authorization = new("Bearer", tokenValue);
            using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
            if (response.StatusCode == HttpStatusCode.NotFound) throw new SessionDiffException("These saved changes are no longer available.");
            if (response.StatusCode == HttpStatusCode.Conflict) throw new SessionDiffException("This snapshot is incomplete and cannot be displayed safely.");
            if (!response.IsSuccessStatusCode) throw new SessionDiffException("Saved changes could not be loaded.");
            byte[] body = await response.Content.ReadAsByteArrayAsync(token);
            if (body.Length > 8 * 1024 * 1024) throw new SessionDiffException("The rendered diff is too large to display.");
            using JsonDocument json = JsonDocument.Parse(body);
            string id = json.RootElement.GetProperty("id").GetString() ?? "";
            string html = json.RootElement.GetProperty("html").GetString() ?? "";
            if (id != diffId || html.Length == 0) throw new SessionDiffException("The server returned an invalid saved diff.");
            int added = json.RootElement.TryGetProperty("added", out var a) ? a.GetInt32() : 0;
            int deleted = json.RootElement.TryGetProperty("deleted", out var d) ? d.GetInt32() : 0;
            return new(id, html, added, deleted);
        }
    }
}
