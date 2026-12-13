namespace SshWorkbench.Core;

// One writer drains each session. No network I/O or asynchronous wait runs under the lock.
internal sealed class TerminalInputQueue
{
    internal const int MaxCharacters = 1 << 20;
    internal const int MaxMessages = 4096;
    internal const int MaxControls = 16;
    internal readonly record struct Item(string? Text, TerminalSize? Size, TaskCompletionSource? Written, byte[]? Binary = null);

    private readonly Queue<Item> entries = new();
    private readonly SemaphoreSlim ready = new(0);
    private TerminalSize? pendingSize;
    private int characters, messages, controls;
    private bool closed;

    internal bool TryEnqueue(string text, TaskCompletionSource? written = null)
    {
        lock (entries)
        {
            if (closed) return false;
            if (text.Length == 0) return true;
            if (written is null)
            {
                if (messages >= MaxMessages || text.Length > MaxCharacters - characters) return false;
                characters += text.Length;
                messages++;
            }
            else
            {
                if (text.Length != 1 || controls >= MaxControls) return false;
                controls++;
            }

            // A trailing resize already owns a permit. Apply it before this input, in order.
            entries.Enqueue(new(text, pendingSize, written));
            if (pendingSize is null) ready.Release();
            pendingSize = null;
            return true;
        }
    }

    // Only the transfer reader submits binary frames, awaiting each write before the next.
    internal bool TryBinary(byte[] bytes, TaskCompletionSource written)
    {
        lock (entries)
        {
            if (closed) return false;
            entries.Enqueue(new(null, pendingSize, written, bytes));
            if (pendingSize is null) ready.Release();
            pendingSize = null;
            return true;
        }
    }

    internal void Resize(TerminalSize size)
    {
        lock (entries)
        {
            if (closed || size.Columns == 0 || size.Rows == 0) return;
            if (pendingSize is null) ready.Release();
            pendingSize = size;
        }
    }

    internal async ValueTask<Item?> TakeAsync(CancellationToken token)
    {
        await ready.WaitAsync(token).ConfigureAwait(false);
        lock (entries)
        {
            if (closed) return null;
            if (entries.TryDequeue(out var item)) return item;
            var size = pendingSize;
            pendingSize = null;
            return new Item(null, size, null);
        }
    }

    // Include the in-flight write in the limit even if the peer has stopped reading.
    internal void Finish(Item item)
    {
        if (item.Text is null) return;
        lock (entries)
        {
            if (item.Written is not null) controls--;
            else
            {
                messages--;
                characters -= item.Text.Length;
            }
        }
    }

    internal void Close()
    {
        lock (entries)
        {
            if (closed) return;
            closed = true;
            entries.Clear();
            pendingSize = null;
            ready.Release();
        }
    }
}
