using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;

using OmniKey.Windows.Diffs;

namespace OmniKey.Windows
{
    internal enum EnhanceCommand { Enhance, Grammar, Task }

    internal sealed class TaskTemplateDto
    {
        public string Id { get; set; } = "";
        public string Heading { get; set; } = "";
        public string Instructions { get; set; } = "";
        public bool IsDefault { get; set; }
    }

    /// <summary>One selectable agent model for the active provider. Mirrors
    /// the server's <c>AgentModelOption</c> (see api/src/agentSettingsStore.ts
    /// AGENT_MODEL_OPTIONS) and macOS <c>APIClient.AgentModelOptionDTO</c>.</summary>
    internal sealed class AgentModelOptionDto
    {
        public string Id { get; set; } = "";
        public string Label { get; set; } = "";
    }

    internal sealed class AIProviderDto
    {
        public string Provider { get; set; } = "";
        public bool IsConfigured { get; set; }
        public string? ApiKeyMasked { get; set; }
        public string? BaseUrl { get; set; }
        public bool? ResponsesApiEnabled { get; set; }
        public bool SupportsResponsesApiToggle { get; set; }
        public string? Model { get; set; }

        /// <summary>Models the server offers for this provider. Empty means the
        /// provider has no curated list (the caller falls back to a local one).</summary>
        public List<AgentModelOptionDto> ModelOptions { get; set; } = new();

        /// <summary>Server flag: whether a model picker should be shown at all.
        /// Derived from <c>modelOptions.length &gt; 0</c> server-side.</summary>
        public bool SupportsModelSelection { get; set; }

        /// <summary>Server flag: whether an arbitrary model id may be typed in
        /// (all providers currently allow it).</summary>
        public bool SupportsCustomModel { get; set; } = true;
    }

    internal sealed class AIProviderListResponse
    {
        public List<AIProviderDto> Providers { get; set; } = new();
        public string ActiveProvider { get; set; } = "openai";
        public string? RuntimeProvider { get; set; }

        /// <summary>Model currently persisted (in the agent_settings table) for
        /// the active provider. Drives the chat composer's model pill.</summary>
        public string? ActiveModel { get; set; }

        /// <summary>Curated options for the *active* provider only.</summary>
        public List<AgentModelOptionDto> ModelOptions { get; set; } = new();

        public bool SupportsCustomModel { get; set; } = true;
    }

    internal sealed class AIProviderMutationResponse
    {
        public string Provider { get; set; } = "";
        public bool? IsConfigured { get; set; }
        public string? ApiKeyMasked { get; set; }
        public string? BaseUrl { get; set; }
        public bool? ResponsesApiEnabled { get; set; }
        public bool? SupportsResponsesApiToggle { get; set; }
        public string? ActiveProvider { get; set; }
        public bool? RestartScheduled { get; set; }
        public string? Message { get; set; }

        /// <summary>Echo of the model that was saved (PATCH .../model).</summary>
        public string? Model { get; set; }

        /// <summary>Model now active for the active provider after the mutation.</summary>
        public string? ActiveModel { get; set; }

        public List<AgentModelOptionDto>? ModelOptions { get; set; }
    }

    internal sealed class AppSettingsDto
    {
        public string TerminalAccess { get; set; } = "limited";
        public bool WebSearchEnabled { get; set; }
        public bool BrowserAccessEnabled { get; set; }
        public bool DiffViewEnabled { get; set; } = true;

        /// <summary>Whether per-call token rows are persisted. Backed by the
        /// <c>agent_settings.usage_recording_enabled</c> column (no longer an
        /// environment variable) and read by the Usage page.</summary>
        public bool UsageRecordingEnabled { get; set; }
        public string? GrammarEnhancementModel { get; set; }

        public string? BrowserDebugBrowserName { get; set; }
        public int? BrowserDebugPort { get; set; }
        public string? BrowserDebugUserDataDir { get; set; }
        public string? BrowserAccessMethod { get; set; }
        public List<string> BrowserJavascriptEventBrowsers { get; set; } = new();

        /// <summary>Where the daemon read these values from. The backend now
        /// reports "database"; older builds reported the config file. Surfaced
        /// in the UI so users can tell the DB-backed store is live.</summary>
        public string? Source { get; set; }
    }

    internal sealed class AppSettingsMutationResponse
    {
        public string TerminalAccess { get; set; } = "limited";
        public bool WebSearchEnabled { get; set; }
        public bool BrowserAccessEnabled { get; set; }
        public bool UsageRecordingEnabled { get; set; }
        public string? GrammarEnhancementModel { get; set; }
        public bool? RestartScheduled { get; set; }
        public string? Message { get; set; }
    }

    // ─── Usage metrics (GET /api/usage) ───────────────────────────────
    // Shapes mirror macOS APIClient.Usage*DTO one-for-one. Cost fields were
    // deliberately dropped server-side, so these are token counters only.

    internal sealed class UsageTotalsDto
    {
        public int PromptTokens { get; set; }
        public int CompletionTokens { get; set; }
        public int TotalTokens { get; set; }
        public int Requests { get; set; }
    }

    internal sealed class UsageBucketDto
    {
        public string Key { get; set; } = "";
        public string Label { get; set; } = "";
        public int PromptTokens { get; set; }
        public int CompletionTokens { get; set; }
        public int TotalTokens { get; set; }
        public int Requests { get; set; }
    }

