using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace OmniKey.Windows
{
    /// <summary>
    /// Session metadata returned by <c>GET /api/agent/sessions</c>.
    /// Mirrors macOS <c>AgentSessionInfo</c>; <see cref="GroupName"/> and
    /// <see cref="GroupDescription"/> were added in v1.1.0 to support
    /// grouping sessions by project name in the picker / sidebar.
    /// </summary>
    internal sealed class AgentSessionInfo : CommunityToolkit.Mvvm.ComponentModel.ObservableObject
    {
        private bool _isRunning;
        private bool _isActive;
        [JsonIgnore]
        public bool IsRunning { get => _isRunning; set => SetProperty(ref _isRunning, value); }
        [JsonIgnore]
        public bool IsActive { get => _isActive; set => SetProperty(ref _isActive, value); }

        public string Id { get; set; } = "";
        public string Title { get; set; } = "";
        [JsonIgnore]
        public string PickerLabel => string.IsNullOrEmpty(Id) ? Title :
            $"{Title} · {Turns} turns · {RemainingContextTokens:N0} tokens remaining";
        public string Platform { get; set; } = "";
        public bool IsPinned { get; set; }
        public string? PinnedProjectName { get; set; }
        public int Turns { get; set; }
        public int TotalTokensUsed { get; set; }
        public int RemainingContextTokens { get; set; }
        public int ContextBudget { get; set; }
        public string? LastActiveAt { get; set; }

        /// <summary>Project group this session belongs to (nullable — older
        /// sessions may not be classified yet).</summary>
        public string? GroupName { get; set; }

        /// <summary>Human-readable description of the project group. Used
        /// as the tooltip on group filter pills.</summary>
        public string? GroupDescription { get; set; }

        /// <summary>Server-persisted snapshot of the task-instruction
        /// template id that was default when this session was first
        /// created. Never changes for the lifetime of the session, even
        /// if the user later renames or replaces their default template
        /// in a different chat. Null when the session was started with
        /// no default template configured, or was created before the
        /// server started snapshotting this field.</summary>
        public string? TaskInstructionId { get; set; }

        /// <summary>Server-persisted heading (display name) of the
        /// task-instruction template that was locked to this session at
        /// creation time. Drives the LOCKED chip shown in the chat
        /// composer for any non-new session — must be surfaced verbatim
        /// so the label stays stable across template renames elsewhere.</summary>
        public string? TaskInstructionHeading { get; set; }
    }

    /// <summary>
    /// Distinct project group returned by <c>GET /api/agent/groups</c>.
    /// Mirrors macOS <c>AgentGroupInfo</c>.
    /// </summary>
    internal sealed class AgentGroupInfo
    {
        public string GroupName { get; set; } = "";
        public string? GroupDescription { get; set; }

        /// <summary>
        /// Display label shown by the composer's project ComboBox.
        /// Returns the friendly "Select project" sentinel label when
        /// <see cref="GroupName"/> is empty (i.e. the row is the
        /// "no project" sentinel) so the closed ComboBox face shows
        /// that copy instead of an empty cell. Tagged
        /// <see cref="System.Text.Json.Serialization.JsonIgnoreAttribute"/>
        /// so it never round-trips back to the server.
        /// </summary>
        [System.Text.Json.Serialization.JsonIgnore]
        public string DisplayName =>
            string.IsNullOrEmpty(GroupName) ? "Select project" : GroupName;
    }

    internal static class AgentSessionService
    {
        private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };

        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            PropertyNameCaseInsensitive = true,
        };

        internal static async Task<List<AgentSessionInfo>> FetchSessionsAsync()
        {
            return await ReadSessionPagesAsync(async offset =>
            {
                using var response = await SendWithReauthAsync(Http, HttpMethod.Get, $"/api/agent/sessions?offset={offset}");
                response.EnsureSuccessStatusCode();
                return (await response.Content.ReadAsStringAsync(), response.Headers.Contains("X-OmniKey-Session-Paging"));
            });
        }

        internal static async Task<List<AgentSessionInfo>> ReadSessionPagesAsync(Func<int, Task<(string Json, bool CanPage)>> fetch)
        {
            var sessions = new List<AgentSessionInfo>();
            var ids = new HashSet<string>(StringComparer.Ordinal);
            for (int offset = 0; ; offset += 50)
            {
                var (json, canPage) = await fetch(offset);
                var page = JsonSerializer.Deserialize<List<AgentSessionInfo>>(json, JsonOptions)
                    ?? throw new JsonException("Invalid session list.");
                foreach (var session in page)
                    if (ids.Add(session.Id)) sessions.Add(session);
                if (!canPage || page.Count < 50) return sessions;
            }
        }

        internal static AgentSessionInfo? ParseUpdatedSession(string json) => JsonSerializer.Deserialize<AgentSessionInfo>(json, JsonOptions);

        internal static async Task<AgentSessionInfo?> UpdateSessionAsync(string sessionId, string? title = null, bool? isPinned = null)
        {
            try
            {
                string? token = await EnsureTokenAsync();
                if (token is null) return null;
                for (int attempt = 0; attempt < 2; attempt++)
                {
                    using var request = new HttpRequestMessage(HttpMethod.Patch, ApiClient.BaseUrl + $"/api/agent/sessions/{Uri.EscapeDataString(sessionId)}");
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                    var payload = new Dictionary<string, object>();
                    if (title is not null) payload["title"] = title;
                    if (isPinned.HasValue) payload["isPinned"] = isPinned.Value;
                    request.Content = JsonContent.Create(payload, options: JsonOptions);
                    using var response = await Http.SendAsync(request);
                    if (attempt == 0 && response.StatusCode is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden)
                    {
                        if (!await SubscriptionManager.Instance.ReactivateStoredKeyIfNeededAsync()) return null;
                        token = SubscriptionManager.Instance.JwtToken;
                        if (string.IsNullOrWhiteSpace(token)) return null;
                        continue;
                    }
                    if (!response.IsSuccessStatusCode) return null;
                    return ParseUpdatedSession(await response.Content.ReadAsStringAsync());
                }
                return null;
            }
            catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException)
            {
                return null;
            }
        }

        /// <summary>
        /// Fetches distinct project groups for the current subscription.
        /// Mirrors macOS <c>fetchGroups()</c>. Returns null on
        /// any failure — callers can keep their cached state.
        /// </summary>
        internal static async Task<List<AgentGroupInfo>?> FetchGroupsAsync()
        {
            try
            {
                string? json = await GetJsonWithReauthAsync("/api/agent/groups");
                if (json is null) return null;

                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                    doc.RootElement.TryGetProperty("groups", out var groups) &&
                    groups.ValueKind == JsonValueKind.Array)
                {
                    return JsonSerializer.Deserialize<List<AgentGroupInfo>>(
                               groups.GetRawText(), JsonOptions);
                }

                // Some self-hosted backends just return an array.
                if (doc.RootElement.ValueKind == JsonValueKind.Array)
                {
                    return JsonSerializer.Deserialize<List<AgentGroupInfo>>(json, JsonOptions);
                }
            }
            catch
            {
            }

            return null;
        }

        // ─── helpers ───────────────────────────────────────────────────

        private static async Task<string?> EnsureTokenAsync()
        {
            var token = SubscriptionManager.Instance.JwtToken;
            if (!string.IsNullOrWhiteSpace(token)) return token;

            bool ok = await SubscriptionManager.Instance.ReactivateStoredKeyIfNeededAsync();
            if (!ok) return null;

            token = SubscriptionManager.Instance.JwtToken;
            return string.IsNullOrWhiteSpace(token) ? null : token;
        }

        private static async Task<string?> GetJsonWithReauthAsync(string path)
        {
            using var response = await SendWithReauthAsync(Http, HttpMethod.Get, path);
            return response.IsSuccessStatusCode ? await response.Content.ReadAsStringAsync() : null;
        }

        internal static async Task<HttpResponseMessage> SendWithReauthAsync(HttpClient client, HttpMethod method, string path,
            Func<HttpContent>? content = null, CancellationToken token = default, HttpCompletionOption completion = HttpCompletionOption.ResponseContentRead)
        {
            string? auth = await EnsureTokenAsync();
            if (auth is null) throw new HttpRequestException("Sign in to connect to the backend.");

            async Task<HttpResponseMessage> SendAsync(string jwt)
            {
                using var request = new HttpRequestMessage(method, ApiClient.BaseUrl.TrimEnd('/') + path);
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", jwt);
                request.Content = content?.Invoke();
                return await client.SendAsync(request, completion, token);
            }

            var response = await SendAsync(auth);
            if (response.StatusCode is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden)
            {
                response.Dispose();
                token.ThrowIfCancellationRequested();
                if (await SubscriptionManager.Instance.ReactivateStoredKeyIfNeededAsync() && SubscriptionManager.Instance.JwtToken is { Length: > 0 } refreshed)
                    return await SendAsync(refreshed);
                throw new HttpRequestException("Sign in again to connect to the backend.");
            }
            return response;
        }
    }
}
