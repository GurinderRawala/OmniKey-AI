using System;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using OmniKey.Windows;
using OmniKey.Windows.ViewModels;
using OmniKey.Windows.Views.Pages;
using Wpf.Ui.Appearance;

internal static partial class Program
{
    private static void ExerciseUsage(App app)
    {
        var page = new UsagePage(false);
        var vm = (UsageViewModel)page.DataContext;
        var apply = typeof(UsageViewModel).GetMethod("Apply", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var metrics = new UsageMetricsResponse {
            Totals = new UsageTotalsDto { PromptTokens = 100, CompletionTokens = 70, TotalTokens = 170, Requests = 1,
                CachedPromptTokens = 60, CacheWritePromptTokens = 20, UncachedPromptTokens = 20, ReasoningTokens = 50 },
            RecordingEnabled = true
        };
        var host = new Window { Width = 780, Height = 820, Content = page, ShowInTaskbar = false };
        try
        {
            foreach (var theme in new[] { ApplicationTheme.Light, ApplicationTheme.Dark })
            {
                app.Theme.SetPreference(theme);
                apply.Invoke(vm, new object[] { metrics });
                vm.HasMetrics = true;
                host.Show(); Pump();
                Capture(host, $"usage-{theme.ToString().ToLowerInvariant()}");
                if (vm.CachedTokensDisplay != "60" || vm.ReasoningTokensDisplay != "50" || vm.TotalTokensDisplay != "170")
                    throw new Exception("Usage subset counts were not projected correctly.");
                if (!Descendants(page).OfType<TextBlock>().Any(t => t.Text == "Cache & token details"))
                    throw new Exception("Cache details panel did not render.");
            }
            apply.Invoke(vm, new object[] { new UsageMetricsResponse() }); Pump();
            if (vm.CachedTokensDisplay != "—" || !vm.CacheStatus.Contains("unavailable"))
                throw new Exception("Legacy cache counts must be unavailable, not zero.");
            Console.WriteLine("PASS: Usage cache panel in light/dark themes and legacy backend state.");
        }
        finally { host.Close(); }
    }
}
