using System;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using OmniKey.Windows;
using OmniKey.Windows.Controls;
using OmniKey.Windows.Diffs;
using OmniKey.Windows.Views;
using Wpf.Ui.Appearance;

internal static partial class Program
{
    private static void ExerciseDiffViewer(App app)
    {
        var converter = new OmniKey.Windows.Converters.WebViewBackgroundConverter();
        foreach (byte alpha in new byte[] { 0, 1, 230, 254, 255 })
        {
            var color = (System.Drawing.Color)converter.Convert(Color.FromArgb(alpha, 30, 30, 32),
                typeof(System.Drawing.Color), null!, System.Globalization.CultureInfo.InvariantCulture);
            if (color.A != 255 || color.R != 30 || color.G != 30 || color.B != 32)
                throw new Exception("WebView2 background must be opaque and retain theme RGB.");
        }
        if (DiffViewerError.Message(new ArgumentException()).Contains("Runtime") ||
            !DiffViewerError.Message(new WebView2RuntimeNotFoundException()).Contains("Runtime") ||
            !DiffViewerError.Message(new System.Net.Http.HttpRequestException()).Contains("backend") ||
            !DiffViewerError.Message(new System.Threading.Tasks.TaskCanceledException()).Contains("timed out"))
            throw new Exception("Diff errors must distinguish runtime, backend and timeout failures.");
        using var panel = new ChatDiffPanel();
        var host = new Window { Width = 250, Height = 420, Content = panel, ShowInTaskbar = false };
        var saved = new SessionDiffWindow(Guid.NewGuid().ToString(), new SavedSessionDiff());
        var browser = (WebView2)panel.FindName("Browser");
        var search = (Wpf.Ui.Controls.TextBox)panel.FindName("FileSearch");
        var layout = (ComboBox)panel.FindName("LayoutPicker");
        try
        {
            foreach (var theme in new[] { ApplicationTheme.Dark, ApplicationTheme.Light })
            {
                app.Theme.SetPreference(theme);
                host.Show();
                saved.Show();
                Pump();
                CheckDiffSurface(panel);
                CheckDiffSurface(saved);
                if (browser.CoreWebView2 is null) InitializeDiffBrowser(panel);
                if (((WebView2)saved.FindName("Browser")).CoreWebView2 is null) InitializeDiffBrowser(saved);
                CheckDiffSurface(panel);
                CheckDiffSurface(saved);
                var origin = search.TranslatePoint(new Point(0, 0), panel);
                var layoutOrigin = layout.TranslatePoint(new Point(0, 0), panel);
                if (search.Icon is null || search.ActualHeight != layout.ActualHeight || origin.Y != layoutOrigin.Y ||
                    origin.X < layoutOrigin.X + layout.ActualWidth || search.ActualWidth < 100 ||
                    AutomationProperties.GetName(search) != "Filter changed files" || AutomationProperties.GetName(layout) != "Diff layout")
                    throw new Exception($"Diff toolbar is misaligned or inaccessible in {theme} mode.");
            }
            if (Environment.GetEnvironmentVariable("OMNIKEY_SMOKE_DIFF_SESSION") is { Length: > 0 } session &&
                Environment.GetEnvironmentVariable("OMNIKEY_SMOKE_DIFF_ID") is { Length: > 0 } diffId)
            {
                panel.Show(new DiffPanelSelection(session, new SavedSessionDiff { id = diffId, repository_count = 1, file_count = 1 }, null));
                var status = (TextBlock)panel.FindName("Status");
                var deadline = DateTime.UtcNow.AddSeconds(30);
                while (!browser.IsVisible && !status.Text.StartsWith("Cannot") && DateTime.UtcNow < deadline) Pump();
                if (!browser.IsVisible) throw new Exception("Session diff failed: " + status.Text);
                Console.WriteLine("PASS: actual session diff loaded through the production panel path.");
                panel.Clear();
            }
            CheckDiffDocument(app, panel, browser, search);
            ExerciseDiffRegressions(app);
            Console.WriteLine("PASS: diff background in both themes, toolbar at narrow width, first-click collapse and live filtering in WebView2.");
        }
        finally { host.Close(); saved.Close(); }
    }

    private static void CheckDiffSurface(FrameworkElement viewer)
    {
        var browser = (WebView2)viewer.FindName("Browser");
        var surface = (Border)viewer.FindName("DiffSurface");
        if (browser.Visibility != Visibility.Hidden || surface.Background is not SolidColorBrush brush ||
            browser.DefaultBackgroundColor.ToArgb() != unchecked((int)0xFF000000 | brush.Color.R << 16 | brush.Color.G << 8 | brush.Color.B))
            throw new Exception($"The idle WebView2 surface did not match the active theme: {viewer.GetType().Name} {browser.Visibility} {browser.DefaultBackgroundColor} vs {surface.Background}.");
    }
    private static void CheckDiffDocument(App app, ChatDiffPanel panel, WebView2 browser, Wpf.Ui.Controls.TextBox search)
    {
        app.Theme.SetPreference(ApplicationTheme.Light);
        if (browser.CoreWebView2 is null) InitializeDiffBrowser(panel);
        CheckDiffSurface(panel);
        var button = (Button)panel.FindName("AllFilesButton");
        typeof(ChatDiffPanel).GetField("_selection", All)!.SetValue(panel, new DiffPanelSelection("fixture", null, null));
        var navigation = (DiffViewerNavigation)typeof(ChatDiffPanel).GetField("_navigation", All)!.GetValue(panel)!;
        navigation.Show(browser.CoreWebView2!, "<section class='repo'><details class='file' open><summary>alpha.cs</summary></details><details class='file'><summary>beta.cs</summary></details></section>");
        WaitForDiff(() => button.IsEnabled && browser.IsVisible);
        var invoke = (IInvokeProvider)new ButtonAutomationPeer(button).GetPattern(PatternInterface.Invoke);
        if (AutomationProperties.GetName(button) != "Collapse all files") throw new Exception("Initial action did not reflect the document.");
        invoke.Invoke();
        WaitForDiff(() => AutomationProperties.GetName(button) == "Expand all files");
        CheckCount("details.file[open]", "0");
        invoke.Invoke();
        WaitForDiff(() => AutomationProperties.GetName(button) == "Collapse all files");
        CheckCount("details.file[open]", "2");
        search.Text = "beta";
        Pump();
        CheckCount("details.file:not([hidden])", "1");

        void CheckCount(string selector, string expected)
        {
            var result = browser.ExecuteScriptAsync($"document.querySelectorAll('{selector}').length");
            WaitForDiff(() => result.IsCompleted);
            if (result.GetAwaiter().GetResult() != expected) throw new Exception($"Unexpected file count for {selector}.");
        }
    }

    private static void InitializeDiffBrowser(FrameworkElement viewer)
    {
        var field = viewer.GetType().GetField(viewer is ChatDiffPanel ? "_initialization" : "_initialize", All)!;
        var initialize = (System.Threading.Tasks.Task?)field.GetValue(viewer)
            ?? (System.Threading.Tasks.Task)viewer.GetType().GetMethod("InitializeBrowserAsync", All)!.Invoke(viewer, null)!;
        field.SetValue(viewer, initialize);
        WaitForDiff(() => initialize.IsCompleted);
        initialize.GetAwaiter().GetResult();
    }

    private static void WaitForDiff(Func<bool> predicate)
    {
        for (int i = 0; i < 20 && !predicate(); i++) Pump();
        if (!predicate()) throw new TimeoutException("The diff viewer did not reach the expected UI state.");
    }
}
