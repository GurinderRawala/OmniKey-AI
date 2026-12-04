using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using OmniKey.Windows;
using OmniKey.Windows.ViewModels;
using OmniKey.Windows.Views.Pages;

internal static class AgentWorkflowSmoke
{
    internal static void Run(Window window, Action pump)
    {
        var provider = new AIProviderListResponse { ActiveProvider = "openai", RuntimeProvider = "openai", ActiveModel = "first",
            ModelOptions = new() { new() { Id = "first", Label = "First" }, new() { Id = "second", Label = "Second" } } };
        int runs = 0, saves = 0, deliveries = 0;
        string? usedSession = null;
        var result = new TaskCompletionSource<string>();
        var vm = new AgentSessionViewModel
        {
            FetchSessions = () => Task.FromResult(new List<AgentSessionInfo> { new() { Id = "existing", Title = "Existing session" }, new() { Id = "busy", Title = "Running", IsRunning = true } }),
            FetchProvider = _ => Task.FromResult(provider),
            SaveModel = (_, model) => { saves++; provider.ActiveModel = model; return Task.FromResult(new AIProviderMutationResponse()); },
            FetchHistory = _ => Task.FromResult(new List<SessionHistoryEntryDto>()),
            ExecuteAgent = (_, _, ct, session) => { runs++; usedSession = session; return result.Task.WaitAsync(ct); }
        };
        var page = new AgentSessionPage { DataContext = vm };
        window.Content = page;
        pump();
        Require(vm.PreparePendingRun("@omniAgent test", (_, _) => { deliveries++; return Task.FromResult("Text is ready"); }), "pending request accepted");
        Require(!vm.PreparePendingRun("duplicate"), "duplicate hotkey rejected");
        vm.SelectedSessionId = "existing";
        vm.SelectedSessionId = "";
        Require(vm.PendingRequestText == "@omniAgent test", "new session keeps pending request");
        vm.SelectedSessionId = "busy";
        Require(!vm.StartCommand.CanExecute(null), "busy session blocked");
        vm.SelectedSessionId = "existing";
        ((ComboBox)page.FindName("ModelPicker")).SelectedValue = "second";
        pump();
        Require(vm.SelectedModelId == "second", "model binding");
        vm.StartCommand.Execute(null);
        vm.StartCommand.Execute(null);
        Require(vm.IsRunning && runs == 1 && saves == 1 && usedSession == "existing", "single execution with chosen model/session");
        Require(!vm.CanChoose, "pickers locked during execution");
        result.SetResult("completed answer");
        pump();
        Require(!vm.IsRunning && vm.CompletedResult == "completed answer" && deliveries == 1, "completion retained and delivered once");
        vm.SelectedSessionId = "";
        Require(vm.CompletedResult == "completed answer", "result survives session navigation");
        var stale = new TaskCompletionSource<List<SessionHistoryEntryDto>>();
        vm.FetchHistory = _ => stale.Task;
        vm.SelectedSessionId = "existing";
        vm.SelectedSessionId = "";
        stale.SetResult(new()); pump();
        Require(vm.SelectedSessionId == "" && vm.FinalAnswer == null, "stale preview ignored");
        vm.FetchHistory = _ => Task.FromResult(new List<SessionHistoryEntryDto>());
        result = new TaskCompletionSource<string>();
        vm.ExecuteAgent = (_, _, _, session) => { usedSession = session; return result.Task; };
        vm.PreparePendingRun("@omniAgent cancel", (_, _) => { deliveries++; return Task.FromResult("unexpected"); });
        vm.StartCommand.Execute(null);
        Require(usedSession == null, "new session execution");
        vm.CancelCommand.Execute(null);
        Require(vm.IsRunning, "cancellation keeps run locked until teardown");
        result.SetResult("cancelled late answer");
        pump();
        Require(!vm.IsRunning && deliveries == 1 && vm.CompletedResult == "completed answer", "cancel does not deliver or lose prior result");
        vm.FetchProvider = _ => Task.FromException<AIProviderListResponse>(new InvalidOperationException("offline"));
        vm.PreparePendingRun("@omniAgent retry"); pump();
        Require(vm.HasError && !vm.StartCommand.CanExecute(null), "loading error blocks start");
        vm.FetchProvider = _ => Task.FromResult(provider);
        vm.RefreshCommand.Execute(null); pump();
        Require(!vm.HasError && vm.StartCommand.CanExecute(null), "refresh recovers");
        vm.ExecuteAgent = (_, _, _, _) => Task.FromException<string>(new InvalidOperationException("run failed"));
        vm.StartCommand.Execute(null); pump();
        Require(vm.HasError && vm.HasPendingRun && !vm.IsRunning, "run failure supports retry");
        vm.DiscardPendingCommand.Execute(null);
        Require(!vm.HasPendingRun && vm.CanAcceptRequest, "dismiss pending");
        window.Width = 760; pump();
        Require(((ComboBox)page.FindName("ModelPicker")).ActualWidth > 0, "model picker renders at narrow width");
        provider.ActiveProvider = "anthropic";
        provider.ActiveModel = "wrong-provider-model";
        provider.Providers.Add(new AIProviderDto { Provider = "openai", Model = "runtime-model",
            ModelOptions = new() { new() { Id = "runtime-model", Label = "Runtime model" } } });
        vm.RefreshCommand.Execute(null); pump();
        Require(vm.SelectedModelId == "runtime-model" && vm.AvailableModels.Count == 1, "runtime provider model/options win over persisted provider");
        ChatModel.Shared.ApplyAgentProvider(provider);
        Require(ChatModel.Shared.ActiveAgentModel == "runtime-model", "chat also uses saved runtime model");
        ExerciseNativePaste(window, pump);
        Console.WriteLine("PASS: OmniAgent session/model selection, duplicate prevention, execution, completion, cancellation, errors, navigation and layout.");
    }
    private static void ExerciseNativePaste(Window window, Action pump)
    {
        var savedClipboard = Clipboard.GetDataObject();
        try
        {
            var editor = new TextBox { Text = "original selection", AcceptsReturn = true };
            window.Content = editor;
            window.Activate(); pump(); Keyboard.Focus(editor); editor.SelectAll(); pump();
            var handle = new System.Windows.Interop.WindowInteropHelper(window).Handle;
            if (GetForegroundWindow() != handle)
            {
                Console.WriteLine("SKIP native paste: Windows foreground activation denied in this desktop session; safe fallback remains active.");
                return;
            }
            var target = AgentPasteTarget.Capture(handle);
            var paste = target.TryPasteAsync("generated result", TimeSpan.FromSeconds(1));
            while (!paste.IsCompleted) pump();
            pump();
            Require(paste.GetAwaiter().GetResult() && editor.Text == "generated result", "native short-run paste reaches original selection");
            editor.SelectAll(); editor.Focus(); pump();
            target = AgentPasteTarget.Capture(handle);
            Require(!target.TryPasteAsync("late result", TimeSpan.FromSeconds(120)).GetAwaiter().GetResult(), "native two-minute completion never pastes");
            Require(editor.Text == "generated result", "late completion leaves target untouched");
            Clipboard.SetText("clipboard sentinel");
            paste = target.TryPasteAsync("deadline result", TimeSpan.FromSeconds(119.95));
            while (!paste.IsCompleted) pump();
            Require(!paste.GetAwaiter().GetResult() && Clipboard.GetText() == "clipboard sentinel", "deadline crossing leaves clipboard unchanged");
            editor.Select(0, 1);
            paste = target.TryPasteAsync("wrong selection", TimeSpan.FromSeconds(1));
            while (!paste.IsCompleted) pump();
            Require(!paste.GetAwaiter().GetResult() && editor.Text == "generated result", "changed selection never overwritten");
            bool opened = false;
            using var toast = new ToastWindow();
            toast.ShowPersistent("Text is ready", "Open OmniAgent Session", () => opened = true);
            pump();
            Require(toast.Visible, "result notification visible without OS permission");
            typeof(ToastWindow).GetMethod("OnClick", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(toast, new object[] { EventArgs.Empty });
            Require(opened && !toast.Visible, "notification opens result and dismisses");
            Console.WriteLine("PASS: native selection paste, long-run no-paste, changed-selection safety and persistent notification action.");
        }
        finally { if (savedClipboard != null) Clipboard.SetDataObject(savedClipboard); else Clipboard.Clear(); }
    }
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException("OmniAgent: " + message);
    }
}
