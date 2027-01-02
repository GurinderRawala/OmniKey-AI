using System;
using OmniKey.Windows;

internal static partial class Program
{
    private static void ExerciseHiddenHotkeyDraftRestartGuard()
    {
        // A fresh model avoids unrelated running sessions and drafts in the shared smoke fixture.
        var model = (ChatModel)Activator.CreateInstance(typeof(ChatModel), nonPublic: true)!;
        model.InputText = "Original unsent draft";
        model.PrepareHotkeyDraft("@omniAgent inspect selection");
        model.InputText = "";
        if (model.UpdateRestartBlocker is null)
            throw new Exception("Saved pre-hotkey draft must block update restart even after clearing the selection.");
        model.StartNewChat();
        if (model.InputText != "Original unsent draft") throw new Exception("Saved draft was not recoverable.");
        model.InputText = "";
        if (model.UpdateRestartBlocker is not null) throw new Exception("Cleared active draft must not leave a stale restart blocker.");
        Console.WriteLine("PASS: saved pre-hotkey draft blocks restart until restored and cleared.");
    }
    private sealed class RestartSmokeClient : OmniKey.Windows.Updates.IDesktopUpdateClient
    {
        public bool IsInstalled => true;
        public OmniKey.Windows.Updates.DesktopRelease? PendingRelease => new("1.22.99");
        public int Attempts;
        public System.Threading.Tasks.Task<OmniKey.Windows.Updates.DesktopRelease?> CheckAsync(System.Threading.CancellationToken token) =>
            throw new Exception("Pending-release test must not use a feed.");
        public System.Threading.Tasks.Task DownloadAsync(OmniKey.Windows.Updates.DesktopRelease release, IProgress<int> progress, System.Threading.CancellationToken token) =>
            throw new Exception("Pending-release test must not download.");
        public System.Threading.Tasks.Task VerifyPendingAsync(OmniKey.Windows.Updates.DesktopRelease release) => System.Threading.Tasks.Task.CompletedTask;
        public void ScheduleApplyAndRestart() { Attempts++; throw new InvalidOperationException("Controlled launch failure"); }
    }

