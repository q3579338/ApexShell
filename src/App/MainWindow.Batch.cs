using System.Windows.Interop;
using System.Windows.Threading;

namespace SshWorkbench.Desktop;

public partial class MainWindow
{
    // Limit the expensive WebView + SSH startup phase across all batch requests in a workspace.
    // Keep one producer per batch on the dispatcher so tab insertion follows the selection order.
    internal const int MaxBatchStarts = 4;
    private int batchGeneration;
    private void StopQueuedStarts() => batchGeneration++;

    internal async Task OpenServerBatchAsync(IEnumerable<Guid> ids)
    {
        var initial = SessionTabs.SelectedItem as SessionTab;
        SessionTab? first = null, last = null;
        void Added(SessionTab tab)
        {
            first ??= tab;
            last = tab;
        }
        await RunConnectionBatchAsync(ids, id =>
            OpenServerCoreAsync(workspace.Servers.Find(s => s.Id == id), initial, Added));
        // Present the first tab while starting the rest. Respect manual switches during the batch.
        if (!exiting && last != null && sessions.Contains(last) &&
            (tools.Preferences.AutoSelect || initial == null) && SessionTabs.SelectedItem == (initial ?? first))
            SessionTabs.SelectedItem = last;
    }

    internal async Task RunConnectionBatchAsync<T>(IEnumerable<T> items, Func<T, Task> start)
    {
        int generation = batchGeneration;
        bool Stopped() => exiting || importing || generation != batchGeneration;
        var pending = new List<Task>(MaxBatchStarts);
        async Task RunOne(T item)
        {
            try { await start(item); }
            finally { group.BatchStarts.Release(); }
        }

        try
        {
            foreach (var item in items)
            {
                if (Stopped()) break;
                if (pending.Count == MaxBatchStarts)
                {
                    var complete = await Task.WhenAny(pending);
                    pending.Remove(complete);
                    await complete;
                }
                // A dialog runs its own message loop. Do not open a second login prompt inside it.
                await Dispatcher.Yield(DispatcherPriority.Background);
                await group.BatchStarts.WaitAsync();
                while (!Stopped() && ComponentDispatcher.IsThreadModal) await Task.Delay(60);
                if (Stopped())
                {
                    group.BatchStarts.Release();
                    break;
                }
                pending.Add(RunOne(item));
            }
        }
        finally { await Task.WhenAll(pending); }
    }
}
