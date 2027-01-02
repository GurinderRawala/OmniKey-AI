using System;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace OmniKey.Windows.ViewModels;

/// <summary>Single application-scoped view-model; page navigation never starts another updater.</summary>
internal partial class UpdatesViewModel : ObservableObject
{
    private static readonly Lazy<UpdatesViewModel> Instance = new(() => new());
    public static UpdatesViewModel Shared => Instance.Value;
    private readonly Updates.DesktopUpdateController _desktop;
    private readonly Updates.UpdatePreferencesStore _store;
    private Updates.UpdatePreferences _preferences;
    private readonly System.Windows.Threading.DispatcherTimer _timer;
    private bool _checking;
    private readonly System.Threading.CancellationTokenSource _shutdown = new();
    public bool CanAutomaticallyUpdateWindows => CanChangePreferences && _desktop.State.Phase != Updates.UpdatePhase.MigrationRequired;
    public bool CanAutomaticallyUpdateBackend => CanChangePreferences && ApiClient.IsSelfHosted && !IsUpdatingBackend;
    private Updates.BackendStage? _stage;
    private bool _automaticStage;
    private DateTimeOffset _nextBackendAttempt;
    private Uri? _stageBackend;
    public bool CanChangePreferences => string.IsNullOrEmpty(PreferenceError);
    partial void OnPreferenceErrorChanged(string value) { OnPropertyChanged(nameof(CanChangePreferences)); OnPropertyChanged(nameof(CanAutomaticallyUpdateBackend)); OnPropertyChanged(nameof(CanAutomaticallyUpdateWindows)); }
    private DateTimeOffset _lastCheck;
    private string? _notificationKey;
    private string? _dismissedInMemory;
    public string CurrentVersion => UpdateChecker.CurrentVersion.ToString(3);
    public string DesktopMessage => _desktop.State.Message;
    public string DesktopVersion => _desktop.State.Release?.Version is { } version ? $"{CurrentVersion} → {version}" : CurrentVersion;
    public string InstalledBackendVersion => _backend?.InstalledVersion ?? "Unknown (installation not verified)";
    public string RunningBackendVersion => _backend?.RunningVersion ?? "Unknown (running daemon metadata unavailable)";
    public string LatestBackendVersion => _backend?.LatestVersion ?? "Unknown (not checked or registry unavailable)";
    public string BackendVersionNotice => "Installed package and running daemon versions can differ. Updating a package does not restart the daemon.";
    public string ReleaseNotes => _desktop.State.Release?.Notes ?? "";
    public int DownloadProgress => _desktop.State.Progress;
    public bool IsDownloading => _desktop.State.Phase == Updates.UpdatePhase.Downloading;
    public bool IsBusy => IsChecking || IsDownloading || IsUpdatingBackend;
    public bool IsChecking => _checking || _desktop.State.Phase == Updates.UpdatePhase.Checking;
    public bool HasWindowsAction => _desktop.State.Phase is Updates.UpdatePhase.Available or Updates.UpdatePhase.Ready or Updates.UpdatePhase.Failed or Updates.UpdatePhase.MigrationRequired;
    public string WindowsActionLabel => _desktop.State.Phase switch
    {
        Updates.UpdatePhase.Ready => "Restart to update",
        Updates.UpdatePhase.MigrationRequired => "Download Windows installer",
        Updates.UpdatePhase.Failed => "Retry Windows update",
        _ => "Update & Restart"
    };
    public bool NotificationVisible => _notificationKey is not null && _notificationKey != (_dismissedInMemory ?? _preferences.DismissedNotification);
    public string NotificationTitle => Updates.UpdateNotification.Title(_desktop.State.Release is not null, HasBackendAction || BackendRestartRequired);
    [ObservableProperty] private string preferenceError = "";
    [ObservableProperty] private string backendMessage = "Backend package has not been checked.";
    [ObservableProperty] private string backendVersions = "Installed: unknown · Running: unknown";
    [ObservableProperty] private bool hasBackendAction;
    [ObservableProperty] private bool backendRestartRequired;
    [ObservableProperty] private bool isUpdatingBackend;
    partial void OnIsUpdatingBackendChanged(bool value) => OnPropertyChanged(nameof(IsBusy));
    private Updates.BackendPackageStatus? _backend;

