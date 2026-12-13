using SshWorkbench.Core;

namespace ApexShell.Bridge;

internal sealed partial class SessionHost
{
    private sealed class Tab
    {
        private readonly Action<object> emit;
        private readonly object sync = new();
        private readonly CancellationTokenSource lifetime = new();
        private readonly SemaphoreSlim window = new(12, 12);
        private readonly HashSet<long> outstanding = [];
        private long sequence;
        private string? promptId;
        private TaskCompletionSource<HostKeyDecision>? prompt;
        private Task? stopping;

        internal string Id { get; }
        internal ServerProfile Server { get; }
        internal string Secret { get; private set; }
        internal SshTransport Transport { get; }
        internal SshRoute? Route;
        internal volatile TerminalSession? Terminal;
        internal int SpeedTestRunning;
        internal readonly SemaphoreSlim FileGate = new(1, 1);
        internal RemoteFiles? Files;
        internal readonly TaskCompletionSource Finished = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal CancellationToken Token { get; }

        internal Tab(string id, ServerProfile server, string secret, SshTransport transport, Action<object> emit)
        {
            Id = id;
            Server = server;
            Secret = secret;
            Transport = transport;
            this.emit = emit;
            Token = lifetime.Token;
        }

        internal HostKeyDecision Approve(HostIdentity identity, string? previous)
        {
            var requestId = Guid.NewGuid().ToString("N");
            var response = new TaskCompletionSource<HostKeyDecision>(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (sync)
            {
                if (stopping != null || prompt != null) return HostKeyDecision.Cancel;
                promptId = requestId;
                prompt = response;
            }
            try
            {
                emit(new
                {
                    @event = "session.hostKey", sessionId = Id, requestId,
                    identity.Host, identity.Port, identity.Algorithm, identity.Fingerprint, previousFingerprint = previous
                });
                // SSH.NET requires a decision in this callback, before authentication.
                // No tab or workspace lock is held while the desktop asks the user.
                return response.Task.WaitAsync(TimeSpan.FromMinutes(2), Token).GetAwaiter().GetResult();
            }
            catch (Exception error) when (error is TimeoutException or OperationCanceledException)
            { return HostKeyDecision.Cancel; }
            finally
            {
                lock (sync) { prompt = null; promptId = null; }
            }
        }

        internal bool Decide(string requestId, HostKeyDecision decision)
        {
            lock (sync) return stopping == null && requestId == promptId && prompt?.TrySetResult(decision) == true;
        }

        internal async Task OutputAsync(ReadOnlyMemory<byte> bytes)
        {
            await window.WaitAsync(Token);
            Token.ThrowIfCancellationRequested();
            long seq = ++sequence;
            lock (sync) outstanding.Add(seq);
            emit(new { @event = "session.output", sessionId = Id, seq, data = Convert.ToBase64String(bytes.Span) });
        }

        internal void Acknowledge(long seq)
        {
            // Duplicate, late or unknown acknowledgements cannot enlarge the window.
            lock (sync) if (outstanding.Remove(seq)) window.Release();
        }

        internal Task StopAsync()
        {
            lock (sync) return stopping ??= lifetime.CancelAsync();
        }

        internal async Task CleanupAsync()
        {
            // Let a cancelling transfer clean up its own temporary file before disconnecting SFTP.
            try { await StopAsync(); }
            finally
            {
                await FileGate.WaitAsync();
                try
                {
                    Secret = string.Empty;
                    using var route = Route;
                    using var terminal = Terminal;
                    Files?.Dispose();
                }
                finally
                {
                    FileGate.Release();
                    lifetime.Dispose();
                }
            }
        }
    }
}
