using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OmniKey.Windows.Skills;

namespace OmniKey.Windows.ViewModels
{
    /// <summary>
    /// Single-instance VM for the WPF OmniAgent session page. Replaces
    /// the legacy WinForms <c>AgentThinkingForm</c>.
    ///
    /// Implements <see cref="IAgentSession"/> so <see cref="AgentRunner"/>
    /// can stream agent steps directly into the observable
    /// <see cref="Timeline"/>. Each callback adds one collapsible
    /// <see cref="AgentTimelineRow"/> — the page shows a one-line
    /// summary by default and the full text on expand, mirroring the
    /// ChatPage thinking-timeline pattern instead of dumping every
    /// reasoning + terminal block in full.
    /// </summary>
    internal sealed partial class AgentSessionViewModel : ObservableObject, IAgentSession, ISkillNoticeSink
    {
        public static readonly AgentSessionViewModel Shared = new();

        private readonly ApiClient _api = new();
        private CancellationTokenSource? _runCts;
        private Func<string, TimeSpan, Task<string>>? _deliverResult;
        private long _requestStarted;
        private int _previewVersion;
        private string? _provider;
        public ObservableCollection<AgentModelOptionDto> AvailableModels { get; } = new();
        [ObservableProperty] private string? selectedModelId;
        [ObservableProperty] private string? completedResult;
        [ObservableProperty] private string completionStatus = "";
        public bool HasCompletedResult => !string.IsNullOrEmpty(CompletedResult);
        public bool CanChoose => !IsRunning && !IsLoadingSessions;
        public bool HasPendingRun => !string.IsNullOrWhiteSpace(PendingRequestText);
        public bool CanAcceptRequest => !IsRunning && !HasPendingRun;

        /// <summary>
        /// While true, changes to <see cref="SelectedSessionId"/> do NOT
        /// fire a session-preview reload. Set during internal updates
        /// (constructor seed, post-run dropdown refresh, run kickoff)
        /// so the user's actual run state isn't clobbered by a redundant
        /// history fetch. User-initiated picks from the dropdown leave
        /// this false and therefore reload the preview as expected.
        /// </summary>
        private bool _suppressPreviewLoad;

        /// <summary>
        /// Dropdown sentinel that represents "start a new session". The
        /// empty Id is what <see cref="AgentRunner.RunAgentSessionAsync"/>
        /// treats as "mint a fresh session id".
        /// </summary>
        public static readonly AgentSessionInfo NewSessionSentinel = new()
        {
            Id = "",
            Title = "Start new session",
        };

        public ObservableCollection<AgentSessionInfo> AvailableSessions { get; } = new();
        public ObservableCollection<AgentTimelineRow> Timeline { get; } = new();
        public ObservableCollection<HistoryTurnRow> History { get; } = new();

        [ObservableProperty] private string? selectedSessionId;
        [ObservableProperty] private string statusText = "Idle";
        [ObservableProperty] private bool isRunning;
        [ObservableProperty] private bool isLoadingSessions;
        [ObservableProperty] private string? pendingRequestText;
        [ObservableProperty] private string? lastErrorMessage;

        /// <summary>The user's @omniAgent request that kicked off this run.</summary>
        [ObservableProperty] private string? requestText;

        /// <summary>The agent's final answer, populated on success.</summary>
        [ObservableProperty] private string? finalAnswer;

        [ObservableProperty] private bool justCopiedFinal;

        public bool HasRequest => !string.IsNullOrEmpty(RequestText);
        public bool HasFinalAnswer => !string.IsNullOrEmpty(FinalAnswer);
        public bool HasHistory => History.Count > 0;
        public bool HasError => !string.IsNullOrWhiteSpace(LastErrorMessage);

        public bool HasNoActivity =>
            !HasRequest
            && !HasFinalAnswer
            && Timeline.Count == 0
            && History.Count == 0
            && string.IsNullOrEmpty(PendingRequestText)
            && !HasError;

        /// <summary>
        /// Header pill: "Thinking…" / "Thought for N steps" — same
        /// vocabulary as ChatPage so the two pages feel consistent.
        /// </summary>
        public string ThinkingHeader =>
            IsRunning
                ? "Thinking…"
                : Timeline.Count switch
                {
                    0 => "No steps",
                    1 => "Thought for 1 step",
                    int n => $"Thought for {n} steps",
                };

