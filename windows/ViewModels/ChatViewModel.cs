using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OmniKey.Windows.Skills;
using OmniKey.Windows.Diffs;
using OmniKey.Windows.Views;
using OmniKey.Windows.GitHub;
using System.Diagnostics;

namespace OmniKey.Windows.ViewModels
{
    /// <summary>
    /// Thin observable wrapper around the singleton <see cref="ChatModel"/>.
    /// Re-projects model events onto WPF binding-friendly properties and
    /// observable collections so the XAML page can stay declarative.
    /// </summary>
    internal partial class ChatViewModel : ObservableObject
    {
        private readonly ChatModel _model = ChatModel.Shared;
        private readonly SynchronizationContext _ui;
        private bool _suppressSelectionFeedback;
        private bool _suppressDefaultTemplateFeedback;
        private bool _suppressSelectedGroupFeedback;
        private bool _suppressAgentModelFeedback;
        private bool _isCheckingCliUpdate;
        private DateTimeOffset? _lastCliUpdateCheckAt;
        private CancellationTokenSource? _gitHubDiscoveryCancellation;
        private string? _gitHubDiscoveryKey;

        public ObservableCollection<AgentSessionInfo> Sessions { get; } = new();
        public ObservableCollection<ChatMessageRow> Messages { get; } = new();
        public bool IsDiffViewEnabled => DiffViewPreference.Enabled;
        private void OnDiffPreferenceChanged(object? sender, EventArgs e) => _ui.Post(_ => OnPropertyChanged(nameof(IsDiffViewEnabled)), null);

        /// <summary>Flattened, section-aware session list. When the visible
        /// sessions span multiple groups (filter = "All") a
        /// <see cref="SessionGroupHeaderRow"/> is emitted before each group's
        /// sessions; when a single group is in view, no headers are added.
        /// The sidebar ListBox binds to this so the UI stays declarative.</summary>
        public ObservableCollection<object> SessionRows { get; } = new();
        private readonly Dictionary<string, int> _sessionsVisibleByGroup = new(StringComparer.Ordinal);
        private (string Query, string? Group) _sessionPageFilter;

        /// <summary>Header and footer rows cached per group key. Reusing them
        /// keeps <see cref="SessionRows"/> reference-stable across rebuilds,
        /// which is what lets an unchanged sidebar skip the collection reset
        /// (see <see cref="ApplySessionRows"/>).</summary>
        private readonly Dictionary<string, SessionGroupHeaderRow> _groupHeaderRows = new(StringComparer.Ordinal);
        private readonly Dictionary<string, SessionShowMoreRow> _showMoreRows = new(StringComparer.Ordinal);

        /// <summary>Project group picker shown in the composer toolbar.
        /// Seeded with a sentinel "No project" row so the ComboBox always
        /// has a resolvable SelectedValue even before <see cref="LoadCommand"/>
        /// fetches groups. Mirrors the task-template pattern next to it.</summary>
        public ObservableCollection<AgentGroupInfo> AvailableProjectGroups { get; } =
            new() { NoProjectSentinel };

        /// <summary>Model options offered by the composer's model pill for the
        /// currently activated provider. Populated from
        /// <see cref="ChatModel.ActiveAgentModelOptions"/> (server-curated, with
        /// a local fallback) so the picker mirrors the macOS AgentModelMenu.</summary>
        public ObservableCollection<AgentModelOptionDto> AvailableAgentModels { get; } = new();

        // Seed with the sentinel so the ComboBox can resolve its SelectedValue
        // (which defaults to "" for "no template active") on the very first
        // render, before SyncTaskTemplates has had a chance to run. Without
        // this seed, the dropdown briefly shows a blank cell after page load
        // until the model's templates arrive.
        public ObservableCollection<TaskTemplateDto> AvailableTaskTemplates { get; } = new() { NoTemplateSentinel };

        [ObservableProperty] private string activeSessionTitle = "New Chat";
        [ObservableProperty] private bool isRunning;
        [ObservableProperty] private bool isLoadingHistory;
        [ObservableProperty] private string? lastErrorMessage;
        [ObservableProperty] private string sessionSearchQuery = string.Empty;
        [ObservableProperty] private int trimmedOlderMessageCount;
        [ObservableProperty] private bool hasMoreHistory;
        [ObservableProperty] private bool isLoadingOlderHistory;
        [ObservableProperty] private string? olderHistoryError;
        [ObservableProperty] private SessionGitHubInfo? gitHubInfo;
        private string? _gitHubDiscoverySessionId;
        private bool _gitHubWasRunning;
        [ObservableProperty] private AgentSessionInfo? selectedSession;
        [ObservableProperty] private bool isSidebarCollapsed;
        [ObservableProperty] private bool isCustomAgentModelEditorOpen;
        [ObservableProperty] private string customAgentModelInput = string.Empty;
        [ObservableProperty] private bool isCliUpdateAvailable;
        [ObservableProperty] private string cliUpdateVersion = string.Empty;
        [ObservableProperty] private bool isUpdatingCli;
        [ObservableProperty] private string cliUpdateStatusMessage = string.Empty;

        /// <summary>
        /// Sentinel row injected at the top of <see cref="AvailableTaskTemplates"/>.
        /// Picking it from the dropdown clears the default — replacing the
        /// old "X" button next to the ComboBox — and it doubles as the
        /// visible selection when no real template is active.
        /// </summary>
        private static readonly TaskTemplateDto NoTemplateSentinel = new()
        {
            Id = "",
            Heading = "No task instructions",
        };

        /// <summary>Sentinel "no project" row injected at the top of
        /// <see cref="AvailableProjectGroups"/>. Mirrors the task-template
        /// sentinel: picking it clears <see cref="ChatModel.SelectedGroup"/>
        /// so the next send goes out ungrouped.</summary>
        private static readonly AgentGroupInfo NoProjectSentinel = new()
        {
            GroupName = "",
            GroupDescription = "No project selected",
        };

        /// <summary>
        /// Id-based binding for the default-task ComboBox. We can't bind
        /// SelectedItem to <see cref="TaskTemplateDto"/> directly because
        /// the model rebuilds the DTOs after every update, which makes
        /// the previous SelectedItem reference orphaned — the ComboBox
        /// then loses its selection and triggers a spurious clear on
        /// the very first user pick. Tracking by Id sidesteps that.
        /// </summary>
        public string? SelectedDefaultTemplateId
        {
            // Return the sentinel Id ("") when no template is active so the
            // ComboBox shows the "No task instructions" row instead of a
            // blank box.
            get => _model.DefaultTaskTemplate?.Id ?? NoTemplateSentinel.Id;
            set
            {
                // Ignore writes coming from the ComboBox while we're projecting
                // model state into AvailableTaskTemplates — Clear+Add transiently
                // leaves the ComboBox with no matching item, and its
                // auto-fired SelectionChanged would push a spurious null back
                // through this setter and wipe the default.
                if (_suppressDefaultTemplateFeedback) return;
                // Sentinel maps back to null on the model side.
                var normalized = string.IsNullOrEmpty(value) ? null : value;
                if (_model.DefaultTaskTemplate?.Id == normalized) return;
                _model.SetDefaultTaskTemplate(normalized);
            }
        }

        /// <summary>Id-based two-way binding for the composer's project
        /// ComboBox. Same pattern as <see cref="SelectedDefaultTemplateId"/>:
        /// the underlying model rebuilds DTO instances on refresh, so
        /// binding by reference would orphan the SelectedItem and trigger
        /// spurious clears. We bind by GroupName instead (empty = "No
        /// project").</summary>
        public string? SelectedProjectGroupName
        {
            get => _model.SelectedGroup?.GroupName ?? NoProjectSentinel.GroupName;
            set
            {
                if (_suppressSelectedGroupFeedback) return;
                string? normalized = string.IsNullOrEmpty(value) ? null : value;
                if (_model.SelectedGroup?.GroupName == normalized) return;

                if (normalized == null)
                {
                    _model.SelectedGroup = null;
                    return;
                }

                // Resolve the GroupName back to the matching AgentGroupInfo
                // so the model carries the description too (used as the
                // ComboBox tooltip and the placeholder GroupDescription
                // on the optimistic session row).
                var match = _model.AvailableGroups
                    .Find(g => string.Equals(g.GroupName, normalized, StringComparison.Ordinal));
                _model.SelectedGroup = match ?? new AgentGroupInfo
                {
                    GroupName = normalized,
                };
            }
        }

        // ── Agent model pill ───────────────────────────────────────

        /// <summary>Id-based two-way binding for the composer's model ComboBox.
        /// Bound by id (not reference) for the same reason as the template and
        /// project pickers: the model rebuilds its option DTOs on every refresh,
        /// which would orphan a reference-based SelectedItem and fire a spurious
        /// change back through the setter.</summary>
        public string? SelectedAgentModelId
        {
            get => _model.ActiveAgentModel;
            set
            {
                if (_suppressAgentModelFeedback) return;
                if (string.IsNullOrWhiteSpace(value)) return;
                if (string.Equals(_model.ActiveAgentModel, value, StringComparison.Ordinal)) return;
                _model.SetAgentModel(value);
            }
        }

