using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using OmniKey.Windows.Skills;
using OmniKey.Windows.Diffs;

namespace OmniKey.Windows
{
    internal enum ChatMessageRole
    {
        User,
        Assistant,
        System
    }

    internal enum ChatBlockKind
    {
        AgentReasoning,
        ShellCommand,
        TerminalOutput,
        WebCall,
        McpCall,
        ImageRendering,
        SessionDiff,
        LiveDiff,
        FinalAnswer
    }

    internal sealed class ChatBlock
    {
        /// <summary>Per-block display cap for non-final-answer text. Long
        /// terminal dumps were stalling the WPF render loop and causing a
        /// visible type lag in the composer; we trim at the model boundary
        /// so every consumer (live stream, history hydration) is covered
        /// while the full text is still sent back to the agent in
        /// <see cref="ChatSessionRunner"/>.</summary>
        public const int MaxDisplayChars = 2000;

        public Guid Id { get; } = Guid.NewGuid();
        public ChatBlockKind Kind { get; }
        public string Text { get; set; }
        public SavedSessionDiff? SessionDiff { get; }
        public LiveTurnDiff? LiveDiff { get; }

        public ChatBlock(ChatBlockKind kind, string text, SavedSessionDiff? sessionDiff = null, LiveTurnDiff? liveDiff = null)
        {
            Kind = kind;
            SessionDiff = sessionDiff;
            LiveDiff = liveDiff;
            Text = kind is ChatBlockKind.FinalAnswer or ChatBlockKind.SessionDiff ? text : TruncateForDisplay(text);
        }

        private static string TruncateForDisplay(string text)
        {
            if (string.IsNullOrEmpty(text) || text.Length <= MaxDisplayChars) return text;
            return text.Substring(0, MaxDisplayChars) + "\n…[truncated]";
        }
    }

    internal sealed class ChatMessage : ISteeringBubble
    {
        public Guid Id { get; } = Guid.NewGuid();
        public string? PersistedId { get; private set; }
        public ChatMessageRole Role { get; }
        public string Text { get; set; }
        public List<ChatBlock> Blocks { get; set; }
        public bool IsSteering { get; }

        /// <summary>Set when a steering update was not applied (rejected, not
        /// delivered, or the task ended first). Live-only; the bubble is kept
        /// so its text is never lost.</summary>
        public string? SteeringFailureReason { get; set; }

        /// <summary>Live acknowledgement state of a steering bubble. Only
        /// <see cref="SteeringBubbleState.Applied"/> may look accepted.</summary>
        public SteeringBubbleState SteeringState { get; set; } = SteeringBubbleState.Pending;

        /// <summary>No acknowledgement within the deadline; it may still apply.</summary>
        public bool SteeringUnconfirmed { get; set; }

        private ChatMessage(
            ChatMessageRole role,
            string text,
            List<ChatBlock>? blocks = null,
            bool isSteering = false)
        {
            Role = role;
            Text = text;
            Blocks = blocks ?? new List<ChatBlock>();
            IsSteering = isSteering;
        }

        public static ChatMessage User(string text, bool isSteering = false) =>
            new(ChatMessageRole.User, text, isSteering: isSteering);
        public static ChatMessage Assistant() => new(ChatMessageRole.Assistant, "");
        public static ChatMessage System(string text) => new(ChatMessageRole.System, text);
        public ChatMessage WithPersistedId(string? id) { PersistedId = string.IsNullOrWhiteSpace(id) ? null : id; return this; }
    }

    internal sealed class ChatSessionState
    {
        public List<ChatMessage> Messages { get; set; } = new();
        public string Draft { get; set; } = "";
        public int TrimmedOlderMessageCount { get; set; }
        public bool HasMoreBefore { get; set; }
        public string? OldestCursor { get; set; }
        public int HistoryGeneration { get; set; }
        public bool IsLoadingOlder { get; set; }
        public string? OlderHistoryError { get; set; }
        public bool IsRunning { get; set; }
        public LiveTurnDiff? LiveDiff { get; set; }
        public ChatSessionRunHandle? RunHandle { get; set; }

        /// <summary>Which assistant bubble live output streams into, plus the
        /// unresolved steering sends of the running turn (ID-based, so
        /// removing a rejected bubble never shifts the streaming target).</summary>
        public SteeringLedger Steering { get; } = new();
    }

    internal sealed class ChatModel
    {
        public static readonly ChatModel Shared = new();
        public const int MaxVisibleMessages = 30;

        private const string PendingNewChatKey = "__pending_new__";
        private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(30) };

        private readonly ApiClient _apiClient = new();
        private readonly Dictionary<string, ChatSessionState> _states = new();
        private SynchronizationContext? _syncContext;

        private string _sessionSearchQuery = "";
        private string? _activeSessionId;
        private string _activeSessionTitle = "New Chat";
        private string? _lastErrorMessage;
        private string _inputText = "";
        private string? _draftBeforeHotkey;
        private AgentGroupInfo? _selectedGroup;

        private ChatModel()
        {
            _states[PendingNewChatKey] = new ChatSessionState();
        }

        public event EventHandler? StateChanged;

        public List<AgentSessionInfo> Sessions { get; private set; } = new();

        /// <summary>All distinct project groups returned by /api/agent/groups
        /// for the active subscription. Drives the sidebar group filter pills.</summary>
        public List<AgentGroupInfo> AvailableGroups { get; private set; } = new();

        // ── Agent model selection ────────────────────────────────────
        // Mirrors macOS ChatModel.activeAIProvider / activeAgentModel /
        // activeAgentModelOptions. The model now lives in the agent_settings
        // table (openai_model / anthropic_model / …), so changing it is a
        // PATCH /api/providers/{provider}/model and takes effect on the next
        // turn with no daemon restart.

        /// <summary>Provider whose key is currently activated server-side.</summary>
        public string ActiveAIProvider { get; private set; } = "openai";

        /// <summary>Model id the agent will use for the next turn.</summary>
        public string ActiveAgentModel { get; private set; } = "gpt-5.5";

        /// <summary>Curated model list for <see cref="ActiveAIProvider"/>.</summary>
        public List<AgentModelOptionDto> ActiveAgentModelOptions { get; private set; } = new();

        /// <summary>True while a model change is in flight; the composer pill
        /// disables itself so two PATCHes can't race.</summary>
        public bool IsUpdatingAgentModel { get; private set; }

        /// <summary>Friendly label for the active model — the server-supplied
        /// label when the id is in the curated list, otherwise a prettified
        /// form of the raw id (so custom models still read well).</summary>
        public string ActiveAgentModelLabel
        {
            get
            {
                var match = ActiveAgentModelOptions
                    .Find(o => string.Equals(o.Id, ActiveAgentModel, StringComparison.Ordinal));
                return ModelDisplayName.WithoutCustomPrefix(match?.Label ?? PrettyModelLabel(ActiveAgentModel));
            }
        }

