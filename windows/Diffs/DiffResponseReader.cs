using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace OmniKey.Windows.Diffs;

internal sealed record SessionDiffDocument(string Id, string Html, int Added, int Deleted);
internal sealed class SessionDiffException(string message, bool isIncomplete = false) : Exception(message)
{
    internal bool IsIncomplete { get; } = isIncomplete;
}

internal static class DiffResponseReader
{
    internal const int MaxHtmlBytes = 16 * 1024 * 1024;
    // JSON can escape one HTML byte as six ASCII bytes (\uXXXX), plus a bounded envelope.
    // Accepts macOS-sized responses and worst-case escaping without changing the backend contract.
    internal const int MaxResponseBytes = 6 * MaxHtmlBytes + 64 * 1024;

    internal static async Task<SessionDiffDocument> ReadAsync(HttpResponseMessage response, string? diffId, CancellationToken token)
    {
        if (response.StatusCode == HttpStatusCode.NotFound) throw new SessionDiffException("These changes are not available on this backend.");
        if (response.StatusCode == HttpStatusCode.Conflict) throw new SessionDiffException("This saved snapshot is incomplete.", isIncomplete: true);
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
        using JsonDocument json = JsonDocument.Parse(body.GetBuffer().AsMemory(0, checked((int)body.Length)));
        if (json.RootElement.ValueKind != JsonValueKind.Object ||
            !json.RootElement.TryGetProperty("id", out var idValue) || idValue.ValueKind != JsonValueKind.String ||
            !json.RootElement.TryGetProperty("html", out var htmlValue) || htmlValue.ValueKind != JsonValueKind.String)
            throw new SessionDiffException("The backend returned an invalid diff.");
        string id = idValue.GetString() ?? "";
        string html = htmlValue.GetString() ?? "";
        if ((diffId is not null ? id != diffId : !id.StartsWith("preview_", StringComparison.Ordinal)) || html.Length == 0)
            throw new SessionDiffException("The backend returned an invalid diff.");
        if (Encoding.UTF8.GetByteCount(html) > MaxHtmlBytes) throw new SessionDiffException("The rendered diff is too large.");
        int Count(string name) => json.RootElement.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int count) && count >= 0 ? count : 0;
        return new(id, html, Count("additions"), Count("deletions"));
    }
}