        /// <summary>Friendly label shown on the pill when it is disabled (a turn
        /// is running or a change is in flight).</summary>
        public string ActiveAgentModelLabel => _model.ActiveAgentModelLabel;

        /// <summary>The provider the model list belongs to — used in the pill's
        /// tooltip so users know which vendor's ids are valid.</summary>
        public string ActiveAIProvider => _model.ActiveAIProvider;
        private string ActiveAIProviderLabel => _model.ActiveAIProvider switch
        {
            "openai" => "OpenAI",
            "anthropic" => "Anthropic",
            "gemini" => "Google Gemini",
            "nemotron" => "Open Model",
            _ => _model.ActiveAIProvider,
        };

        public bool IsUpdatingAgentModel => _model.IsUpdatingAgentModel;

        /// <summary>The picker is hidden entirely when there is nothing to pick
        /// (no provider activated yet / offline first load).</summary>
        public bool HasAgentModelOptions => AvailableAgentModels.Count > 0;

        /// <summary>Model is locked mid-turn so the request and the recorded
        /// usage row can't disagree about which model served it.</summary>
        public bool CanChangeAgentModel => !_model.IsRunning && !_model.IsUpdatingAgentModel;

        public string AgentModelTooltip => _model.IsRunning
            ? "Model is locked while a turn is running"
            : $"Choose the {ActiveAIProviderLabel} model for the next turn";

        public string CustomAgentModelHelp => $"Use the exact model ID for {ActiveAIProviderLabel}.";

        public bool CanOpenCustomAgentModel => CanChangeAgentModel;

        public bool CanApplyCustomAgentModel =>
            CanChangeAgentModel && !string.IsNullOrWhiteSpace(CustomAgentModelInput);

        public string CliUpdateBannerTitle =>
            IsUpdatingCli ? "Updating omnikey-cli" : "Update omnikey-cli";

        public string CliUpdateBannerSubtitle
        {
            get
            {
                if (!string.IsNullOrWhiteSpace(CliUpdateStatusMessage))
                    return CliUpdateStatusMessage;

                return string.IsNullOrWhiteSpace(CliUpdateVersion)
                    ? "New CLI version available"
                    : $"Version {CliUpdateVersion}";
            }
        }

        public bool CanUpdateCli => IsCliUpdateAvailable && !IsUpdatingCli;

        public string InputText
        {
            get => _model.InputText;
            set
            {
                if (_model.InputText == value) return;
                _model.InputText = value;
                OnPropertyChanged();
                SendCommand.NotifyCanExecuteChanged();
                OnPropertyChanged(nameof(IsInputEmpty));
                OnPropertyChanged(nameof(IsStopState));
                OnPropertyChanged(nameof(IsSteeringState));
                OnPropertyChanged(nameof(ComposerPlaceholder));
                OnPropertyChanged(nameof(SendButtonToolTip));
            }
        }

        public bool CanSend => !string.IsNullOrWhiteSpace(InputText);
        public bool IsInputEmpty => string.IsNullOrWhiteSpace(InputText);
        public bool IsStopState => IsRunning && IsInputEmpty;
        public bool IsSteeringState => IsRunning && !IsInputEmpty;
        public string ComposerPlaceholder => IsRunning ? "Steer the current task..." : "Ask OmniAgent anything...";
        public string SendButtonToolTip => IsSteeringState ? "Steer current task (Enter)" : "Send (Enter)";
        public string SessionPullRequestsLabel => GitHubInfo?.PullRequests.Count switch
        {
            1 => $"#{GitHubInfo.PullRequests[0].Number} ▾",
            > 1 => $"GitHub · {GitHubInfo.PullRequests.Count} PRs ▾",
            _ => "GitHub ▾",
        };
        public bool HasGitHubInfo => GitHubInfo is not null;
        public string? GitHubRepositoryUrl => GitHubInfo is null ? null : "https://github.com/" + GitHubInfo.Repository;
        public bool HasError => !string.IsNullOrWhiteSpace(LastErrorMessage);
        public bool HasNoMessages => Messages.Count == 0;
        public bool HasSearchQuery => !string.IsNullOrWhiteSpace(SessionSearchQuery);
        public bool SidebarHasSessions => Sessions.Count > 0;

        /// <summary>Tooltip text for the context-window ring. Format mirrors
        /// macOS: "32k of 200k context tokens left".</summary>
        public string? ContextSummary
        {
            get
            {
                var s = _model.ActiveSession;
                if (s == null || s.ContextBudget <= 0) return null;
                return $"{FormatTokens(s.RemainingContextTokens)} of {FormatTokens(s.ContextBudget)} context tokens left";
            }
        }

        public bool HasContextSummary => ContextSummary is not null;

        /// <summary>Group name of the active session, for the small
        /// uppercase eyebrow above the conversation title. Null when the
        /// active session is ungrouped or no session is selected — the
        /// XAML hides the eyebrow in that case.</summary>
        public string? ActiveSessionGroup
        {
            get
            {
                var s = _model.ActiveSession;
                return string.IsNullOrWhiteSpace(s?.GroupName) ? null : s!.GroupName;
            }
        }

        public bool HasActiveSessionGroup => !string.IsNullOrEmpty(ActiveSessionGroup);

        /// <summary>Mirrors <see cref="ChatModel.CanChangeSessionSetup"/>.
        /// Drives the enable/disable + lock-icon state of the composer's
        /// task-instruction and project chips.</summary>
        public bool CanChangeSessionSetup => _model.CanChangeSessionSetup;

        /// <summary>Inverse of <see cref="CanChangeSessionSetup"/>. Bound
        /// as the ComboBox <c>Visibility</c> converter's negation so we
        /// can show the locked read-only chip in its place.</summary>
        public bool IsSessionSetupLocked => !_model.CanChangeSessionSetup;

        /// <summary>Heading to display inside the composer's
        /// task-instruction chip. Locked to the session's snapshot once
        /// a session has been started — see
        /// <see cref="ChatModel.DisplayedTaskInstructionHeading"/>.</summary>
        public string DisplayedTaskInstructionHeading => _model.DisplayedTaskInstructionHeading;

        /// <summary>Tooltip for the composer's task-instruction chip.
        /// Explains why the picker is disabled after a session starts.</summary>
        public string TaskInstructionTooltip => CanChangeSessionSetup
            ? "Default task instruction (used for Ctrl+T)"
            : "Task instructions are locked to this session";

        /// <summary>Project name to display in the composer's project chip.
        /// Locked to the session's group once a chat has started — see
        /// <see cref="ChatModel.DisplayedProjectGroupName"/>.</summary>
        public string DisplayedProjectGroupName => _model.DisplayedProjectGroupName;

        /// <summary>Tooltip for the composer's project chip. Mirrors
        /// <see cref="TaskInstructionTooltip"/>: a chat is filed under one
        /// project for its whole life, so the picker closes once the session
        /// exists. Only the model pill stays live after that, because the
        /// served model can legitimately change between turns.</summary>
        public string ProjectTooltip => CanChangeSessionSetup
            ? "Project this chat belongs to (mirrors macOS)"
            : "Project is locked to this session";

        /// <summary>Fraction of the context window already consumed, 0..1.</summary>
        public double ContextUsedFraction
        {
            get
            {
                var s = _model.ActiveSession;
                if (s == null || s.ContextBudget <= 0) return 0;
                double used = Math.Max(0, s.ContextBudget - s.RemainingContextTokens);
                return Math.Min(1, used / s.ContextBudget);
            }
        }

        /// <summary>Tint of the ring — green when there's plenty of headroom,
        /// amber as it fills, red near the limit. Mirrors macOS behavior so
        /// the user gets nudged toward starting a new chat before the
        /// backend truncates older turns.</summary>
        public Brush ContextRingBrush
        {
            get
            {
                var key = ContextUsedFraction switch
                {
                    < 0.6 => "Nord.AccentGreenBrush",
                    < 0.85 => "Nord.AccentAmberBrush",
                    _ => null,
                };
                if (key is not null)
                    return (Brush)System.Windows.Application.Current.Resources[key];
                return (Brush)System.Windows.Application.Current.Resources["Nord.ErrorBrush"];
            }
        }

        private static string FormatTokens(int n)
        {
            if (n >= 1000) return (n / 1000.0).ToString("0.#") + "k";
            return n.ToString();
        }

        public Brush ErrorBrush => (Brush)System.Windows.Application.Current.Resources["Nord.ErrorBrush"];

