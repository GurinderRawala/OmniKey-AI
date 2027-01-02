using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using OmniKey.Windows.Updates;
using OmniKey.Windows.ViewModels;
using OmniKey.Windows.Views;
using OmniKey.Windows.Views.Pages;

internal static partial class Program
{
    private sealed class SmokeUpdateClient : IDesktopUpdateClient
    {
        public bool IsInstalled => true;
        public DesktopRelease? PendingRelease => null;
        public Task<DesktopRelease?> CheckAsync(CancellationToken token) => Task.FromResult<DesktopRelease?>(new("1.22.99", "Controlled UI smoke release; not a production package."));
        public Task DownloadAsync(DesktopRelease release, IProgress<int> progress, CancellationToken token) => Task.CompletedTask;
        public Task VerifyPendingAsync(DesktopRelease release) => Task.CompletedTask;
        public void ScheduleApplyAndRestart() => throw new Exception("Smoke test must never apply updates.");
    }

    private static void ExerciseUpdates()
    {
        var path = Path.Combine(Path.GetTempPath(), "omnikey-smoke-updates-" + Guid.NewGuid() + ".json");
        var vm = new UpdatesViewModel(new SmokeUpdateClient(), path);
        var controller = (DesktopUpdateController)typeof(UpdatesViewModel).GetField("_desktop", All)!.GetValue(vm)!;
        controller.CheckAsync().GetAwaiter().GetResult();
        var page = new UpdatesPage(vm, false);
        var pageWindow = new Window { Content = page, Width = 940, Height = 820 };
        var shell = new MainWindow(vm, false);
        var settings = new SettingsPage(vm, false);
        var settingsWindow = new Window { Content = settings, Width = 1080, Height = 880 };
        try
        {
            pageWindow.Show(); shell.Show(); Pump();
            var app = (OmniKey.Windows.App)Application.Current;
            void AssertCardText()
            {
                var expected = ((System.Windows.Media.SolidColorBrush)app.Resources["Nord.PrimaryTextBrush"]).Color;
                var cards = Descendants(page).OfType<Border>().Where(b => b.Padding == new Thickness(20)).ToArray();
                if (cards.Length != 2) throw new Exception("Expected both update cards.");
                foreach (var text in cards.SelectMany(Descendants).OfType<TextBlock>().Where(t =>
                    t.Text is "Windows app" or "npm / backend package" or "Installed npm package" or "Running daemon" or "Latest npm package" ||
                    t.Name.EndsWith("BackendVersionText", StringComparison.Ordinal)))
                    if (text.Foreground is not System.Windows.Media.SolidColorBrush brush || brush.Color != expected)
                        throw new Exception("Update card text does not use theme foreground: " + text.Text);
            }
            app.Theme.Apply(false); Pump(); AssertCardText();
            app.Theme.SetPreference(Wpf.Ui.Appearance.ApplicationTheme.Light); Pump(); AssertCardText();
            app.Theme.SetPreference(Wpf.Ui.Appearance.ApplicationTheme.Dark); Pump(); AssertCardText();
            app.Theme.Apply(true); Pump(); AssertCardText();
            app.Theme.Apply(SystemParameters.HighContrast); Pump();
            var sidebarIcon = (Wpf.Ui.Controls.ImageIcon)shell.FindName("TitleBarOmniKeyIcon");
            if (!sidebarIcon.IsVisible || sidebarIcon.Source is null || sidebarIcon.ActualWidth <= 0)
                throw new Exception("Original OmniKey icon did not render in the title bar.");
            var navigation = (Wpf.Ui.Controls.NavigationView)shell.FindName("RootNavigation");
            foreach (bool open in new[] { false, true })
            {
                navigation.IsPaneOpen = open; Pump();
                if (!sidebarIcon.IsVisible || sidebarIcon.ActualWidth != 16 || sidebarIcon.ActualHeight != 16)
                    throw new Exception("Title-bar icon must remain visible at 16px in both pane states.");
                var ancestor = System.Windows.Media.VisualTreeHelper.GetParent(sidebarIcon);
                while (ancestor is not null && !ReferenceEquals(ancestor, shell))
                {
                    if (ancestor is FrameworkElement element && element.ClipToBounds)
                    {
                        var bounds = sidebarIcon.TransformToAncestor(element).TransformBounds(new Rect(sidebarIcon.RenderSize));
                        if (bounds.Left < -0.5 || bounds.Top < -0.5 || bounds.Right > element.ActualWidth + 0.5 || bounds.Bottom > element.ActualHeight + 0.5)
                            throw new Exception("Title-bar icon is cropped by " + element.GetType().Name);
                    }
                    ancestor = System.Windows.Media.VisualTreeHelper.GetParent(ancestor);
                }
                Capture(shell, open ? "titlebar-icon-expanded" : "titlebar-icon-collapsed");
            }
            var spinner = (Wpf.Ui.Controls.ProgressRing)shell.FindName("UpdatesBusySpinner");
            if (spinner.IsVisible) throw new Exception("Idle Updates spinner must be hidden.");
            vm.IsUpdatingBackend = true; Pump();
            if (!spinner.IsVisible || !spinner.IsIndeterminate) throw new Exception("Busy Updates spinner did not appear.");
            vm.IsUpdatingBackend = false; Pump();
            if (spinner.IsVisible) throw new Exception("Completed Updates spinner remained visible.");
            foreach (var card in Descendants(page).OfType<Border>().Where(b => b.Padding == new Thickness(20)))
                if (card.CornerRadius != new CornerRadius(20)) throw new Exception("Updates cards must have 20px corners.");
            if (Descendants(shell).OfType<OmniKey.Windows.Controls.OmniAgentBrand>().Any()) throw new Exception("Brand must not appear in the title bar.");
            if (!vm.NotificationVisible || vm.NotificationTitle != "Windows app update") throw new Exception("Windows-only notification missing.");
            var notice = Descendants(shell).OfType<Border>().Single(b => ReferenceEquals(b.DataContext, vm) && b.VerticalAlignment == VerticalAlignment.Bottom);
            if (!notice.IsVisible || notice.ActualHeight <= 0) throw new Exception("Bottom notification did not render.");
            Capture(shell, "updates-windows-notification"); Capture(pageWindow, "updates-page-dark");
            vm.DismissNotificationCommand.Execute(null); Pump();
            if (notice.IsVisible || !vm.HasWindowsAction) throw new Exception("Dismissal removed update access or failed to hide notification.");
            var npm = Descendants(page).OfType<CheckBox>().Single(c => c.Content?.ToString()?.Contains("backend package") == true);
            if (npm.IsEnabled != OmniKey.Windows.ApiClient.IsSelfHosted || npm.IsChecked != false)
                throw new Exception("Backend preference must be opt-in for local installations.");
            vm.AutomaticallyUpdateBackend = true;
            if (!new UpdatesViewModel(new SmokeUpdateClient(), path).AutomaticallyUpdateBackend || vm.AutomaticallyUpdateWindows)
                throw new Exception("Backend opt-in did not persist independently.");
            vm.AutomaticallyUpdateBackend = false;
            vm.AutomaticallyUpdateWindows = true;
            if (!new UpdatesViewModel(new SmokeUpdateClient(), path).AutomaticallyUpdateWindows) throw new Exception("Automatic preference did not persist.");
            vm.AutomaticallyUpdateWindows = false;
            typeof(UpdatesViewModel).GetField("_backend", All)!.SetValue(vm, new BackendPackageStatus("1.8.32", "1.8.31", "1.8.33", true, false, false, "Safe staging required."));
            vm.HasBackendAction = true; vm.BackendVersions = "Installed: 1.8.32 | Running: 1.8.31 | Latest: 1.8.33";
            typeof(UpdatesViewModel).GetMethod("Refresh", All)!.Invoke(vm, null); Pump();
            if (!vm.NotificationVisible || vm.NotificationTitle != "Windows app and backend updates") throw new Exception("Combined notification failed.");
            Capture(shell, "updates-combined-notification");
            settingsWindow.Show();
            ((SettingsViewModel)settings.DataContext).SelectedSection = SettingsSection.Updates;
            Pump();
            var hosted = ((Frame)settings.FindName("UpdatesFrame")).Content as UpdatesPage
                ?? throw new Exception("Settings did not host UpdatesPage.");
            if (!ReferenceEquals(hosted.DataContext, vm)) throw new Exception("Settings does not share the update state.");
            string ReadVersion(string name) => ((TextBlock)hosted.FindName(name)).Text;
            if (ReadVersion("InstalledBackendVersionText") != "1.8.32" ||
                ReadVersion("RunningBackendVersionText") != "1.8.31" ||
                ReadVersion("LatestBackendVersionText") != "1.8.33")
                throw new Exception("Settings Updates did not distinguish installed/running/latest backend versions.");
            Capture(settingsWindow, "settings-updates-backend-versions");
            typeof(UpdatesViewModel).GetField("_backend", All)!.SetValue(vm,
                new BackendPackageStatus("1.8.32", null, null, false, false, false, "Registry unavailable; legacy daemon."));
            typeof(UpdatesViewModel).GetMethod("Refresh", All)!.Invoke(vm, null); Pump();
            if (ReadVersion("InstalledBackendVersionText") != "1.8.32" ||
                !ReadVersion("RunningBackendVersionText").StartsWith("Unknown") ||
                !ReadVersion("LatestBackendVersionText").StartsWith("Unknown"))
                throw new Exception("Settings conflated installed and running versions or lost known installed version.");
            Console.WriteLine("PASS: Settings > Check for updates shows separate installed/running/latest npm versions and honest unknown states.");
            var independent = BackendPackageDiscovery.CheckAsync(
                () => throw new BackendProbeException(BackendProbeFailure.AccessDenied),
                () => Task.FromResult("1.8.35"),
                () => Task.FromResult(new BackendRuntimeInfo("1.8.34", 2, 3))).GetAwaiter().GetResult();
            typeof(UpdatesViewModel).GetField("_backend", All)!.SetValue(vm, independent);
            vm.HasBackendAction = independent.UpdateAvailable;
            vm.BackendMessage = independent.Message;
            typeof(UpdatesViewModel).GetMethod("Refresh", All)!.Invoke(vm, null); Pump();
            if (!ReadVersion("InstalledBackendVersionText").StartsWith("Unknown") || ReadVersion("RunningBackendVersionText") != "1.8.34")
                throw new Exception("Ownership failure erased independent daemon runtime information.");
            if (vm.UpdateBackendCommand.CanExecute(null) || !vm.BackendMessage.Contains("inspection permission") || !vm.BackendMessage.Contains("Incompatible backend protocol"))
                throw new Exception("Ownership/protocol diagnostics or disabled-write policy were lost.");
            Capture(settingsWindow, "runtime-identity-independent");
            // Restore an available backend after exercising registry failure. A title alone
            // is not evidence that the bottom notification actually rendered.
            typeof(UpdatesViewModel).GetField("_backend", All)!.SetValue(vm,
                new BackendPackageStatus("1.8.32", "1.8.31", "1.8.33", true, false, false, "Safe staging required."));
            vm.HasBackendAction = true;
            typeof(DesktopUpdateController).GetMethod("Set", All)!.Invoke(controller, new object[] { new DesktopUpdateState(UpdatePhase.Current, "Windows app is current.") }); Pump();
            if (!vm.NotificationVisible || !notice.IsVisible) throw new Exception("Backend-only notification is not visible.");
            if (vm.NotificationTitle != "Backend package update") throw new Exception("Backend-only notification failed.");
            Capture(shell, "updates-backend-notification");
            typeof(DesktopUpdateController).GetMethod("Set", All)!.Invoke(controller,
                new object[] { new DesktopUpdateState(UpdatePhase.Failed, "Windows discovery unavailable.") }); Pump();
            if (!vm.NotificationVisible || !notice.IsVisible || vm.NotificationTitle != "Backend package update")
                throw new Exception("Failed Windows discovery must not label a backend-only notification as a Windows update.");
            if (!vm.HasWindowsAction || !vm.DesktopMessage.Contains("unavailable"))
                throw new Exception("Windows discovery failure/retry was lost from Updates.");
            void RestartFixture(string? latest, string installed = "1.8.35")
            {
                typeof(UpdatesViewModel).GetField("_backend", All)!.SetValue(vm,
                    new BackendPackageStatus(installed, "1.8.34", latest, latest is not null, true, false, "Restart when idle."));
                vm.HasBackendAction = latest is not null; vm.BackendRestartRequired = true;
                typeof(UpdatesViewModel).GetMethod("Refresh", All)!.Invoke(vm, null); Pump();
            }
            RestartFixture("1.8.36"); vm.DismissNotificationCommand.Execute(null); Pump();
            RestartFixture(null);
            if (vm.NotificationVisible || notice.IsVisible) throw new Exception("Registry outage repeated dismissed restart.");
            RestartFixture("1.8.36");
            if (vm.NotificationVisible || notice.IsVisible) throw new Exception("Registry recovery repeated dismissed restart.");
            RestartFixture("1.8.37", "1.8.36");
            if (!vm.NotificationVisible || !notice.IsVisible) throw new Exception("New installed version failed to notify.");            Console.WriteLine("PASS: rendered Updates page, bottom Windows/backend/combined notifications, dismissal, retained controls and persisted preference (fake update client; no install/apply performed).");
        }
        finally { vm.Stop(); settingsWindow.Close(); shell.Close(); pageWindow.Close(); if (File.Exists(path)) File.Delete(path); }
    }
}
