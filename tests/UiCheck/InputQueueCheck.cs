using SshWorkbench.Core;

internal static partial class Program
{
    private static void CheckInputQueue()
    {
        static void Require(bool condition, string detail)
        {
            if (!condition) throw new InvalidOperationException("Terminal input queue: " + detail);
        }
        static TerminalInputQueue.Item Next(TerminalInputQueue queue)
        {
            var next = queue.TakeAsync(CancellationToken.None);
            if (!next.IsCompletedSuccessfully || next.Result is not { } item)
                throw new InvalidOperationException("Missing queued input.");
            return item;
        }

        var slow = new TerminalInputQueue();
        var other = new TerminalInputQueue();
        string paste = new string('界', TerminalInputQueue.MaxCharacters - 2) + "🙂";
        Require(!slow.TryEnqueue(paste + "\r") && slow.TryEnqueue(paste), "whole-paste admission");
        var held = Next(slow);
        Require(held.Text == paste && !slow.TryEnqueue("x"), "in-flight character limit");
        Require(other.TryEnqueue("separate\r") && Next(other).Text == "separate\r", "session independence");
        var control = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Require(slow.TryEnqueue("\u0003", control), "reserved interrupt");
        slow.Finish(held);
        slow.Resize(new(80, 20, 0, 0));
        slow.Resize(TerminalSize.Default);
        Require(slow.TryEnqueue("after\r"), "recovery");
        var interrupt = Next(slow);
        Require(interrupt.Written == control && interrupt.Text == "\u0003" && interrupt.Size is null &&
            !control.Task.IsCompleted, "control order and completion");
        slow.Finish(interrupt);
        var after = Next(slow);
        Require(after.Text == "after\r" && after.Size == TerminalSize.Default, "resize order");
        slow.Finish(after);

        var burst = new TerminalInputQueue();
        int accepted = 0;
        Parallel.For(0, 8, producer =>
        {
            for (int i = 0; i < TerminalInputQueue.MaxMessages / 4; i++)
                if (burst.TryEnqueue($"{producer}/{i}")) Interlocked.Increment(ref accepted);
        });
        Require(accepted == TerminalInputQueue.MaxMessages && !burst.TryEnqueue("overflow"), "message bound");
        for (int i = 0; i < TerminalInputQueue.MaxControls; i++)
            Require(burst.TryEnqueue("\u0004", new TaskCompletionSource()), "control reserve");
        Require(!burst.TryEnqueue("\u0003", new TaskCompletionSource()), "control bound");
        for (uint i = 1; i <= 1000; i++) burst.Resize(new(i, 32, 0, 0));
        var seen = new int[8];
        for (int i = 0; i < accepted; i++)
        {
            var current = Next(burst);
            var parts = current.Text!.Split('/');
            Require(parts.Length == 2 && int.Parse(parts[1]) == seen[int.Parse(parts[0])]++, "producer order");
            burst.Finish(current);
        }
        for (int i = 0; i < TerminalInputQueue.MaxControls; i++)
        {
            var current = Next(burst);
            Require(current.Text == "\u0004", "FIFO control");
            burst.Finish(current);
        }
        Require(Next(burst).Size == new TerminalSize(1000, 32, 0, 0), "coalesced final size");
        var idle = burst.TakeAsync(CancellationToken.None).AsTask();
        Require(!idle.IsCompleted, "extra message after resize");
        burst.Close();
        Require(idle.WaitAsync(TimeSpan.FromSeconds(3)).GetAwaiter().GetResult() is null &&
            !burst.TryEnqueue("closed"), "close wakeup and rejection");
        Console.WriteLine($"Input queue passed: {accepted} FIFO messages, bounded paste and controls, resize, recovery, close.");
    }
}
