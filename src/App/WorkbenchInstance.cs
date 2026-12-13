using System.Windows.Threading;

namespace SshWorkbench.Desktop;

/// <summary>One workspace writer per Windows user and logon session. Create and dispose on the UI thread.</summary>
internal sealed class WorkbenchInstance : IDisposable
{
    private readonly Mutex mutex;
    private readonly EventWaitHandle restore;
    private RegisteredWaitHandle? listener;
    public bool IsPrimary { get; private set; }

    public WorkbenchInstance(string name)
    {
        // A second process may still hold a handle to an unowned or abandoned mutex.
        // Only actual ownership determines whether a workspace can be opened.
        mutex = new Mutex(false, name);
        try
        {
            restore = new EventWaitHandle(false, EventResetMode.AutoReset, name + "-Restore");
        }
        catch
        {
            mutex.Dispose();
            throw;
        }
        try
        {
            if (!mutex.WaitOne(0))
            {
                restore.Set();
                // Also cover a relaunch while the old dispatcher is already shutting down.
                if (!mutex.WaitOne(350)) return;
            }
        }
        catch (AbandonedMutexException)
        {
            // WaitOne transferred ownership after the previous UI thread exited.
        }
        IsPrimary = true;
    }

    public void Listen(Dispatcher dispatcher, Action show)
    {
        if (!IsPrimary || listener != null) throw new InvalidOperationException();
        listener = ThreadPool.RegisterWaitForSingleObject(restore, (_, _) =>
        {
            if (!dispatcher.HasShutdownStarted)
                dispatcher.InvokeAsync(() => { if (IsPrimary && !dispatcher.HasShutdownStarted) show(); });
        }, null, Timeout.Infinite, executeOnlyOnce: false);
    }

    public void Dispose()
    {
        listener?.Unregister(null);
        restore.Dispose();
        if (IsPrimary)
        {
            IsPrimary = false;
            mutex.ReleaseMutex();
        }
        mutex.Dispose();
    }
}
