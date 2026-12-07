using System;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace OmniKey.Windows.Diffs;

internal sealed class SessionDiffService
{
    private readonly Func<HttpMethod, string, Func<HttpContent>?, CancellationToken, Task<HttpResponseMessage>> _send;

    public SessionDiffService() => _send = (method, route, content, token) =>
        AgentSessionService.SendWithReauthAsync(Http, method, route, content, token, HttpCompletionOption.ResponseHeadersRead);

    // Isolated HTTP boundary for native loopback integration tests; production always uses authenticated transport.
    internal SessionDiffService(HttpClient client, Uri baseUri) => _send = async (method, route, content, token) =>
    {
        using var request = new HttpRequestMessage(method, new Uri(baseUri, route));
        request.Content = content?.Invoke();
        return await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
    };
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
        if (!Guid.TryParse(sessionId, out _) || (diffId is not null && (!diffId.StartsWith("sdiff_", StringComparison.Ordinal) || diffId.Length > 128 || !diffId.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-'))) ||
            theme is not ("dark" or "light") || layout is not ("unified" or "split"))
            throw new SessionDiffException("This change reference is invalid.");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(20));
        token = deadline.Token;
        string path = diffId is null ? "preview" : Uri.EscapeDataString(diffId);
        string route = $"/api/agent/sessions/{Uri.EscapeDataString(sessionId)}/diffs/{path}?theme={theme}&layout={layout}";
        string? payload = preview is null ? null : PreviewPayload(preview, theme, layout);
        using var response = await _send(
            payload is null ? HttpMethod.Get : HttpMethod.Post, route,
            payload is null ? null : () => new StringContent(payload, Encoding.UTF8, "application/vnd.omnikey.diff+json"),
            token);
        return await DiffResponseReader.ReadAsync(response, diffId, token);
    }
}
