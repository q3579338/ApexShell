using System.IO;
using System.Text.Json;
using System.Windows.Threading;

namespace SshWorkbench.Desktop;

public partial class SessionPane
{
    private TerminalOutputWindow? terminalOutput;
    private long outputSequence;
    private readonly record struct OutputChunk(long Sequence, int Length, string Json);

    // The UI thread owns the accounting. The SSH reader awaits every handoff, so there
    // can be only one producer waiting for space, even while this pane is hidden.
    private sealed class TerminalOutputWindow
    {
        public const int ChunkBytes = 24 * 1024; // Keep the base64 JSON string below the large object threshold.
        private const int MaxBytes = 128 * 1024;
        private const int MaxChunks = 8;
        private readonly Queue<(long Sequence, int Length)> pending = new(MaxChunks);
        private int bytes;
        private long lastPosted;
        private long lastSmallPost;
        private TaskCompletionSource? space;

        // Reserve room for one worst-case next chunk before resuming the reader.
        public bool Idle => pending.Count == 0;
        private bool HasSpace => pending.Count < MaxChunks && bytes <= MaxBytes - ChunkBytes;

        public bool ShouldCoalesce(bool visible, int readBytes)
        {
            if (visible || readBytes > 4096)
            {
                lastSmallPost = 0;
                return false;
            }
            long now = Environment.TickCount64;
            bool burst = lastSmallPost != 0 && now - lastSmallPost < 64;
            lastSmallPost = now;
            return burst;
        }

        public Task Posted(long sequence, int length)
        {
            pending.Enqueue((sequence, length));
            bytes += length;
            lastPosted = sequence;
            if (HasSpace) return Task.CompletedTask;
            space = new(TaskCreationOptions.RunContinuationsAsynchronously);
            return space.Task;
        }

        public void Acknowledge(long sequence)
        {
            if (sequence > lastPosted) return;
            while (pending.TryPeek(out var next) && next.Sequence <= sequence)
                bytes -= pending.Dequeue().Length;
            if (space != null && HasSpace)
            {
                space.TrySetResult();
                space = null;
            }
        }
    }

    private OutputChunk TakeOutputChunk(ref ReadOnlyMemory<byte> bytes)
    {
        int length = Math.Min(bytes.Length, TerminalOutputWindow.ChunkBytes);
        // Sequence numbers span reconnects. A late xterm callback cannot release
        // any credit in the replacement window. Serialize off the UI thread.
        long sequence = Interlocked.Increment(ref outputSequence);
        string json = JsonSerializer.Serialize(new { type = "output", sequence, data = bytes[..length] });
        bytes = bytes[length..];
        return new(sequence, length, json);
    }

    private async Task SendTerminalOutputAsync(TerminalOutputWindow output, ReadOnlyMemory<byte> bytes, CancellationToken token)
    {
        int readBytes = bytes.Length;
        OutputChunk? waiting = null;
        while (!bytes.IsEmpty || waiting.HasValue)
        {
            token.ThrowIfCancellationRequested();
            // A full 32 KiB SSH read fits in two messages. Share one dispatcher
            // turn when possible, but check the window after each message.
            var first = waiting ?? TakeOutputChunk(ref bytes);
            OutputChunk? second = bytes.IsEmpty ? null : TakeOutputChunk(ref bytes);
            var (capacity, paired, coalesce) = await Dispatcher.InvokeAsync(() =>
            {
                if (closed || !ReferenceEquals(terminalOutput, output)) throw new OperationCanceledException(token);
                token.ThrowIfCancellationRequested();
                WakeRenderer();
                var browser = TerminalWeb.CoreWebView2 ?? throw new IOException(Ui.T("终端页面加载失败。"));
                Task PostChunk(OutputChunk chunk)
                {
                    browser.PostWebMessageAsJson(chunk.Json);
                    return output.Posted(chunk.Sequence, chunk.Length);
                }
                var room = PostChunk(first);
                bool sendBoth = room.IsCompletedSuccessfully && second.HasValue;
                if (sendBoth) room = PostChunk(second.GetValueOrDefault());
                return (room, sendBoth, output.ShouldCoalesce(IsVisible, readBytes));
            }, DispatcherPriority.Background, token).Task.ConfigureAwait(false);
            waiting = paired ? null : second;
            // Background WebViews can throttle timers. Allow slow parsing, but don't
            // wait forever or grant speculative credit if the renderer stops replying.
            if (!capacity.IsCompletedSuccessfully)
                await capacity.WaitAsync(TimeSpan.FromMinutes(2), token).ConfigureAwait(false);
            else if (coalesce)
                // The current read is already posted. Let the SSH stream combine
                // subsequent small writes without holding a tail or a worker thread.
                await Task.Delay(24, token).ConfigureAwait(false);
        }
    }
}