        public ChatViewModel()
        {
            _ui = SynchronizationContext.Current ?? new SynchronizationContext();
            _model.BindToCurrentThread();
            _model.StateChanged += OnModelStateChanged;
            DiffViewPreference.Changed += OnDiffPreferenceChanged;
            _model.InputTextChanged += OnModelInputTextChanged;
            ProjectFromModel();
        }

        public void Dispose()
        {
            _gitHubDiscoveryCancellation?.Cancel();
            _model.StateChanged -= OnModelStateChanged;
            DiffViewPreference.Changed -= OnDiffPreferenceChanged;
            _model.InputTextChanged -= OnModelInputTextChanged;
        }

        /// <summary>Lightweight handler for input-text-only model edits.
        /// Avoids the full <see cref="ProjectFromModel"/> rebuild that would otherwise
        /// tear down the transcript on every keystroke. Was the root cause
        /// of typing / scroll lag in long chats.</summary>
        private void OnModelInputTextChanged(object? sender, EventArgs e) =>
            _ui.Post(_ =>
            {
                OnPropertyChanged(nameof(InputText));
                SendCommand.NotifyCanExecuteChanged();
                OnPropertyChanged(nameof(IsInputEmpty));
                OnPropertyChanged(nameof(IsStopState));
                OnPropertyChanged(nameof(IsSteeringState));
                OnPropertyChanged(nameof(ComposerPlaceholder));
                OnPropertyChanged(nameof(SendButtonToolTip));
            }, null);

        [RelayCommand]
        private void Load()
        {
            _model.RefreshSessions();
            _model.FetchGroups();
            _model.FetchDefaultTaskTemplate();
            // Populate the composer's model pill. Mirrors macOS ChatView.onAppear
            // calling fetchAgentModelOptions().
            _model.FetchAgentModelOptions();
            _ = CheckCliUpdateAsync();
        }

        [RelayCommand(CanExecute = nameof(CanUpdateCli))]
        private async Task UpdateCliAsync()
        {
            if (IsUpdatingCli) return;

            IsUpdatingCli = true;
            CliUpdateStatusMessage = "Updating omnikey-cli...";

            try
            {
                await SelfHostedBootstrap.InstallOrUpdateCliAsync();
                int? port = SelfHostedBootstrap.ConfiguredDaemonPort();
                CliUpdateVersion = string.Empty;
                CliUpdateStatusMessage = port is int p
                    ? $"Updated. Run as Administrator: omnikey daemon --port {p}"
                    : "Updated. Finish self-hosted setup to start the daemon.";
            }
            catch (Exception ex)
            {
                CliUpdateStatusMessage = ex.Message;
            }
            finally
            {
                IsUpdatingCli = false;
            }
        }

        private async Task CheckCliUpdateAsync(bool force = false)
        {
            if (_isCheckingCliUpdate || IsUpdatingCli) return;
            if (!force &&
                _lastCliUpdateCheckAt is DateTimeOffset last &&
                DateTimeOffset.UtcNow - last < TimeSpan.FromSeconds(30))
            {
                return;
            }

            _isCheckingCliUpdate = true;
            _lastCliUpdateCheckAt = DateTimeOffset.UtcNow;

            try
            {
                CliUpdateStatus status = await SelfHostedBootstrap.CheckCliUpdateAsync();
                _ui.Post(_ =>
                {
                    CliUpdateVersion = status.LatestVersion ?? string.Empty;
                    IsCliUpdateAvailable = status.IsUpdateAvailable;
                    if (status.IsUpdateAvailable)
                        CliUpdateStatusMessage = string.Empty;
                }, null);
            }
            catch
            {
                // Missing npm/network access should not interrupt chat.
            }
            finally
            {
                _isCheckingCliUpdate = false;
            }
        }

        [RelayCommand]
        private void NewChat() => _model.StartNewChat();

        [RelayCommand]
        private void ToggleSidebar() => IsSidebarCollapsed = !IsSidebarCollapsed;

        [RelayCommand]
        private void OpenSession(AgentSessionInfo? session)
        {
            if (session is null) return;
            _model.OpenSession(session);
        }

        [RelayCommand]
        private void RenameSession(AgentSessionInfo? session)
        {
            if (session is null) return;
            string? value = Microsoft.VisualBasic.Interaction.InputBox("Enter a new chat title", "Rename chat", session.Title);
            if (!string.IsNullOrWhiteSpace(value) && value.Trim() != session.Title) _model.RenameSession(session, value);
        }

        [RelayCommand]
        private void TogglePinSession(AgentSessionInfo? session)
        {
            if (session is null) return;
            _model.SetSessionPinned(session, !session.IsPinned);
        }

        [RelayCommand]
        private void DeleteSession(AgentSessionInfo? session)
        {
            if (session is null) return;
            _model.DeleteSession(session);
        }

        [RelayCommand(CanExecute = nameof(CanSend), AllowConcurrentExecutions = true)]
        private async Task SendAsync()
        {
            await _model.SendCurrentInputAsync();
            OnPropertyChanged(nameof(InputText));
        }

        [RelayCommand]
        private void Cancel() => _model.CancelCurrentTurn();

        [RelayCommand]
        private void DismissError() => _model.DismissError();

        [RelayCommand(CanExecute = nameof(CanOpenCustomAgentModel))]
        private void OpenCustomAgentModel()
        {
            if (!CanChangeAgentModel) return;
            CustomAgentModelInput = _model.ActiveAgentModel;
            IsCustomAgentModelEditorOpen = true;
        }

        [RelayCommand]
        private void CancelCustomAgentModel()
        {
            IsCustomAgentModelEditorOpen = false;
            CustomAgentModelInput = _model.ActiveAgentModel;
        }

        [RelayCommand(CanExecute = nameof(CanApplyCustomAgentModel))]
        private void ApplyCustomAgentModel()
        {
            string modelId = CustomAgentModelInput.Trim();
            if (string.IsNullOrEmpty(modelId)) return;

            IsCustomAgentModelEditorOpen = false;
            _model.SetAgentModel(modelId);
        }

        [RelayCommand]
        private async Task LoadOlderMessages() => await _model.LoadOlderMessagesAsync();

        private void ScheduleGitHubDiscovery(bool force = false)
        {
            // Repository/PR association is intentionally stable while a turn runs.
            // Refresh only after final/error (or session activation), never per tool frame.
            if (_model.IsRunning) return;
            string key = $"{_model.ActiveSessionId}:{SessionGitHubDiscovery.EvidenceKey(_model.Messages)}";
            if (!force && _gitHubDiscoverySessionId == _model.ActiveSessionId && _gitHubDiscoveryKey == key) return;
            _gitHubDiscoverySessionId = _model.ActiveSessionId;
            _gitHubDiscoveryKey = key;
            _gitHubDiscoveryCancellation?.Cancel();
            var cancellation = _gitHubDiscoveryCancellation = new CancellationTokenSource();
            GitHubInfo = null;
            OnPropertyChanged(nameof(HasGitHubInfo));
            OnPropertyChanged(nameof(SessionPullRequestsLabel));
            OnPropertyChanged(nameof(GitHubRepositoryUrl));
            var snapshot = SessionGitHubDiscovery.SnapshotText(_model.Messages);
            _ = Task.Run(() => SessionGitHubDiscovery.DiscoverAsync(snapshot, cancellation.Token), cancellation.Token)
                .ContinueWith(task =>
                {
                    if (task.IsCanceled || task.IsFaulted || cancellation.IsCancellationRequested) return;
                    _ui.Post(_ =>
                    {
                        if (cancellation.IsCancellationRequested || _gitHubDiscoveryKey != key) return;
                        GitHubInfo = task.Result;
                        OnPropertyChanged(nameof(SessionPullRequestsLabel));
                        OnPropertyChanged(nameof(HasGitHubInfo));
                        OnPropertyChanged(nameof(GitHubRepositoryUrl));
                    }, null);
                }, CancellationToken.None);
        }

        [RelayCommand]
        private void OpenGitHub(string? url)
        {
            if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == "https" && uri.Host == "github.com")
                Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
        }

        [RelayCommand]
        private void ClearSearch() => _model.ClearSessionSearch();

        partial void OnSessionSearchQueryChanged(string value)
        {
            if (_model.SessionSearchQuery == value) return;
            _model.SessionSearchQuery = value;
            OnPropertyChanged(nameof(HasSearchQuery));
        }

        partial void OnSelectedSessionChanged(AgentSessionInfo? value)
        {
            if (_suppressSelectionFeedback) return;
            if (value is null) return;
            if (_model.ActiveSessionId == value.Id) return;
            _model.OpenSession(value);
        }

