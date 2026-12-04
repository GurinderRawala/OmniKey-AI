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
        using var panel = new ChatDiffPanel();
        var host = new Window { Width = 250, Height = 420, Content = panel, ShowInTaskbar = false };
        var saved = new SessionDiffWindow(Guid.NewGuid().ToString(), new SavedSessionDiff());
        var browser = (WebView2)panel.FindName("Browser");
        var search = (Wpf.Ui.Controls.TextBox)panel.FindName("FileSearch");
        var layout = (ComboBox)panel.FindName("LayoutPicker");
        try
        {
            foreach (var theme in new[] { ApplicationTheme.Light, ApplicationTheme.Dark })
            {
                app.Theme.SetPreference(theme);
                host.Show();
                Pump();
                CheckDiffSurface(panel);
                CheckDiffSurface(saved);
                var origin = search.TranslatePoint(new Point(0, 0), panel);
                var layoutOrigin = layout.TranslatePoint(new Point(0, 0), panel);
                if (search.Icon is null || search.ActualHeight != layout.ActualHeight || origin.Y != layoutOrigin.Y ||
                    origin.X < layoutOrigin.X + layout.ActualWidth || search.ActualWidth < 100 ||
                    AutomationProperties.GetName(search) != "Filter changed files" || AutomationProperties.GetName(layout) != "Diff layout")
                    throw new Exception($"Diff toolbar is misaligned or inaccessible in {theme} mode.");
            }
            CheckDiffDocument(app, panel, browser, search);
            Console.WriteLine("PASS: diff background in both themes, toolbar at narrow width, first-click collapse and live filtering in WebView2.");
        }
        finally { host.Close(); saved.Close(); }
    }

    private static void CheckDiffSurface(FrameworkElement viewer)
    {
        var browser = (WebView2)viewer.FindName("Browser");
        var surface = (Border)viewer.FindName("DiffSurface");
        if (browser.Visibility != Visibility.Hidden || surface.Background is not SolidColorBrush brush ||
            browser.DefaultBackgroundColor.ToArgb() != (brush.Color.A << 24 | brush.Color.R << 16 | brush.Color.G << 8 | brush.Color.B))
            throw new Exception($"The idle WebView2 surface did not match the active theme: {viewer.GetType().Name} {browser.Visibility} {browser.DefaultBackgroundColor} vs {surface.Background}.");
    }
    private static void CheckDiffDocument(App app, ChatDiffPanel panel, WebView2 browser, Wpf.Ui.Controls.TextBox search)
    {
        app.Theme.SetPreference(ApplicationTheme.Light);
        var initialize = (System.Threading.Tasks.Task)typeof(ChatDiffPanel).GetMethod("InitializeBrowserAsync", All)!.Invoke(panel, null)!;
        for (int i = 0; i < 20 && !initialize.IsCompleted; i++) Pump();
        initialize.GetAwaiter().GetResult();
        CheckDiffSurface(panel);
        var button = (Button)panel.FindName("AllFilesButton");
        typeof(ChatDiffPanel).GetField("_selection", All)!.SetValue(panel, new DiffPanelSelection("fixture", null, null));
        var navigation = (DiffViewerNavigation)typeof(ChatDiffPanel).GetField("_navigation", All)!.GetValue(panel)!;
        navigation.Show(browser.CoreWebView2, "<section class='repo'><details class='file' open><summary>alpha.cs</summary></details><details class='file'><summary>beta.cs</summary></details></section>");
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

    private static void WaitForDiff(Func<bool> predicate)
    {
        for (int i = 0; i < 20 && !predicate(); i++) Pump();
        if (!predicate()) throw new TimeoutException("The diff viewer did not reach the expected UI state.");
    }
}