        /// <summary>Local fallback list used when the server returns no
        /// <c>modelOptions</c> (older daemon). Kept byte-identical to
        /// AGENT_MODEL_OPTIONS in api/src/agentSettingsStore.ts and to the
        /// macOS fallbackAgentModelOptions(for:) switch.</summary>
        private static List<AgentModelOptionDto> FallbackAgentModelOptions(string provider) => provider switch
        {
            "anthropic" => new()
            {
                new() { Id = "claude-opus-4-5",   Label = "Claude Opus 4.5" },
                new() { Id = "claude-opus-4-7",   Label = "Claude Opus 4.7" },
                new() { Id = "claude-opus-5",     Label = "Claude Opus 5.0" },
                new() { Id = "claude-sonnet-4-5", Label = "Claude Sonnet 4.5" },
                new() { Id = "claude-sonnet-4-6", Label = "Claude Sonnet 4.6" },
                new() { Id = "claude-sonnet-5",   Label = "Claude Sonnet 5.0" },
                new() { Id = "claude-fable-5",    Label = "Claude Fable 5.0" },
            },
            "gemini" => new()
            {
                new() { Id = "gemini-2.5-pro",   Label = "Gemini 2.5 Pro" },
                new() { Id = "gemini-2.5-flash", Label = "Gemini 2.5 Flash" },
            },
            "nemotron" => new()
            {
                new() { Id = "nvidia/nemotron-3-ultra-550b-a55b", Label = "nvidia/nemotron-3-ultra-550b-a55b" },
                new() { Id = "nvidia/nemotron-3-super-120b-a12b", Label = "nvidia/nemotron-3-super-120b-a12b" },
                new() { Id = "nvidia/nemotron-3-nano-30b-a3b",    Label = "nvidia/nemotron-3-nano-30b-a3b" },
            },
            _ => new()
            {
                new() { Id = "gpt-5.6", Label = "GPT 5.6" },
                new() { Id = "gpt-5.5", Label = "GPT 5.5" },
                new() { Id = "gpt-5.1", Label = "GPT 5.1" },
                new() { Id = "gpt-4.1", Label = "GPT 4.1" },
            },
        };

        private static string PrettyModelLabel(string model)
        {
            if (string.IsNullOrEmpty(model)) return "Model";
            if (model.StartsWith("gpt-", StringComparison.Ordinal))
                return model.Replace("gpt-", "GPT ", StringComparison.Ordinal);
            if (model.StartsWith("nvidia/", StringComparison.Ordinal)) return model;
            if (model.Contains("opus", StringComparison.Ordinal)) return "Opus";
            if (model.Contains("fable", StringComparison.Ordinal)) return "Fable";
            if (model.Contains("sonnet", StringComparison.Ordinal)) return "Sonnet";
            return model;
        }

        /// <summary>Load the active provider, its persisted model and the
        /// curated option list. Fire-and-forget; failures leave the previous
        /// selection intact so the composer never loses its pill.</summary>
        public void FetchAgentModelOptions() => _ = FetchAgentModelOptionsAsync();

        private async Task FetchAgentModelOptionsAsync()
        {
            try
            {
                var response = await _apiClient.FetchAIProvidersAsync();
                ApplyAgentProvider(response);
            }
            catch
            {
                // Non-fatal: the pill keeps whatever it last showed. A model
                // list is a convenience, not a precondition for chatting.
            }
        }

        /// <summary>Persist a new model for the active provider. Optimistically
        /// updates the pill, then rolls back and surfaces an error if the PATCH
        /// fails — mirrors macOS setAgentModel(_:).</summary>
        internal void ApplyAgentProvider(AIProviderListResponse response)
        {
            RunOnUi(() =>
            {
                string provider = response.RuntimeProvider ?? response.ActiveProvider;
                if (string.IsNullOrEmpty(provider)) return;
                bool matchesPersisted = provider == response.ActiveProvider;
                var runtime = response.Providers.FirstOrDefault(p => p.Provider == provider);
                var options = runtime?.ModelOptions is { Count: > 0 } runtimeOptions ? runtimeOptions
                    : matchesPersisted && response.ModelOptions.Count > 0 ? response.ModelOptions : FallbackAgentModelOptions(provider);
                ActiveAIProvider = provider;
                ActiveAgentModelOptions = options;
                ActiveAgentModel = runtime?.Model ?? (matchesPersisted ? response.ActiveModel : null) ?? "";
                NotifyStateChanged();
            });
        }

        public void SetAgentModel(string modelId)
        {
            if (string.IsNullOrWhiteSpace(modelId)) return;
            modelId = modelId.Trim();
            if (string.Equals(modelId, ActiveAgentModel, StringComparison.Ordinal)) return;
            if (IsUpdatingAgentModel) return;
            _ = SetAgentModelAsync(modelId);
        }

        private async Task SetAgentModelAsync(string modelId)
        {
            string provider = ActiveAIProvider;
            string previousModel = ActiveAgentModel;

            ActiveAgentModel = modelId;
            IsUpdatingAgentModel = true;
            NotifyStateChanged();

            try
            {
                var response = await _apiClient.UpdateProviderModelAsync(provider, modelId);
                RunOnUi(() =>
                {
                    IsUpdatingAgentModel = false;
                    if (!string.Equals(ActiveAIProvider, provider, StringComparison.Ordinal))
                    {
                        NotifyStateChanged();
                        return;
                    }
                    ActiveAgentModel = modelId;
                    // Null means "server didn't report options" — keep the current
                    // list rather than emptying the picker.
                    if (response.ModelOptions is { Count: > 0 } options)
                        ActiveAgentModelOptions = options;
                    NotifyStateChanged();
                });
            }
            catch (Exception ex)
            {
                RunOnUi(() =>
                {
                    IsUpdatingAgentModel = false;
                    if (!string.Equals(ActiveAIProvider, provider, StringComparison.Ordinal))
                    {
                        NotifyStateChanged();
                        return;
                    }
                    ActiveAgentModel = previousModel;
                    LastErrorMessage = $"Failed to change model: {ex.Message}";
                    NotifyStateChanged();
                });
            }
        }

        /// <summary>The project group the user picked in the composer.
        /// When set, its <c>GroupName</c> is sent with the next chat turn
        /// so the backend can stamp the new session with that group.
        /// Mirrors macOS <c>ChatModel.selectedGroup</c>.</summary>
        public AgentGroupInfo? SelectedGroup
        {
            get => _selectedGroup;
            set
            {
                if (ReferenceEquals(_selectedGroup, value)) return;
                // Treat null and "empty Id" equivalently so the dropdown
                // sentinel doesn't constantly fire spurious changes.
                if (_selectedGroup?.GroupName == value?.GroupName) return;
                _selectedGroup = value;
                NotifyStateChanged();
            }
        }

        public string SessionSearchQuery
        {
            get => _sessionSearchQuery;
            set
            {
                if (_sessionSearchQuery == value) return;
                _sessionSearchQuery = value;
                NotifyStateChanged();
            }
        }

        public string? ActiveSessionId
        {
            get => _activeSessionId;
            private set
            {
                if (_activeSessionId == value) return;
                _activeSessionId = value;
                NotifyStateChanged();
            }
        }

        public string ActiveSessionTitle
        {
            get => _activeSessionTitle;
            private set
            {
                if (_activeSessionTitle == value) return;
                _activeSessionTitle = value;
                NotifyStateChanged();
            }
        }

