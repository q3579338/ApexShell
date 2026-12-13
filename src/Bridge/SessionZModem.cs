using System.Runtime.CompilerServices;
using System.Text.Json;
using SshWorkbench.Core;

namespace ApexShell.Bridge;

internal sealed partial class SessionHost
{
    private enum ZInput { Empty, R, S, Rz, Sz, RzArgs, SzArgs, Other }
    private sealed class ZSession
    {
        internal ZInput Input;
        internal bool? Upload;
        internal long Until;
        internal string? Request;
        internal bool FirstFile;
        internal TaskCompletionSource<string[]?>? Choice;
    }

    private readonly ConditionalWeakTable<Tab, ZSession> modem = new();

    // Remember only a command prefix, never shell text or arguments. An unsolicited remote
    // handshake cannot open a picker, and each accepted file still needs its own local choice.
    private void RememberZModemCommand(Tab tab, string text)
    {
        var state = modem.GetOrCreateValue(tab);
        lock (state)
        {
            if (state.Request != null || tab.Terminal?.Transferring == true) return;
            var input = text.AsSpan();
            if (input.StartsWith("\x1b[200~") && input.EndsWith("\x1b[201~")) input = input[6..^6];
            foreach (char c in input)
            {
                if (c is '\r' or '\n')
                {
                    if (state.Input != ZInput.Empty)
                    {
                        state.Upload = state.Input switch
                        {
                            ZInput.Rz or ZInput.RzArgs => true,
                            ZInput.Sz or ZInput.SzArgs => false,
                            _ => null
                        };
                        state.Until = Environment.TickCount64 + 30000;
                    }
                    state.Input = ZInput.Empty;
                    continue;
                }
                state.Upload = null;
                state.Input = (state.Input, c) switch
                {
                    (_, '\x03' or '\x15') => ZInput.Empty,
                    (ZInput.Empty, ' ' or '\t') => ZInput.Empty,
                    (ZInput.Empty, 'r') => ZInput.R,
                    (ZInput.Empty, 's') => ZInput.S,
                    (ZInput.R, 'z') => ZInput.Rz,
                    (ZInput.S, 'z') => ZInput.Sz,
                    (ZInput.Rz, ' ' or '\t') => ZInput.RzArgs,
                    (ZInput.Sz, ' ' or '\t') => ZInput.SzArgs,
                    (ZInput.RzArgs or ZInput.SzArgs, not (';' or '&' or '|' or '<' or '>')) when !char.IsControl(c) => state.Input,
                    _ => ZInput.Other
                };
            }
        }
    }

    private void ForgetZModemCommand(Tab tab)
    {
        if (!modem.TryGetValue(tab, out var state)) return;
        lock (state)
        {
            state.Input = ZInput.Empty;
            if (state.Request == null) state.Upload = null;
        }
    }

    private ZDialogs ZModemDialogs(Tab tab)
    {
        var state = modem.GetOrCreateValue(tab);
        bool AllowStart(bool upload)
        {
            string requestId;
            lock (state)
            {
                if (state.Upload != upload || Environment.TickCount64 > state.Until || tab.Token.IsCancellationRequested)
                    return false;
                state.Request = requestId = Guid.NewGuid().ToString("N");
                state.FirstFile = true;
            }
            if (!upload) emit(new { @event = "session.zmodem", sessionId = tab.Id, requestId, state = "waiting", upload });
            return true;
        }
        async Task<string[]?> Choose(bool upload, string name, long size)
        {
            var choice = new TaskCompletionSource<string[]?>(TaskCreationOptions.RunContinuationsAsynchronously);
            string requestId;
            lock (state)
            {
                if (state.Upload != upload || state.Request == null) return null;
                if (!state.FirstFile) state.Request = Guid.NewGuid().ToString("N");
                state.FirstFile = false;
                requestId = state.Request;
                state.Choice = choice;
            }
            try
            {
                tab.Token.ThrowIfCancellationRequested();
                emit(new { @event = "session.zmodem", sessionId = tab.Id, requestId, state = "choose", upload, name, size });
                return await choice.Task.WaitAsync(TimeSpan.FromMinutes(2), tab.Token);
            }
            catch (TimeoutException) { return null; }
            finally { lock (state) state.Choice = null; }
        }
        void Report(ZProgress progress)
        {
            string? requestId;
            bool transferring = progress.State == ZState.Transferring;
            lock (state)
            {
                requestId = state.Request;
                if (!transferring)
                {
                    state.Request = null;
                    state.Upload = null;
                }
            }
            if (requestId == null || tab.Token.IsCancellationRequested) return;
            emit(new
            {
                @event = "session.zmodem", sessionId = tab.Id, requestId,
                state = progress.State.ToString().ToLowerInvariant(), progress.Upload, progress.Bytes,
                progress.Size, progress.Completed, name = transferring ? progress.Name : ""
            });
        }
        return new(async () => await Choose(true, "", 0) ?? [],
            async (name, size) => (await Choose(false, name, size))?.SingleOrDefault(), Report) { AllowStart = AllowStart };
    }

    private object ZModemReply(Tab? tab, string method, JsonElement args)
    {
        var terminal = Connected(tab);
        var state = modem.GetOrCreateValue(tab!);
        string? request = args.TryGetProperty("requestId", out var id) ? Identifier(id) : null;
        lock (state)
        {
            if (request != null && state.Request != request)
                throw new InvalidOperationException("本次 ZMODEM 文件选择已失效。");
            if (method == "session.zCancel")
            {
                terminal.CancelTransfer();
                state.Choice?.TrySetResult(null);
                return Ok;
            }
            bool upload = method == "session.zUpload";
            if (request == null || state.Choice == null || state.Choice.Task.IsCompleted || state.Upload != upload)
                throw new InvalidOperationException("请在对应的 SSH 会话中重新选择文件。");
            var paths = upload && args.TryGetProperty("paths", out var selected)
                ? selected.EnumerateArray().Select(item => item.GetString() ?? "").ToArray()
                : [args.GetProperty("path").GetString() ?? ""];
            if (paths.Length is < 1 or > 512 ||
                paths.Select(Path.GetFileName).Distinct(StringComparer.OrdinalIgnoreCase).Count() != paths.Length)
                throw new ArgumentException("每次最多选择 512 个文件，文件名不能重复。");
            foreach (var path in paths)
            {
                if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path) || path.StartsWith(@"\\") ||
                    path.StartsWith("//", StringComparison.Ordinal) || Path.GetFullPath(path) != path)
                    throw new ArgumentException("请选择本机文件。");
                try
                {
                    var file = new FileInfo(path);
                    RemoteFiles.LocalChild("", file.Name);
                    for (var dir = file.Directory; dir != null; dir = dir.Parent)
                        if (!dir.Exists || dir.Attributes.HasFlag(FileAttributes.ReparsePoint)) throw new IOException();
                    if (file.LinkTarget != null || (upload ? !file.Exists || file.Length > uint.MaxValue : Path.Exists(path)))
                        throw new IOException();
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
                {
                    throw new IOException(upload ? "请选择小于 4 GiB 的本机普通文件，不支持链接。" :
                        "请选择未被占用的新文件名，不支持覆盖或链接。", ex);
                }
            }
            state.Choice.SetResult(paths);
        }
        return Ok;
    }
}