    internal sealed class UsageRangeDto
    {
        public string Label { get; set; } = "";
        public string? From { get; set; }
        public string To { get; set; } = "";
        public int Days { get; set; }
    }

    internal sealed class UsageProviderDto
    {
        public string Provider { get; set; } = "all";
        public string ProviderLabel { get; set; } = "All Providers";
    }

    internal sealed class UsageEstimatesDto
    {
        public double AverageDailyTokens { get; set; }
    }

    internal sealed class UsageSessionDto
    {
        public string Id { get; set; } = "";
        public string Title { get; set; } = "";
        public int Turns { get; set; }
        public int TotalTokens { get; set; }
        public string LastActiveAt { get; set; } = "";
    }

    internal sealed class UsageMetricsResponse
    {
        public bool RecordingEnabled { get; set; }
        public string GeneratedAt { get; set; } = "";
        public UsageRangeDto Range { get; set; } = new();
        public UsageProviderDto Provider { get; set; } = new();
        public UsageTotalsDto Totals { get; set; } = new();
        public UsageEstimatesDto Estimates { get; set; } = new();
        public List<UsageBucketDto> ByProvider { get; set; } = new();
        public List<UsageBucketDto> ByModel { get; set; } = new();
        public List<UsageBucketDto> Daily { get; set; } = new();
        public List<UsageSessionDto> RecentSessions { get; set; } = new();
    }

    internal sealed class BrowserAccessMutationResponse
    {
        public bool BrowserAccessEnabled { get; set; }
        public bool? Launched { get; set; }
        public string? Message { get; set; }
        public bool? RestartScheduled { get; set; }
    }
    internal sealed class ScheduledJobDto
    {
        public string  Id            { get; set; } = "";
        public string  Label         { get; set; } = "";
        public string  Prompt        { get; set; } = "";
        public string? CronExpression { get; set; }
        public string? RunAt          { get; set; }
        public bool    IsActive       { get; set; }
        public string? LastRunAt      { get; set; }
        public string? NextRunAt      { get; set; }
        public string? SessionId      { get; set; }
        public string? LastRunSessionId { get; set; }
    }

