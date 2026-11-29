using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using OmniKey.Windows.Diffs;

namespace OmniKey.Windows.Views;

public partial class SessionDiffWindow : Window
{
    private readonly string _sessionId;
    private readonly string _diffId;
    private bool _loaded;
    private bool _closed;
    private int _requestVersion;
    private CancellationTokenSource? _request;
    private Task? _initialize;
    private bool _allowInlineNavigation;

    internal SessionDiffWindow(string sessionId, SavedSessionDiff diff)
    {
        InitializeComponent();
        _sessionId = sessionId; _diffId = diff.id;
        Title = $"OmniKey AI — {diff.Detail}";
        Loaded += async (_, _) => { _loaded = true; await LoadDiffAsync(); };
        Closed += (_, _) => { _closed = true; ++_requestVersion; _request?.Cancel(); Browser.Dispose(); };
    }

    private async void OnLayoutChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loaded) await LoadDiffAsync();
    }
    private async void OnRetry(object sender, RoutedEventArgs e) => await LoadDiffAsync();

    private async Task InitializeBrowserAsync()
    {
        string cache = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OmniKey", "DiffViewer");
        var environment = await CoreWebView2Environment.CreateAsync(null, cache);
        if (_closed) return;
        await Browser.EnsureCoreWebView2Async(environment);
        if (_closed) return;
        Browser.CoreWebView2.Settings.AreDevToolsEnabled = false;
        Browser.CoreWebView2.Settings.AreDefaultContextMenusEnabled = false;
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

    private async Task LoadDiffAsync()
    {
        if (_closed) return;
        int version = ++_requestVersion;
        _request?.Cancel();
        using var request = new CancellationTokenSource();
        _request = request;
        string layout = (LayoutPicker.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "unified";
        StatusText.Text = "Loading saved changes…";
        ErrorText.Text = "";
        try
        {
            await (_initialize ??= InitializeBrowserAsync());
            if (_closed || version != _requestVersion) return;
            var background = TryFindResource("Nord.EditorBackgroundBrush") as SolidColorBrush;
            bool light = background is not null && (background.Color.R + background.Color.G + background.Color.B) > 384;
            SessionDiffDocument document = await new SessionDiffService().FetchAsync(_sessionId, _diffId, light ? "light" : "dark", layout, request.Token);
            if (_closed || version != _requestVersion) return;
            _allowInlineNavigation = true; Browser.NavigateToString(document.Html);
            Browser.Visibility = Visibility.Visible;
            StatusText.Text = $"+{document.Added}  −{document.Deleted}";
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (_closed || version != _requestVersion) return;
            if (_initialize?.IsFaulted == true) _initialize = null;
            Browser.Visibility = Visibility.Hidden;
            StatusText.Text = "Changes unavailable";
            ErrorText.Text = ex is SessionDiffException ? ex.Message : "Could not display changes. Ensure Microsoft Edge WebView2 Runtime is installed, then retry.";
        }
        finally { if (ReferenceEquals(_request, request)) _request = null; }
    }
}