        partial void OnIsRunningChanged(bool value)
        {
            SendCommand.NotifyCanExecuteChanged();
            OpenCustomAgentModelCommand.NotifyCanExecuteChanged();
            ApplyCustomAgentModelCommand.NotifyCanExecuteChanged();
            OnPropertyChanged(nameof(IsStopState));
            OnPropertyChanged(nameof(IsSteeringState));
            OnPropertyChanged(nameof(ComposerPlaceholder));
            OnPropertyChanged(nameof(SendButtonToolTip));
            OnPropertyChanged(nameof(CanChangeAgentModel));
            OnPropertyChanged(nameof(CanOpenCustomAgentModel));
            OnPropertyChanged(nameof(CanApplyCustomAgentModel));
        }

        partial void OnCustomAgentModelInputChanged(string value)
        {
            ApplyCustomAgentModelCommand.NotifyCanExecuteChanged();
            OnPropertyChanged(nameof(CanApplyCustomAgentModel));
        }

        partial void OnIsCliUpdateAvailableChanged(bool value)
        {
            UpdateCliCommand.NotifyCanExecuteChanged();
            OnPropertyChanged(nameof(CanUpdateCli));
        }

        partial void OnCliUpdateVersionChanged(string value)
        {
            OnPropertyChanged(nameof(CliUpdateBannerSubtitle));
        }

        partial void OnIsUpdatingCliChanged(bool value)
        {
            UpdateCliCommand.NotifyCanExecuteChanged();
            OnPropertyChanged(nameof(CanUpdateCli));
            OnPropertyChanged(nameof(CliUpdateBannerTitle));
            OnPropertyChanged(nameof(CliUpdateBannerSubtitle));
        }

        partial void OnCliUpdateStatusMessageChanged(string value)
        {
            OnPropertyChanged(nameof(CliUpdateBannerSubtitle));
        }

        private void OnModelStateChanged(object? sender, EventArgs e) =>
            _ui.Post(_ => ProjectFromModel(), null);

        private void ProjectFromModel()
        {
            // Sessions list — filtered for search AND active group.
            var visible = _model.FilteredSessions;
            ReplaceCollection(Sessions, visible);

            // One-shot expand request from the model: when a final answer
            // lands and the just-refreshed sidebar now carries an updated
            // group_name for the active session, expand that group so the
            // newly-classified chat is visible without the user clicking
            // folders. Must run before RebuildSessionRows so the resolved
            // group is marked seen (preventing the default-collapse path
            // below from re-collapsing it).
            if (_model.PendingExpandSessionId is { Length: > 0 } expandId)
            {
                var target = _model.Sessions.Find(s => s.Id == expandId);
                if (target != null)
                {
                    string key = target.GroupName ?? "";
                    _collapsedGroups[key] = false;
                    _seenGroups.Add(key);
                }
                _model.ClearPendingExpand();
            }

            // Sectioned session rows: when more than one group is visible
            // (i.e. the user hasn't picked a specific group filter and the
            // backend reports multiple) inject uppercase eyebrow headers
            // so the sidebar reads like a tidy contact list.
            RebuildSessionRows(visible);

            // Active session sync (without re-entering OpenSession)
            var active = _model.ActiveSession;
            if (!ReferenceEquals(SelectedSession, active))
            {
                _suppressSelectionFeedback = true;
                try { SelectedSession = active; }
                finally { _suppressSelectionFeedback = false; }
            }

            // Messages - diff against the existing collection so untouched
            // rows keep their realized visuals (FlowDocumentScrollViewer,
            // markdown parses, thinking timelines, ...). Wholesale Clear+Add
            // on every model tick used to rebuild all 30 rows on every
            // streamed block, which was the root cause of scroll lag in
            // long conversations.
            ProjectMessages();
            bool sessionChanged = _model.ActiveSessionId != _gitHubDiscoverySessionId;
            bool runningNow = _model.IsRunning;
            bool turnCompleted = _gitHubWasRunning && !runningNow;
            if (sessionChanged || turnCompleted || (!runningNow && !_model.IsLoadingSessionHistory))
                ScheduleGitHubDiscovery(force: turnCompleted);
            _gitHubWasRunning = runningNow;

            // Templates list — keep existing item references when only the
            // Default flag changed. Replacing the items wholesale forces the
            // ComboBox to re-resolve its SelectedItem from SelectedValue,
            // which it doesn't always do reliably (the displayed selection
            // would only show on the second click). Diffing by Id avoids the
            // churn entirely.
            _suppressDefaultTemplateFeedback = true;
            try
            {
                SyncTaskTemplates(_model.AvailableTaskTemplates);
                OnPropertyChanged(nameof(SelectedDefaultTemplateId));
            }
            finally
            {
                _suppressDefaultTemplateFeedback = false;
            }

            // Project groups — same diff-by-key pattern so the open
            // ComboBox doesn't reset its selection on every model tick.
            _suppressSelectedGroupFeedback = true;
            try
            {
                SyncProjectGroups(_model.AvailableGroups);
                OnPropertyChanged(nameof(SelectedProjectGroupName));
            }
            finally
            {
                _suppressSelectedGroupFeedback = false;
            }

            // Agent models — same suppression window: rebuilding the items
            // transiently leaves the ComboBox with no match, and its auto-fired
            // SelectionChanged would otherwise PATCH a model the user never picked.
            _suppressAgentModelFeedback = true;
            try
            {
                SyncAgentModels(AgentModelMenuOptions(_model.ActiveAgentModelOptions));
                OnPropertyChanged(nameof(SelectedAgentModelId));
            }
            finally
            {
                _suppressAgentModelFeedback = false;
            }

            // Scalar properties
            ActiveSessionTitle = _model.ActiveSessionTitle;
            IsRunning = _model.IsRunning;
            IsLoadingHistory = _model.IsLoadingSessionHistory;
            LastErrorMessage = _model.LastErrorMessage;
            TrimmedOlderMessageCount = _model.TrimmedOlderMessageCount;
            HasMoreHistory = _model.HasMoreHistory;
            IsLoadingOlderHistory = _model.IsLoadingOlderHistory;
            OlderHistoryError = _model.OlderHistoryError;
            OnPropertyChanged(nameof(InputText));
            OnPropertyChanged(nameof(HasError));
            OnPropertyChanged(nameof(CanSend));
            OnPropertyChanged(nameof(IsInputEmpty));
            OnPropertyChanged(nameof(IsStopState));
            OnPropertyChanged(nameof(IsSteeringState));
            OnPropertyChanged(nameof(ComposerPlaceholder));
            OnPropertyChanged(nameof(SendButtonToolTip));
            OnPropertyChanged(nameof(HasNoMessages));
            OnPropertyChanged(nameof(SidebarHasSessions));
            OnPropertyChanged(nameof(HasSearchQuery));
            OnPropertyChanged(nameof(ContextSummary));
            OnPropertyChanged(nameof(HasContextSummary));
            OnPropertyChanged(nameof(ContextUsedFraction));
            OnPropertyChanged(nameof(ContextRingBrush));
            OnPropertyChanged(nameof(ActiveSessionGroup));
            OnPropertyChanged(nameof(HasActiveSessionGroup));
            OnPropertyChanged(nameof(CanChangeSessionSetup));
            OnPropertyChanged(nameof(IsSessionSetupLocked));
            OnPropertyChanged(nameof(DisplayedTaskInstructionHeading));
            OnPropertyChanged(nameof(TaskInstructionTooltip));
            OnPropertyChanged(nameof(DisplayedProjectGroupName));
            OnPropertyChanged(nameof(ProjectTooltip));
            OnPropertyChanged(nameof(ActiveAgentModelLabel));
            OnPropertyChanged(nameof(ActiveAIProvider));
            OnPropertyChanged(nameof(ActiveAIProviderLabel));
            OnPropertyChanged(nameof(IsUpdatingAgentModel));
            OnPropertyChanged(nameof(HasAgentModelOptions));
            OnPropertyChanged(nameof(CanChangeAgentModel));
            OnPropertyChanged(nameof(CanOpenCustomAgentModel));
            OnPropertyChanged(nameof(CanApplyCustomAgentModel));
            OnPropertyChanged(nameof(AgentModelTooltip));
            OnPropertyChanged(nameof(CustomAgentModelHelp));
            OpenCustomAgentModelCommand.NotifyCanExecuteChanged();
            ApplyCustomAgentModelCommand.NotifyCanExecuteChanged();
            if (!CanChangeAgentModel)
                IsCustomAgentModelEditorOpen = false;
        }

        private IList<AgentModelOptionDto> AgentModelMenuOptions(IList<AgentModelOptionDto> source)
        {
            var options = source.Select(option => new AgentModelOptionDto
            {
                Id = option.Id,
                Label = ModelDisplayName.WithoutCustomPrefix(option.Label),
            }).ToList();
            string active = _model.ActiveAgentModel;
            if (!string.IsNullOrWhiteSpace(active)
                && !options.Any(o => string.Equals(o.Id, active, StringComparison.Ordinal)))
            {
                options.Insert(0, new AgentModelOptionDto
                {
                    Id = active,
                    Label = ModelDisplayName.WithoutCustomPrefix(active),
                });
            }
            return options;
        }