        public bool HasTimeline => Timeline.Count > 0;

        /// <summary>
        /// True when the dropdown selection matches the stored default.
        /// Drives the "Set as default" / "Default ✓" toggle visuals.
        /// </summary>
        public bool SelectedIsDefault
        {
            get
            {
                var stored = AgentSessionPreferences.ReadDefaultSessionId();
                if (string.IsNullOrEmpty(stored)) return false;
                if (SelectedSessionId == "")
                    return stored == AgentSessionPreferences.NewSessionSentinel;
                return stored == SelectedSessionId;
            }
        }

        internal Func<Task<List<AgentSessionInfo>>> FetchSessions { get; set; } = () => AgentSessionService.FetchSessionsAsync(throwOnError: true);
        internal Func<CancellationToken, Task<AIProviderListResponse>> FetchProvider { get; set; }
        internal Func<string, string, Task<AIProviderMutationResponse>> SaveModel { get; set; }
        internal Func<string, Task<List<SessionHistoryEntryDto>>> FetchHistory { get; set; }
        internal Func<string, IAgentSession, CancellationToken, string?, Task<string>> ExecuteAgent { get; set; } = AgentRunner.RunAgentSessionAsync;

        internal AgentSessionViewModel()
        {
            FetchProvider = ct => _api.FetchAIProvidersAsync(ct);
            SaveModel = (provider, model) => _api.UpdateProviderModelAsync(provider, model);
            FetchHistory = session => _api.FetchCompleteSessionMessagesAsync(session);
            AvailableSessions.Add(NewSessionSentinel);
            // Seed the dropdown to the stored default without triggering a
            // preview fetch — the dropdown is empty at this point so the
            // fetch would be wasted; LoadSessionsAsync will replay once
            // the page opens.
            _suppressPreviewLoad = true;
            try { SelectedSessionId = ResolveStoredDefaultId(); }
            finally { _suppressPreviewLoad = false; }
        }

        // ─── Public surface used by HotkeyForm / page ─────────────────────

        public bool PreparePendingRun(string requestTextValue, Func<string, TimeSpan, Task<string>>? deliverResult = null)
        {
            if (Application.Current?.Dispatcher is { } d && !d.CheckAccess())
                return d.Invoke(() => PreparePendingRun(requestTextValue, deliverResult));
            if (!CanAcceptRequest || string.IsNullOrWhiteSpace(requestTextValue)) return false;
            _previewVersion++;
            _deliverResult = deliverResult;
            _requestStarted = System.Diagnostics.Stopwatch.GetTimestamp();
            PendingRequestText = requestTextValue;
            LastErrorMessage = null;
            StatusText = "Choose a session and model, then Start agent.";
            _ = LoadSessionsAsync();
            NotifyComputed();
            return true;
        }

        public async Task LoadSessionsAsync()
        {
            if (IsLoadingSessions || IsRunning) return;
            IsLoadingSessions = true;
            try
            {
                var fetched = await FetchSessions();
                var provider = await FetchProvider(CancellationToken.None);
                _provider = provider.RuntimeProvider ?? provider.ActiveProvider;
                var runtime = provider.Providers.FirstOrDefault(p => p.Provider == _provider);
                var options = runtime?.ModelOptions ?? (provider.ActiveProvider == _provider ? provider.ModelOptions : new());
                var activeModel = runtime?.Model ?? (provider.ActiveProvider == _provider ? provider.ActiveModel : null);
                AvailableModels.Clear();
                foreach (var model in options) AvailableModels.Add(model);
                if (!string.IsNullOrWhiteSpace(activeModel) && !AvailableModels.Any(m => m.Id == activeModel))
                    AvailableModels.Add(new AgentModelOptionDto { Id = activeModel, Label = activeModel });
                SelectedModelId = activeModel;
                ReplaceSessions(fetched);
                LastErrorMessage = null;
            }
            catch (Exception ex)
            {
                SelectedModelId = null;
                LastErrorMessage = $"Could not load sessions/models: {ex.Message}. Use Refresh to retry.";
                NotifyComputed();
            }
            finally
            {
                IsLoadingSessions = false;
            }
        }

