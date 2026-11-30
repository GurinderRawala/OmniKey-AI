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
    private bool _allowInlineNavigation;
    private bool _disposed;
    private int _revision;
    private string? _displayedSession;
    private string? _turnKey;
    private bool? _allFilesExpanded;
    private readonly DispatcherTimer _filterDebounce = new() { Interval = TimeSpan.FromMilliseconds(120) };
    public event EventHandler? CloseRequested;

    public ChatDiffPanel()
    {
        InitializeComponent();
        _filterDebounce.Tick += async (_, _) => { _filterDebounce.Stop(); await ApplyFilterAsync(); };
        Loaded += async (_, _) => { if (_selection is not null) await RenderAsync(); };
        Unloaded += (_, _) => { _request?.Cancel(); _filterDebounce.Stop(); ++_revision; };
    }

    internal void Show(DiffPanelSelection selection)
    {
        if (_disposed || selection.Key == _selection?.Key) return;
        string turnKey = selection.SessionId + ":" + (selection.Live?.TurnId ?? selection.Saved?.id);
        if (turnKey != _turnKey) { Clear(); _turnKey = turnKey; }
        _selection = selection;
        if (IsLoaded) _ = RenderAsync();
    }

    internal void Clear()
    {
        _request?.Cancel(); ++_revision; _selection = null; _displayedSession = null; _turnKey = null;
        _filterDebounce.Stop();
        FileSearch.Clear();
        _allFilesExpanded = null;
        UpdateAllFilesButton(false);
        Browser.Visibility = Visibility.Hidden;
        if (Browser.CoreWebView2 is not null) { _allowInlineNavigation = true; Browser.NavigateToString("<html></html>"); }
        Notice.Text = "Select a turn to view changes."; Notice.Visibility = Visibility.Visible;
    }

    private async Task InitializeBrowserAsync()
    {
        string cache = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OmniKey", "DiffViewer");
        var environment = await CoreWebView2Environment.CreateAsync(null, cache);
        if (_disposed) return;
        // WebView2 needs a realized visible host to create its controller.
        Browser.Visibility = Visibility.Visible;
        await Browser.EnsureCoreWebView2Async(environment);
        if (_disposed) return;
        Browser.CoreWebView2.Settings.AreDevToolsEnabled = false;
        Browser.CoreWebView2.Settings.AreDefaultContextMenusEnabled = false;
        Browser.CoreWebView2.NavigationCompleted += async (_, e) =>
        {
            if (_disposed || !e.IsSuccess) return;
            try
            {
                await Browser.ExecuteScriptAsync(DiffViewerScript.EnhanceScrolling);
                await ApplyFilterAsync();
                if (_allFilesExpanded is bool expanded)
                    await Browser.ExecuteScriptAsync(DiffViewerScript.SetAllFilesExpanded(expanded));
                UpdateAllFilesButton(true);
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException or ObjectDisposedException) { }
        };
        Browser.CoreWebView2.NewWindowRequested += (_, e) => e.Handled = true;
        Browser.CoreWebView2.NavigationStarting += (_, e) =>
        {
            bool inline = e.Uri == "about:blank" || e.Uri.StartsWith("data:text/html", StringComparison.OrdinalIgnoreCase);
            e.Cancel = !_allowInlineNavigation || !inline;
            if (!e.Cancel) _allowInlineNavigation = false;
        };
        Browser.CoreWebView2.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
        Browser.CoreWebView2.WebResourceRequested += (_, e) =>
        {
            if (e.Request.Uri.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                e.Response = environment.CreateWebResourceResponse(null, 403, "External resources disabled", "");
        };
    }

    private async Task RenderAsync()
    {
        if (_disposed || _selection is not { } selected) return;
        int revision = ++_revision;
        _request?.Cancel();
        using var request = new CancellationTokenSource(); _request = request;
        Status.Text = selected.Status;
        try
        {
            if (!selected.UseSaved && !selected.HasPatch)
            {
                Browser.Visibility = Visibility.Hidden;
                UpdateAllFilesButton(false);
                Notice.Visibility = Visibility.Visible;
                Notice.Text = selected.Live?.Detail ?? selected.Saved?.Detail ?? "No file changes captured.";
                return;
            }
            Status.Text = "Loading changes…";
            if (_displayedSession != selected.SessionId) { Notice.Text = "Loading changes…"; Notice.Visibility = Visibility.Visible; }
            // Coalesce rapid revisions without clearing a valid displayed document.
            await Task.Delay(180, request.Token);
            await (_initialization ??= InitializeBrowserAsync());
            if (_disposed || revision != _revision) return;
            string theme = TryFindResource("Nord.EditorBackgroundBrush") is SolidColorBrush b && b.Color.R + b.Color.G + b.Color.B > 384 ? "light" : "dark";
            string layout = (LayoutPicker.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "unified";
            var service = new SessionDiffService();
            SessionDiffDocument doc;
            bool usedFallback = false;
            try
            {
                doc = selected.UseSaved
                    ? await service.FetchAsync(selected.SessionId, selected.Saved!.id, theme, layout, request.Token)
                    : await service.PreviewAsync(selected.SessionId, selected.Live!, theme, layout, request.Token);
            }
            catch (SessionDiffException) when (selected.UseSaved && selected.HasPatch)
            {
                doc = await service.PreviewAsync(selected.SessionId, selected.Live!, theme, layout, request.Token);
                usedFallback = true;
            }
            if (_disposed || revision != _revision) return;
            // NavigateToString is limited to 2 MiB by WebView2; report rather than lose old content.
            if (System.Text.Encoding.UTF8.GetByteCount(doc.Html) > 2 * 1024 * 1024)
                throw new SessionDiffException("Rendered diff exceeds the viewer limit. Use a smaller changeset.");
            _allowInlineNavigation = true; Browser.NavigateToString(doc.Html); Browser.Visibility = Visibility.Visible;
            Notice.Visibility = Visibility.Collapsed; _displayedSession = selected.SessionId;
            Status.Text = $"{(usedFallback ? "Saved diff unavailable — showing local capture" : selected.Status)} · +{doc.Added} −{doc.Deleted}";
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (_disposed || revision != _revision) return;
            if (_initialization?.IsFaulted == true) _initialization = null;
            Status.Text = ex is SessionDiffException ? ex.Message : "Cannot display changes. Check WebView2 Runtime and retry.";
            if (_displayedSession != selected.SessionId) { Notice.Text = Status.Text; Notice.Visibility = Visibility.Visible; }
        }
        finally { if (ReferenceEquals(_request, request)) _request = null; }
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

    private void UpdateAllFilesButton(bool enabled)
    {
        AllFilesButton.IsEnabled = enabled;
        string label = _allFilesExpanded == true ? "Collapse all files" : "Expand all files";
        AllFilesButton.ToolTip = label;
        System.Windows.Automation.AutomationProperties.SetName(AllFilesButton, label);
        AllFilesIcon.Symbol = _allFilesExpanded == true ? Wpf.Ui.Controls.SymbolRegular.ChevronUp24 : Wpf.Ui.Controls.SymbolRegular.ChevronDown24;
    }

    private async void ToggleAllFilesClicked(object sender, RoutedEventArgs e)
    {
        if (_disposed || Browser.CoreWebView2 is null) return;
        bool expanded = _allFilesExpanded != true;
        try
        {
            await Browser.ExecuteScriptAsync(DiffViewerScript.SetAllFilesExpanded(expanded));
            _allFilesExpanded = expanded;
            UpdateAllFilesButton(true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException or ObjectDisposedException) { }
    }

    private async void RetryClicked(object sender, RoutedEventArgs e) => await RenderAsync();
    private async void LayoutChanged(object sender, SelectionChangedEventArgs e) { if (IsLoaded) await RenderAsync(); }
    private void CloseClicked(object sender, RoutedEventArgs e) { Clear(); CloseRequested?.Invoke(this, EventArgs.Empty); }
    public void Dispose() { _filterDebounce.Stop(); _disposed = true; _request?.Cancel(); ++_revision; Browser.Dispose(); }
}