        public List<ChatMessage> Messages { get; private set; } = new();
        public bool IsLoadingSessionHistory { get; private set; }
        public bool HasMoreHistory { get; private set; }
        public bool IsLoadingOlderHistory { get; private set; }
        public string? OlderHistoryError { get; private set; }
        public bool IsRunning { get; private set; }
        public bool IsSessionRunning(string sessionId) => _states.TryGetValue(sessionId, out var state) && state.IsRunning;


        /// <summary>
        /// True while the composer setup (task instruction + project) can
        /// still be modified. Mirrors macOS <c>canChangeSessionSetup</c>:
        /// once a session has been started (an id exists, or the user has
        /// staged the first turn, or a stream is in flight) the choices
        /// become LOCKED so an existing conversation can't silently switch
        /// its stored instructions or project mid-thread.
        /// </summary>
        public bool CanChangeSessionSetup =>
            ActiveSessionId == null
            && Messages.Count == 0
            && !IsRunning
            && !IsLoadingSessionHistory;

        /// <summary>
        /// The task-instruction heading to display in the composer chip.
        ///
        /// While the session is still editable this tracks the
        /// subscription's current default template. Once a session has
        /// been started, the label is locked to that session:
        ///   1. <see cref="AgentSessionInfo.TaskInstructionHeading"/> is
        ///      authoritative — it was snapshotted by the server at
        ///      session-create time and never changes.
        ///   2. If a pre-existing session predates that snapshot the
        ///      composer falls through to <c>"No instruction"</c>.
        /// The subscription's CURRENT default is intentionally not used
        /// as a fallback for locked sessions — that was the source of
        /// the bug where the chip silently changed whenever the user
        /// picked a different default template in another chat.
        /// </summary>
        public string DisplayedTaskInstructionHeading
        {
            get
            {
                if (CanChangeSessionSetup)
                    return DefaultTaskTemplate?.Heading ?? "No task instructions";

                var locked = ActiveSession?.TaskInstructionHeading;
                if (!string.IsNullOrEmpty(locked))
                    return locked!;

                return "No task instructions";
            }
        }

        public bool HasDisplayedTaskInstruction =>
            DisplayedTaskInstructionHeading != "No task instructions";

        /// <summary>
        /// The project name to display in the composer chip. Counterpart to
        /// <see cref="DisplayedTaskInstructionHeading"/>: editable while the
        /// session can still be configured, then locked to the session.
        ///
        /// The middle fallback matters. A session's <c>group_name</c> is
        /// assigned by the backend only after the first final answer, so
        /// between "user sends the first message" and "classification lands"
        /// <see cref="AgentSessionInfo.GroupName"/> is still empty. Reading it
        /// alone would flash "No project" over a chat the user had explicitly
        /// filed, so we fall back to the group they picked on the way in.
        /// </summary>
        public string DisplayedProjectGroupName
        {
            get
            {
                if (CanChangeSessionSetup)
                    return SelectedGroup?.GroupName ?? "No project";

                var locked = ActiveSession?.GroupName;
                if (!string.IsNullOrEmpty(locked))
                    return locked!;

                return string.IsNullOrEmpty(SelectedGroup?.GroupName)
                    ? "No project"
                    : SelectedGroup!.GroupName;
            }
        }


        /// <summary>One-shot signal consumed by the sidebar: when set, the
        /// sidebar expands whichever group currently contains this session
        /// id so the user can see the freshly-classified chat right after
        /// the backend assigns its <c>group_name</c> (post final answer).
        /// Cleared by the view-model once it has acted on it. Mirrors
        /// macOS <c>pendingExpandSessionId</c>.</summary>
        public string? PendingExpandSessionId { get; private set; }

        public void ClearPendingExpand()
        {
            if (PendingExpandSessionId == null) return;
            PendingExpandSessionId = null;
            // No NotifyStateChanged — the caller is reacting to the very
            // state-change event that surfaced the signal.
        }

        public string? LastErrorMessage
        {
            get => _lastErrorMessage;
            private set
            {
                if (_lastErrorMessage == value) return;
                _lastErrorMessage = value;
                NotifyStateChanged();
            }
        }

        public string InputText
        {
            get => _inputText;
            set
            {
                if (_inputText == value) return;
                _inputText = value;
                // Hot path: input edits fire on every keystroke. Don't run the
                // full StateChanged -> ProjectFromModel pipeline (which rebuilds
                // the entire transcript). Use a dedicated lightweight event
                // so the view model can just sync the InputText binding.
                InputTextChanged?.Invoke(this, EventArgs.Empty);
            }
        }

        /// <summary>Raised when only <see cref="InputText"/> changes. Decoupled
        /// from <see cref="StateChanged"/> so per-keystroke edits don't force
        /// view models to re-project the entire chat transcript (which was
        /// the root cause of typing / scroll lag in long conversations).</summary>
        public event EventHandler? InputTextChanged;

        public TaskTemplateDto? DefaultTaskTemplate { get; private set; }
        public List<TaskTemplateDto> AvailableTaskTemplates { get; private set; } = new();
        public bool IsUpdatingDefaultTaskTemplate { get; private set; }
        public int TrimmedOlderMessageCount { get; private set; }

        public AgentSessionInfo? ActiveSession =>
            ActiveSessionId == null ? null : Sessions.FirstOrDefault(s => s.Id == ActiveSessionId);

        public List<AgentSessionInfo> FilteredSessions
        {
            get
            {
                string query = SessionSearchQuery.Trim();
                if (query.Length == 0) return Sessions;

                var tokens = NormalizeSearchText(query)
                    .Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                if (tokens.Length == 0) return Sessions;

                return Sessions
                    .Where(session =>
                    {
                        string haystack = NormalizeSearchText(session.Title ?? "");
                        return tokens.All(haystack.Contains);
                    })
                    .ToList();
            }
        }

        public bool IsSessionSearchActive => SessionSearchQuery.Trim().Length > 0;

        public void BindToCurrentThread()
        {
            _syncContext = SynchronizationContext.Current;
        }

        public void ClearSessionSearch()
        {
            SessionSearchQuery = "";
        }

        public void RefreshSessions(Action? completion = null)
        {
            _ = RefreshSessionsAsync(completion);
        }

        /// <summary>Reload the list of distinct project groups in the
        /// background. Safe to call repeatedly — failures are swallowed
        /// and the existing list is preserved.</summary>
        public void FetchGroups()
        {
            _ = RefreshGroupsAsync();
        }

        public void StartNewChat()
        {
            string draft = _draftBeforeHotkey ?? "";
            _draftBeforeHotkey = null;
            OpenNewChat(draft);
        }

        public void PrepareHotkeyDraft(string text)
        {
            if (ActiveSessionId is null && InputText == text) return;
            if (ActiveSessionId is null && !string.IsNullOrWhiteSpace(InputText))
                _draftBeforeHotkey ??= InputText;

            OpenNewChat(text);
        }

        private void OpenNewChat(string draft)
        {
            savePublishedToActiveState();

            ActiveSessionId = null;
            ActiveSessionTitle = "New Chat";
            LastErrorMessage = null;
            IsLoadingSessionHistory = false;

            var fresh = new ChatSessionState();
            _states[PendingNewChatKey] = fresh;
            loadState(fresh);
            InputText = draft;

            DefaultTaskTemplate = null;
            FetchDefaultTaskTemplate();
            NotifyStateChanged();
        }

