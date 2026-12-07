using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using OmniKey.Windows.Diffs;

namespace OmniKey.Windows.Controls;

public partial class ChatDiffPanel : UserControl, IDisposable
{
    private DiffPanelSelection? _selection;
    private CancellationTokenSource? _request;
    private Task? _initialization;
    private readonly DiffViewerNavigation _navigation = new();
    private bool _disposed;
    private int _revision;
    private string? _displayedSession;
    private string? _turnKey;
    private readonly SessionDiffService _service;
    private readonly DiffLayoutPreference _layoutPreference;
    private (DiffPanelSelection Selection, string Theme, string Layout)? _pending;
    private bool _rendering;
    private string? _activeGroup;
    private string? _readingState;
    private bool _documentReady;
    private TaskCompletionSource? _documentLoaded;
    private AppTheme? _theme;
    private string Theme => TryFindResource("Nord.EditorBackgroundBrush") is SolidColorBrush b && b.Color.R + b.Color.G + b.Color.B > 384 ? "light" : "dark";
    private string Layout => (LayoutPicker.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "unified";
    private int _documentRevision;
    private readonly DispatcherTimer _filterDebounce = new() { Interval = TimeSpan.FromMilliseconds(120) };
    public event EventHandler? CloseRequested;

    public ChatDiffPanel() : this(new SessionDiffService(), new DiffLayoutPreference()) { }

    internal ChatDiffPanel(SessionDiffService service, DiffLayoutPreference preference)
    {
        _service = service;
        _layoutPreference = preference;
        InitializeComponent();
        LayoutPicker.SelectedIndex = preference.Read() == "split" ? 1 : 0;
        _filterDebounce.Tick += async (_, _) => { _filterDebounce.Stop(); await ApplyFilterAsync(); };
        Loaded += async (_, _) =>
        {
            _theme = (Application.Current as App)?.Theme;
            if (_theme is not null) _theme.Changed += ThemeChanged;
            if (_selection is not null) await RenderAsync();
        };
        Unloaded += (_, _) =>
        {
            if (_theme is not null) _theme.Changed -= ThemeChanged;
            _theme = null;
            _pending = null; _request?.Cancel(); _filterDebounce.Stop(); ++_revision;
        };
    }

    internal void Show(DiffPanelSelection selection)
    {
        if (_disposed || selection.Key == _selection?.Key && selection.Identity == _selection.Identity) return;
        string turnKey = selection.Identity;
        if (turnKey != _turnKey) { Clear(); _turnKey = turnKey; }
        _selection = selection;
        if (IsLoaded) _ = RenderAsync();
    }

    internal void Clear()
    {
        _request?.Cancel(); ++_revision; _selection = null; _displayedSession = null; _turnKey = null;
        _filterDebounce.Stop();
        FileSearch.Clear();
        _readingState = null; _documentReady = false; _pending = null; _activeGroup = null;
        _navigation.Invalidate();
        UpdateAllFilesButton(null);
        Browser.Visibility = Visibility.Hidden;
        ++_documentRevision;
        Notice.Text = "Select a turn to view changes."; Notice.Visibility = Visibility.Visible;
    }

    private async Task InitializeBrowserAsync()
    {
        string cache = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OmniKey", "DiffViewer");
        var environment = await CoreWebView2Environment.CreateAsync(null, cache);
        if (_disposed) return;
        await Browser.EnsureCoreWebView2Async(environment);
        if (_disposed) return;
        Browser.CoreWebView2.Settings.AreDevToolsEnabled = false;
        Browser.CoreWebView2.Settings.AreDefaultContextMenusEnabled = false;
        Browser.CoreWebView2.NavigationCompleted += async (_, e) =>
        {
            if (_disposed || _selection is null || e.NavigationId != _navigation.CurrentNavigationId) return;
            if (!e.IsSuccess)
            {
                _documentLoaded?.TrySetException(new SessionDiffException("The diff document could not be loaded. Retry."));
                return;
            }
            int documentRevision = _documentRevision;
            try
            {
                await Browser.ExecuteScriptAsync(DiffViewerScript.EnhanceScrolling);
                if (_disposed || documentRevision != _documentRevision) return;
                await ApplyFilterAsync();
                if (_disposed || documentRevision != _documentRevision) return;
                if (_readingState is { } state)
                    await Browser.ExecuteScriptAsync(DiffViewerScript.RestoreState(state));
                if (_disposed || documentRevision != _documentRevision) return;
                bool? open = ReadExpansionState(await Browser.ExecuteScriptAsync(DiffViewerScript.FileExpansionState));
                if (!_disposed && documentRevision == _documentRevision)
                {
                    _documentReady = true;
                    UpdateAllFilesButton(open);
                    Browser.Visibility = Visibility.Visible;
                    Notice.Visibility = Visibility.Collapsed;
                    _documentLoaded?.TrySetResult();
                }
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException or ObjectDisposedException)
            {
                if (!_disposed && documentRevision == _documentRevision) _documentLoaded?.TrySetException(ex);
            }
        };
        _navigation.Attach(Browser.CoreWebView2, environment);
    }

    private void ThemeChanged(object? sender, EventArgs e) { if (IsLoaded && !_disposed) _ = RenderAsync(); }

    // Serial native render pump: revisions replace only the pending slot, not an in-flight
    // same-source/style request. Source/style/close invalidations still cancel immediately.
    private async Task RenderAsync()
    {
        if (_disposed || _selection is not { } selected) return;
        string group = selected.Identity + ":" + Theme + ":" + Layout + ":" + selected.UseSaved;
        _pending = (selected, Theme, Layout);
        if (_rendering)
        {
            if (_activeGroup != group) { ++_revision; _request?.Cancel(); }
            return;
        }
        _rendering = true;
        try
        {
            while (!_disposed && _pending is { } next)
            {
                _pending = null;
                _activeGroup = next.Selection.Identity + ":" + next.Theme + ":" + next.Layout + ":" + next.Selection.UseSaved;
                await RenderOneAsync(next.Selection, next.Theme, next.Layout);
            }
        }
        finally { _rendering = false; _activeGroup = null; }
    }

    private async Task RenderOneAsync(DiffPanelSelection selected, string theme, string layout)
    {
        int revision = ++_revision;
        using var request = new CancellationTokenSource(); _request = request;
        Status.Text = selected.Status;
        try
        {
            if (!selected.UseSaved && !selected.HasPatch)
            {
                ShowCaptureNotice(selected);
                return;
            }
            Status.Text = "Loading changes…";
            if (_displayedSession != selected.SessionId) { Notice.Text = "Loading changes…"; Notice.Visibility = Visibility.Visible; }
            // Coalesce rapid revisions without clearing a valid displayed document.
            await Task.Delay(180, request.Token);
            await (_initialization ??= InitializeBrowserAsync());
            if (_disposed || revision != _revision) return;

            SessionDiffDocument doc;
            bool usedFallback = false;
            try
            {
                doc = selected.UseSaved
                    ? await _service.FetchAsync(selected.SessionId, selected.Saved!.id, theme, layout, request.Token)
                    : await _service.PreviewAsync(selected.SessionId, selected.Live!, theme, layout, request.Token);
            }
            catch (SessionDiffException) when (selected.UseSaved && selected.HasPatch)
            {
                doc = await _service.PreviewAsync(selected.SessionId, selected.Live!, theme, layout, request.Token);
                usedFallback = true;
            }
            if (_disposed || revision != _revision) return;
            if (_documentReady)
            {
                string capturedState = await Browser.ExecuteScriptAsync(DiffViewerScript.CaptureState);
                if (_disposed || revision != _revision) return;
                _readingState = capturedState;
            }
            if (_disposed || revision != _revision) return;
            _documentReady = false;
            ++_documentRevision;
            UpdateAllFilesButton(null);
            _documentLoaded = new(TaskCreationOptions.RunContinuationsAsynchronously);
            _navigation.Show(Browser.CoreWebView2, doc.Html);
            _displayedSession = selected.SessionId;
            Status.Text = $"{(usedFallback ? "Saved diff unavailable — showing local capture" : selected.Status)} · +{doc.Added} −{doc.Deleted}";
            await _documentLoaded.Task.WaitAsync(TimeSpan.FromSeconds(20), request.Token);
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception ex)
        {
            App.LogException("DiffViewer", ex);
            if (_disposed || revision != _revision) return;
            if (ex is SessionDiffException { IsIncomplete: true } && selected.UseSaved && !selected.HasPatch)
            {
                ShowCaptureNotice(selected);
                return;
            }
            if (_initialization?.IsFaulted == true) _initialization = null;
            Status.Text = DiffViewerError.Message(ex);
            if (_displayedSession != selected.SessionId) { Notice.Text = Status.Text; Notice.Visibility = Visibility.Visible; }
        }
        finally { if (ReferenceEquals(_request, request)) _request = null; }
    }

    private void ShowCaptureNotice(DiffPanelSelection selected)
    {
        ++_documentRevision;
        _documentReady = false; _readingState = null; _navigation.Invalidate();
        Browser.Visibility = Visibility.Hidden;
        UpdateAllFilesButton(null);
        Notice.Visibility = Visibility.Visible;
        Notice.Text = selected.Live?.Detail ?? selected.Saved?.Detail ?? "No file changes captured.";
        Status.Text = selected.Live?.StatusText ?? "Changes unavailable";
    }

    private void FilterChanged(object sender, TextChangedEventArgs e)
    {
        // XAML may raise TextChanged before all named controls are initialized.
        if (_filterDebounce is null || _disposed) return;
        _filterDebounce.Stop(); _filterDebounce.Start();
    }

    private async Task ApplyFilterAsync()
    {
        if (_disposed || Browser.CoreWebView2 is null) return;
        try { await Browser.ExecuteScriptAsync(DiffViewerScript.Filter(FileSearch.Text ?? "")); }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException or ObjectDisposedException) { }
    }

