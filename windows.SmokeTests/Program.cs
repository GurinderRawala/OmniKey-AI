using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using OmniKey.Windows;
using OmniKey.Windows.Views.Pages;

internal static class Program
{
    private static readonly Assembly AppAssembly = typeof(App).Assembly;
    private static readonly List<Exception> Errors = new();
    private static readonly BindingFlags All = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    [STAThread]
    private static int Main()
    {
        // The app's production handler swallows dispatcher errors; tests must not.
        using var watchdog = new Timer(_ => Environment.FailFast("Chat layout stalled for 45 seconds."), null, 45000, Timeout.Infinite);
        var app = new App { ShutdownMode = ShutdownMode.OnExplicitShutdown };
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
            ExerciseSend(page, window);
            ExerciseProjection(page, window);
            Console.WriteLine("PASS: send, running tools, resize and completion render without dispatcher errors.");
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error);
            foreach (var pending in Errors) Console.Error.WriteLine(pending);
            return 1;
        }
        finally { window?.Close(); app.Shutdown(); }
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

}
