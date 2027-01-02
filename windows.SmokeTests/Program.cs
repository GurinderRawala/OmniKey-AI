using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Wpf.Ui.Appearance;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using OmniKey.Windows;
using OmniKey.Windows.Views.Pages;

internal static partial class Program
{
    private static readonly Assembly AppAssembly = typeof(App).Assembly;
    private static readonly List<Exception> Errors = new();
    private static readonly BindingFlags All = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    [STAThread]
    private static int Main(string[] args)
    {
        if (args is ["--reopen", var id])
        {
            using var other = new DesktopInstance(@"Local\OmniKey.Smoke." + Guid.Parse(id));
            return other.IsPrimary ? 1 : 0;
        }
        if (args is ["--npm-stage-smoke"]) return ExerciseNpmStage().GetAwaiter().GetResult();
        // The app's production handler swallows dispatcher errors; tests must not.
        using var watchdog = new Timer(_ => Environment.FailFast("Windows smoke suite exceeded 120 seconds."), null, 120000, Timeout.Infinite);
        var themePath = Path.Combine(Path.GetTempPath(), $"omnikey-theme-{Guid.NewGuid():N}.txt");
        var app = new App(themePath) { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.DispatcherUnhandledException += (_, e) => { Errors.Add(e.Exception); e.Handled = true; };
        Window? window = null;
        try
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(app.Dispatcher));
            var page = new ChatPage();
            // Keep the real UI and bindings, but do not call the daemon or navigate.
            var onLoaded = (RoutedEventHandler)Delegate.CreateDelegate(typeof(RoutedEventHandler), page,
                typeof(ChatPage).GetMethod("OnPageLoaded", All)!);
            page.Loaded -= onLoaded;
            window = new Window { Width = 1180, Height = 820, Content = page };
            window.Show();
            Pump();
            Console.WriteLine("Initial page rendered.");
            ExerciseReopen(window);
            ExerciseTaskTemplateRefresh(page);
            ExerciseTheme(app, themePath);
            ExerciseSend(page, window);
            ExerciseProjection(page, window);
            ExerciseCollapsedGroups(page);
            ExerciseRunningSidebarStream(page);
            ExerciseHotkeyDraft(page);
            ExerciseDiffViewer(app);
            ExerciseUsage(app);
            ExerciseTrayNotice();
            ExerciseHiddenHotkeyDraftRestartGuard();
            ExerciseUpdates();
            ExerciseAutomaticRestartAttempts();
            ExercisePageEditorRestartGuards();
            ExercisePinnedAndModels(app);
            Console.WriteLine("PASS: send, running tools, resize and completion render without dispatcher errors.");
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error);
            foreach (var pending in Errors) Console.Error.WriteLine(pending);
            return 1;
        }
        finally { window?.Close(); app.Shutdown(); File.Delete(themePath); }
    }

    private static void ExerciseReopen(Window window)
    {
        var id = Guid.NewGuid();
        using var first = new DesktopInstance(@"Local\OmniKey.Smoke." + id);
        int restores = 0;
        for (int i = 0; i < 2; i++)
        {
            if (i == 0) window.Hide();
            else window.WindowState = WindowState.Minimized;
            using var second = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = Environment.ProcessPath!, UseShellExecute = false, CreateNoWindow = true,
                ArgumentList = { "--reopen", id.ToString() }
            })!;
            if (!second.WaitForExit(5000) || second.ExitCode != 0) throw new Exception("Duplicate desktop did not exit.");
            if (i == 0) first.Listen(window.Dispatcher, () => { restores++; OmniKey.Windows.Program.RestoreWindow(window); });
            for (int n = 0; restores <= i && n < 50; n++) { Pump(); Thread.Sleep(20); }
            if (restores != i + 1 || !window.IsVisible || window.WindowState == WindowState.Minimized)
                throw new Exception("Launch did not restore the original window.");
        }
        Console.WriteLine("PASS: two secondary processes exited and restored the same hidden/minimized window.");
    }

    private static void ExerciseTaskTemplateRefresh(ChatPage page)
    {
        var vm = (OmniKey.Windows.ViewModels.ChatViewModel)page.DataContext;
        var sync = vm.GetType().GetMethod("SyncTaskTemplates", All)!;
        void Refresh(params TaskTemplateDto[] rows) => sync.Invoke(vm, new object[] { rows });
        var personal = new TaskTemplateDto { Id = "same", Heading = "Coding Agent" };
        Refresh(personal);
        Refresh(new TaskTemplateDto { Id = personal.Id, Heading = personal.Heading, IsDefault = true });
        if (!ReferenceEquals(vm.AvailableTaskTemplates[1], personal))
            throw new Exception("A default-only change rebuilt the task picker.");
        Refresh(new TaskTemplateDto { Id = personal.Id, Heading = personal.Heading, IsBuiltIn = true });
        if (vm.AvailableTaskTemplates[1].SectionName != "Built-in Instructions")
            throw new Exception("The task picker ignored a same-ID classification change.");
        Refresh();
    }

    private static void ExerciseTheme(App app, string path)
    {
        var mcp = new MCPServersPage();
        var vm = (OmniKey.Windows.ViewModels.MCPServersViewModel)mcp.DataContext;
        vm.AddServerCommand.Execute(null);
        vm.EditArgs = "--port 8080";
        var settings = new SettingsPage();
        ((OmniKey.Windows.ViewModels.SettingsViewModel)settings.DataContext).SelectedSection = OmniKey.Windows.ViewModels.SettingsSection.Appearance;
        var selector = (ComboBox)settings.FindName("AppThemeSelector");
        var mcpWindow = new Window { Width = 1050, Height = 740, Content = mcp };
        var settingsWindow = new Window { Width = 900, Height = 680, Content = settings };
        mcpWindow.SetResourceReference(Window.BackgroundProperty, "Nord.WindowBackgroundBrush");
        settingsWindow.SetResourceReference(Window.BackgroundProperty, "Nord.WindowBackgroundBrush");
        try
        {
            mcpWindow.Show();
            settingsWindow.Show();
            Pump();
            vm.AddServerCommand.Execute(null);
            vm.EditArgs = "--port 8080";
            Pump();
            var editor = Descendants(mcp).OfType<OmniKey.Windows.Controls.MarkdownInput>().First(e => e.IsVisible);
            if (app.Theme.Preference is not null || File.Exists(path)) throw new Exception("Opening Settings persisted a theme.");
            var brush = (SolidColorBrush)editor.Foreground;
            var dark = brush.Color;
            selector.SelectedIndex = 0;
            Pump();
            var contrastEnabled = SystemParameters.HighContrast;
            if (AppTheme.ReadPreference(path) != ApplicationTheme.Light ||
                (contrastEnabled ? brush.Color != SystemColors.WindowTextColor || brush.Color != dark : brush.Color == dark))
                throw new Exception("Light did not persist or respect the effective theme in the existing editor.");
            if (!contrastEnabled)
            {
                AssertToggleFills(app);
            }
            Capture(mcpWindow, "mcp-light");
            Capture(settingsWindow, "settings-light");
            selector.SelectedIndex = 1;
            Pump();
            if (brush.Color != dark || AppTheme.ReadPreference(path) != ApplicationTheme.Dark) throw new Exception("Dark did not restore the editor or persist.");
            if (!contrastEnabled) AssertToggleFills(app);
            Capture(mcpWindow, "mcp-dark-after");
            Capture(settingsWindow, "settings-dark");
            app.Theme.Apply(true);
            Pump();
            if (brush.Color != SystemColors.WindowTextColor || app.Theme.Preference != ApplicationTheme.Dark) throw new Exception("Contrast did not take precedence.");
            app.Theme.Apply(false);
            Console.WriteLine("PASS: live theme changes in two windows, preference reload, and contrast override.");
        }
        finally { settingsWindow.Close(); mcpWindow.Close(); }
    }

    private static void AssertToggleFills(App app)
    {
        foreach (var (state, key) in new[] { ("PointerOver", "AccentFillColorSecondary"), ("Pressed", "AccentFillColorTertiary") })
        {
            if (app.TryFindResource("ToggleSwitchFillOn" + state) is not SolidColorBrush fill ||
                app.TryFindResource(key) is not Color color || color.A == 0 || fill.Color != color)
                throw new Exception($"Missing or unreadable toggle fill: {state}");
        }
    }

    private static void Capture(Window window, string name)
    {
        if (Environment.GetEnvironmentVariable("OMNIKEY_THEME_SCREENSHOTS") is not { Length: > 0 } folder) return;
        Directory.CreateDirectory(folder);
        var content = (FrameworkElement)window.Content;
        var bitmap = new RenderTargetBitmap((int)content.ActualWidth, (int)content.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        var background = new DrawingVisual();
        using (var drawing = background.RenderOpen())
            drawing.DrawRectangle((Brush)Application.Current.Resources["Nord.WindowBackgroundBrush"], null,
                new Rect(0, 0, content.ActualWidth, content.ActualHeight));
        bitmap.Render(background);
        bitmap.Render(content);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(bitmap));
        using var output = File.Create(Path.Combine(folder, name + ".png"));
        png.Save(output);
    }

    private static void Pump()
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer(DispatcherPriority.ApplicationIdle) { Interval = TimeSpan.FromMilliseconds(400) };
        timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
        timer.Start();
        Dispatcher.PushFrame(frame);
        if (Errors.Count != 0) throw new AggregateException("Chat dispatcher failed", Errors);
    }

    private static Type Type(string name) => AppAssembly.GetType("OmniKey.Windows." + name, throwOnError: true)!;
    private static object CreateRow(object message, bool streaming) => Type("ViewModels.ChatMessageRow")
        .GetMethod("Create", BindingFlags.Static | BindingFlags.Public)!.Invoke(null, new[] { message, streaming })!;
    private static void Set(object instance, string name, object value) => instance.GetType().GetProperty(name, All)!.SetValue(instance, value);

    private static void ExerciseHotkeyDraft(ChatPage page)
    {
        var model = ChatModel.Shared;
        var composer = (OmniKey.Windows.Controls.MarkdownInput)page.FindName("ComposerInput");
        var previousChat = model.Sessions.First(session => session.Id == model.ActiveSessionId);
        var states = (IDictionary)typeof(ChatModel).GetField("_states", All)!.GetValue(model)!;
        Set(states[previousChat.Id]!, "IsRunning", true);
        model.InputText = "existing chat draft";

        const string selection = "@OmNiAgEnT review this\r\nKeep both lines.";
        model.PrepareHotkeyDraft(selection);
        Pump();
        if (model.ActiveSessionId != null || model.IsRunning || model.Messages.Count != 0 ||
            model.InputText != selection || composer.Source != selection)
            throw new InvalidOperationException("Ctrl+T must prefill a fresh chat without sending.");

        model.OpenSession(previousChat);
        Pump();
        if (composer.Source != "existing chat draft" || !model.IsSessionRunning(previousChat.Id))
            throw new InvalidOperationException("Ctrl+T disturbed the previous chat's draft or running turn.");

        model.StartNewChat();
        model.InputText = "unsent new chat draft";
        model.PrepareHotkeyDraft(selection);
        model.PrepareHotkeyDraft(selection);
        model.StartNewChat();
        Pump();
        if (composer.Source != "unsent new chat draft")
            throw new InvalidOperationException("Ctrl+T did not preserve the unsent new chat draft.");

        Console.WriteLine("PASS: Ctrl+T prefills a new Agent Chat without sending and preserves existing drafts.");
    }

    private static void ExerciseSend(ChatPage page, Window window)
    {
        var vm = page.DataContext;
        var messages = (IList)vm.GetType().GetProperty("Messages")!.GetValue(vm)!;
        var sessions = (IList)vm.GetType().GetProperty("SessionRows")!.GetValue(vm)!;
        var session = Activator.CreateInstance(Type("AgentSessionInfo"), nonPublic: true)!;
        Set(session, "Id", Guid.NewGuid().ToString());
        Set(session, "Title", "Running session");
        Set(session, "IsRunning", true);
        sessions.Add(session);
        ((IList)vm.GetType().GetProperty("Sessions")!.GetValue(vm)!).Add(session);
        vm.GetType().GetMethod("OnPropertyChanged", All, null, new[] { typeof(string) }, null)!
            .Invoke(vm, new object[] { "SidebarHasSessions" });
        Set(vm, "IsRunning", true);
        Set(vm, "ActiveSessionTitle", "Test send");
        var messageType = Type("ChatMessage");
        var user = messageType.GetMethod("User", BindingFlags.Static | BindingFlags.Public)!
            .Invoke(null, new object[] { "Hello from the chat send smoke test", false })!;
        var assistant = messageType.GetMethod("Assistant", BindingFlags.Static | BindingFlags.Public)!.Invoke(null, null)!;
        messages.Add(CreateRow(user, false));
        messages.Add(CreateRow(assistant, true));
        Set(vm, "InputText", "");
        Pump();
        Console.WriteLine("User and waiting assistant rendered.");
        var blocks = (IList)messageType.GetProperty("Blocks")!.GetValue(assistant)!;
        var kindType = Type("ChatBlockKind");
        foreach (var (kind, text) in new[] { ("AgentReasoning", "Checking the request."), ("ShellCommand", "echo hello"), ("TerminalOutput", "hello") })
        {
            blocks.Add(Activator.CreateInstance(Type("ChatBlock"), new object?[] { Enum.Parse(kindType, kind), text, null, null })!);
            messages[1] = CreateRow(assistant, true);
            Pump();
            Console.WriteLine(kind + " rendered.");
        }
        foreach (double width in new[] { 940.0, 1180.0 })
        {
            window.Width = width;
            Pump();
            var scroll = (ScrollViewer)page.FindName("TranscriptScroll");
            var composer = (FrameworkElement)page.FindName("ComposerCard");
            if (scroll.ActualHeight < 60 || composer.ActualHeight <= 0 || !composer.IsVisible)
                throw new InvalidOperationException($"Broken viewport: transcript={scroll.ActualHeight}, composer={composer.ActualHeight}");
        }
        messages[1] = CreateRow(assistant, false);
        Set(session, "IsRunning", false);
        Set(vm, "IsRunning", false);
        Pump();
    }
    private static void ExerciseProjection(ChatPage page, Window window)
    {
        var model = Type("ChatModel").GetField("Shared", BindingFlags.Static | BindingFlags.Public)!.GetValue(null)!;
        var state = Activator.CreateInstance(Type("ChatSessionState"), nonPublic: true)!;
        string id = Guid.NewGuid().ToString();
        var session = Activator.CreateInstance(Type("AgentSessionInfo"), nonPublic: true)!;
        Set(session, "Id", id); Set(session, "Title", "Projected chat"); Set(session, "GroupName", "Test project");
        ((IDictionary)model.GetType().GetField("_states", All)!.GetValue(model)!)[id] = state;
        ((IList)model.GetType().GetProperty("Sessions")!.GetValue(model)!).Add(session);
        model.GetType().GetField("_activeSessionId", All)!.SetValue(model, id);
        Set(model, "IsRunning", true); Set(state, "IsRunning", true);
        var messages = (IList)state.GetType().GetProperty("Messages")!.GetValue(state)!;
        Set(model, "Messages", messages);
        var vm = page.DataContext;
        var project = vm.GetType().GetMethod("ProjectFromModel", All)!;
        for (int i = 0; i < 12; i++)
        {
            string text = i % 2 == 0 ? "Hello there" : "# Long message\n\n" + new string('x', 2000) + "\n\n```cs\nvar x = 1;\n```";
            Set(vm, "InputText", text);
            Pump();
            messages.Add(Type("ChatMessage").GetMethod("User", BindingFlags.Static | BindingFlags.Public)!.Invoke(null, new object[] { text, false })!);
            messages.Add(Type("ChatMessage").GetMethod("Assistant", BindingFlags.Static | BindingFlags.Public)!.Invoke(null, null)!);
            Set(vm, "InputText", "");
            project.Invoke(vm, null);
            Pump();
            Console.WriteLine($"Projected send {i + 1} rendered.");
            var scroll = (ScrollViewer)page.FindName("TranscriptScroll");
            if (scroll.ActualHeight < 60 || !scroll.IsVisible) throw new InvalidOperationException("Projection collapsed the transcript.");
        }
    }

    private static void ExerciseCollapsedGroups(ChatPage page)
    {
        var vm = page.DataContext;
        var rows = (IList)vm.GetType().GetProperty("SessionRows")!.GetValue(vm)!;
        var headers = rows.Cast<object>().Where(row => row.GetType().Name == "SessionGroupHeaderRow").ToList();
        if (headers.Count == 0 || headers.Any(row => !(bool)row.GetType().GetProperty("IsCollapsed")!.GetValue(row)!))
            throw new InvalidOperationException("New sidebar groups must start collapsed.");
        if (rows.Cast<object>().Any(row => row.GetType().Name == "AgentSessionInfo"))
            throw new InvalidOperationException("Collapsed groups must hide their session rows.");
        var model = Type("ChatModel").GetField("Shared", BindingFlags.Static | BindingFlags.Public)!.GetValue(null)!;
        var activeId = model.GetType().GetProperty("ActiveSessionId")!.GetValue(model);
        var messages = model.GetType().GetProperty("Messages")!.GetValue(model);
        var header = headers[0];
        var toggle = (System.Windows.Input.ICommand)header.GetType().GetProperty("ToggleCommand")!.GetValue(header)!;
        toggle.Execute(null);
        vm.GetType().GetMethod("ProjectFromModel", All)!.Invoke(vm, null);
        if ((bool)header.GetType().GetProperty("IsCollapsed")!.GetValue(header)!)
            throw new InvalidOperationException("Manual group expansion must survive refresh.");
        toggle.Execute(null);
        vm.GetType().GetMethod("ProjectFromModel", All)!.Invoke(vm, null);
        if (!(bool)header.GetType().GetProperty("IsCollapsed")!.GetValue(header)!)
            throw new InvalidOperationException("Manual group collapse must survive refresh.");
        if (!Equals(activeId, model.GetType().GetProperty("ActiveSessionId")!.GetValue(model)) ||
            !ReferenceEquals(messages, model.GetType().GetProperty("Messages")!.GetValue(model)))
            throw new InvalidOperationException("Group toggles must leave the open conversation untouched.");
        Console.WriteLine("PASS: sidebar groups default collapsed, preserve toggles and keep the active chat open.");
    }

    /// <summary>
    /// The sidebar renders a running-session heartbeat whose storyboard starts
    /// while the virtualized session list is being measured. A throw there
    /// (e.g. animating a transform the template loader froze) aborts the whole
    /// window's layout pass, so the transcript rows stay unmeasured and the
    /// chat reads as blank until the turn ends. Stream a turn with a running
    /// session in a grouped sidebar and require every transcript row to keep a
    /// real height throughout.
    /// </summary>
    private static void ExerciseRunningSidebarStream(ChatPage page)
    {
        var model = Type("ChatModel").GetField("Shared", BindingFlags.Static | BindingFlags.Public)!.GetValue(null)!;
        var modelSessions = (IList)model.GetType().GetProperty("Sessions")!.GetValue(model)!;
        string activeId = Guid.NewGuid().ToString();
        for (int i = 0; i < 4; i++)
        {
            var info = Activator.CreateInstance(Type("AgentSessionInfo"), nonPublic: true)!;
            Set(info, "Id", i == 0 ? activeId : Guid.NewGuid().ToString());
            Set(info, "Title", "Heartbeat session " + i);
            Set(info, "GroupName", "Heartbeat project");
            modelSessions.Add(info);
        }
        var state = Activator.CreateInstance(Type("ChatSessionState"), nonPublic: true)!;
        ((IDictionary)model.GetType().GetField("_states", All)!.GetValue(model)!)[activeId] = state;
        model.GetType().GetField("_activeSessionId", All)!.SetValue(model, activeId);
        var messages = (IList)state.GetType().GetProperty("Messages")!.GetValue(state)!;
        Set(model, "Messages", messages);

        var messageType = Type("ChatMessage");
        var assistant = messageType.GetMethod("Assistant", BindingFlags.Static | BindingFlags.Public)!.Invoke(null, null)!;
        messages.Add(messageType.GetMethod("User", BindingFlags.Static | BindingFlags.Public)!
            .Invoke(null, new object[] { "Start a turn with the sidebar heartbeat running", false })!);
        messages.Add(assistant);
        Set(state, "IsRunning", true);
        Set(model, "IsRunning", true);
        var steering = state.GetType().GetProperty("Steering")!.GetValue(state)!;
        steering.GetType().GetMethod("BeginTurn")!.Invoke(steering, new object[] { (Guid)messageType.GetProperty("Id")!.GetValue(assistant)! });

        var vm = page.DataContext;
        var project = vm.GetType().GetMethod("ProjectFromModel", All)!;
        var blocks = (IList)messageType.GetProperty("Blocks")!.GetValue(assistant)!;
        var kindType = Type("ChatBlockKind");
        string[] kinds = { "AgentReasoning", "ShellCommand", "TerminalOutput" };
        project.Invoke(vm, null);
        Pump();
        // The heartbeat fixture explicitly opens its group now that groups default closed.
        var sidebarRows = (IList)vm.GetType().GetProperty("SessionRows")!.GetValue(vm)!;
        var heartbeatGroup = sidebarRows.Cast<object>().Single(row => row.GetType().Name == "SessionGroupHeaderRow" &&
            (string)row.GetType().GetProperty("GroupName")!.GetValue(row)! == "Heartbeat project");
        if (!(bool)heartbeatGroup.GetType().GetProperty("IsCollapsed")!.GetValue(heartbeatGroup)!)
            throw new InvalidOperationException("A newly discovered running group must also default collapsed.");
        ((System.Windows.Input.ICommand)heartbeatGroup.GetType().GetProperty("ToggleCommand")!.GetValue(heartbeatGroup)!).Execute(null);
        Pump();
        // The sidebar is realized once; every tick afterwards must keep the
        // very same heartbeat elements. A new element means the rows were
        // rebuilt mid-stream, which restarts the storyboard before a beat can
        // finish — and is what used to reload the templates (and throw) on
        // every streamed block.
        var heartbeats = new HashSet<int>(HeartbeatIdentities(page));
        if (heartbeats.Count == 0) throw new InvalidOperationException("No sidebar heartbeat was realized for the running session.");
        for (int tick = 0; tick < 6; tick++)
        {
            blocks.Add(Activator.CreateInstance(Type("ChatBlock"),
                new object?[] { Enum.Parse(kindType, kinds[tick % kinds.Length]), "streamed step " + tick, null, null })!);
            project.Invoke(vm, null);
            Pump();
            RequireRenderedTranscript(page, "streaming tick " + tick);
            int[] regenerated = HeartbeatIdentities(page).Where(id => !heartbeats.Contains(id)).ToArray();
            if (regenerated.Length != 0)
                throw new InvalidOperationException($"Sidebar rebuilt {regenerated.Length} session row(s) at streaming tick {tick}.");
        }
        blocks.Add(Activator.CreateInstance(Type("ChatBlock"),
            new object?[] { Enum.Parse(kindType, "FinalAnswer"), "Done.", null, null })!);
        Set(state, "IsRunning", false);
        Set(model, "IsRunning", false);
        project.Invoke(vm, null);
        Pump();
        RequireRenderedTranscript(page, "after final answer");
        Console.WriteLine("Sidebar heartbeat streamed a full turn with the transcript still rendering.");
    }

    /// <summary>Identity of every sidebar heartbeat currently realized. Keyed
    /// on the element itself so a regenerated container shows up as a new
    /// entry even though it renders the same session.</summary>
    private static IEnumerable<int> HeartbeatIdentities(ChatPage page) =>
        Descendants((FrameworkElement)page.FindName("SessionList"))
            .OfType<System.Windows.Shapes.Path>()
            .Where(path => path.Name == "SessionHeartbeat")
            .Select(System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode);

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        int count = System.Windows.Media.VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (var nested in Descendants(child)) yield return nested;
        }
    }

    private static void RequireRenderedTranscript(ChatPage page, string stage)
    {
        var items = (ItemsControl)page.FindName("TranscriptItems");
        var generator = items.ItemContainerGenerator;
        for (int i = 0; i < items.Items.Count; i++)
        {
            if (generator.ContainerFromIndex(i) is not FrameworkElement container || container.ActualHeight <= 0)
                throw new InvalidOperationException($"Transcript row {i} did not render at {stage} — the layout pass is being aborted.");
        }
    }
}
