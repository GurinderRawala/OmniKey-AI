using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using OmniKey.Windows;
using OmniKey.Windows.ViewModels;
using OmniKey.Windows.Views.Pages;

internal static partial class Program
{
    // Explicit opt-in: only authentication and read-only production client calls.
    private static int ExerciseLiveBackendReadOnly(App app)
    {
        if (!ApiClient.IsSelfHosted || !Uri.TryCreate(ApiClient.BaseUrl, UriKind.Absolute, out var endpoint) || !endpoint.IsLoopback)
            throw new Exception("Live smoke requires the configured local daemon.");
        T Await<T>(Task<T> task)
        {
            var deadline = DateTime.UtcNow.AddSeconds(30);
            while (!task.IsCompleted && DateTime.UtcNow < deadline) Pump();
            if (!task.IsCompleted) throw new TimeoutException("Live backend read timed out.");
            return task.GetAwaiter().GetResult();
        }
        if (!Await(SubscriptionManager.Instance.ActivateStoredKeyAsync())) throw new Exception("Local daemon authentication failed.");
        var api = new ApiClient();
        var providers = Await(api.FetchAIProvidersAsync());
        var settings = Await(api.FetchAppSettingsAsync());
        var templates = Await(api.FetchTaskTemplatesAsync());
        var sessions = Await(AgentSessionService.FetchSessionsAsync());
        var groups = Await(AgentSessionService.FetchGroupsAsync());

        if (sessions.Select(s => s.Id).Distinct(StringComparer.Ordinal).Count() != sessions.Count)
            throw new Exception("Production session paging returned duplicates.");
        if (sessions.Any(s => s.IsPinned && !string.IsNullOrWhiteSpace(s.GroupName)))
            throw new Exception("Live backend retained pinned group memberships.");
        if (providers.Providers.Count == 0 || groups is null)
            throw new Exception("Live backend metadata incomplete.");
        Console.WriteLine($"PASS: production Windows client authenticated against loopback port {endpoint.Port}; providers/settings/templates/sessions/groups loaded.");
        Console.WriteLine($"PASS: {sessions.Count} unique sessions loaded without logging titles/prompts; pinned membership invariant holds.");

        var model = (ChatModel)Activator.CreateInstance(typeof(ChatModel), nonPublic: true)!;
        typeof(ChatModel).GetProperty("Sessions", All)!.SetValue(model, sessions);
        model.ApplyAgentProvider(providers);
        var vm = new ChatViewModel(model);
        try
        {
            if (vm.SelectedAgentModelId != model.ActiveAgentModel || !vm.AvailableAgentModels.Any(o => o.Id == model.ActiveAgentModel))
                throw new Exception("Live provider model not selected in the Windows view model.");
            if (vm.SessionRows.OfType<AgentSessionInfo>().GroupBy(s => s.Id).Any(g => g.Count() != 1))
                throw new Exception("Live sidebar projection duplicates sessions.");
            Console.WriteLine("PASS: live provider/model selection and sidebar projection use production DTOs.");
        }
        finally { vm.Dispose(); }
        var path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "omnikey-live-updates-" + Guid.NewGuid() + ".json");
        var updates = new UpdatesViewModel(new OmniKey.Windows.Updates.VelopackDesktopUpdateClient(), path);
        var page = new UpdatesPage(updates, false);
        var host = new Window { Width = 1000, Height = 820, Content = page };
        host.SetResourceReference(Window.BackgroundProperty, "Nord.WindowBackgroundBrush");
        try
        {
            async Task<bool> CheckBackend()
            {
                await (Task)typeof(UpdatesViewModel).GetMethod("CheckBackendAsync", All)!.Invoke(updates, null)!;
                return true;
            }
            Await(CheckBackend());
            var backend = (OmniKey.Windows.Updates.BackendPackageStatus?)typeof(UpdatesViewModel).GetField("_backend", All)!.GetValue(updates);
            typeof(UpdatesViewModel).GetMethod("Refresh", All)!.Invoke(updates, null);
            host.Show(); Pump();
            if (((TextBlock)page.FindName("InstalledBackendVersionText")).Text != (backend?.InstalledVersion ?? "Unknown (installation not verified)"))
                throw new Exception("Live installed version not rendered.");
            if (!((TextBlock)page.FindName("RunningBackendVersionText")).Text.StartsWith("Unknown", StringComparison.Ordinal) && backend?.RunningVersion is null)
                throw new Exception("UI invented a running version.");
            if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("OMNIKEY_THEME_SCREENSHOTS"))) Capture(host, "live-backend-updates");
            if (Errors.Count != 0) throw new Exception("Dispatcher errors during live render.");
            if (backend is null)
            {
                if (updates.HasBackendAction || updates.UpdateBackendCommand.CanExecute(null))
                    throw new Exception("Unverified backend exposed an enabled update action.");
                Console.WriteLine("PASS: actual Updates page renders unknown identity and disables backend writes when OS ownership discovery is unavailable.");
                Console.WriteLine("RELEASE GAP: service-owned backend identity is unavailable to this user; installed/running backend ownership is not verified by the app.");
            }
            else Console.WriteLine($"PASS: actual Updates page renders installed backend {backend.InstalledVersion}; running {backend.RunningVersion ?? "unknown"} (not inferred).");
            Console.WriteLine("No sessions, provider settings or packages changed; no chat request, daemon restart, updater apply or user window close performed.");
            return backend is null ? 2 : 0;
        }
        finally { host.Close(); updates.Stop(); if (System.IO.File.Exists(path)) System.IO.File.Delete(path); }
    }
}