        [RelayCommand(CanExecute = nameof(CanStart))]
        private void Start()
        {
            string? text = PendingRequestText;
            if (string.IsNullOrWhiteSpace(text)) return;
            string? sessionId = string.IsNullOrEmpty(SelectedSessionId) ? null : SelectedSessionId;
            _ = StartRunCoreAsync(text, sessionId);
        }

        private bool CanStart() => AgentCompletionPolicy.CanStart(IsRunning, IsLoadingSessions, PendingRequestText,
            SelectedModelId, AvailableSessions.Any(s => s.Id == SelectedSessionId && s.IsRunning));

        [RelayCommand] private async Task RefreshAsync() => await LoadSessionsAsync();
        [RelayCommand] private void DiscardPending()
        {
            if (IsRunning) return;
            PendingRequestText = null;
            _deliverResult = null;
            StatusText = "Request dismissed";
            NotifyComputed();
        }

        [RelayCommand]
        private void Cancel()
        {
            StatusText = "Cancelling…";
            AgentRunner.CancelCurrentSession();
            _runCts?.Cancel();
            OnPropertyChanged(nameof(ThinkingHeader));
        }

        [RelayCommand]
        private void ToggleSelectedAsDefault()
        {
            if (SelectedIsDefault)
            {
                AgentSessionPreferences.ClearDefaultSessionId();
            }
            else
            {
                string toPersist = SelectedSessionId switch
                {
                    null or "" => AgentSessionPreferences.NewSessionSentinel,
                    _ => SelectedSessionId,
                };
                AgentSessionPreferences.WriteDefaultSessionId(toPersist);
            }
            OnPropertyChanged(nameof(SelectedIsDefault));
        }

        [RelayCommand]
        private void DismissError() => LastErrorMessage = null;

        [RelayCommand]
        private void ClearTranscript()
        {
            if (IsRunning) return;
            Timeline.Clear();
            History.Clear();
            RequestText = null;
            FinalAnswer = null;
            PendingRequestText = null;
            NotifyComputed();
        }

        [RelayCommand]
        private void CopyFinalAnswer()
        {
            if (string.IsNullOrEmpty(FinalAnswer)) return;
            try { System.Windows.Clipboard.SetText(FinalAnswer); }
            catch { LastErrorMessage = "Clipboard is busy. Result is still available; retry Copy."; return; }
            JustCopiedFinal = true;
            var timer = new System.Windows.Threading.DispatcherTimer
            {
                Interval = TimeSpan.FromSeconds(2),
            };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                JustCopiedFinal = false;
            };
            timer.Start();
        }

        // ─── Run plumbing ────────────────────────────────────────────────

        private async Task StartRunCoreAsync(string requestTextValue, string? sessionId)
        {
            if (!CanStart()) return;
            _previewVersion++;
            using var cts = new CancellationTokenSource();
            _runCts = cts;
            var ct = cts.Token;
            IsRunning = true;
            var model = SelectedModelId!;
            var deliver = _deliverResult;
            Timeline.Clear();
            History.Clear();
            FinalAnswer = null;
            LastErrorMessage = null;
            RequestText = requestTextValue;
            StatusText = "Preparing agent…";
            NotifyComputed();
            try
            {
                var provider = await FetchProvider(ct);
                if ((provider.RuntimeProvider ?? provider.ActiveProvider) != _provider)
                    throw new InvalidOperationException("Provider changed. Refresh models before starting.");
                var runtimeModel = provider.Providers.FirstOrDefault(p => p.Provider == _provider)?.Model
                    ?? (provider.ActiveProvider == _provider ? provider.ActiveModel : null);
                if (runtimeModel != model)
                    await SaveModel(_provider!, model);
                ct.ThrowIfCancellationRequested();
                PendingRequestText = null;
                if (!string.IsNullOrWhiteSpace(sessionId))
                {
                    try { var prior = await FetchHistory(sessionId); ct.ThrowIfCancellationRequested(); HydrateHistory(prior); }
                    catch (Exception) when (!ct.IsCancellationRequested) { /* History is optional. */ }
                }
                ct.ThrowIfCancellationRequested();
                StatusText = "Running…";
                var result = await ExecuteAgent(requestTextValue, this, ct, sessionId);
                ct.ThrowIfCancellationRequested();
                FinalAnswer = result;
                CompletedResult = result;
                CompletionStatus = "Text is ready — use Copy result.";
                StatusText = "Finished";
                if (deliver != null)
                {
                    try { CompletionStatus = await deliver(result, System.Diagnostics.Stopwatch.GetElapsedTime(_requestStarted)); }
                    catch { CompletionStatus = "Text is ready — automatic delivery failed. Use Copy result."; }
                }
            }
            catch (OperationCanceledException) { StatusText = "Cancelled"; PendingRequestText = null; }
            catch (Exception ex) { LastErrorMessage = ex.Message; StatusText = "Error — retry your request"; PendingRequestText = requestTextValue; }
            finally
            {
                _runCts = null;
                IsRunning = false;
                NotifyComputed();
                OnPropertyChanged(nameof(ThinkingHeader));
            }
        }