    private static void ExerciseAutomaticRestartAttempts()
    {
        var path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "omnikey-restart-smoke-" + Guid.NewGuid() + ".json");
        bool busy = true;
        var client = new RestartSmokeClient();
        var vm = new OmniKey.Windows.ViewModels.UpdatesViewModel(client, path,
            () => System.Threading.Tasks.Task.FromResult<string?>(busy ? "Unsaved editor" : null),
            () => System.Threading.Tasks.Task.CompletedTask, () => throw new Exception("Must not exit"));
        try
        {
            var controller = (OmniKey.Windows.Updates.DesktopUpdateController)typeof(OmniKey.Windows.ViewModels.UpdatesViewModel).GetField("_desktop", All)!.GetValue(vm)!;
            controller.CheckAsync().GetAwaiter().GetResult();
            vm.AutomaticallyUpdateWindows = true;
            var store = new OmniKey.Windows.Updates.UpdatePreferencesStore(path);
            vm.TryAutomaticRestartAsync().GetAwaiter().GetResult();
            if (store.Load().LastAutomaticRestartVersion is not null || client.Attempts != 0)
                throw new Exception("Deferring an automatic restart spent its launch marker.");
            busy = false;
            vm.TryAutomaticRestartAsync().GetAwaiter().GetResult();
            vm.TryAutomaticRestartAsync().GetAwaiter().GetResult();
            if (client.Attempts != 1 || store.Load().LastAutomaticRestartVersion != "1.22.99")
                throw new Exception("Automatic launch failure must retain marker and suppress repeating attempts.");
            vm.WindowsUpdateCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            if (client.Attempts != 2) throw new Exception("Manual retry must remain available after automatic launch failure.");
            Console.WriteLine("PASS: automatic restart deferral releases marker; failed launch retains it across ticks; manual retry remains available.");
        }
        finally { vm.Stop(); if (System.IO.File.Exists(path)) System.IO.File.Delete(path); }
    }

    private static void ExercisePageEditorRestartGuards()
    {
        foreach (var type in new[] { typeof(OmniKey.Windows.Views.Pages.SettingsPage), typeof(OmniKey.Windows.Views.Pages.LicensePage),
            typeof(OmniKey.Windows.Views.Pages.ScheduledJobsPage), typeof(OmniKey.Windows.Views.Pages.TaskInstructionsPage),
            typeof(OmniKey.Windows.Views.Pages.SkillsPage), typeof(OmniKey.Windows.Views.Pages.MCPServersPage) })
            if (!OmniKey.Windows.Views.MainWindow.IsUpdateEditorPage(type)) throw new Exception(type.Name + " lacks conservative restart protection.");
        if (OmniKey.Windows.Views.MainWindow.IsUpdateEditorPage(typeof(OmniKey.Windows.Views.Pages.UpdatesPage)))
            throw new Exception("Updates page must permit restart.");
        var path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "omnikey-editor-smoke-" + Guid.NewGuid() + ".json");
        var vm = new OmniKey.Windows.ViewModels.UpdatesViewModel(new RestartSmokeClient(), path);
        var shell = new OmniKey.Windows.Views.MainWindow(vm, false);
        try
        {
            var jobs = new OmniKey.Windows.ViewModels.ScheduledJobsViewModel();
            jobs.NewJobCommand.Execute(null); jobs.EditorPrompt = "Keep unsaved job";
            shell.Show(); Pump();
            var navigation = (Wpf.Ui.Controls.NavigationView)shell.FindName("RootNavigation");
            var presenter = typeof(Wpf.Ui.Controls.NavigationView).GetProperty("NavigationViewContentPresenter", All)!.GetValue(navigation)!;
            presenter.GetType().GetProperty("Content", All)!.SetValue(presenter, new System.Windows.Controls.Grid { DataContext = jobs });
            Pump();
            if (!shell.HasUpdateRestartSensitivePage) throw new Exception("Visible unsaved job was not discovered by the shell.");
            presenter.GetType().GetProperty("Content", All)!.SetValue(presenter, null);
            if (!shell.HasUpdateRestartSensitivePage) throw new Exception("Cached job editor did not block restart.");
            jobs.CancelEditCommand.Execute(null);
            var instructions = new OmniKey.Windows.ViewModels.TaskInstructionsViewModel { Instructions = "Keep unsaved instructions" };
            shell.TrackUpdateEditor(instructions);
            if (!shell.HasUpdateRestartSensitivePage) throw new Exception("Cached task instructions did not block restart.");
            instructions.Instructions = "";
            var skills = new OmniKey.Windows.ViewModels.SkillsViewModel(OmniKey.Windows.ApiClient.CreateSkillsService());
            skills.StartCreate(); skills.EditInstructions = "Keep unsaved skill"; shell.TrackUpdateEditor(skills);
            if (!shell.HasUpdateRestartSensitivePage) throw new Exception("Cached skill editor did not block restart.");
            skills.CancelEditCommand.Execute(null);
            var servers = new OmniKey.Windows.ViewModels.MCPServersViewModel();
            servers.AddServerCommand.Execute(null); servers.EditName = "Keep unsaved MCP"; shell.TrackUpdateEditor(servers);
            if (!shell.HasUpdateRestartSensitivePage) throw new Exception("Cached MCP editor did not block restart.");
            servers.SelectedServer = null;
            if (shell.HasUpdateRestartSensitivePage) throw new Exception("Canceled editors left a stale restart block.");
            Console.WriteLine("PASS: all six editor page types and cached unsaved job/instructions/skill/MCP editors block restart until canceled.");
        }
        finally { shell.Close(); vm.Stop(); }
    }
}