        public void OpenSession(AgentSessionInfo session)
        {
            savePublishedToActiveState();

            ActiveSessionId = session.Id;
            ActiveSessionTitle = string.IsNullOrWhiteSpace(session.Title) ? "Untitled Chat" : session.Title;
            LastErrorMessage = null;
            var state = sessionState(session.Id);
            IsLoadingSessionHistory = !state.IsRunning;
            loadState(state);
            InputText = state.Draft;

            DefaultTaskTemplate = null;
            FetchDefaultTaskTemplate();
            NotifyStateChanged();

            if (!state.IsRunning)
                _ = LoadSessionHistoryAsync(session.Id);
        }

        public void RenameSession(AgentSessionInfo session, string proposedTitle)
        {
            string title = proposedTitle.Trim();
            if (title.Length is < 1 or > 255) { LastErrorMessage = "Chat titles must be between 1 and 255 characters."; NotifyStateChanged(); return; }
            _ = UpdateSessionMetadataAsync(session, title, null);
        }

        public void SetSessionPinned(AgentSessionInfo session, bool isPinned) =>
            _ = UpdateSessionMetadataAsync(session, null, isPinned);

        private readonly HashSet<(string Session, string Field)> _pendingMetadata = new();

        private async Task UpdateSessionMetadataAsync(AgentSessionInfo session, string? title, bool? isPinned)
        {
            var key = (session.Id, title is not null ? "title" : "pin");
            if (!_pendingMetadata.Add(key)) return;
            string oldTitle = session.Title; bool oldPinned = session.IsPinned;
            if (title != null) session.Title = title;
            if (isPinned.HasValue) session.IsPinned = isPinned.Value;
            Sessions = Sessions.OrderByDescending(x => x.IsPinned).ThenByDescending(x => x.LastActiveAt).ToList();
            if (ActiveSessionId == session.Id && title != null) ActiveSessionTitle = title;
            NotifyStateChanged();
            AgentSessionInfo? updated;
            try { updated = await AgentSessionService.UpdateSessionAsync(session.Id, title, isPinned); }
            catch { updated = null; }
            RunOnUi(() =>
            {
                _pendingMetadata.Remove(key);
                session = Sessions.FirstOrDefault(item => item.Id == session.Id) ?? session;
                if (updated is null)
                {
                    if (title is not null)
                    {
                        session.Title = oldTitle;
                        if (ActiveSessionId == session.Id) ActiveSessionTitle = oldTitle;
                    }
                    if (isPinned.HasValue) session.IsPinned = oldPinned;
                    LastErrorMessage = "Chat details could not be saved.";
                }
                else
                {
                    if (title is not null) session.Title = updated.Title;
                    if (isPinned.HasValue) session.IsPinned = updated.IsPinned;
                    if (ActiveSessionId == session.Id) ActiveSessionTitle = session.Title;
                }
                Sessions = Sessions.OrderByDescending(x => x.IsPinned).ThenByDescending(x => x.LastActiveAt).ToList();
                NotifyStateChanged();
            });
        }

        public void DeleteSession(AgentSessionInfo session)
        {
            if (_states.TryGetValue(session.Id, out var state))
                state.RunHandle?.Cancel();

            _ = DeleteSessionAsync(session);
        }

        private readonly HashSet<ChatSessionState> _resolvingSessionInstructions = new();

        public async Task SendCurrentInputAsync()
        {
            if (_resolvingSessionInstructions.Contains(sessionState(activeStateKey))) return;
            string text = InputText.Trim();
            if (text.Length == 0) return;

            if (OmniSessionCommand.TryParse(text, out var request))
            {
                if (request.Length == 0)
                {
                    LastErrorMessage = "Enter a request after /OmniSession.";
                    return;
                }
                if (ActiveSessionId is not null || sessionState(activeStateKey).IsRunning)
                {
                    LastErrorMessage = "Open a new chat to start an /OmniSession.";
                    return;
                }

                var group = _selectedGroup;
                var originatingState = sessionState(activeStateKey);
                if (!_resolvingSessionInstructions.Add(originatingState)) return;
                try
                {
                    if (!await EnsureSubscriptionReadyAsync())
                    {
                        LastErrorMessage = "Sign in before starting an /OmniSession.";
                        return;
                    }
                    var templates = await _apiClient.FetchTaskTemplatesAsync();
                    if (!ReferenceEquals(originatingState, sessionState(activeStateKey)) || ActiveSessionId is not null || !ReferenceEquals(group, _selectedGroup) || InputText.Trim() != text)
                        return;
                    DefaultTaskTemplate = templates.FirstOrDefault(t => t.IsDefault && !string.IsNullOrWhiteSpace(t.Instructions))
                        ?? Program.PromptForDefaultTaskInstructions();
                    if (!ReferenceEquals(originatingState, sessionState(activeStateKey)) || DefaultTaskTemplate is null || ActiveSessionId is not null ||
                        !ReferenceEquals(group, _selectedGroup) || InputText.Trim() != text) return;
                    text = request;
                }
                catch (Exception)
                {
                    LastErrorMessage = "Couldn't load or save default task instructions. Check the daemon connection and try again.";
                    return;
                }
                finally { _resolvingSessionInstructions.Remove(originatingState); }
            }

            var currentState = sessionState(activeStateKey);
            InputText = "";
            LastErrorMessage = null;

            if (currentState.IsRunning)
            {
                SendSteeringInput(text, currentState);
                return;
            }

            string sessionId = ActiveSessionId ?? Guid.NewGuid().ToString();
            ChatSessionState sessionSt;
            if (ActiveSessionId == null)
            {
                sessionSt = currentState;
                _states[sessionId] = sessionSt;
                _states.Remove(PendingNewChatKey);
            }
            else
            {
                sessionSt = currentState;
            }

            var assistantMessage = ChatMessage.Assistant();
            Guid turnRoot = assistantMessage.Id;
            sessionSt.Messages.Add(ChatMessage.User(text));
            sessionSt.Messages.Add(assistantMessage);
            enforceMessageCap(sessionSt);
            sessionSt.Steering.BeginTurn(turnRoot);
            sessionSt.LiveDiff = null;
            sessionSt.IsRunning = true;

            Messages = new List<ChatMessage>(sessionSt.Messages);
            TrimmedOlderMessageCount = sessionSt.TrimmedOlderMessageCount;
            IsRunning = true;

            if (ActiveSessionId == null)
            {
                string title = text.Length > 60 ? text[..60] : text;
                // Stamp the placeholder with the task-instruction heading we
                // just locked in. The next RefreshSessions() will replace this
                // row with the server-authoritative record; until then the
                // composer chip reads the right value straight from the
                // placeholder rather than falling through to "No instruction"
                // on the very first turn.
                var placeholder = new AgentSessionInfo
                {
                    Id = sessionId,
                    Title = string.IsNullOrWhiteSpace(title) ? "New Chat" : title,
                    Platform = "windows",
                    Turns = 0,
                    RemainingContextTokens = 0,
                    GroupName = _selectedGroup?.GroupName,
                    GroupDescription = _selectedGroup?.GroupDescription,
                    TaskInstructionId = DefaultTaskTemplate?.Id,
                    TaskInstructionHeading = DefaultTaskTemplate?.Heading,
                    LastActiveAt = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture),
                };

                Sessions.RemoveAll(s => s.Id == sessionId);
                Sessions.Insert(0, placeholder);
                ActiveSessionId = sessionId;
                ActiveSessionTitle = placeholder.Title;
            }

