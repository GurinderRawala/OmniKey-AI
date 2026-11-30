using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace OmniKey.Windows.Diffs;

internal sealed record SessionDiffDocument(string Id, string Html, int Added, int Deleted);
internal sealed class SessionDiffException(string message) : Exception(message);

internal sealed class SessionDiffService
{
    private const int MaxResponseBytes = 8 * 1024 * 1024;
    private static readonly HttpClient Http = new(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(20) };

    public Task<SessionDiffDocument> FetchAsync(string sessionId, string diffId, string theme, string layout, CancellationToken token = default) =>
        RequestAsync(sessionId, diffId, null, theme, layout, token);

    public Task<SessionDiffDocument> PreviewAsync(string sessionId, LiveTurnDiff diff, string theme, string layout, CancellationToken token = default) =>
        RequestAsync(sessionId, null, diff, theme, layout, token);

    internal static string PreviewPayload(LiveTurnDiff diff, string theme, string layout) => JsonSerializer.Serialize(new
    {
        theme, layout,
        // Preview validation accepts raw working-tree patches, not turn provenance.
        repositories = diff.Repositories.Select(r => new { r.root, r.patch }),
        coverage = diff.Coverage,
    });

    private async Task<SessionDiffDocument> RequestAsync(string sessionId, string? diffId, LiveTurnDiff? preview, string theme, string layout, CancellationToken token)
    {
        if (!Guid.TryParse(sessionId, out _) || (diffId is not null && !diffId.StartsWith("sdiff_", StringComparison.Ordinal)) ||
            theme is not ("dark" or "light") || layout is not ("unified" or "split"))
            throw new SessionDiffException("This change reference is invalid.");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(20));
        token = deadline.Token;
        string path = diffId is null ? "preview" : Uri.EscapeDataString(diffId);
        string url = $"{ApiClient.BaseUrl.TrimEnd('/')}/api/agent/sessions/{Uri.EscapeDataString(sessionId)}/diffs/{path}?theme={theme}&layout={layout}";
        using var request = new HttpRequestMessage(preview is null ? HttpMethod.Get : HttpMethod.Post, url);
        string? auth = SubscriptionManager.Instance.JwtToken;
        if (string.IsNullOrWhiteSpace(auth)) throw new SessionDiffException("Sign in to view changes.");
        request.Headers.Authorization = new("Bearer", auth);
        if (preview is not null) request.Content = new StringContent(PreviewPayload(preview, theme, layout), Encoding.UTF8, "application/vnd.omnikey.diff+json");
        using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        if (response.StatusCode == HttpStatusCode.NotFound) throw new SessionDiffException("These changes are not available on this backend.");
        if (response.StatusCode == HttpStatusCode.Conflict) throw new SessionDiffException("This saved snapshot is incomplete.");
        if (!response.IsSuccessStatusCode) throw new SessionDiffException("Changes could not be loaded. Retry or check the backend connection.");
        if (response.Content.Headers.ContentLength > MaxResponseBytes) throw new SessionDiffException("The rendered diff is too large.");
        using var body = new MemoryStream();
        await using var input = await response.Content.ReadAsStreamAsync(token);
        byte[] buffer = new byte[8192];
        int read;
        while ((read = await input.ReadAsync(buffer, token)) > 0)
        {
            if (body.Length + read > MaxResponseBytes) throw new SessionDiffException("The rendered diff is too large.");
            body.Write(buffer, 0, read);
        }
        using JsonDocument json = JsonDocument.Parse(body.ToArray());
        string id = json.RootElement.GetProperty("id").GetString() ?? "";
        string html = json.RootElement.GetProperty("html").GetString() ?? "";
        if ((diffId is not null ? id != diffId : !id.StartsWith("preview_", StringComparison.Ordinal)) || html.Length == 0)
            throw new SessionDiffException("The backend returned an invalid diff.");
        return new(id, html, json.RootElement.TryGetProperty("added", out var a) ? a.GetInt32() : 0,
            json.RootElement.TryGetProperty("deleted", out var d) ? d.GetInt32() : 0);
    }
}
