using System.Security.Cryptography;
using System.Text.Json;
using SshWorkbench.Core;

namespace ApexShell.Bridge;

internal sealed partial class SessionHost
{
    // The picker grants access to a path once. Only the bridge may turn a saved
    // request back into a plan; a resume request cannot supply replacement paths.
    private sealed record TransferRequest(Guid Id, long Order, bool Upload, bool Folder,
        string Local, string[] Remote, bool Replace, long? LocalSize, long? LocalModified);
    private sealed record SavedTransfer(TransferRequest Request, TransferPlan[]? Plans = null, int Skipped = 0);
    private sealed record TransferPosition(int Index);
    private const string InvalidTransfer = "传输记录无效或已由其他标签接管。";
    private const string SaveTransferError = "无法保存传输记录，请检查工作区。";

    private sealed class TransferJournal
    {
        private readonly string directory, key;
        private readonly PortableVault vault;

        public TransferJournal(WorkspaceHost workspace, Tab tab)
        {
            var peer = Connected(tab).Peer;
            var server = tab.Server;
            // JsonFile authenticates the filename. Include the actual SSH peer,
            // even if it was only trusted for this connection, and the route.
            key = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
            {
                server.Id, Host = server.Host.ToLowerInvariant(), server.Port, server.Username,
                server.Route, peer.Fingerprint
            })));
            directory = Path.Combine(workspace.DirectoryPath, "transfers");
            vault = workspace.Vault;
            if (new DirectoryInfo(directory).LinkTarget != null)
                throw new FileActionException(SaveTransferError);
        }

        private string FileName(Guid id) => Path.Combine(directory, $"{key}-{id:N}.apx");
        private string Cursor(Guid id) => FileName(id) + ".next";
        public bool Exists(Guid id) => File.Exists(FileName(id));

        public IEnumerable<Guid> Ids()
        {
            if (!Directory.Exists(directory)) yield break;
            foreach (var path in Directory.EnumerateFiles(directory, key + "-*.apx"))
                if (Guid.TryParseExact(Path.GetFileNameWithoutExtension(path)[(key.Length + 1)..], "N", out var id))
                    yield return id;
        }

        public (SavedTransfer Item, int Index) Read(Guid id)
        {
            try
            {
                var item = JsonFile.Read<SavedTransfer>(FileName(id), vault);
                int index = JsonFile.Read<TransferPosition>(Cursor(id), vault)?.Index ?? 0;
                if (item?.Request.Id != id || index < 0 || index > (item.Plans?.Length ?? 0) ||
                    !Path.IsPathFullyQualified(item.Request.Local) || item.Request.Remote.Length == 0)
                    throw new InvalidDataException();
                return (item, index);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidDataException or OverflowException)
            { throw new FileActionException(InvalidTransfer); }
        }

        // The immutable plan can contain thousands of files. Commit a small,
        // encrypted cursor after each rename rather than rewriting the whole tree.
        public void Save(SavedTransfer item) => Write(FileName(item.Request.Id), item);
        public void Advance(Guid id, int index) => Write(Cursor(id), new TransferPosition(index));

        private void Write<T>(string path, T value)
        {
            try { JsonFile.Write(path, value, vault); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            { throw new FileActionException(SaveTransferError); }
        }

        public void Forget(Guid id)
        {
            try
            {
                File.Delete(FileName(id));
                File.Delete(Cursor(id));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            { throw new FileActionException(SaveTransferError); }
        }
    }

    // WorkspaceHost holds an exclusive process lease on the desktop data root.
    // Within that process a single live tab owns each unfinished job.
    private readonly Dictionary<Guid, (Tab Tab, bool Upload, string[] Targets)> queueOwners = [];
    private readonly HashSet<Guid> runningTransfers = [];

    private object RestoreTransfers(Tab tab, TransferJournal journal)
    {
        var items = new List<TransferRequest>();
        int invalid = 0;
        foreach (var id in journal.Ids())
        {
            try
            {
                var request = journal.Read(id).Item.Request;
                var targets = TransferTargets(request);
                lock (gate)
                {
                    tab.Token.ThrowIfCancellationRequested();
                    if (queueOwners.TryGetValue(id, out var owner) && owner.Tab != tab ||
                        runningTransfers.Contains(id) || !journal.Exists(id)) continue;
                    queueOwners[id] = (tab, request.Upload, targets);
                    items.Add(request);
                }
            }
            catch (FileActionException) { invalid++; }
        }
        return new
        {
            items = items.OrderBy(item => item.Order).Select(item => new
            {
                transferId = item.Id, item.Upload, item.Folder, item.Local, item.Remote, item.Replace
            }),
            invalid
        };
    }

    private void ReleaseTransferQueue(Tab tab)
    {
        lock (gate)
            foreach (var id in queueOwners.Where(x => x.Value.Tab == tab).Select(x => x.Key).ToArray())
                queueOwners.Remove(id);
    }

    private static bool SameTarget(ServerProfile a, ServerProfile b) =>
        a.Host.Equals(b.Host, StringComparison.OrdinalIgnoreCase) && a.Port == b.Port && a.Username == b.Username && a.Route == b.Route;

    private static string[] TransferTargets(TransferRequest request)
    {
        if (request.Upload) return request.Remote;
        if (!request.Folder) return [request.Local];
        string[] targets;
        try
        {
            targets = request.Remote.Select(path => RemoteFiles.LocalChild(request.Local, path[(path.LastIndexOf('/') + 1)..])).ToArray();
        }
        catch (IOException) { throw new FileActionException("文件名无法安全保存，请先在远端重命名。"); }
        if (targets.Distinct(StringComparer.OrdinalIgnoreCase).Count() != targets.Length)
            throw new FileActionException("多个项目在本机同名，请分开下载。");
        return targets;
    }

    private bool TargetsReserved(Tab tab, bool upload, string[] targets)
    {
        var comparison = upload ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        char slash = upload ? '/' : Path.DirectorySeparatorChar;
        bool Overlap(string a, string b) => a.Equals(b, comparison) ||
            a.StartsWith(b + slash, comparison) || b.StartsWith(a + slash, comparison);
        lock (gate)
            return queueOwners.Values.Any(x => x.Upload == upload && (!upload || SameTarget(x.Tab.Server, tab.Server)) &&
                x.Targets.Any(a => targets.Any(b => Overlap(a, b))));
    }

    private void RegisterTransfer(Tab tab, TransferJournal journal, SavedTransfer item, bool running)
    {
        var request = item.Request;
        var targets = TransferTargets(request);
        lock (gate)
        {
            tab.Token.ThrowIfCancellationRequested();
            if (TargetsReserved(tab, request.Upload, targets))
                throw new FileActionException("已有任务使用这个目标路径。");
            queueOwners.Add(request.Id, (tab, request.Upload, targets));
            if (running) runningTransfers.Add(request.Id);
        }
        try { journal.Save(item); }
        catch
        {
            lock (gate) { queueOwners.Remove(request.Id); runningTransfers.Remove(request.Id); }
            throw;
        }
    }

    private void ForgetTransfer(TransferJournal journal, Guid id)
    {
        journal.Forget(id);
        lock (gate) queueOwners.Remove(id);
    }
}
