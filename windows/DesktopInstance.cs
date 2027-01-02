using System;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Threading;

namespace OmniKey.Windows;

internal sealed class DesktopInstance : IDisposable
{
    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int processId);

    private readonly MemoryMappedFile owner;
    private readonly Mutex gate;
    private readonly EventWaitHandle reopen;
    private RegisteredWaitHandle? listener;
    internal bool IsPrimary { get; }

    internal DesktopInstance(string name)
    {
        // Create the auto-reset event before competing for the mutex. A launch
        // during startup stays pending until the primary dispatcher is ready.
        reopen = new EventWaitHandle(false, EventResetMode.AutoReset, name + ".Reopen");
        owner = MemoryMappedFile.CreateOrOpen(name + ".Owner", sizeof(int));
        gate = new Mutex(false, name, out bool first);
        IsPrimary = first;
        using var view = owner.CreateViewAccessor();
        if (first) view.Write(0, Environment.ProcessId);
        else
        {
            // Windows grants foreground rights to the new launch. Transfer them
            // to the primary only; a concurrent cold start may still be publishing its PID.
            SpinWait.SpinUntil(() => view.ReadInt32(0) > 0, 250);
            int pid = view.ReadInt32(0);
            if (pid > 0) AllowSetForegroundWindow(pid);
            reopen.Set();
        }
    }

    internal void Listen(Dispatcher dispatcher, Action restore)
    {
        if (!IsPrimary || listener is not null) throw new InvalidOperationException();
        listener = ThreadPool.RegisterWaitForSingleObject(reopen, (_, _) =>
        {
            if (!dispatcher.HasShutdownStarted) dispatcher.BeginInvoke(restore);
        }, null, Timeout.Infinite, executeOnlyOnce: false);
    }

    public void Dispose()
    {
        listener?.Unregister(null);
        owner.Dispose();
        gate.Dispose();
        reopen.Dispose();
    }
}