    internal sealed class MCPServerDto
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public string? Description { get; set; }
        public string Transport { get; set; } = "stdio";
        public string? Command { get; set; }
        public List<string> Args { get; set; } = new();
        public Dictionary<string, string> Env { get; set; } = new();
        public string? Url { get; set; }
        public Dictionary<string, string> Headers { get; set; } = new();
        public bool IsEnabled { get; set; } = true;
        public string? LastConnectedAt { get; set; }
        public string? LastError { get; set; }
    }

    internal sealed class SessionHistoryEntryDto
    {
        public string Id { get; set; } = "";
        public string Role { get; set; } = "";
        public string Text { get; set; } = "";
        public List<SessionHistoryBlockDto>? Blocks { get; set; }
    }

    internal sealed class SessionHistoryBlockDto
    {
        public string Kind { get; set; } = "";
        public string Text { get; set; } = "";
        public SavedSessionDiff? SessionDiff { get; set; }
    }

    internal sealed class SessionHistoryPageDto
    {
        public List<SessionHistoryEntryDto> Messages { get; set; } = new();
        public bool HasMoreBefore { get; set; }
        public string? StartCursor { get; set; }
    }

    internal sealed class ApiClient
    {
        private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(60) };

        // BaseUrl and IsSelfHosted are derived from the same cached config
        // snapshot and can be refreshed after first-run onboarding writes
        // ~/.omnikey/config.json.
        private static string? _selfHostedPort = ReadSelfHostedPort();

        /// <summary>
        /// Base URL resolution order (mirrors macOS APIClient.swift):
        /// 1. ~/.omnikey/config.json OMNIKEY_PORT  →  http://127.0.0.1:{port}
        /// 2. OMNIKEY_BACKEND_URL environment variable
        /// 3. Fallback: https://getomnikey.com (production)
        /// </summary>
        public static string BaseUrl { get; private set; } = ResolveBaseUrl(_selfHostedPort);

        public static bool IsSelfHosted => _selfHostedPort != null;

        public static void ReloadRuntimeConfiguration()
        {
            _selfHostedPort = ReadSelfHostedPort();
            BaseUrl = ResolveBaseUrl(_selfHostedPort);
        }

        private static string ResolveBaseUrl(string? selfHostedPort) =>
            selfHostedPort is { Length: > 0 } port
                ? $"http://127.0.0.1:{port}"
                : Environment.GetEnvironmentVariable("OMNIKEY_BACKEND_URL") is { Length: > 0 } env
                    ? env
                    : "https://getomnikey.com";

        /// Reads OMNIKEY_PORT from ~/.omnikey/config.json.
        /// Returns the port string when found, null otherwise.
        /// Mirrors macOS APIClient.selfHostedPort().
        private static string? ReadSelfHostedPort() => SelfHostedBootstrap.ConfiguredDaemonPort()?.ToString();

        private HttpRequestMessage BuildRequest(HttpMethod method, string path)
        {
            var req = new HttpRequestMessage(method, new Uri(BaseUrl + path));
            var token = SubscriptionManager.Instance.JwtToken;
            if (!string.IsNullOrEmpty(token))
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            return req;
        }

        // ─── Skills ───────────────────────────────────────────────────

        // Dedicated client: per-request 30 s timeouts are enforced by the
        // service itself, so the shared 60 s client limit does not apply.
        private static readonly HttpClient SkillsHttp = new() { Timeout = System.Threading.Timeout.InfiniteTimeSpan };

        /// <summary>Authenticated <c>/api/skills</c> client for the same backend
        /// (<see cref="BaseUrl"/>) and identity as every other call. A 401/403
        /// re-activates the stored key once; a second failure clears the token.
        /// Skills are stored only on the backend — never locally.</summary>
        public static Skills.ISkillsService CreateSkillsService() => new Skills.SkillsHttpService(
            SkillsHttp,
            baseUrl: () => BaseUrl,
            token: () => SubscriptionManager.Instance.JwtToken,
            reauthenticate: () => SubscriptionManager.Instance.ReactivateStoredKeyIfNeededAsync(),
            onFinalUnauthorized: () => SubscriptionManager.Instance.InvalidateToken());

        // ─── Enhance / Grammar / Custom-task ─────────────────────────

        public async Task<string> SendAsync(string text, EnhanceCommand command)
        {
            string path = command switch
            {
                EnhanceCommand.Enhance => "/api/feature/enhance",
                EnhanceCommand.Grammar => "/api/feature/grammar",
                EnhanceCommand.Task    => "/api/feature/custom-task",
                _                      => "/api/feature/enhance"
            };

            return await ExecuteWithReauthAsync(async () =>
            {
                using var req = BuildRequest(HttpMethod.Post, path);
                req.Headers.TryAddWithoutValidation("x-omnikey-stream", "true");
                req.Content = JsonContent.Create(new { text });

                using var resp = await Http.SendAsync(req);
                await EnsureSuccessAsync(resp);

                string body = await resp.Content.ReadAsStringAsync();
                try
                {
                    using var doc = JsonDocument.Parse(body);
                    if (doc.RootElement.TryGetProperty("result", out var r) &&
                        r.ValueKind == JsonValueKind.String)
                        return ExtractImprovedText(r.GetString() ?? text);
                }
                catch { }

                return body.Length > 0 ? ExtractImprovedText(body) : text;
            });
        }

        // ─── Task Templates ───────────────────────────────────────────

        public async Task<List<TaskTemplateDto>> FetchTaskTemplatesAsync()
        {
            using var req = BuildRequest(HttpMethod.Get, "/api/instructions/templates");
            using var resp = await Http.SendAsync(req);
            await EnsureSuccessAsync(resp);

            string body = await resp.Content.ReadAsStringAsync();
            using var doc = JsonDocument.Parse(body);

            var source = doc.RootElement.TryGetProperty("templates", out var arr)
                ? arr : doc.RootElement;

            var list = new List<TaskTemplateDto>();
            if (source.ValueKind == JsonValueKind.Array)
                foreach (var el in source.EnumerateArray())
                    list.Add(ParseTemplate(el));
            return list;
        }

        public async Task<TaskTemplateDto> CreateTaskTemplateAsync(string heading, string instructions)
        {
            using var req = BuildRequest(HttpMethod.Post, "/api/instructions/templates");
            req.Content = JsonContent.Create(new { heading, instructions });
            using var resp = await Http.SendAsync(req);
            await EnsureSuccessAsync(resp);
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            return ParseTemplate(doc.RootElement);
        }

        public async Task<TaskTemplateDto> UpdateTaskTemplateAsync(string id, string heading, string instructions)
        {
            using var req = BuildRequest(HttpMethod.Put, $"/api/instructions/templates/{id}");
            req.Content = JsonContent.Create(new { heading, instructions });
            using var resp = await Http.SendAsync(req);
            await EnsureSuccessAsync(resp);
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            return ParseTemplate(doc.RootElement);
        }

        public async Task DeleteTaskTemplateAsync(string id)
        {
            using var req = BuildRequest(HttpMethod.Delete, $"/api/instructions/templates/{id}");
            using var resp = await Http.SendAsync(req);
            if (resp.StatusCode != HttpStatusCode.NoContent)
                await EnsureSuccessAsync(resp);
        }

        public async Task<TaskTemplateDto> SetDefaultTaskTemplateAsync(string id)
        {
            using var req = BuildRequest(HttpMethod.Post, $"/api/instructions/templates/{id}/set-default");
            using var resp = await Http.SendAsync(req);
            await EnsureSuccessAsync(resp);
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            return ParseTemplate(doc.RootElement);
        }

        public async Task ClearDefaultTaskTemplateAsync()
        {
            using var req = BuildRequest(HttpMethod.Post, "/api/instructions/templates/clear-default");
            using var resp = await Http.SendAsync(req);
            if (resp.StatusCode != HttpStatusCode.NoContent)
                await EnsureSuccessAsync(resp);
        }

        // ─── Scheduled Jobs ───────────────────────────────────────────

        public async Task<List<ScheduledJobDto>> FetchScheduledJobsAsync()
        {
            using var req  = BuildRequest(HttpMethod.Get, "/api/scheduled-jobs");
            using var resp = await Http.SendAsync(req);
            await EnsureSuccessAsync(resp);
            using var doc  = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            var jobs = new List<ScheduledJobDto>();
            if (doc.RootElement.TryGetProperty("jobs", out var arr))
            {
                foreach (var el in arr.EnumerateArray())
                    jobs.Add(ParseScheduledJob(el));
            }
            return jobs;
        }

        public async Task<ScheduledJobDto> CreateScheduledJobAsync(
            string label, string prompt, string? cronExpression, DateTime? runAt)
        {
            using var req = BuildRequest(HttpMethod.Post, "/api/scheduled-jobs");
            var body = new System.Collections.Generic.Dictionary<string, object?>
            {
                ["label"]  = label,
                ["prompt"] = prompt,
            };
            if (cronExpression != null) body["cronExpression"] = cronExpression;
            if (runAt.HasValue)         body["runAt"]          = runAt.Value.ToUniversalTime().ToString("o");
            req.Content = JsonContent.Create(body);
            using var resp = await Http.SendAsync(req);
            await EnsureSuccessAsync(resp);
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            return ParseScheduledJob(doc.RootElement);
        }

        public async Task<ScheduledJobDto> UpdateScheduledJobAsync(
            string id, string label, string prompt, string? cronExpression, DateTime? runAt, bool? isActive = null)
        {
            using var req = BuildRequest(HttpMethod.Put, $"/api/scheduled-jobs/{id}");
            var body = new System.Collections.Generic.Dictionary<string, object?>
            {
                ["label"]  = label,
                ["prompt"] = prompt,
            };
            if (cronExpression != null) body["cronExpression"] = cronExpression;
            if (runAt.HasValue)         body["runAt"]          = runAt.Value.ToUniversalTime().ToString("o");
            if (isActive.HasValue)      body["isActive"]       = isActive.Value;
            req.Content = JsonContent.Create(body);
            using var resp = await Http.SendAsync(req);
            await EnsureSuccessAsync(resp);
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            return ParseScheduledJob(doc.RootElement);
        }

        public async Task DeleteScheduledJobAsync(string id)
        {
            using var req  = BuildRequest(HttpMethod.Delete, $"/api/scheduled-jobs/{id}");
            using var resp = await Http.SendAsync(req);
            if (resp.StatusCode != HttpStatusCode.NoContent)
                await EnsureSuccessAsync(resp);
        }

        public async Task<ScheduledJobDto> RunScheduledJobNowAsync(string id)
        {
            using var req  = BuildRequest(HttpMethod.Post, $"/api/scheduled-jobs/{id}/run-now");
            using var resp = await Http.SendAsync(req);
            await EnsureSuccessAsync(resp);
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            return ParseScheduledJob(doc.RootElement);
        }

        // ─── MCP Servers ──────────────────────────────────────────────

        public async Task<List<MCPServerDto>> FetchMCPServersAsync()
        {
            using var req  = BuildRequest(HttpMethod.Get, "/api/mcp-servers");
            using var resp = await Http.SendAsync(req);
            await EnsureSuccessAsync(resp);
            using var doc  = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            var list = new List<MCPServerDto>();
            if (doc.RootElement.TryGetProperty("servers", out var arr))
            {
                foreach (var el in arr.EnumerateArray())
                    list.Add(ParseMCPServer(el));
            }
            return list;
        }

        /// <summary>Fetch a single server by id. Unlike the list endpoint
        /// (which redacts <c>env</c> and <c>headers</c> values to <c>***</c>
        /// for accidental-disclosure safety), this returns the full record
        /// so the editor can round-trip secrets.</summary>
        public async Task<MCPServerDto> FetchMCPServerAsync(string id)
        {
            using var req  = BuildRequest(HttpMethod.Get, $"/api/mcp-servers/{id}");
            using var resp = await Http.SendAsync(req);
            await EnsureSuccessAsync(resp);
            using var doc  = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            return ParseMCPServer(doc.RootElement);
        }

        public async Task<MCPServerDto> CreateMCPServerAsync(MCPServerDto dto)
        {
            using var req = BuildRequest(HttpMethod.Post, "/api/mcp-servers");
            req.Content = JsonContent.Create(BuildMCPPayload(dto));
            using var resp = await Http.SendAsync(req);
            await EnsureSuccessAsync(resp);
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            return ParseMCPServer(doc.RootElement);
        }

        public async Task<MCPServerDto> UpdateMCPServerAsync(string id, MCPServerDto dto)
        {
            using var req = BuildRequest(HttpMethod.Patch, $"/api/mcp-servers/{id}");
            req.Content = JsonContent.Create(BuildMCPPayload(dto));
            using var resp = await Http.SendAsync(req);
            await EnsureSuccessAsync(resp);
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            return ParseMCPServer(doc.RootElement);
        }

        public async Task<MCPServerDto> ToggleMCPServerAsync(string id, bool isEnabled)
        {
            using var req = BuildRequest(HttpMethod.Patch, $"/api/mcp-servers/{id}");
            req.Content = JsonContent.Create(new Dictionary<string, object?> { ["isEnabled"] = isEnabled });
            using var resp = await Http.SendAsync(req);
            await EnsureSuccessAsync(resp);
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            return ParseMCPServer(doc.RootElement);
        }

        public async Task DeleteMCPServerAsync(string id)
        {
            using var req = BuildRequest(HttpMethod.Delete, $"/api/mcp-servers/{id}");
            using var resp = await Http.SendAsync(req);
            if (resp.StatusCode != HttpStatusCode.NoContent)
                await EnsureSuccessAsync(resp);
        }

        private static Dictionary<string, object?> BuildMCPPayload(MCPServerDto dto)
        {
            return new Dictionary<string, object?>
            {
                ["name"]        = dto.Name,
                ["description"] = string.IsNullOrWhiteSpace(dto.Description) ? null : dto.Description,
                ["transport"]   = dto.Transport,
                ["command"]     = string.IsNullOrWhiteSpace(dto.Command) ? null : dto.Command,
                ["args"]        = dto.Args ?? new List<string>(),
                ["env"]         = dto.Env ?? new Dictionary<string, string>(),
                ["url"]         = string.IsNullOrWhiteSpace(dto.Url) ? null : dto.Url,
                ["headers"]     = dto.Headers ?? new Dictionary<string, string>(),
                ["isEnabled"]   = dto.IsEnabled,
            };
        }

        private static MCPServerDto ParseMCPServer(JsonElement el)
        {
            var dto = new MCPServerDto
            {
                Id          = el.TryGetProperty("id",          out var id)   ? id.GetString()   ?? "" : "",
                Name        = el.TryGetProperty("name",        out var name) ? name.GetString() ?? "" : "",
                Description = el.TryGetProperty("description", out var d)    ? d.GetString()         : null,
                Transport   = el.TryGetProperty("transport",   out var t)    ? t.GetString() ?? "stdio" : "stdio",
                Command     = el.TryGetProperty("command",     out var c)    ? c.GetString()         : null,
                Url         = el.TryGetProperty("url",         out var u)    ? u.GetString()         : null,
                IsEnabled   = el.TryGetProperty("isEnabled",   out var en)   ? en.GetBoolean() : true,
                LastConnectedAt = el.TryGetProperty("lastConnectedAt", out var lc) ? lc.GetString() : null,
                LastError   = el.TryGetProperty("lastError",   out var le)   ? le.GetString()        : null,
            };

            if (el.TryGetProperty("args", out var argsEl) && argsEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var a in argsEl.EnumerateArray())
                {
                    if (a.ValueKind == JsonValueKind.String)
                        dto.Args.Add(a.GetString() ?? "");
                }
            }

            if (el.TryGetProperty("env", out var envEl) && envEl.ValueKind == JsonValueKind.Object)
            {
                foreach (var p in envEl.EnumerateObject())
                {
                    if (p.Value.ValueKind == JsonValueKind.String)
                        dto.Env[p.Name] = p.Value.GetString() ?? "";
                }
            }

            if (el.TryGetProperty("headers", out var hEl) && hEl.ValueKind == JsonValueKind.Object)
            {
                foreach (var p in hEl.EnumerateObject())
                {
                    if (p.Value.ValueKind == JsonValueKind.String)
                        dto.Headers[p.Name] = p.Value.GetString() ?? "";
                }
            }

            return dto;
        }

        public async Task<List<SessionHistoryEntryDto>> FetchCompleteSessionMessagesAsync(string sessionId)
        {
            using var request = BuildRequest(HttpMethod.Get, $"/api/agent/sessions/{sessionId}/messages");
            using var response = await Http.SendAsync(request);
            await EnsureSuccessAsync(response);
            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            return ParseSessionHistoryEntries(document.RootElement);
        }

        public async Task<SessionHistoryPageDto> FetchSessionMessagesAsync(string sessionId, string? before = null)
        {
            string query = before == null ? "?limit=30" : $"?limit=30&before={Uri.EscapeDataString(before)}";
            using var req = BuildRequest(HttpMethod.Get, $"/api/agent/sessions/{sessionId}/messages{query}");
            using var resp = await Http.SendAsync(req);
            await EnsureSuccessAsync(resp);
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            var page = new SessionHistoryPageDto { Messages = ParseSessionHistoryEntries(doc.RootElement) };
            if (doc.RootElement.TryGetProperty("pageInfo", out var info))
            {
                page.HasMoreBefore = info.TryGetProperty("hasMoreBefore", out var more) && more.GetBoolean();
                page.StartCursor = info.TryGetProperty("startCursor", out var cursor) ? cursor.GetString() : null;
            }
            return page;
        }

        // ─── AI Providers & App Settings ──────────────────────────────
        // Mirror macOS APIClient.swift: AI providers live under /api/providers
        // and the "Agent Access" toggles under /api/app-settings. Both persist
        // to ~/.omnikey/config.json server-side and may schedule a daemon
        // restart; the mutation responses carry a human-readable `message`.

        /// <summary>GET /api/providers — list providers + which is active.</summary>
        public async Task<AIProviderListResponse> FetchAIProvidersAsync(System.Threading.CancellationToken cancellationToken = default)
        {
            using var req  = BuildRequest(HttpMethod.Get, "/api/providers");
            using var resp = await Http.SendAsync(req, cancellationToken);
            await EnsureSuccessAsync(resp);
            return await resp.Content.ReadFromJsonAsync<AIProviderListResponse>(cancellationToken: cancellationToken)
                   ?? new AIProviderListResponse();
        }

        internal async Task<AIProviderListResponse> WaitForRuntimeProviderAsync(string provider)
        {
            using var deadline = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(30));
            try
            {
                while (true)
                {
                    try
                    {
                        var state = await FetchAIProvidersAsync(deadline.Token);
                        if (state.ActiveProvider == provider && state.RuntimeProvider == provider)
                            return state;
                    }
                    catch (HttpRequestException) { } // Expected during daemon restart.
                    await Task.Delay(750, deadline.Token);
                }
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested)
            {
                throw new TimeoutException("The daemon did not confirm the switch. Check that it is running, then retry activation.");
            }
        }

        /// <summary>PUT /api/providers/{provider} — store/update its API key.
        /// <paramref name="baseUrl"/> and <paramref name="responsesApiEnabled"/>
        /// are only meaningful for the OpenAI-compatible open-model provider.</summary>
        public async Task<AIProviderMutationResponse> SaveAIProviderKeyAsync(
            string provider, string apiKey, string? baseUrl, bool? responsesApiEnabled = null)
        {
            using var req = BuildRequest(HttpMethod.Put, $"/api/providers/{provider}");
            var body = new Dictionary<string, object?> { ["apiKey"] = apiKey };
            body["baseUrl"] = string.IsNullOrWhiteSpace(baseUrl) ? null : baseUrl;
            if (responsesApiEnabled.HasValue) body["responsesApiEnabled"] = responsesApiEnabled.Value;
            req.Content = JsonContent.Create(body);
            using var resp = await Http.SendAsync(req);
            await EnsureSuccessAsync(resp);
            return ParseAIProviderMutation(await resp.Content.ReadAsStringAsync());
        }

        /// <summary>DELETE /api/providers/{provider} — remove the saved key.</summary>
        public async Task DeleteAIProviderKeyAsync(string provider)
        {
            using var req  = BuildRequest(HttpMethod.Delete, $"/api/providers/{provider}");
            using var resp = await Http.SendAsync(req);
            if (resp.StatusCode != HttpStatusCode.NoContent)
                await EnsureSuccessAsync(resp);
        }

        /// <summary>POST /api/providers/{provider}/activate — switch the active
        /// provider; the server restarts the daemon to apply it.</summary>
        public async Task<AIProviderMutationResponse> ActivateAIProviderAsync(string provider)
        {
            using var req  = BuildRequest(HttpMethod.Post, $"/api/providers/{provider}/activate");
            using var resp = await Http.SendAsync(req);
            await EnsureSuccessAsync(resp);
            return ParseAIProviderMutation(await resp.Content.ReadAsStringAsync());
        }

        /// <summary>PATCH /api/providers/{provider}/model — set the model
        /// (OpenAI only, enforced server-side).</summary>
        public async Task<AIProviderMutationResponse> UpdateProviderModelAsync(string provider, string model)
        {
            using var req = BuildRequest(HttpMethod.Patch, $"/api/providers/{provider}/model");
            req.Content = JsonContent.Create(new { model });
            using var resp = await Http.SendAsync(req);
            await EnsureSuccessAsync(resp);
            return ParseAIProviderMutation(await resp.Content.ReadAsStringAsync());
        }

        /// <summary>GET /api/app-settings — terminal-access mode, web-search and
        /// browser-access toggles.</summary>
        public async Task<AppSettingsDto> FetchAppSettingsAsync()
        {
            using var req  = BuildRequest(HttpMethod.Get, "/api/app-settings");
            using var resp = await Http.SendAsync(req);
            await EnsureSuccessAsync(resp);
            return await resp.Content.ReadFromJsonAsync<AppSettingsDto>()
                   ?? new AppSettingsDto();
        }

        /// <summary>PATCH /api/app-settings — partial update of terminalAccess,
        /// webSearchEnabled, usageRecordingEnabled, and/or the optional writing
        /// model. The explicit update flag lets callers distinguish an omitted
        /// model from clearing the override with JSON null.
        /// These values are persisted in the <c>agent_settings</c> table rather
        /// than written back as environment variables, so no daemon restart is
        /// required — the agent re-reads them on every turn.</summary>
        public async Task<AppSettingsMutationResponse> UpdateAppSettingsAsync(
            string? terminalAccess,
            bool? webSearchEnabled,
            bool? usageRecordingEnabled = null,
            bool updateGrammarEnhancementModel = false,
            string? grammarEnhancementModel = null,
            bool? diffViewEnabled = null)
        {
            using var req = BuildRequest(HttpMethod.Patch, "/api/app-settings");
            var body = new Dictionary<string, object?>();
            if (terminalAccess != null)          body["terminalAccess"]        = terminalAccess;
            if (webSearchEnabled.HasValue)       body["webSearchEnabled"]      = webSearchEnabled.Value;
            if (usageRecordingEnabled.HasValue)  body["usageRecordingEnabled"] = usageRecordingEnabled.Value;
            if (diffViewEnabled.HasValue) body["diffViewEnabled"] = diffViewEnabled.Value;
            if (updateGrammarEnhancementModel)
                body["grammarEnhancementModel"] = string.IsNullOrWhiteSpace(grammarEnhancementModel)
                    ? null
                    : grammarEnhancementModel.Trim();
            req.Content = JsonContent.Create(body);
            using var resp = await Http.SendAsync(req);
            await EnsureSuccessAsync(resp);
            return ParseAppSettingsMutation(await resp.Content.ReadAsStringAsync());
        }

        /// <summary>GET /api/usage?range=&amp;provider= — token counters for the
        /// selected window. <paramref name="range"/> accepts the same tokens as
        /// macOS ("7d" / "30d" / "90d" / "month" / "all"); <paramref name="provider"/>
        /// of null or "all" omits the filter so every provider is aggregated.</summary>
        public async Task<UsageMetricsResponse> FetchUsageMetricsAsync(
            string range, string? provider = null)
        {
            string path = $"/api/usage?range={Uri.EscapeDataString(range)}";
            if (!string.IsNullOrWhiteSpace(provider) && provider != "all")
                path += $"&provider={Uri.EscapeDataString(provider)}";

            using var req  = BuildRequest(HttpMethod.Get, path);
            using var resp = await Http.SendAsync(req);
            await EnsureSuccessAsync(resp);
            return await resp.Content.ReadFromJsonAsync<UsageMetricsResponse>()
                   ?? new UsageMetricsResponse();
        }

        /// <summary>POST /api/app-settings/browser-access — enable/disable
        /// authenticated browser session reading.</summary>
        public async Task<BrowserAccessMutationResponse> SetBrowserAccessEnabledAsync(bool enabled)
        {
            using var req = BuildRequest(HttpMethod.Post, "/api/app-settings/browser-access");
            req.Content = JsonContent.Create(new { enabled });
            using var resp = await Http.SendAsync(req);
            await EnsureSuccessAsync(resp);
            return await resp.Content.ReadFromJsonAsync<BrowserAccessMutationResponse>()
                   ?? new BrowserAccessMutationResponse();
        }

        // ─── Helpers ──────────────────────────────────────────────────

        private static ScheduledJobDto ParseScheduledJob(JsonElement el) => new()
        {
            Id             = el.TryGetProperty("id",             out var id)   ? id.GetString()  ?? "" : "",
            Label          = el.TryGetProperty("label",          out var lbl)  ? lbl.GetString() ?? "" : "",
            Prompt         = el.TryGetProperty("prompt",         out var prm)  ? prm.GetString() ?? "" : "",
            CronExpression = el.TryGetProperty("cronExpression", out var cron) ? cron.GetString()     : null,
            RunAt          = el.TryGetProperty("runAt",          out var rAt)  ? rAt.GetString()      : null,
            IsActive       = el.TryGetProperty("isActive",       out var act) && act.GetBoolean(),
            LastRunAt      = el.TryGetProperty("lastRunAt",      out var lRun) ? lRun.GetString()     : null,
            NextRunAt      = el.TryGetProperty("nextRunAt",      out var nRun) ? nRun.GetString()     : null,
            SessionId      = el.TryGetProperty("sessionId",      out var sid)  ? sid.GetString()      : null,
            LastRunSessionId = el.TryGetProperty("lastRunSessionId", out var lrs) ? lrs.GetString()    : null,
        };

        private static TaskTemplateDto ParseTemplate(JsonElement el) => new()
        {
            Id           = el.TryGetProperty("id", out var id)           ? id.GetString()  ?? "" : "",
            Heading      = el.TryGetProperty("heading", out var h)        ? h.GetString()   ?? "" : "",
            Instructions = el.TryGetProperty("instructions", out var ins) ? ins.GetString() ?? "" : "",
            IsDefault    = el.TryGetProperty("isDefault", out var def) && def.GetBoolean()
        };

        private static List<SessionHistoryEntryDto> ParseSessionHistoryEntries(JsonElement root)
        {
            var messages = new List<SessionHistoryEntryDto>();
            if (!root.TryGetProperty("messages", out var arr) || arr.ValueKind != JsonValueKind.Array) return messages;
            foreach (var el in arr.EnumerateArray())
                messages.Add(new SessionHistoryEntryDto {
                    Id = el.TryGetProperty("id", out var id) ? id.GetString() ?? "" : "",
                    Role = el.TryGetProperty("role", out var role) ? role.GetString() ?? "" : "",
                    Text = el.TryGetProperty("text", out var text) ? text.GetString() ?? "" : "",
                    Blocks = ParseSessionHistoryBlocks(el),
                });
            return messages;
        }

        private static List<SessionHistoryBlockDto>? ParseSessionHistoryBlocks(JsonElement el)
        {
            if (!el.TryGetProperty("blocks", out var arr) || arr.ValueKind != JsonValueKind.Array)
                return null;

            var blocks = new List<SessionHistoryBlockDto>();
            foreach (var block in arr.EnumerateArray())
            {
                blocks.Add(new SessionHistoryBlockDto
                {
                    Kind = block.TryGetProperty("kind", out var kind) ? kind.GetString() ?? "" : "",
                    Text = block.TryGetProperty("text", out var text) ? text.GetString() ?? "" : "",
                    SessionDiff = block.TryGetProperty("sessionDiff", out var diff)
                        ? JsonSerializer.Deserialize<SavedSessionDiff>(diff.GetRawText(), new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) : null,
                });
            }

            return blocks;
        }

        private static AIProviderMutationResponse ParseAIProviderMutation(string body)
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            return new AIProviderMutationResponse
            {
                Provider = ReadString(root, "provider") ?? "",
                IsConfigured = ReadNullableBool(root, "isConfigured"),
                ApiKeyMasked = ReadString(root, "apiKeyMasked"),
                BaseUrl = ReadString(root, "baseUrl"),
                ResponsesApiEnabled = ReadNullableBool(root, "responsesApiEnabled"),
                SupportsResponsesApiToggle = ReadNullableBool(root, "supportsResponsesApiToggle"),
                ActiveProvider = ReadString(root, "activeProvider"),
                RestartScheduled = ReadNullableBool(root, "restartScheduled"),
                Message = ReadString(root, "message"),
                Model = ReadString(root, "model"),
                ActiveModel = ReadString(root, "activeModel"),
                ModelOptions = ReadModelOptions(root, "modelOptions")
            };
        }

        /// <summary>Reads a <c>modelOptions</c> array off a mutation response.
        /// Returns null (rather than an empty list) when the key is absent so
        /// callers can tell "server didn't say" from "server says none" and keep
        /// the previously-loaded options instead of blanking the picker.</summary>
        private static List<AgentModelOptionDto>? ReadModelOptions(JsonElement el, string name)
        {
            if (!el.TryGetProperty(name, out var arr) || arr.ValueKind != JsonValueKind.Array)
                return null;

            var options = new List<AgentModelOptionDto>();
            foreach (var item in arr.EnumerateArray())
            {
                string id = ReadString(item, "id") ?? "";
                if (id.Length == 0) continue;
                options.Add(new AgentModelOptionDto { Id = id, Label = ReadString(item, "label") ?? id });
            }
            return options;
        }

        private static AppSettingsMutationResponse ParseAppSettingsMutation(string body)
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            return new AppSettingsMutationResponse
            {
                TerminalAccess = ReadString(root, "terminalAccess") ?? "limited",
                WebSearchEnabled = ReadBool(root, "webSearchEnabled"),
                BrowserAccessEnabled = ReadBool(root, "browserAccessEnabled"),
                UsageRecordingEnabled = ReadBool(root, "usageRecordingEnabled"),
                GrammarEnhancementModel = ReadString(root, "grammarEnhancementModel"),
                RestartScheduled = ReadNullableBool(root, "restartScheduled"),
                Message = ReadString(root, "message")
            };
        }

        private static string? ReadString(JsonElement el, string name) =>
            el.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
                ? value.GetString()
                : null;

        private static bool ReadBool(JsonElement el, string name) =>
            el.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

        private static bool? ReadNullableBool(JsonElement el, string name) =>
            el.TryGetProperty(name, out var value)
                ? value.ValueKind == JsonValueKind.True ? true : value.ValueKind == JsonValueKind.False ? false : null
                : null;

        private static int? ReadInt(JsonElement el, string name)
        {
            if (!el.TryGetProperty(name, out var value)) return null;
            if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number)) return number;
            if (value.ValueKind == JsonValueKind.String && int.TryParse(value.GetString(), out number)) return number;
            return null;
        }
        private static string ExtractImprovedText(string response)
        {
            string trimmed = response.Trim();
            int start = trimmed.IndexOf("<improved_text>", StringComparison.Ordinal);
            if (start < 0) return trimmed;
            start += "<improved_text>".Length;
            int end = trimmed.IndexOf("</improved_text>", start, StringComparison.Ordinal);
            if (end < 0) return trimmed;
            return trimmed[start..end].Trim();
        }

        private static async Task EnsureSuccessAsync(HttpResponseMessage resp)
        {
            if (resp.IsSuccessStatusCode) return;
            string body = await resp.Content.ReadAsStringAsync();
            string? code = null;
            try
            {
                using var json = JsonDocument.Parse(body);
                if (json.RootElement.ValueKind == JsonValueKind.Object &&
                    json.RootElement.TryGetProperty("code", out var value) && value.ValueKind == JsonValueKind.String)
                    code = value.GetString();
            }
            catch (JsonException) { }
            throw new ApiException((int)resp.StatusCode, ExtractError(body, (int)resp.StatusCode), code);
        }

        private static string ExtractError(string body, int code)
        {
            if (!string.IsNullOrWhiteSpace(body))
            {
                try
                {
                    using var doc = JsonDocument.Parse(body);
                    foreach (var key in new[] { "message", "error", "detail" })
                        if (doc.RootElement.TryGetProperty(key, out var v) &&
                            v.ValueKind == JsonValueKind.String)
                            return v.GetString()!;
                }
                catch { }
                if (body.Length < 200) return body.Trim();
            }
            return $"Server returned {code}";
        }

        private async Task<string> ExecuteWithReauthAsync(Func<Task<string>> action)
        {
            try
            {
                return await action();
            }
            catch (ApiException ex) when (ex.StatusCode == 401 || ex.StatusCode == 403)
            {
                bool ok = await SubscriptionManager.Instance.ReactivateStoredKeyIfNeededAsync();
                if (ok) return await action();
                throw;
            }
        }
    }

    internal sealed class ApiException : Exception
    {
        public int StatusCode { get; }
        public string? Code { get; }
        public ApiException(int statusCode, string message, string? code = null) : base(message)
            => (StatusCode, Code) = (statusCode, code);
    }
}