            var handle = ChatSessionRunner.Shared.Run(
                sessionId,
                text,
                _selectedGroup?.GroupName,
                // Every callback is ignored once this turn is no longer the
                // session's current one (Stop, then a new send): a late frame
                // or completion from the old run must not touch the new turn.
                block => RunOnUi(() =>
                {
                    if (sessionSt.Steering.IsTurn(turnRoot))
                        appendBlock(block, sessionSt);
                }),
                live => RunOnUi(() =>
                {
                    if (sessionSt.Steering.IsTurn(turnRoot))
                        appendBlock(new ChatBlock(ChatBlockKind.LiveDiff, "", liveDiff: live), sessionSt);
                }),
                ack => RunOnUi(() =>
                {
                    if (sessionSt.Steering.IsTurn(turnRoot))
                        handleSteeringAck(ack, sessionSt);
                }),
                finalText => RunOnUi(() =>
                {
                    if (!sessionSt.Steering.IsTurn(turnRoot))
                        return;
                    appendBlock(new ChatBlock(ChatBlockKind.FinalAnswer, finalText), sessionSt);
                    endTurnSteering(sessionSt, turnRoot,
                        "The task finished before this update was applied. Send it again as a follow-up.");
                    sessionSt.IsRunning = false;
                    sessionSt.RunHandle = null;
                    if (ReferenceEquals(_states.GetValueOrDefault(activeStateKey), sessionSt))
                        IsRunning = false;
                    NotifyStateChanged();
                    // After the backend has persisted the turn (and possibly
                    // assigned / updated this session's group_name) refresh
                    // the sidebar list, then ask the view-model to expand
                    // whichever group the active session now lives in so
                    // the user sees the newly-classified chat without
                    // manually opening folders. Mirrors macOS.
                    string completedSessionId = sessionId;
                    RefreshSessions(() =>
                    {
                        PendingExpandSessionId = completedSessionId;
                        NotifyStateChanged();
                    });
                }),
                error => RunOnUi(() =>
                {
                    if (!sessionSt.Steering.IsTurn(turnRoot))
                        return;
                    appendBlock(new ChatBlock(ChatBlockKind.FinalAnswer, $"**Error:** {error.Message}"), sessionSt);
                    endTurnSteering(sessionSt, turnRoot, "The task ended before this update was applied.");
                    sessionSt.IsRunning = false;
                    sessionSt.RunHandle = null;
                    if (ReferenceEquals(_states.GetValueOrDefault(activeStateKey), sessionSt))
                        IsRunning = false;
                    LastErrorMessage = error.Message;
                    NotifyStateChanged();
                }));