        /// <summary>Diff the model-option list by id so a realized ComboBox keeps
        /// its item containers (and its open dropdown) across refresh ticks.
        /// Only rebuilds when the ids actually differ.</summary>
        private void SyncAgentModels(IList<AgentModelOptionDto> source)
        {
            bool sameIds = AvailableAgentModels.Count == source.Count;
            if (sameIds)
            {
                for (int i = 0; i < source.Count; i++)
                {
                    if (string.Equals(AvailableAgentModels[i].Id, source[i].Id, StringComparison.Ordinal))
                        continue;
                    sameIds = false;
                    break;
                }
            }
            if (sameIds) return;

            AvailableAgentModels.Clear();
            foreach (var option in source) AvailableAgentModels.Add(option);
        }

        private static void ReplaceCollection<T>(ObservableCollection<T> target, IList<T> source)
        {
            target.Clear();
            foreach (var item in source) target.Add(item);
        }

        /// <summary>Diff <see cref="Messages"/> against <see cref="ChatModel.Messages"/>:
        /// reuse the existing <see cref="ChatMessageRow"/> for any source message
        /// whose Id and streaming-flag match the current row. Only the
        /// streaming row (and any genuinely new tail rows) are rebuilt.
        /// This avoids tearing down the entire transcript visual tree on
        /// every appended block - the previous implementation recreated
        /// up to 30 FlowDocumentScrollViewers and reparsed every markdown
        /// answer on every NotifyStateChanged tick, which is what was
        /// making typing and scrolling lag in long chats.</summary>
        private void ProjectMessages()
        {
            var src = _model.Messages;
            bool isRunning = _model.IsRunning;
            Guid? streamingTarget = _model.StreamingMessageId;

            bool StreamingFor(ChatMessage m) =>
                ChatRowRefresh.IsStreaming(isRunning, streamingTarget, m.Id, m.Role == ChatMessageRole.Assistant);

            // Fast path: counts match and all message Ids align in order.
            // Rebuild only rows whose shown state changed (by id: the
            // streaming target, an earlier assistant that just stopped
            // streaming, a steering bubble whose status moved); everything
            // else keeps its realized visuals.
            // Sending appends rows; keep the existing transcript mounted.
            if (ChatRowRefresh.CanAppend(Messages.Select(row => row.Source.Id).ToArray(), src.Select(message => message.Id).ToArray()))
            {
                for (int i = 0; i < Messages.Count; i++)
                {
                    bool streaming = StreamingFor(src[i]);
                    if (!ChatRowRefresh.NeedsRebuild(Messages[i].Snapshot, ChatMessageRow.SnapshotOf(src[i], streaming)))
                        continue;
                    if (Messages[i].TryUpdateChanges(src[i], streaming)) continue;
                    DetachRow(Messages[i]);
                    var row = ChatMessageRow.Create(src[i], streaming);
                    AttachExpansionTracking(row);
                    Messages[i] = row;
                }
                for (int i = Messages.Count; i < src.Count; i++)
                {
                    var row = ChatMessageRow.Create(src[i], StreamingFor(src[i]));
                    AttachExpansionTracking(row);
                    Messages.Add(row);
                }
                return;
            }

            // Slow path: structural change (session switched, history
            // loaded, message trimmed, ...). Rebuild from scratch.
            foreach (var existing in Messages) DetachRow(existing);
            Messages.Clear();
            for (int i = 0; i < src.Count; i++)
            {
                var row = ChatMessageRow.Create(src[i], StreamingFor(src[i]));
                AttachExpansionTracking(row);
                Messages.Add(row);
            }
        }

        private void DetachRow(ChatMessageRow row)
        {
            row.PropertyChanged -= OnRowPropertyChanged;
            foreach (var block in row.TimelineBlocks)
                block.PropertyChanged -= OnBlockPropertyChanged;
            if (row.FinalAnswer != null)
                row.FinalAnswer.PropertyChanged -= OnBlockPropertyChanged;
        }


        /// <summary>Rehydrate previously-toggled expansion state onto the
        /// freshly-built row and wire up listeners so future user toggles
        /// are persisted. Without this the thinking panel snaps closed
        /// every time a new block streams in.</summary>
        private void AttachExpansionTracking(ChatMessageRow row)
        {
            if (_thinkingExpandedByMessage.TryGetValue(row.Source.Id, out var expanded))
                row.IsThinkingExpanded = expanded;
            if (_toolsExpandedByMessage.TryGetValue(row.Source.Id, out var toolsExpanded))
                row.IsToolsExpanded = toolsExpanded;

            if (_toolHistoryByMessage.TryGetValue(row.Source.Id, out var history))
                row.VisibleToolCount = history.Visible <= ToolActivityPagination.PageSize ? ToolActivityPagination.PageSize
                    : Math.Max(history.Visible, history.Visible + row.ToolActivities.Count - history.Total);
            _toolHistoryByMessage[row.Source.Id] = (row.VisibleToolCount, row.ToolActivities.Count);
            row.PropertyChanged += OnRowPropertyChanged;

            foreach (var block in row.TimelineBlocks)
                AttachBlockTracking(block);

            if (row.FinalAnswer != null)
                AttachBlockTracking(row.FinalAnswer);
        }

        private void AttachBlockTracking(ChatBlockRow block)
        {
            if (_blockExpanded.TryGetValue(block.Source.Id, out var expanded))
                block.IsExpanded = expanded;

            block.PropertyChanged += OnBlockPropertyChanged;
        }