        [RelayCommand]
        private void CopyCompletedResult()
        {
            if (string.IsNullOrEmpty(CompletedResult)) return;
            try { System.Windows.Clipboard.SetText(CompletedResult); CompletionStatus = "Result copied."; }
            catch { CompletionStatus = "Clipboard is busy. Result is saved here; retry Copy result."; }
        }

        public void SetInitialRequest(string text) => OnUi(() =>
        {
            RequestText = text;
            NotifyComputed();
        });

        public void AppendAgentMessage(string text) => OnUi(() =>
        {
            Timeline.Add(new AgentTimelineRow(TimelineKind.Reasoning, (text ?? "").Trim()));
            BumpThinking();
        });

        /// <summary>Live Skills notice: one literal line in this run's
        /// timeline. Cleared with the timeline at the next run; never part of
        /// the final answer and never restored from session history.</summary>
        public void AppendSkillNotice(string text) => OnUi(() =>
        {
            Timeline.Add(new AgentTimelineRow(TimelineKind.SkillNotice, (text ?? "").Trim()));
            BumpThinking();
        });

        public void AppendWebCall(string text) => OnUi(() =>
        {
            Timeline.Add(new AgentTimelineRow(TimelineKind.Web, StripWebPrefix(text ?? "")));
            BumpThinking();
        });

        public void AppendMcpCall(string text) => OnUi(() =>
        {
            Timeline.Add(new AgentTimelineRow(TimelineKind.Mcp, (text ?? "").Trim()));
            BumpThinking();
        });

        public void AppendTerminalOutput(string text) => OnUi(() =>
        {
            Timeline.Add(new AgentTimelineRow(TimelineKind.Terminal, text ?? ""));
            BumpThinking();
        });

        public void SetRunning(bool running) => OnUi(() =>
        {
            IsRunning = running;
            if (!running && string.IsNullOrEmpty(StatusText))
                StatusText = "Finished";
            OnPropertyChanged(nameof(ThinkingHeader));
        });

        private void BumpThinking()
        {
            NotifyComputed();
            OnPropertyChanged(nameof(ThinkingHeader));
            OnPropertyChanged(nameof(HasTimeline));
        }

        // ─── Session list / history helpers ──────────────────────────────

        private void ReplaceSessions(IList<AgentSessionInfo> fetched)
        {
            string? prevSelection = SelectedSessionId;
            // Rebinding the dropdown items is internal — do not trigger a
            // preview fetch, that would clobber an in-progress run or a
            // just-finished result.
            _suppressPreviewLoad = true;
            try
            {
                AvailableSessions.Clear();
                AvailableSessions.Add(NewSessionSentinel);
                foreach (var session in fetched) AvailableSessions.Add(session);
                if (prevSelection != null && AvailableSessions.Any(s => s.Id == prevSelection))
                    SelectedSessionId = prevSelection;
                else
                    SelectedSessionId = AvailableSessions.Any(s => s.Id == ResolveStoredDefaultId()) ? ResolveStoredDefaultId() : "";
            }
            finally { _suppressPreviewLoad = false; }

            OnPropertyChanged(nameof(SelectedIsDefault));
        }

        private void HydrateHistory(IList<SessionHistoryEntryDto> prior)
        {
            History.Clear();
            foreach (var entry in prior)
            {
                if (string.IsNullOrWhiteSpace(entry?.Text)) continue;
                string scrubbed;
                if (string.Equals(entry.Role, "assistant", StringComparison.OrdinalIgnoreCase))
                {
                    scrubbed = (AgentRunner.ExtractFinalAnswer(entry.Text)
                                ?? AgentRunner.CleanDisplayText(entry.Text)).Trim();
                }
                else
                {
                    scrubbed = AgentRunner.CleanDisplayText(entry.Text).Trim();
                }
                if (string.IsNullOrWhiteSpace(scrubbed)) continue;
                History.Add(new HistoryTurnRow(entry.Role ?? "", scrubbed));
            }
            OnPropertyChanged(nameof(HasHistory));
        }

