using System;
using System.Threading;
using System.Windows.Threading;

namespace OmniKey.Windows;

internal sealed class DesktopInstance : IDisposable
{
    private readonly Mutex gate;
    private readonly EventWaitHandle reopen;
    private RegisteredWaitHandle? listener;
    internal bool IsPrimary { get; }

    internal DesktopInstance(string name)
    {
        // Create the auto-reset event before competing for the mutex. A launch
        // during startup stays pending until the primary dispatcher is ready.
        reopen = new EventWaitHandle(false, EventResetMode.AutoReset, name + ".Reopen");
        gate = new Mutex(false, name, out bool first);
        IsPrimary = first;
        if (!first) reopen.Set();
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
        gate.Dispose();
        reopen.Dispose();
    }
}