            sessionSt.RunHandle = handle;
            NotifyStateChanged();
        }

        private void SendSteeringInput(string text, ChatSessionState sessionSt)
        {
            if (ActiveSessionId is not { Length: > 0 } sessionId || sessionSt.RunHandle is not { } handle)
            {
                LastErrorMessage = "The current task is no longer connected.";
                InputText = text;
                return;
            }

            int anchorIndex = sessionSt.Steering.InsertionAnchor is Guid anchor
                ? sessionSt.Messages.FindIndex(m => m.Id == anchor)
                : -1;
            if (anchorIndex < 0)
            {
                LastErrorMessage = "The current task has no active response to steer.";
                InputText = text;
                return;
            }

            // Keep earlier failed updates above the new one (chronological).
            while (anchorIndex + 1 < sessionSt.Messages.Count
                && sessionSt.Messages[anchorIndex + 1] is { IsSteering: true, SteeringFailureReason: not null })
                anchorIndex++;

            // Optimistic bubble only. Output keeps streaming into the current
            // assistant bubble until the server reports the update applied
            // (handleSteeringAck); a successful transport send is not that.
            string steeringId = ChatSessionRunner.NewSteeringId();
            var steeringMessage = ChatMessage.User(text, isSteering: true);
            sessionSt.Messages.Insert(anchorIndex + 1, steeringMessage);
            sessionSt.Steering.Add(steeringId, steeringMessage.Id, text);
            publishSteering(sessionSt);

            _ = SendSteeringInputAsync(sessionId, steeringId, text, handle, sessionSt);
        }

        /// <summary>How long a sent update may go without even a <c>received</c>
        /// acknowledgement before it is reported as not delivered (macOS: 12 s).</summary>
        private static readonly TimeSpan SteeringAckTimeout = TimeSpan.FromSeconds(12);

        private async Task SendSteeringInputAsync(
            string sessionId,
            string steeringId,
            string text,
            ChatSessionRunHandle handle,
            ChatSessionState sessionSt)
        {
            try
            {
                await ChatSessionRunner.Shared.SendSteeringMessageAsync(sessionId, steeringId, text, handle);
            }
            catch (Exception ex)
            {
                RunOnUi(() =>
                {
                    if (sessionSt.Steering.Fail(steeringId) is { } failed)
                        rejectSteering(sessionSt, failed, $"Couldn't steer the current task: {ex.Message}");
                });
                return;
            }

            // Only time during which the run can actually read frames counts:
            // while a shell command runs, an acknowledgement the server already
            // sent sits unread in the socket.
            try { await SteeringAckDeadline.WaitAsync(handle.Receive, SteeringAckTimeout, d => Task.Delay(d)); }
            catch { return; }

            RunOnUi(() =>
            {
                // Not failed: the entry stays routable, so a late received/
                // applied/rejected still resolves this bubble. The text is not
                // pushed back into the composer, since a retry could apply twice.
                if (sessionSt.Steering.MarkUnconfirmedIfUnacknowledged(steeringId) is not { } unconfirmed)
                    return;
                SteeringBubbleTransition.MarkUnconfirmed(findMessage(sessionSt, unconfirmed.UserMessageId));
                LastErrorMessage = SteeringBubbleTransition.BannerAfterUnconfirmed(
                    LastErrorMessage, isActiveSession(sessionSt));
                publishSteering(sessionSt);
            });
        }

        private static ChatMessage? findMessage(ChatSessionState sessionSt, Guid id) =>
            sessionSt.Messages.Find(m => m.Id == id);

        private bool isActiveSession(ChatSessionState sessionSt) =>
            ReferenceEquals(_states.GetValueOrDefault(activeStateKey), sessionSt);

        /// <summary>Call after the ledger resolved an acknowledgement: clears
        /// the "not confirmed" banner once no send is still unconfirmed.</summary>
        private void clearResolvedUnconfirmedBanner(ChatSessionState sessionSt) =>
            LastErrorMessage = SteeringBubbleTransition.BannerAfterAck(
                LastErrorMessage, isActiveSession(sessionSt), sessionSt.Steering.Pending);

        /// <summary>Routes one server acknowledgement to its pending send by
        /// id. Unknown, stale or duplicate ids change nothing.</summary>
        private void handleSteeringAck(SteeringAck ack, ChatSessionState sessionSt)
        {
            var outcome = sessionSt.Steering.Handle(ack);
            switch (outcome.Kind)
            {
                case SteeringOutcomeKind.Received when outcome.Entry is { } queued:
                    SteeringBubbleTransition.ApplyAck(findMessage(sessionSt, queued.UserMessageId), outcome.Kind);
                    clearResolvedUnconfirmedBanner(sessionSt);
                    publishSteering(sessionSt);
                    break;

                case SteeringOutcomeKind.CreateContinuation when outcome.Entry is { } applied:
                    {
                        SteeringBubbleTransition.ApplyAck(findMessage(sessionSt, applied.UserMessageId), outcome.Kind);
                        int userIndex = sessionSt.Messages.FindIndex(m => m.Id == applied.UserMessageId);
                        var continuation = ChatMessage.Assistant();
                        sessionSt.Messages.Insert(
                            userIndex >= 0 ? userIndex + 1 : sessionSt.Messages.Count,
                            continuation);
                        sessionSt.Steering.AttachContinuation(applied, continuation.Id);
                        clearResolvedUnconfirmedBanner(sessionSt);
                        publishSteering(sessionSt);
                        break;
                    }

                case SteeringOutcomeKind.Rejected when outcome.Entry is { } rejected:
                    rejectSteering(sessionSt, rejected, outcome.Reason);
                    break;
            }
        }

        private void rejectSteering(ChatSessionState sessionSt, PendingSteering entry, string reason) =>
            rejectSteering(sessionSt, new[] { entry }, reason);

        /// <summary>Reports sends that were not applied (same as macOS
        /// <c>failSteering</c>): each bubble is kept and marked failed with the
        /// reason, so its text is never lost and never looks applied. An
        /// unapplied send has no continuation, so no streamed block is touched.
        /// The text is restored for retry only into an empty composer of the
        /// session on screen (<see cref="SteeringFailureResolver"/>).</summary>
        private void rejectSteering(ChatSessionState sessionSt, IReadOnlyList<PendingSteering> entries, string reason)
        {
            if (entries.Count == 0)
                return;

            bool isActive = isActiveSession(sessionSt);
            var plan = SteeringFailureResolver.Resolve(
                sessionSt.Messages,
                m => m.Id,
                SteeringBubbleTransition.MarkFailed,
                failed => ChatMessage.User(failed.Text, isSteering: true),
                entries,
                reason,
                isActive,
                InputText);

            if (plan.ComposerText is { } restored)
                InputText = restored;
            if (plan.ShowReason)
                LastErrorMessage = reason;

            publishSteering(sessionSt);
        }

        private void endTurnSteering(ChatSessionState sessionSt, Guid turnRoot, string reason)
        {
            if (!sessionSt.Steering.IsTurn(turnRoot))
                return;

            rejectSteering(sessionSt, sessionSt.Steering.EndTurn(), reason);
        }

        private void publishSteering(ChatSessionState sessionSt)
        {
            if (!ReferenceEquals(_states.GetValueOrDefault(activeStateKey), sessionSt))
                return;

            Messages = new List<ChatMessage>(sessionSt.Messages);
            TrimmedOlderMessageCount = sessionSt.TrimmedOlderMessageCount;
            NotifyStateChanged();
        }

        public bool RecallLastUserMessage()
        {
            if (InputText.Length > 0)
                return false;

            var last = Messages.LastOrDefault(m => m.Role == ChatMessageRole.User);
            if (last == null || string.IsNullOrWhiteSpace(last.Text))
                return false;

            InputText = last.Text;
            return true;
        }

        public void DismissError()
        {
            LastErrorMessage = null;
        }

        public void CancelCurrentTurn()
        {
            if (!_states.TryGetValue(activeStateKey, out var state))
                return;

            state.RunHandle?.Cancel();
            rejectSteering(state, state.Steering.EndTurn(), "The task was stopped before this update was applied.");
            state.IsRunning = false;
            state.RunHandle = null;
            IsRunning = false;
            NotifyStateChanged();
        }

        public void FetchDefaultTaskTemplate()
        {
            _ = FetchDefaultTaskTemplateAsync();
        }

        public void SetDefaultTaskTemplate(string? id)
        {
            if (IsUpdatingDefaultTaskTemplate)
                return;
            if (id == DefaultTaskTemplate?.Id)
                return;

            _ = SetDefaultTaskTemplateAsync(id);
        }

        private string activeStateKey => ActiveSessionId ?? PendingNewChatKey;

        /// <summary>The assistant bubble of the on-screen session that live
        /// output currently appends to (the ledger target, which is not
        /// necessarily the last message: steering bubbles can follow it).</summary>
        public Guid? StreamingMessageId =>
            IsRunning && _states.GetValueOrDefault(activeStateKey) is { } state
                ? state.Steering.StreamingTarget
                : null;

        private ChatSessionState sessionState(string key)
        {
            if (_states.TryGetValue(key, out var existing))
                return existing;

            var state = new ChatSessionState();
            _states[key] = state;
            return state;
        }

        private void savePublishedToActiveState()
        {
            var state = sessionState(activeStateKey);
            state.Messages = new List<ChatMessage>(Messages);
            state.TrimmedOlderMessageCount = TrimmedOlderMessageCount;
            state.Draft = InputText;
        }

        private void loadState(ChatSessionState state)
        {
            Messages = new List<ChatMessage>(state.Messages);
            TrimmedOlderMessageCount = state.TrimmedOlderMessageCount;
            IsRunning = state.IsRunning;
            HasMoreHistory = state.HasMoreBefore;
            IsLoadingOlderHistory = state.IsLoadingOlder;
            OlderHistoryError = state.OlderHistoryError;
        }

        private static void enforceMessageCap(ChatSessionState state)
        {
            // Keep fetched history aligned with its server cursor.
            if (state.OldestCursor is not null) return;
            int overflow = state.Messages.Count - MaxVisibleMessages;
            if (overflow <= 0)
                return;

            state.Messages.RemoveRange(0, overflow);
            state.TrimmedOlderMessageCount += overflow;
        }

        private async Task RefreshSessionsAsync(Action? completion)
        {
            try
            {
                var sessions = await AgentSessionService.FetchSessionsAsync();
                RunOnUi(() =>
                {
                    Sessions = sessions;
                    NotifyStateChanged();
                    completion?.Invoke();
                });
            }
            catch (Exception ex)
            {
                RunOnUi(() =>
                {
                    LastErrorMessage = ex.Message;
                    completion?.Invoke();
                });
            }

            // Refresh groups alongside sessions so the sidebar pills stay in
            // step (new project group can appear after the first turn that
            // gets classified). Best-effort — fetch failures leave the list
            // intact.
            _ = RefreshGroupsAsync();
        }

        private async Task RefreshGroupsAsync()
        {
            try
            {
                var groups = await AgentSessionService.FetchGroupsAsync();
                if (groups is null) return;
                RunOnUi(() =>
                {
                    AvailableGroups = groups;

                    // If the user's chosen project disappeared from the
                    // server (no longer reported by /api/agent/groups) clear
                    // it so the composer doesn't keep claiming a project
                    // that no longer exists.
                    if (_selectedGroup is { GroupName: { Length: > 0 } current } &&
                        !groups.Exists(g => g.GroupName == current))
                    {
                        _selectedGroup = null;
                    }

                    NotifyStateChanged();
                });
            }
            catch
            {
                // Swallow — the existing group list is still valid.
            }
        }

        private async Task LoadSessionHistoryAsync(string sessionId)
        {
            if (!await EnsureSubscriptionReadyAsync())
            {
                RunOnUi(() =>
                {
                    if (ActiveSessionId != sessionId) return;
                    IsLoadingSessionHistory = false;
                    LastErrorMessage = "Sign in to load this chat history.";
                    NotifyStateChanged();
                });
                return;
            }

            try
            {
                var page = await _apiClient.FetchSessionMessagesAsync(sessionId);
                var visible = HydrateTranscript(page.Messages);

                RunOnUi(() =>
                {
                    if (ActiveSessionId != sessionId) return;

                    var state = sessionState(sessionId);
                    state.HistoryGeneration++;
                    state.Messages = visible;
                    state.TrimmedOlderMessageCount = 0;
                    state.HasMoreBefore = page.HasMoreBefore;
                    state.OldestCursor = page.StartCursor;
                    state.OlderHistoryError = null;

                    Messages = new List<ChatMessage>(visible);
                    TrimmedOlderMessageCount = 0;
                    HasMoreHistory = page.HasMoreBefore;
                    OlderHistoryError = null;
                    IsLoadingSessionHistory = false;
                    NotifyStateChanged();
                });
            }
            catch (Exception ex)
            {
                RunOnUi(() =>
                {
                    if (ActiveSessionId != sessionId) return;
                    IsLoadingSessionHistory = false;
                    LastErrorMessage = "Couldn't load this chat history.";
                    if (!string.IsNullOrWhiteSpace(ex.Message))
                        LastErrorMessage = ex.Message;
                    NotifyStateChanged();
                });
            }
        }

        private async Task DeleteSessionAsync(AgentSessionInfo session)
        {
            if (!await EnsureSubscriptionReadyAsync())
                return;

            var token = SubscriptionManager.Instance.JwtToken;
            if (string.IsNullOrWhiteSpace(token))
                return;

            try
            {
                using var req = new HttpRequestMessage(
                    HttpMethod.Delete,
                    ApiClient.BaseUrl.TrimEnd('/') + $"/api/agent/sessions/{session.Id}");
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

                using var resp = await Http.SendAsync(req);
                if (!resp.IsSuccessStatusCode)
                    return;

                RunOnUi(() =>
                {
                    _states.Remove(session.Id);
                    Sessions.RemoveAll(s => s.Id == session.Id);
                    if (ActiveSessionId == session.Id)
                        StartNewChat();
                    else
                        NotifyStateChanged();
                });
            }
            catch
            {
            }
        }

        private async Task FetchDefaultTaskTemplateAsync()
        {
            if (!await EnsureSubscriptionReadyAsync())
            {
                RunOnUi(() =>
                {
                    DefaultTaskTemplate = null;
                    AvailableTaskTemplates = new List<TaskTemplateDto>();
                    NotifyStateChanged();
                });
                return;
            }

            try
            {
                var templates = await _apiClient.FetchTaskTemplatesAsync();
                RunOnUi(() =>
                {
                    AvailableTaskTemplates = templates;
                    DefaultTaskTemplate = templates.FirstOrDefault(t => t.IsDefault);
                    NotifyStateChanged();
                });
            }
            catch
            {
                RunOnUi(() =>
                {
                    AvailableTaskTemplates = new List<TaskTemplateDto>();
                    DefaultTaskTemplate = null;
                    NotifyStateChanged();
                });
            }
        }

        private async Task SetDefaultTaskTemplateAsync(string? id)
        {
            var previousDefault = DefaultTaskTemplate;
            var previousTemplates = AvailableTaskTemplates;

            RunOnUi(() =>
            {
                if (id != null && AvailableTaskTemplates.FirstOrDefault(t => t.Id == id) is { } target)
                {
                    AvailableTaskTemplates = AvailableTaskTemplates
                        .Select(t => new TaskTemplateDto
                        {
                            Id = t.Id,
                            Heading = t.Heading,
                            Instructions = t.Instructions,
                            IsDefault = t.Id == id
                        })
                        .ToList();
                    DefaultTaskTemplate = new TaskTemplateDto
                    {
                        Id = target.Id,
                        Heading = target.Heading,
                        Instructions = target.Instructions,
                        IsDefault = true
                    };
                }
                else
                {
                    AvailableTaskTemplates = AvailableTaskTemplates
                        .Select(t => new TaskTemplateDto
                        {
                            Id = t.Id,
                            Heading = t.Heading,
                            Instructions = t.Instructions,
                            IsDefault = false
                        })
                        .ToList();
                    DefaultTaskTemplate = null;
                }

                IsUpdatingDefaultTaskTemplate = true;
                NotifyStateChanged();
            });

            try
            {
                if (id != null)
                {
                    var updated = await _apiClient.SetDefaultTaskTemplateAsync(id);
                    RunOnUi(() =>
                    {
                        AvailableTaskTemplates = AvailableTaskTemplates
                            .Select(t => new TaskTemplateDto
                            {
                                Id = t.Id,
                                Heading = t.Heading,
                                Instructions = t.Instructions,
                                IsDefault = t.Id == updated.Id
                            })
                            .ToList();
                        DefaultTaskTemplate = updated;
                        IsUpdatingDefaultTaskTemplate = false;
                        NotifyStateChanged();
                    });
                }
                else
                {
                    await _apiClient.ClearDefaultTaskTemplateAsync();
                    RunOnUi(() =>
                    {
                        AvailableTaskTemplates = AvailableTaskTemplates
                            .Select(t => new TaskTemplateDto
                            {
                                Id = t.Id,
                                Heading = t.Heading,
                                Instructions = t.Instructions,
                                IsDefault = false
                            })
                            .ToList();
                        DefaultTaskTemplate = null;
                        IsUpdatingDefaultTaskTemplate = false;
                        NotifyStateChanged();
                    });
                }
            }
            catch (Exception ex)
            {
                RunOnUi(() =>
                {
                    AvailableTaskTemplates = previousTemplates;
                    DefaultTaskTemplate = previousDefault;
                    IsUpdatingDefaultTaskTemplate = false;
                    LastErrorMessage = id == null
                        ? $"Failed to clear task instruction: {ex.Message}"
                        : $"Failed to change task instruction: {ex.Message}";
                    NotifyStateChanged();
                });
            }
        }

        private void appendBlock(ChatBlock block, ChatSessionState state)
        {
            if (state.Steering.StreamingTarget is not Guid target)
                return;

            int targetIndex = state.Messages.FindIndex(m => m.Id == target);
            if (targetIndex < 0)
                return;

            var message = state.Messages[targetIndex];
            if (message.Role != ChatMessageRole.Assistant)
                return;

            if (block.LiveDiff is { } live)
            {
                if (state.LiveDiff is { } current && current.TurnId == live.TurnId && current.Revision >= live.Revision) return;
                state.LiveDiff = live;
                foreach (var turnMessage in state.Messages)
                    turnMessage.Blocks.RemoveAll(item => item.LiveDiff?.TurnId == live.TurnId);
            }
            if (block.SessionDiff is { HasIncompleteCoverage: false })
            {
                state.LiveDiff = null;
                message.Blocks.RemoveAll(item => item.Kind == ChatBlockKind.LiveDiff);
            }
            message.Blocks.Add(block);

            if (ReferenceEquals(_states.GetValueOrDefault(activeStateKey), state))
            {
                Messages = new List<ChatMessage>(state.Messages);
                NotifyStateChanged();
            }
        }

        public async Task LoadOlderMessagesAsync()
        {
            if (ActiveSessionId is not { Length: > 0 } sessionId) return;
            var state = sessionState(sessionId);
            if (!state.HasMoreBefore || state.IsLoadingOlder || string.IsNullOrWhiteSpace(state.OldestCursor)) return;
            int generation = state.HistoryGeneration;
            string cursor = state.OldestCursor;
            state.IsLoadingOlder = true;
            state.OlderHistoryError = null;
            IsLoadingOlderHistory = true;
            OlderHistoryError = null;
            NotifyStateChanged();
            try
            {
                var page = await _apiClient.FetchSessionMessagesAsync(sessionId, cursor);
                var older = HydrateTranscript(page.Messages);
                RunOnUi(() =>
                {
                    state.IsLoadingOlder = false;
                    if (state.HistoryGeneration != generation)
                    {
                        if (ActiveSessionId == sessionId) { IsLoadingOlderHistory = false; NotifyStateChanged(); }
                        return;
                    }
                    var known = new HashSet<string>(state.Messages.Select(m => m.PersistedId).OfType<string>(), StringComparer.Ordinal);
                    older = older.Where(m => m.PersistedId is null || known.Add(m.PersistedId)).ToList();
                    state.Messages.InsertRange(0, older);
                    state.HasMoreBefore = page.HasMoreBefore;
                    state.OldestCursor = page.StartCursor;
                    state.OlderHistoryError = null;
                    if (ActiveSessionId != sessionId) return;
                    Messages = new List<ChatMessage>(state.Messages);
                    HasMoreHistory = state.HasMoreBefore;
                    IsLoadingOlderHistory = false;
                    OlderHistoryError = null;
                    NotifyStateChanged();
                });
            }
            catch
            {
                RunOnUi(() =>
                {
                    state.IsLoadingOlder = false;
                    state.OlderHistoryError = "Older messages could not be loaded.";
                    if (ActiveSessionId != sessionId) return;
                    IsLoadingOlderHistory = false;
                    OlderHistoryError = state.OlderHistoryError;
                    NotifyStateChanged();
                });
            }
        }

        private static List<ChatMessage> HydrateTranscript(List<SessionHistoryEntryDto> entries)
        {
            if (entries.Any(e => e.Blocks is { Count: > 0 }))
            {
                return entries
                    .Select(entry =>
                    {
                        if (entry.Role.Equals("user", StringComparison.OrdinalIgnoreCase))
                            return ChatMessage.User(entry.Text).WithPersistedId(entry.Id);

                        if (!entry.Role.Equals("assistant", StringComparison.OrdinalIgnoreCase))
                            return null;

                        var message = ChatMessage.Assistant();
                        foreach (var block in entry.Blocks ?? new List<SessionHistoryBlockDto>())
                        {
                            if (BlockKindFromString(block.Kind) is not { } kind) continue;

                            // Strip stray <final_answer>…</final_answer> wrappers that
                            // the API sometimes embeds inside hydrated block text.
                            // For FinalAnswer blocks, extract the inner text; for
                            // everything else, scrub any control tags so the chat
                            // doesn't render literal XML.
                            string text = block.Text ?? string.Empty;
                            text = kind == ChatBlockKind.FinalAnswer
                                ? (AgentRunner.ExtractFinalAnswer(text) ?? AgentRunner.CleanDisplayText(text))
                                : AgentRunner.CleanDisplayText(text);

                            if (block.SessionDiff is { IsViewable: true } diff)
                                message.Blocks.Add(new ChatBlock(ChatBlockKind.SessionDiff, "", diff));
                            if (string.IsNullOrWhiteSpace(text)) continue;
                            message.Blocks.Add(new ChatBlock(kind, text));
                        }

                        return message.Blocks.Count == 0 ? null : message.WithPersistedId(entry.Id);
                    })
                    .Where(m => m != null)
                    .Cast<ChatMessage>()
                    .ToList();
            }

            var result = new List<ChatMessage>();
            var pendingAssistantTexts = new List<string>();

            void FlushAssistant()
            {
                string? text = pendingAssistantTexts
                    .AsEnumerable()
                    .Reverse()
                    .Select(HistoryAssistantDisplayText)
                    .FirstOrDefault(t => !string.IsNullOrWhiteSpace(t));

                pendingAssistantTexts.Clear();
                if (string.IsNullOrWhiteSpace(text))
                    return;

                var message = ChatMessage.Assistant();
                message.Blocks.Add(new ChatBlock(ChatBlockKind.FinalAnswer, text));
                result.Add(message);
            }

            foreach (var entry in entries)
            {
                if (entry.Role.Equals("user", StringComparison.OrdinalIgnoreCase))
                {
                    FlushAssistant();
                    result.Add(ChatMessage.User(entry.Text).WithPersistedId(entry.Id));
                }
                else if (entry.Role.Equals("assistant", StringComparison.OrdinalIgnoreCase))
                {
                    pendingAssistantTexts.Add(entry.Text);
                }
            }

            FlushAssistant();
            return result;
        }

        private static string? HistoryAssistantDisplayText(string raw)
        {
            string cleaned = (AgentRunner.ExtractFinalAnswer(raw) ?? AgentRunner.CleanDisplayText(raw)).Trim();
            if (cleaned.Length == 0) return null;
            if (cleaned == "[shell command]") return null;
            if (cleaned.StartsWith("[terminal ", StringComparison.OrdinalIgnoreCase)) return null;
            return cleaned;
        }

        private static ChatBlockKind? BlockKindFromString(string value) =>
            value switch
            {
                "agentReasoning" => ChatBlockKind.AgentReasoning,
                "shellCommand" => ChatBlockKind.ShellCommand,
                "terminalOutput" => ChatBlockKind.TerminalOutput,
                "webCall" => ChatBlockKind.WebCall,
                "mcpCall" => ChatBlockKind.McpCall,
                "imageRendering" => ChatBlockKind.ImageRendering,
                "finalAnswer" => ChatBlockKind.FinalAnswer,
                "liveDiff" => ChatBlockKind.LiveDiff,
                _ => null
            };

        private static async Task<bool> EnsureSubscriptionReadyAsync()
        {
            if (!string.IsNullOrWhiteSpace(SubscriptionManager.Instance.JwtToken))
                return true;

            return await SubscriptionManager.Instance.ReactivateStoredKeyIfNeededAsync();
        }

        private static string NormalizeSearchText(string text)
        {
            var normalized = text.ToLowerInvariant().Normalize(NormalizationForm.FormD);
            var sb = new StringBuilder(normalized.Length);
            foreach (char c in normalized)
            {
                if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
                    sb.Append(c);
            }

            return sb.ToString().Normalize(NormalizationForm.FormC);
        }

        private void RunOnUi(Action action)
        {
            var context = _syncContext;
            if (context == null || SynchronizationContext.Current == context)
            {
                action();
                return;
            }

            context.Post(_ => action(), null);
        }

        private void NotifyStateChanged()
        {
            StateChanged?.Invoke(this, EventArgs.Empty);
        }
    }
}