        private void OnRowPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (sender is not ChatMessageRow row) return;
            if (e.PropertyName == nameof(ChatMessageRow.IsThinkingExpanded))
                _thinkingExpandedByMessage[row.Source.Id] = row.IsThinkingExpanded;
            else if (e.PropertyName == nameof(ChatMessageRow.IsToolsExpanded))
                _toolsExpandedByMessage[row.Source.Id] = row.IsToolsExpanded;
            else if (e.PropertyName == nameof(ChatMessageRow.VisibleToolCount))
                _toolHistoryByMessage[row.Source.Id] = (row.VisibleToolCount, row.ToolActivities.Count);
        }

        private void OnBlockPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName != nameof(ChatBlockRow.IsExpanded)) return;
            if (sender is not ChatBlockRow block) return;
            _blockExpanded[block.Source.Id] = block.IsExpanded;
        }


        /// <summary>Mirror of <see cref="SyncTaskTemplates"/> for the
        /// project-group ComboBox. Always renders as [sentinel, ...groups];
        /// diffs by <see cref="AgentGroupInfo.GroupName"/> so the open
        /// dropdown stays mounted across refreshes.</summary>
        private void SyncProjectGroups(IList<AgentGroupInfo> source)
        {
            if (AvailableProjectGroups.Count == source.Count + 1
                && ReferenceEquals(AvailableProjectGroups[0], NoProjectSentinel))
            {
                bool sameOrder = true;
                for (int i = 0; i < source.Count; i++)
                {
                    if (!string.Equals(
                            AvailableProjectGroups[i + 1].GroupName,
                            source[i].GroupName,
                            StringComparison.Ordinal))
                    {
                        sameOrder = false;
                        break;
                    }
                }
                if (sameOrder) return;
            }

            AvailableProjectGroups.Clear();
            AvailableProjectGroups.Add(NoProjectSentinel);
            foreach (var item in source) AvailableProjectGroups.Add(item);
        }

        /// <summary>
        /// Diff <see cref="AvailableTaskTemplates"/> against the model's list
        /// by ID, heading and section, so a "set default" round-trip — which only flips IsDefault
        /// on every item — doesn't tear down the ComboBox's ItemsSource. The
        /// ComboBox keeps its SelectedItem reference and the user's choice
        /// renders on the first click.
        /// </summary>
        private void SyncTaskTemplates(IList<TaskTemplateDto> source)
        {
            // The collection bound to the ComboBox is always [sentinel, ...source].
            // Diff against that shape so a "set default" round-trip that only
            // flips IsDefault on each item doesn't tear down the ItemsSource.
            if (AvailableTaskTemplates.Count == source.Count + 1
                && ReferenceEquals(AvailableTaskTemplates[0], NoTemplateSentinel))
            {
                bool sameOrder = true;
                for (int i = 0; i < source.Count; i++)
                {
                    var current = AvailableTaskTemplates[i + 1];
                    var incoming = source[i];
                    if (current.Id != incoming.Id || current.Heading != incoming.Heading ||
                        current.IsBuiltIn != incoming.IsBuiltIn)
                    {
                        sameOrder = false;
                        break;
                    }
                }
                if (sameOrder) return;
            }

            AvailableTaskTemplates.Clear();
            AvailableTaskTemplates.Add(NoTemplateSentinel);
            foreach (var item in source) AvailableTaskTemplates.Add(item);
        }

        /// <summary>Map of header-key → collapsed flag. Keeps collapse state
        /// across session-list rebuilds so a streaming-in turn doesn't
        /// snap the user's view open. Key is the raw GroupName ("" for
        /// "Ungrouped") so it matches the macOS grouping behaviour.</summary>
        private readonly Dictionary<string, bool> _collapsedGroups = new(StringComparer.Ordinal);

        /// <summary>Tracks which group keys we've already observed so newly-
        /// discovered groups can default to collapsed without re-collapsing
        /// groups the user has explicitly expanded. Mirrors macOS
        /// <c>seenGroups</c>.</summary>
        private readonly HashSet<string> _seenGroups = new(StringComparer.Ordinal);

        /// <summary>Per-message persisted "thinking expanded" flag. The row
        /// objects are rebuilt every time the model publishes (every block
        /// arrival, every input edit) — without this map the user's
        /// expanded thinking panel would snap shut on the next streamed
        /// step. Key is <see cref="ChatMessage.Id"/>.</summary>
        private readonly Dictionary<Guid, bool> _thinkingExpandedByMessage = new();

        /// <summary>Keep the tools disclosure independent from Thinking across row rebuilds.</summary>
        private readonly Dictionary<Guid, bool> _toolsExpandedByMessage = new();
        private readonly Dictionary<Guid, (int Visible, int Total)> _toolHistoryByMessage = new();

        /// <summary>Per-block persisted "expanded" flag. Same rationale as
        /// <see cref="_thinkingExpandedByMessage"/> but for individual
        /// reasoning / command / output rows inside the thinking panel.</summary>
        private readonly Dictionary<Guid, bool> _blockExpanded = new();

        private void RebuildSessionRows(IList<AgentSessionInfo> visible)
        {
            var filter = (_model.SessionSearchQuery, _model.SelectedGroup?.GroupName);
            if (_sessionPageFilter != filter) { _sessionsVisibleByGroup.Clear(); _sessionPageFilter = filter; }
            var page = visible;
            foreach (var session in visible)
            {
                session.IsRunning = _model.IsSessionRunning(session.Id);
                session.IsActive = session.Id == _model.ActiveSessionId;
            }

            // Group sessions by GroupName preserving the source order (which
            // is already sorted by lastActiveAt on the server).
            var orderedKeys = new List<string>();
            var bucket = new Dictionary<string, List<AgentSessionInfo>>(StringComparer.Ordinal);
            foreach (var s in page)
            {
                string key = s.GroupName ?? "";
                if (!bucket.TryGetValue(key, out var list))
                {
                    list = new List<AgentSessionInfo>();
                    bucket[key] = list;
                    orderedKeys.Add(key);
                }
                list.Add(s);
            }

            // Inject headers when we have grouped sessions (at least one
            // sees a non-empty GroupName). For an entirely ungrouped list
            // (older sessions without classification) we skip headers so
            // the sidebar stays compact, mirroring macOS behaviour.
            bool hasNamedGroup = orderedKeys.Exists(k => !string.IsNullOrEmpty(k));
            bool injectHeaders = hasNamedGroup;

            // Compose into a scratch list and reuse the header / footer rows of
            // groups that are still present, so an unchanged sidebar produces
            // the identical sequence and the bound collection is left alone.
            // ProjectFromModel runs on every model tick, and clearing
            // SessionRows regenerates every container: during a streaming turn
            // that tore down and rebuilt the running-session heartbeat several
            // times a second, so its storyboard restarted before a single beat
            // could finish.
            var next = new List<object>(SessionRows.Count);
            foreach (var key in orderedKeys)
            {
                var sessions = bucket[key];
                int limit = _sessionsVisibleByGroup.GetValueOrDefault(key, SidebarSessionPagination.PageSize);

                if (injectHeaders)
                {
                    // New groups start collapsed; opening a group is an explicit choice.
                    // Explicit user collapse choices survive refreshes.
                    if (_seenGroups.Add(key) && !_collapsedGroups.ContainsKey(key))
                        _collapsedGroups[key] = true;

                    bool collapsed = _collapsedGroups.TryGetValue(key, out var c) && c;
                    var header = HeaderRowFor(key);
                    header.GroupName = string.IsNullOrEmpty(key) ? "Ungrouped" : key;
                    header.IsCollapsed = collapsed;
                    header.SessionCount = sessions.Count;
                    header.IsRunning = sessions.Any(session => session.IsRunning);
                    header.IsActive = sessions.Any(session => session.IsActive);
                    next.Add(header);

                    if (collapsed) continue;
                }

                foreach (var s in sessions.Take(limit)) next.Add(s);
                if (sessions.Count > limit || limit > SidebarSessionPagination.PageSize)
                    next.Add(ShowMoreRowFor(key, sessions.Count, limit));
            }

            PruneRowCaches(bucket.Keys);
            ApplySessionRows(next);
        }

        /// <summary>The reusable header row for <paramref name="key"/>. Its
        /// toggle callback is wired once: the closure only needs the group key,
        /// which never changes for a cached instance.</summary>
        private SessionGroupHeaderRow HeaderRowFor(string key)
        {
            if (_groupHeaderRows.TryGetValue(key, out var cached)) return cached;
            var header = new SessionGroupHeaderRow();
            header.ToggleRequested = () =>
            {
                // Persist toggles back into the dictionary so the next
                // rebuild starts from the same state.
                _collapsedGroups[key] = header.IsCollapsed;
                RebuildSessionRows(_model.FilteredSessions);
            };
            _groupHeaderRows[key] = header;
            return header;
        }

        /// <summary>The reusable "show more / show less" footer for
        /// <paramref name="key"/>. Unlike the header, its callbacks depend on
        /// the group's current size and page limit, so they are re-bound on
        /// every rebuild.</summary>
        private SessionShowMoreRow ShowMoreRowFor(string key, int total, int limit)
        {
            if (!_showMoreRows.TryGetValue(key, out var row))
                _showMoreRows[key] = row = new SessionShowMoreRow(key);
            row.HasMore = total > limit;
            row.CanShowLess = limit > SidebarSessionPagination.PageSize;
            row.ShowMoreRequested = () =>
            {
                _sessionsVisibleByGroup[key] = SidebarSessionPagination.NextCount(total, limit);
                RebuildSessionRows(_model.FilteredSessions);
            };
            row.ShowLessRequested = () =>
            {
                _sessionsVisibleByGroup[key] = SidebarSessionPagination.PageSize;
                RebuildSessionRows(_model.FilteredSessions);
            };
            return row;
        }

        private void PruneRowCaches(ICollection<string> liveGroups)
        {
            foreach (var key in _groupHeaderRows.Keys.Where(k => !liveGroups.Contains(k)).ToList())
                _groupHeaderRows.Remove(key);
            foreach (var key in _showMoreRows.Keys.Where(k => !liveGroups.Contains(k)).ToList())
                _showMoreRows.Remove(key);
        }

        private void ApplySessionRows(List<object> next)
        {
            if (SessionRows.Count == next.Count)
            {
                bool unchanged = true;
                for (int i = 0; i < next.Count; i++)
                {
                    if (ReferenceEquals(SessionRows[i], next[i])) continue;
                    unchanged = false;
                    break;
                }
                if (unchanged) return;
            }

            SessionRows.Clear();
            foreach (var row in next) SessionRows.Add(row);
        }
    }

    /// <summary>Pagination footer for one sidebar group. The instance is
    /// cached per group and re-used across rebuilds, so everything the
    /// rebuild updates has to raise change notifications and the click
    /// callbacks have to be re-assignable.</summary>
    internal sealed partial class SessionShowMoreRow : ObservableObject
    {
        public string GroupName { get; }
        public string AccessibleName => "Show 10 more sessions in " + (GroupName.Length == 0 ? "Ungrouped" : GroupName);
        [ObservableProperty] private bool hasMore;
        [ObservableProperty] private bool canShowLess;
        public string ShowLessAccessibleName => "Show fewer sessions in " + (GroupName.Length == 0 ? "Ungrouped" : GroupName);
        public Action? ShowMoreRequested { get; set; }
        public Action? ShowLessRequested { get; set; }
        public IRelayCommand ShowMoreCommand { get; }
        public IRelayCommand ShowLessCommand { get; }
        public SessionShowMoreRow(string group)
        {
            GroupName = group;
            ShowMoreCommand = new RelayCommand(() => ShowMoreRequested?.Invoke());
            ShowLessCommand = new RelayCommand(() => ShowLessRequested?.Invoke());
        }
    }

    /// <summary>Section header injected between groups in the sessions
    /// ListBox. Clickable: toggles whether the sessions under the header
    /// are visible. Collapsed state lives on the ChatViewModel so it
    /// survives session-list rebuilds.</summary>
    internal sealed partial class SessionGroupHeaderRow : ObservableObject
    {
        // Observable because the instance is cached per group and updated in
        // place on every rebuild rather than replaced.
        [ObservableProperty] private string groupName = "";
        [ObservableProperty] private bool isRunning;
        [ObservableProperty] private bool isActive;

        /// <summary>UI binding for the chevron glyph + the row visibility
        /// of the sessions below this header.</summary>
        [ObservableProperty] private bool isCollapsed;

        /// <summary>Number of sessions currently grouped under this header.
        /// Shown as a small muted count on the right of the chevron so the
        /// user knows how many are hidden when collapsed.</summary>
        [ObservableProperty] private int sessionCount;

        public Action? ToggleRequested { get; set; }

        [RelayCommand]
        private void Toggle()
        {
            IsCollapsed = !IsCollapsed;
            ToggleRequested?.Invoke();
        }
    }

    /// <summary>
    /// Single row in the chat transcript. Wraps a <see cref="ChatMessage"/> and
    /// pre-splits its blocks into "thinking" (non-final) and the single FinalAnswer
    /// so the XAML can render the collapsible timeline + answer panel separately.
    /// </summary>
    internal sealed partial class ChatMessageRow : ObservableObject
    {
        public ChatMessage Source { get; }
        public ChatMessageRole Role => Source.Role;
        public string Text => Source.Text;
        public bool IsStreaming { get; }
        public bool IsSteering => Source.IsSteering;

        /// <summary>What this row was built from; <see cref="ChatViewModel"/>
        /// rebuilds the row when the model's current values differ.</summary>
        public ChatRowSnapshot Snapshot { get; private set; }

        public static ChatRowSnapshot SnapshotOf(ChatMessage m, bool isStreaming) => new(
            m.Id, isStreaming, m.Blocks.Count, ChatRowRefresh.ContentRevision(m.Blocks), m.SteeringState, m.SteeringFailureReason, m.SteeringUnconfirmed);

        public string? SteeringFailureReason => Snapshot.SteeringFailureReason;
        private SteeringBubbleState SteeringState =>
            SteeringPresentation.Effective(Snapshot.SteeringState, Snapshot.SteeringFailureReason);

        public bool IsSteeringFailed => IsSteering && SteeringState == SteeringBubbleState.Failed;
        /// <summary>Only once the server reports it applied (or a legacy receipt).</summary>
        public bool IsSteeringAccepted => IsSteering && SteeringState == SteeringBubbleState.Applied;
        /// <summary>Sent or queued; neither failed nor applied yet.</summary>
        public bool IsSteeringInFlight =>
            IsSteering && SteeringState is SteeringBubbleState.Pending or SteeringBubbleState.Received;
        public string SteeringStatusText =>
            SteeringPresentation.StatusText(Snapshot.SteeringState, Snapshot.SteeringFailureReason, Snapshot.SteeringUnconfirmed);
        public string SteeringFailureText => SteeringStatusText;

        public bool IsUser => Role == ChatMessageRole.User;
        public bool IsAssistant => Role == ChatMessageRole.Assistant;
        public bool IsSystem => Role == ChatMessageRole.System;

        public bool HasPlainText => !string.IsNullOrWhiteSpace(Text);

        public IReadOnlyList<ChatBlockRow> SkillNotices { get; }
        public IReadOnlyList<ChatBlockRow> ProgressMilestones { get; }
        public IReadOnlyList<ChatBlockRow> ToolActivities { get; }
        public bool HasProgressMilestones => ProgressMilestones.Count > 0;
        public bool HasToolActivities => ToolActivities.Count > 0;
        public IEnumerable<ChatBlockRow> VisibleToolActivities => ToolActivities.Skip(ToolActivityPagination.StartIndex(ToolActivities.Count, VisibleToolCount));
        public bool CanShowLessTools => VisibleToolCount > ToolActivityPagination.PageSize;
        public bool IsTurnInProgress => IsAssistant && IsStreaming && !HasFinalAnswer;
        public bool IsToolRunning => ToolActivities.Any(tool => tool.IsActive);
        public bool HasMoreToolActivities => ToolActivityPagination.StartIndex(ToolActivities.Count, VisibleToolCount) > 0;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(VisibleToolActivities))]
        [NotifyPropertyChangedFor(nameof(HasMoreToolActivities))]
        [NotifyPropertyChangedFor(nameof(CanShowLessTools))]
        [NotifyCanExecuteChangedFor(nameof(ShowLessToolsCommand))]
        [NotifyCanExecuteChangedFor(nameof(ShowMoreToolsCommand))]
        private int visibleToolCount = ToolActivityPagination.PageSize;

        [RelayCommand(CanExecute = nameof(HasMoreToolActivities))]
        private void ShowMoreTools() => VisibleToolCount = ToolActivityPagination.NextCount(ToolActivities.Count, VisibleToolCount);
        [RelayCommand(CanExecute = nameof(CanShowLessTools))]
        private void ShowLessTools() => VisibleToolCount = ToolActivityPagination.PageSize;

        public string ToolDisclosureCommand
        {
            get
            {
                string command = ToolActivities.LastOrDefault(tool => tool.Kind == ChatBlockKind.ShellCommand)?.Text ?? "";
                return command.Length <= 240 ? command : command[..240] + "…";
            }
        }
        public bool HasToolDisclosureCommand => ToolDisclosureCommand.Length > 0;
        public string ToolDisclosureLabel => (ToolActivities.LastOrDefault(tool => tool.IsActive) ?? ToolActivities.LastOrDefault())?.ToolStatusLabel ?? "Tool activity";
        public IEnumerable<ChatBlockRow> ProgressRows => TimelineBlocks.Where(block => block.IsReasoning);
        public bool HasSkillNotices => SkillNotices.Count > 0;
        public IReadOnlyList<ChatBlockRow> TimelineBlocks { get; }
        public IReadOnlyList<ChatBlockRow> ThinkingBlocks { get; }
        public IReadOnlyList<ChatBlockRow> ChangeBlocks { get; private set; }
        private (Guid Id, string Text)[] _contentBlocks = Array.Empty<(Guid, string)>();
        public ChatBlockRow? FinalAnswer { get; }

        public bool HasThinking => ThinkingBlocks.Count > 0;
        public bool HasChanges => ChangeBlocks.Count > 0;
        public bool HasFinalAnswer => FinalAnswer is not null;
        public bool IsAwaitingTool => IsAssistant && ChatThinkingPresentation.IsAwaitingTool(Source.Blocks.Select(b => b.Kind), IsStreaming);

        public string ThinkingHeaderText =>
            IsStreaming
                ? "Thinking…"
                : ThinkingBlocks.Count switch
                {
                    0 => "Thought",
                    1 => "Thought for 1 step",
                    int n => $"Thought for {n} steps",
                };

        [ObservableProperty] private bool isThinkingExpanded;
        [ObservableProperty] private bool isToolsExpanded;

        [ObservableProperty] private bool justCopied;

        [RelayCommand]
        private void ToggleThinkingExpanded() => IsThinkingExpanded = !IsThinkingExpanded;

        [RelayCommand]
        private void ToggleToolsExpanded() => IsToolsExpanded = !IsToolsExpanded;

        /// <summary>
        /// Copies the user-visible text of this row to the clipboard:
        /// the message body for user turns, the final-answer text for
        /// assistant turns. Briefly flips <see cref="JustCopied"/> so the
        /// XAML can swap the icon to a checkmark for two seconds.
        /// </summary>
        [RelayCommand]
        private void CopyVisibleText()
        {
            string? text = IsUser
                ? Text
                : (FinalAnswer?.Text ?? Text);
            if (string.IsNullOrEmpty(text)) return;

            try { System.Windows.Clipboard.SetText(text); }
            catch { /* clipboard can throw transiently — swallow */ }

            JustCopied = true;
            var timer = new System.Windows.Threading.DispatcherTimer
            {
                Interval = System.TimeSpan.FromSeconds(2),
            };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                JustCopied = false;
            };
            timer.Start();
        }

        private ChatMessageRow(ChatMessage source, bool isStreaming)
        {
            Source = source;
            IsStreaming = isStreaming;
            Snapshot = SnapshotOf(source, isStreaming);
            _contentBlocks = source.Blocks.Where(b => b.Kind is not (ChatBlockKind.LiveDiff or ChatBlockKind.SessionDiff)).Select(b => (b.Id, b.Text)).ToArray();
            var skills = new List<ChatBlockRow>();
            var milestones = new List<ChatBlockRow>();
            var tools = new List<ChatBlockRow>();
            var timeline = new List<ChatBlockRow>();
            var thinking = new List<ChatBlockRow>();
            var changes = new List<ChatBlockRow>();
            ChatBlockRow? final = null;
            int activeTool = ChatThinkingPresentation.ActiveToolIndex(source.Blocks.Select(b => b.Kind).ToArray(), isStreaming);
            for (int i = 0; i < source.Blocks.Count; i++)
            {
                var b = source.Blocks[i];
                var row = new ChatBlockRow(b, i == activeTool);
                if (!row.IsSkillNotice && ChatThinkingPresentation.IsTimelineActivity(b.Kind)
                    && (row.IsToolActivity || !string.IsNullOrWhiteSpace(row.ReasoningText)))
                    timeline.Add(row);
                if (row.IsSkillNotice)
                    skills.Add(row);
                else if (row.IsProgressMilestone)
                    milestones.Add(row);
                else if (row.IsToolActivity)
                    tools.Add(row);
                else if (b.Kind == ChatBlockKind.FinalAnswer && final is null)
                    final = row;
                else if (b.Kind is ChatBlockKind.SessionDiff or ChatBlockKind.LiveDiff)
                    changes.Add(row);
                else
                    thinking.Add(row);
            }
            SkillNotices = skills;
            ProgressMilestones = milestones;
            ToolActivities = tools;
            TimelineBlocks = timeline;
            ThinkingBlocks = thinking;
            ChangeBlocks = changes;
            FinalAnswer = final;
        }

        // Diff-only updates must not recreate selected tool text or steal focus.
        internal bool TryUpdateChanges(ChatMessage source, bool streaming)
        {
            if (streaming != IsStreaming || source.Id != Source.Id) return false;
            var ids = source.Blocks.Where(b => b.Kind is not (ChatBlockKind.LiveDiff or ChatBlockKind.SessionDiff)).Select(b => (b.Id, b.Text));
            if (!_contentBlocks.SequenceEqual(ids)) return false;
            var next = SnapshotOf(source, streaming);
            if (Snapshot.SteeringState != next.SteeringState || Snapshot.SteeringFailureReason != next.SteeringFailureReason || Snapshot.SteeringUnconfirmed != next.SteeringUnconfirmed) return false;
            ChangeBlocks = source.Blocks.Where(b => b.Kind is ChatBlockKind.LiveDiff or ChatBlockKind.SessionDiff).Select(b => new ChatBlockRow(b)).ToArray();
            Snapshot = next;
            OnPropertyChanged(nameof(ChangeBlocks));
            OnPropertyChanged(nameof(HasChanges));
            return true;
        }

        public static ChatMessageRow Create(ChatMessage m, bool isStreaming = false) => new(m, isStreaming);
    }

    /// <summary>
    /// One streamed block. Holds per-kind icon + accent metadata so the XAML
    /// timeline row can stay declarative.
    /// </summary>
    internal sealed partial class ChatBlockRow : ObservableObject
    {
        public ChatBlock Source { get; }
        public ChatBlockKind Kind => Source.Kind;
        public string Text => Source.Text;
        public bool IsActive { get; }

        [ObservableProperty] private bool isExpanded;

        /// <summary>Live Skills notice (marked by ChatSessionRunner). Shown
        /// with a neutral "Skills" label instead of "Reasoning".</summary>
        public bool IsSkillNotice { get; }

        public string Label => IsSkillNotice ? "Skills" : Kind switch
        {
            ChatBlockKind.AgentReasoning => "Reasoning",
            ChatBlockKind.ShellCommand => "Command",
            ChatBlockKind.TerminalOutput => "Output",
            ChatBlockKind.WebCall => "Web Search",
            ChatBlockKind.McpCall => "MCP Call",
            ChatBlockKind.GenericTool => "Tool activity",
            ChatBlockKind.ImageRendering => "Image",
            ChatBlockKind.SessionDiff => "Changes",
            ChatBlockKind.LiveDiff => "Changes",
            ChatBlockKind.FinalAnswer => "Answer",
            _ => Kind.ToString(),
        };

        /// <summary>Fluent system icon name for the block kind.</summary>
        public string IconGlyph => IsSkillNotice ? "Info24" : Kind switch
        {
            ChatBlockKind.AgentReasoning => "BrainCircuit24",
            ChatBlockKind.ShellCommand => "WindowConsole20",
            ChatBlockKind.TerminalOutput => "WindowDevTools20",
            ChatBlockKind.WebCall => "Globe24",
            ChatBlockKind.McpCall => "Server24",
            ChatBlockKind.GenericTool => "WindowDevTools20",
            ChatBlockKind.ImageRendering => "Image24",
            ChatBlockKind.SessionDiff => "DocumentEdit24",
            ChatBlockKind.LiveDiff => "DocumentEdit24",
            ChatBlockKind.FinalAnswer => "CheckmarkCircle24",
            _ => "Circle24",
        };

        /// <summary>Concise preview for raw tool/script blocks.</summary>
        public string Summary => AgentTimelineSummarizer.CollapsedSummary(Kind, Text);

        /// <summary>Expanded detail still shows a readable summary, not raw
        /// payload text. A Skills notice expands to its full sanitized line so
        /// every applied skill name is visible (collapsed stays a preview).</summary>
        public string ExpandedSummary => IsSkillNotice
            ? SkillNoticeDisplay.Expanded(Text)
            : AgentTimelineSummarizer.ExpandedSummary(Kind, Text);

        public Brush AccentBrush => IsSkillNotice ? GetBrush("Nord.SecondaryTextBrush") : Kind switch
        {
            ChatBlockKind.AgentReasoning => GetBrush("Nord.AccentPurpleBrush"),
            ChatBlockKind.ShellCommand => GetBrush("Nord.AccentBrush"),
            ChatBlockKind.TerminalOutput => GetBrush("Nord.SecondaryTextBrush"),
            ChatBlockKind.WebCall => GetBrush("Nord.AccentBlueBrush"),
            ChatBlockKind.McpCall => GetBrush("Nord.AccentAmberBrush"),
            ChatBlockKind.ImageRendering => GetBrush("Nord.AccentGreenBrush"),
            ChatBlockKind.SessionDiff => GetBrush("Nord.AccentBlueBrush"),
            ChatBlockKind.FinalAnswer => GetBrush("Nord.AccentGreenBrush"),
            _ => GetBrush("Nord.SecondaryTextBrush"),
        };

        public bool IsProgressMilestone => Kind == ChatBlockKind.AgentReasoning && !IsSkillNotice && ProgressMilestoneText.TrySanitizeReasoning(Text, out _);
        public string ReasoningText => ProgressMilestoneText.TrySanitizeReasoning(Text, out string prose) ? prose : "";
        public string ProgressText => ProgressMilestoneText.TrySanitizeReasoning(Text, out string text) ? text : "";
        public bool IsToolActivity => ChatThinkingPresentation.IsToolActivity(Kind);
        public string ToolStatusLabel => ToolActivityPresentation.Label(Kind, Text, IsActive);
        public bool IsCode => Kind is ChatBlockKind.ShellCommand or ChatBlockKind.TerminalOutput;
        public bool IsReasoning => Kind == ChatBlockKind.AgentReasoning && !IsSkillNotice;
        public bool IsFinalAnswer => Kind == ChatBlockKind.FinalAnswer;
        public bool IsExternalCall => Kind is ChatBlockKind.WebCall or ChatBlockKind.McpCall or ChatBlockKind.GenericTool;
        public bool IsImage => Kind == ChatBlockKind.ImageRendering;
        public bool IsSessionDiff => Kind == ChatBlockKind.SessionDiff;
        public bool IsLiveDiff => Kind == ChatBlockKind.LiveDiff;
        public string LiveDiffStatus => Source.LiveDiff?.StatusText ?? "Checking changes.";
        public string LiveDiffDetail => Source.LiveDiff?.Detail ?? "";
        public string DiffDetail => Source.SessionDiff?.Detail ?? "Saved changes";
        public string ChangesTitle => Source.LiveDiff?.StatusText ?? (Source.SessionDiff?.HasIncompleteCoverage == true ? "Capture incomplete" : "Saved changes");
        public string ChangesDetail => IsLiveDiff ? LiveDiffDetail : DiffDetail;
        public bool CanOpenChanges => Source.LiveDiff is not null || Source.SessionDiff is { IsViewable: true };

        [RelayCommand(CanExecute = nameof(CanOpenChanges))]
        private void OpenChanges()
        {
            string? sessionId = ChatModel.Shared.ActiveSessionId;
            if (string.IsNullOrWhiteSpace(sessionId)) return;
            if (Source.LiveDiff is { } live)
                new LiveDiffWindow(sessionId, live) { Owner = System.Windows.Application.Current.MainWindow }.Show();
            else if (Source.SessionDiff is { IsViewable: true } diff)
                new SessionDiffWindow(sessionId, diff) { Owner = System.Windows.Application.Current.MainWindow }.Show();
        }

        public ChatBlockRow(ChatBlock source, bool isActive = false)
        {
            Source = source;
            IsActive = isActive;
            IsSkillNotice = SkillNoticeBlocks.IsNotice(source);
        }

        [RelayCommand]
        private void Toggle() => IsExpanded = !IsExpanded;

        private static Brush GetBrush(string key) =>
            (Brush)System.Windows.Application.Current.Resources[key];
    }
}