        private static string? ResolveStoredDefaultId()
        {
            string? stored = AgentSessionPreferences.ReadDefaultSessionId();
            if (string.IsNullOrEmpty(stored)) return null;
            if (stored == AgentSessionPreferences.NewSessionSentinel) return "";
            return stored;
        }

        partial void OnSelectedSessionIdChanged(string? value)
        {
            OnPropertyChanged(nameof(SelectedIsDefault));
            StartCommand.NotifyCanExecuteChanged();
            if (_suppressPreviewLoad) return;
            _ = LoadSessionPreviewAsync(value);
        }

        /// <summary>
        /// Populate <see cref="RequestText"/>, <see cref="Timeline"/>, and
        /// <see cref="FinalAnswer"/> from the most recent user→assistant
        /// turn of <paramref name="sessionId"/>. Earlier turns are shown
        /// in the collapsible <see cref="History"/> card so the user can
        /// still see the full conversation context. Cleared when the
        /// dropdown lands on the "new session" sentinel. Skipped during
        /// a live run so the in-flight stream isn't overwritten.
        /// </summary>
        public async Task LoadSessionPreviewAsync(string? sessionId)
        {
            if (IsRunning) return;
            int version = ++_previewVersion;

            // "Start new session" sentinel → reset the preview surface so
            // the page shows its empty-state.
            if (string.IsNullOrEmpty(sessionId))
            {
                Timeline.Clear();
                History.Clear();
                RequestText = null;
                FinalAnswer = null;
                LastErrorMessage = null;
                StatusText = HasPendingRun ? "Choose a session and model, then Start agent." : "Idle";
                NotifyComputed();
                OnPropertyChanged(nameof(ThinkingHeader));
                return;
            }

            StatusText = $"Loading session {Short(sessionId)}…";
            List<SessionHistoryEntryDto> entries;
            try
            {
                entries = await FetchHistory(sessionId);
            }
            catch (Exception ex)
            {
                if (version != _previewVersion || IsRunning || SelectedSessionId != sessionId) return;
                LastErrorMessage = $"Couldn't load session history: {ex.Message}";
                StatusText = "Idle";
                return;
            }

            if (version != _previewVersion || IsRunning || SelectedSessionId != sessionId) return;
            ApplySessionPreview(entries);
            StatusText = "Idle";
        }

        /// <summary>
        /// Decompose the fetched session entries into the page's three
        /// regions: the last user message becomes the request card, the
        /// last assistant turn's blocks become the live-style timeline +
        /// final-answer card, and everything before that is folded into
        /// the Previous Conversation expander.
        /// </summary>
        private void ApplySessionPreview(List<SessionHistoryEntryDto> entries)
        {
            Timeline.Clear();
            History.Clear();
            RequestText = null;
            FinalAnswer = null;

            if (entries == null || entries.Count == 0)
            {
                NotifyComputed();
                OnPropertyChanged(nameof(ThinkingHeader));
                return;
            }

            int lastAssistantIdx = -1;
            for (int i = entries.Count - 1; i >= 0; i--)
            {
                if (string.Equals(entries[i].Role, "assistant", StringComparison.OrdinalIgnoreCase))
                {
                    lastAssistantIdx = i;
                    break;
                }
            }

            int lastUserIdx = -1;
            int upperBound = lastAssistantIdx >= 0 ? lastAssistantIdx : entries.Count;
            for (int i = upperBound - 1; i >= 0; i--)
            {
                if (string.Equals(entries[i].Role, "user", StringComparison.OrdinalIgnoreCase))
                {
                    lastUserIdx = i;
                    break;
                }
            }

            // Anything before the last user→assistant pair goes into the
            // collapsible "Previous Conversation" expander.
            int earlierCutoff = lastUserIdx >= 0 ? lastUserIdx : lastAssistantIdx;
            if (earlierCutoff > 0)
                HydrateHistory(entries.Take(earlierCutoff).ToList());

            // Last user message → the prominent request card at top.
            if (lastUserIdx >= 0)
            {
                var userText = AgentRunner.CleanDisplayText(entries[lastUserIdx].Text).Trim();
                if (!string.IsNullOrWhiteSpace(userText))
                    RequestText = userText;
            }

            // Last assistant turn → its non-final blocks become timeline
            // rows; its final block becomes the FinalAnswer card.
            if (lastAssistantIdx >= 0)
            {
                IngestAssistantTurn(entries[lastAssistantIdx]);
            }

            NotifyComputed();
            OnPropertyChanged(nameof(ThinkingHeader));
        }