    private static bool? ReadExpansionState(string result) => result switch { "true" => true, "false" => false, _ => null };

    private void UpdateAllFilesButton(bool? anyOpen)
    {
        AllFilesButton.IsEnabled = anyOpen.HasValue;
        string label = anyOpen == true ? "Collapse all files" : "Expand all files";
        AllFilesButton.ToolTip = label;
        System.Windows.Automation.AutomationProperties.SetName(AllFilesButton, label);
        AllFilesIcon.Symbol = anyOpen == true ? Wpf.Ui.Controls.SymbolRegular.ChevronUp24 : Wpf.Ui.Controls.SymbolRegular.ChevronDown24;
    }

    private async void ToggleAllFilesClicked(object sender, RoutedEventArgs e)
    {
        if (_disposed || !AllFilesButton.IsEnabled || Browser.CoreWebView2 is null) return;
        int documentRevision = _documentRevision;
        AllFilesButton.IsEnabled = false;
        try
        {
            bool? expanded = ReadExpansionState(await Browser.ExecuteScriptAsync(DiffViewerScript.ToggleAllFiles));
            if (_disposed || documentRevision != _documentRevision) return;
            UpdateAllFilesButton(expanded);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException or ObjectDisposedException)
        {
            if (!_disposed && documentRevision == _documentRevision) AllFilesButton.IsEnabled = true;
        }
    }

    private async void RetryClicked(object sender, RoutedEventArgs e) => await RenderAsync();
    private async void LayoutChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded || _disposed) return;
        _layoutPreference.Write(Layout);
        await RenderAsync();
    }
    private void CloseClicked(object sender, RoutedEventArgs e) { Clear(); CloseRequested?.Invoke(this, EventArgs.Empty); }
    public void Dispose() { if (_theme is not null) _theme.Changed -= ThemeChanged; _pending = null; _filterDebounce.Stop(); _disposed = true; _request?.Cancel(); ++_revision; Browser.Dispose(); }
}
