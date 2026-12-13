using System.Text.Json;
using SshWorkbench.Core;

namespace ApexShell.Bridge;

internal sealed partial class SessionHost
{
    private sealed record PingResult(string? SessionId, string State, double Milliseconds);
    private string? activePing;
    private long nextPingRound;

    // One request represents one round, not a background job. A closed renderer cannot leave a loop running.
    private async Task<object> PingAsync(JsonElement args, CancellationToken token)
    {
        var operationId = Identifier(args.GetProperty("operationId"));
        if (args.TryGetProperty("cancel", out var stop) && stop.GetBoolean())
        {
            lock (gate)
            {
                if (activePing != operationId || !operations.TryGetValue(operationId, out var pending))
                    return new { cancelled = false };
                _ = pending.CancelAsync();
                return new { cancelled = true };
            }
        }

        var list = args.GetProperty("sessionIds");
        if (list.ValueKind != JsonValueKind.Array || list.GetArrayLength() > 4)
            throw new ArgumentException("最多选择 4 个 SSH 测点。");
        var ids = list.EnumerateArray().Select(Identifier).ToArray();
        if (ids.Distinct(StringComparer.Ordinal).Count() != ids.Length)
            throw new ArgumentException("同一个会话只能选择一次。");

        // Never accept an address or a command from the renderer. Pin both destination and sources.
        if (args.GetProperty("expectedVersion").ValueKind != JsonValueKind.String)
            throw new ArgumentException("请选择一台已保存的服务器。");
        workspace.CheckConnectionVersion(args);
        var serverId = args.GetProperty("serverId").GetGuid();
        var server = workspace.Workspace.Servers.Find(s => s.Id == serverId);
        if (server == null || PingProbe.Host(server.Host) is not { } host)
            throw new ArgumentException("目标地址无效，请检查已保存的服务器。");
        var tabs = ids.Select(Find).ToArray();
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(token);
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            var remaining = nextPingRound - Environment.TickCount64;
            if (activePing != null || remaining > 0)
                return new { retryAfter = Math.Max(500, remaining), results = Array.Empty<PingResult>() };
            if (!operations.TryAdd(operationId, cancel)) throw new InvalidOperationException("此任务正在执行。");
            activePing = operationId;
        }

        var ct = cancel.Token;
        var results = new PingResult[ids.Length + 1];
        try
        {
            foreach (var chunk in Enumerable.Range(0, results.Length).Chunk(3))
            {
                ct.ThrowIfCancellationRequested();
                workspace.CheckConnectionVersion(args);
                lock (gate) nextPingRound = Environment.TickCount64 + 5000;
                await Task.WhenAll(chunk.Select(MeasureAsync));
            }
            ct.ThrowIfCancellationRequested();
            workspace.CheckConnectionVersion(args);
            return new { retryAfter = Math.Max(0, nextPingRound - Environment.TickCount64), results };
        }
        finally
        {
            lock (gate)
            {
                activePing = null;
                operations.Remove(operationId);
            }
        }

        async Task MeasureAsync(int index)
        {
            ct.ThrowIfCancellationRequested();
            PingSample sample;
            try
            {
                if (index == 0) sample = await PingProbe.LocalAsync(host, ct);
                else if (tabs[index - 1] is not { Terminal: { } terminal } tab || tab.Token.IsCancellationRequested)
                    sample = new(PingState.Disconnected);
                else if (!tab.Server.EnableExecChannel) sample = new(PingState.ExecDisabled);
                else sample = await terminal.PingAsync(host, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch { sample = new(PingState.Unavailable); }
            results[index] = new(index == 0 ? null : ids[index - 1], sample.State.ToString(), sample.Milliseconds);
        }
    }
}