        private void IngestAssistantTurn(SessionHistoryEntryDto entry)
        {
            // Server already structured per-step blocks for us — use them
            // when present.
            if (entry.Blocks is { Count: > 0 } blocks)
            {
                foreach (var b in blocks)
                {
                    string text = b.Text ?? "";
                    if (string.Equals(b.Kind, "finalAnswer", StringComparison.Ordinal))
                    {
                        text = (AgentRunner.ExtractFinalAnswer(text) ?? AgentRunner.CleanDisplayText(text)).Trim();
                        if (!string.IsNullOrWhiteSpace(text)) FinalAnswer = text;
                        continue;
                    }

                    text = AgentRunner.CleanDisplayText(text).Trim();
                    if (string.IsNullOrWhiteSpace(text)) continue;

                    var kind = b.Kind switch
                    {
                        "webCall"        => TimelineKind.Web,
                        "mcpCall"        => TimelineKind.Mcp,
                        "terminalOutput" => TimelineKind.Terminal,
                        "shellCommand"   => TimelineKind.Terminal,
                        _                => TimelineKind.Reasoning,
                    };
                    Timeline.Add(new AgentTimelineRow(kind, text));
                }
                return;
            }

            // No structured blocks — fall back to the assistant's raw
            // text as the final answer.
            var raw = entry.Text ?? "";
            var fallback = (AgentRunner.ExtractFinalAnswer(raw) ?? AgentRunner.CleanDisplayText(raw)).Trim();
            if (!string.IsNullOrWhiteSpace(fallback))
                FinalAnswer = fallback;
        }

        partial void OnIsRunningChanged(bool value) { StartCommand.NotifyCanExecuteChanged(); OnPropertyChanged(nameof(CanChoose)); }
        partial void OnIsLoadingSessionsChanged(bool value) { StartCommand.NotifyCanExecuteChanged(); OnPropertyChanged(nameof(CanChoose)); }
        partial void OnSelectedModelIdChanged(string? value) => StartCommand.NotifyCanExecuteChanged();
        partial void OnCompletedResultChanged(string? value) => OnPropertyChanged(nameof(HasCompletedResult));

        partial void OnPendingRequestTextChanged(string? value) { StartCommand.NotifyCanExecuteChanged(); OnPropertyChanged(nameof(HasPendingRun)); }

        partial void OnLastErrorMessageChanged(string? value) { OnPropertyChanged(nameof(HasError)); OnPropertyChanged(nameof(HasNoActivity)); }

        partial void OnRequestTextChanged(string? value) =>
            OnPropertyChanged(nameof(HasRequest));

        partial void OnFinalAnswerChanged(string? value) =>
            OnPropertyChanged(nameof(HasFinalAnswer));

        private void NotifyComputed()
        {
            OnPropertyChanged(nameof(HasNoActivity));
            OnPropertyChanged(nameof(HasRequest));
            OnPropertyChanged(nameof(HasFinalAnswer));
            OnPropertyChanged(nameof(HasHistory));
            OnPropertyChanged(nameof(HasError));
            OnPropertyChanged(nameof(HasTimeline));
        }

        private static void OnUi(Action a)
        {
            var d = Application.Current?.Dispatcher;
            if (d == null) { a(); return; }
            if (d.CheckAccess()) a();
            else d.BeginInvoke(a);
        }

        private static string StripWebPrefix(string text)
        {
            string t = text.Trim();
            foreach (string prefix in new[] { "[web_search]", "[web_call]", "[web]" })
            {
                if (t.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    return t[prefix.Length..].TrimStart();
                }
            }
            return t;
        }

        private static string Short(string id)
        {
            if (string.IsNullOrEmpty(id)) return "";
            return id.Length > 8 ? id[..8] : id;
        }
    }
}