    private UpdatesViewModel() : this(new Updates.VelopackDesktopUpdateClient(),
        System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OmniKeyAI", "updates.json")) { }

    internal UpdatesViewModel(Updates.IDesktopUpdateClient client, string preferencesPath,
        Func<Task<string?>>? restartBlocker = null, Func<Task>? prepareShutdown = null, Action? exit = null)
    {
        _store = new(preferencesPath);
        try { _preferences = _store.Load(); }
        catch { _preferences = new(); PreferenceError = "Update preferences could not be read. Automatic updates are off. Repair the preferences file before changing settings."; }
        _desktop = new(client, restartBlocker ?? Program.GetUpdateRestartBlockerAsync, prepareShutdown ?? Program.PrepareForUpdateAsync, exit ?? Program.Exit);
        _desktop.Changed += () =>
        {
            var dispatcher = System.Windows.Application.Current?.Dispatcher;
            if (_shutdown.IsCancellationRequested || dispatcher is null || dispatcher.HasShutdownStarted) return;
            if (dispatcher.CheckAccess()) Refresh();
            else dispatcher.BeginInvoke(new Action(() => { if (!_shutdown.IsCancellationRequested && !dispatcher.HasShutdownStarted) Refresh(); }));
        };
        _timer = new(TimeSpan.FromSeconds(30), System.Windows.Threading.DispatcherPriority.Background,
            async (_, _) => await TickAsync(), System.Windows.Application.Current.Dispatcher);
    }

    public bool AutomaticallyUpdateWindows
    {
        get => _preferences.AutomaticallyUpdateWindows;
        set { SavePreferences(() => _preferences.AutomaticallyUpdateWindows = value); OnPropertyChanged(); }
    }
    public bool AutomaticallyUpdateBackend
    {
        get => _preferences.AutomaticallyUpdateBackend;
        set { SavePreferences(() => _preferences.AutomaticallyUpdateBackend = value); OnPropertyChanged(); }
    }
    private bool SavePreferences(Action mutation)
    {
        if (!string.IsNullOrEmpty(PreferenceError)) return false;
        var old = System.Text.Json.JsonSerializer.Serialize(_preferences);
        try { mutation(); _store.Save(_preferences); return true; }
        catch { _preferences = System.Text.Json.JsonSerializer.Deserialize<Updates.UpdatePreferences>(old)!; PreferenceError = "Update preferences could not be saved. Automatic changes are paused; check disk access."; return false; }
    }
    public void Start() { _timer.Start(); _ = CheckForUpdatesAsync(); }
    public void Stop() { _timer.Stop(); _shutdown.Cancel(); if (!IsUpdatingBackend) _stage?.Discard(); }
    public async Task CheckOnLoadAsync()
    {
        if (DateTimeOffset.UtcNow - _lastCheck > TimeSpan.FromMinutes(5)) await CheckForUpdatesAsync();
    }

    private void Refresh()
    {
        if (!IsChecking) _notificationKey = Updates.UpdateNotification.Key(_desktop.State, HasBackendAction ? _backend?.LatestVersion : null, BackendRestartRequired, _backend?.InstalledVersion, _backend?.RunningVersion);
        foreach (var name in new[] { nameof(InstalledBackendVersion), nameof(RunningBackendVersion), nameof(LatestBackendVersion), nameof(DesktopMessage), nameof(DesktopVersion), nameof(ReleaseNotes), nameof(DownloadProgress), nameof(IsDownloading), nameof(IsChecking), nameof(IsBusy), nameof(HasWindowsAction), nameof(WindowsActionLabel), nameof(NotificationVisible), nameof(NotificationTitle), nameof(CanAutomaticallyUpdateBackend), nameof(CanAutomaticallyUpdateWindows) }) OnPropertyChanged(name);
        WindowsUpdateCommand.NotifyCanExecuteChanged();
        UpdateBackendCommand.NotifyCanExecuteChanged();
    }
    [RelayCommand]
    private async Task CheckForUpdatesAsync()
    {
        if (_shutdown.IsCancellationRequested || _checking || IsUpdatingBackend) return;
        _checking = true; Refresh();
        try
        {
            await _desktop.CheckAsync(_shutdown.Token);
            await CheckBackendAsync();
            _lastCheck = DateTimeOffset.UtcNow;
        }
        finally { _checking = false; Refresh(); }
    }
    private async Task TickAsync()
    {
        if (_shutdown.IsCancellationRequested || _checking || IsUpdatingBackend) return;
        if (_stage is not null) await ActivateBackendAsync();
        if (DateTimeOffset.UtcNow - _lastCheck > TimeSpan.FromHours(4)) await CheckForUpdatesAsync();
        if (!string.IsNullOrEmpty(PreferenceError) || _shutdown.IsCancellationRequested || IsUpdatingBackend) return;
        if (AutomaticallyUpdateWindows)
        {
            if (_desktop.State.Phase == Updates.UpdatePhase.Available) await _desktop.DownloadAsync(_shutdown.Token);
            await TryAutomaticRestartAsync();
        }
        if (!_shutdown.IsCancellationRequested && AutomaticallyUpdateBackend && CanUpdateBackend() && DateTimeOffset.UtcNow >= _nextBackendAttempt)
            await DownloadBackendAsync(true);
    }
    internal async Task TryAutomaticRestartAsync()
    {
        if (_shutdown.IsCancellationRequested || IsUpdatingBackend || !AutomaticallyUpdateWindows || !CanChangePreferences ||
            _desktop.State.Phase != Updates.UpdatePhase.Ready ||
            _preferences.LastAutomaticRestartVersion == _desktop.State.Release?.Version) return;
        // Persist before the attempt to prevent loops even if the process exits during scheduling.
        // Only a genuine deferral releases this marker; a failed launch still spent an attempt.
        if (SavePreferences(() => _preferences.LastAutomaticRestartVersion = _desktop.State.Release?.Version))
        {
            var outcome = await _desktop.RestartAsync(() =>
                !_shutdown.IsCancellationRequested && AutomaticallyUpdateWindows && CanChangePreferences);
            if (outcome == Updates.RestartOutcome.Deferred)
                SavePreferences(() => _preferences.LastAutomaticRestartVersion = null);
        }
    }
    private bool CanWindowsUpdate() => HasWindowsAction && !IsBusy;
    [RelayCommand(CanExecute = nameof(CanWindowsUpdate))]
    private async Task WindowsUpdateAsync()
    {
        if (_desktop.State.Phase == Updates.UpdatePhase.MigrationRequired)
        {
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Updates.DesktopUpdateController.InstallerUrl) { UseShellExecute = true }); }
            catch { _desktop.ReportMigrationError(); }
            return;
        }
        if (_desktop.State.Phase == Updates.UpdatePhase.Ready) { await _desktop.RestartAsync(() => !_shutdown.IsCancellationRequested); return; }
        if (_desktop.State.Phase == Updates.UpdatePhase.Failed || _desktop.State.Release is null)
            await _desktop.CheckAsync(_shutdown.Token);
        if (_desktop.State.Phase == Updates.UpdatePhase.Available)
            await _desktop.DownloadAsync(_shutdown.Token);
        if (_desktop.State.Phase == Updates.UpdatePhase.Ready) await _desktop.RestartAsync(() => !_shutdown.IsCancellationRequested);
    }
    private async Task CheckBackendAsync()
    {
        if (_stage is not null) { await ActivateBackendAsync(); return; }
        if (!ApiClient.IsSelfHosted) { BackendMessage = "This backend is managed remotely. Local npm updates do not apply."; HasBackendAction = false; BackendRestartRequired = false; _backend = null; BackendVersions = "No local backend package (remotely managed)"; return; }
        try
        {
            _backend = await Updates.BackendPackageUpdater.CheckAsync(_shutdown.Token);
            BackendVersions = $"Installed: {_backend.InstalledVersion ?? "unknown"} · Running: {_backend.RunningVersion ?? "unknown"} · Latest: {_backend.LatestVersion ?? "unknown"}";
            HasBackendAction = _backend.UpdateAvailable;
            BackendRestartRequired = _backend.RestartRequired;
            BackendMessage = _backend.Message;
        }
        catch (OperationCanceledException) when (_shutdown.IsCancellationRequested) { return; }
        catch { _backend = null; BackendVersions = "Installed: unknown | Running: unknown | Latest: unknown"; BackendRestartRequired = false; BackendMessage = "Cannot verify the running backend and its installation. Check daemon connectivity and npm, then retry. No package was changed."; HasBackendAction = false; }
    }
    private bool CanUpdateBackend() => !_shutdown.IsCancellationRequested && !_checking && _stage is null && HasBackendAction && !IsUpdatingBackend && _backend?.CanUpdate == true;
    [RelayCommand(CanExecute = nameof(CanUpdateBackend))]
    private Task UpdateBackendAsync() => DownloadBackendAsync(false);

    private async Task DownloadBackendAsync(bool automatic)
    {
        if (!CanUpdateBackend() || _backend is null) return;
        IsUpdatingBackend = true; Refresh();
        _nextBackendAttempt = DateTimeOffset.UtcNow.AddHours(4);
        try
        {
            BackendMessage = "Installing the new npm version in a separate folder…";
            _stageBackend = new Uri(ApiClient.BaseUrl);
            _stage = await Updates.BackendPackageUpdater.StageAsync(_backend, _shutdown.Token);
            _automaticStage = automatic;
            HasBackendAction = false;
            BackendMessage = $"Version {_stage.Version} is ready. When idle, stop OmnikeyDaemon and any OmnikeyTelegram service. Keep OmniKey open until installation finishes.";
        }
        catch (Exception) { BackendMessage = "Could not stage the npm update. Check npm access, service ownership and network, then retry. The running package was left in place."; }
        finally { IsUpdatingBackend = false; Refresh(); }
    }

    private async Task ActivateBackendAsync()
    {
        if (_stage is not { } stage || IsUpdatingBackend) return;
        IsUpdatingBackend = true; Refresh();
        try
        {
            if (!ApiClient.IsSelfHosted || _stageBackend != new Uri(ApiClient.BaseUrl) ||
                (_automaticStage && (!AutomaticallyUpdateBackend || !CanChangePreferences)))
            {
                _stage = null;
                await Task.Run(stage.Discard);
                BackendMessage = "Pending backend download discarded. Check for updates to retry.";
                return;
            }
            if (!await Updates.BackendPackageUpdater.TryActivateAsync(stage, _stageBackend!, _shutdown.Token))
            {
                BackendMessage = $"Version {stage.Version} is ready. Stop OmnikeyDaemon and, if installed, OmnikeyTelegram when idle and keep OmniKey open until installation finishes.";
                return;
            }
            _stage = null;
            _backend = new(stage.Version, null, stage.Version, false, true, false, "Installation complete.");
            BackendRestartRequired = true;
            BackendMessage = $"Installed omnikey-cli {stage.Version}. Start the services you stopped to use it.";
        }
        catch (Exception)
        {
            _stage = null;
            await Task.Run(stage.Discard);
            BackendMessage = "Could not activate the staged package. Check the installed version and service status before retrying.";
        }
        finally { IsUpdatingBackend = false; Refresh(); }
    }
    [RelayCommand]
    private void DismissNotification()
    {
        _dismissedInMemory = _notificationKey;
        SavePreferences(() => _preferences.DismissedNotification = _notificationKey);
        OnPropertyChanged(nameof(NotificationVisible));
    }
    [RelayCommand]
    private void OpenUpdates() => Program.ShowMainWindow<Views.Pages.UpdatesPage>();
}
