using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SshWorkbench.Core;

namespace SshWorkbench.Desktop;

public enum TransferState { Waiting, Running, Paused, Failed, Finished, Cancelling, Cancelled }

public sealed class TransferItem(TransferPlan plan, string journal, long order) : INotifyPropertyChanged
{
    public TransferPlan Plan { get; } = plan;
    public string Journal { get; } = journal;
    public long Order { get; } = order;
    public TransferState State { get; private set; }
    private Func<string>? detailText;
    public string Detail => detailText?.Invoke() ?? "";
    public string Title => Path.GetFileName(Plan.Local);
    public string Direction => Plan.Upload ? Ui.T("上传 ↑") : Ui.T("下载 ↓");
    public string Location => $"{Plan.Local}\n{Plan.Remote}";
    public long Bytes { get; private set; }
    public double Progress => State == TransferState.Finished ? 100 : Plan.Size == 0 ? 0 : Math.Min(100, 100d * Bytes / Plan.Size);
    public string Size => Plan.Directory ? Ui.T("创建文件夹") : $"{Progress:0.#}%  ·  " + (Plan.Size < 1024 ? $"{Plan.Size} B" :
        Plan.Size < 1048576 ? $"{Plan.Size / 1024d:0.#} KiB" : Plan.Size < 1073741824 ? $"{Plan.Size / 1048576d:0.#} MiB" : $"{Plan.Size / 1073741824d:0.##} GiB");
    public string Status => State switch
    {
        TransferState.Waiting => Ui.T("排队中"), TransferState.Running => Ui.T("传输中"), TransferState.Paused => Ui.T("已暂停"),
        TransferState.Failed => Ui.T("失败"), TransferState.Finished => Ui.T("已完成"), TransferState.Cancelling => Ui.T("取消中"), _ => Ui.T("已取消")
    };
    public event PropertyChangedEventHandler? PropertyChanged;
    public void Update(TransferState state, string detail = "") =>
        UpdateLabel(state, detail.Length == 0 ? null : () => detail);

    internal void UpdateLabel(TransferState state, Func<string>? text)
    {
        State = state;
        detailText = text;
        RefreshLabels();
    }

    internal void RefreshLabels() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
    public void Report(long bytes)
    {
        if (State != TransferState.Running) return;
        Bytes = bytes;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Progress)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Size)));
    }
}

// Each encrypted file represents one unfinished item. The exclusive lease keeps tabs and
// independent application instances from claiming each other's transfers.
internal sealed class TransferJournal : IDisposable
{
    private sealed record Record(long Order, TransferPlan Plan);
    private readonly string folder;
    private readonly PortableVault? vault;
    private readonly string extension;
    private readonly Dictionary<string, FileStream> leases = [];
    private long next = DateTime.UtcNow.Ticks;

    public TransferJournal(string directory, ServerProfile server, PortableVault? vault = null)
    {
        this.vault = vault;
        extension = WorkspaceFiles.Extension(vault);
        string key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{server.Id:N}\n{server.Endpoint}\n{server.Username}")));
        folder = Path.Combine(directory, "transfers", key);
    }

    private bool Claim(string path)
    {
        if (leases.ContainsKey(path)) return false;
        try
        {
            leases[path] = new FileStream(path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
            return true;
        }
        catch (IOException) { return false; }
    }

    public TransferItem Save(TransferPlan plan)
    {
        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, plan.Id.ToString("N") + extension);
        if (!Claim(path)) throw new IOException(Ui.T("无法锁定传输任务。"));
        var record = new Record(++next, plan);
        try
        {
            if (File.Exists(path)) throw new IOException(Ui.T("传输任务已存在。"));
            WorkspaceFiles.Write(path, record, vault, Purpose(path));
            return new TransferItem(plan, path, record.Order);
        }
        catch { Release(path); throw; }
    }

    public List<TransferItem> Restore(out int invalid)
    {
        invalid = 0;
        var items = new List<TransferItem>();
        if (!Directory.Exists(folder)) return items;
        foreach (var path in Directory.EnumerateFiles(folder, "*" + extension))
        {
            if (!Claim(path)) continue;
            try
            {
                var record = WorkspaceFiles.Read<Record>(path, vault, Purpose(path));
                if (record is null || record.Plan.Id.ToString("N") != Path.GetFileNameWithoutExtension(path)) throw new InvalidDataException();
                var row = new TransferItem(record.Plan, path, record.Order);
                row.UpdateLabel(TransferState.Paused, () => Ui.T("上次未完成。确认路径后点击继续。"));
                items.Add(row);
                next = Math.Max(next, record.Order);
            }
            catch (Exception) { Release(path); invalid++; }
        }
        return items.OrderBy(x => x.Order).ToList();
    }

    internal static string Purpose(string path) => "transfer/" + Path.GetFileName(Path.GetDirectoryName(path)) + "/" + Path.GetFileName(path);

    public void Forget(TransferItem row)
    {
        File.Delete(row.Journal);
        Release(row.Journal);
    }

    private void Release(string key)
    {
        if (leases.Remove(key, out var stream)) stream.Dispose();
    }

    public void Dispose()
    {
        foreach (var stream in leases.Values) stream.Dispose();
        leases.Clear();
    }
}

internal sealed class TransferQueue : IDisposable
{
    private readonly TransferJournal journal;
    private RemoteFiles? remote;
    private CancellationToken lifetime;
    private CancellationTokenSource? current;
    private TransferItem? running;
    private bool disposed, pumping;
    public ObservableCollection<TransferItem> Rows { get; } = [];
    public event Action<Func<string>>? Changed;
    public event Action? Uploaded;

    public TransferQueue(string path, ServerProfile server, PortableVault? vault = null) => journal = new TransferJournal(path, server, vault);

    public void Attach(RemoteFiles files, CancellationToken token)
    {
        remote = files;
        lifetime = token;
        try
        {
            var restored = journal.Restore(out int invalid);
            foreach (var row in restored) Rows.Add(row);
            int count = restored.Count;
            if (count > 0 || invalid > 0) Changed?.Invoke(() => Ui.F($"{count} 项可在队列中继续，{invalid} 项读取失败。"));
        }
        catch (Exception ex)
        {
            string message = ex.Message;
            Changed?.Invoke(() => Ui.F($"无法恢复传输任务。{message}"));
        }
    }

    public void Disconnect()
    {
        remote = null;
        foreach (var row in Rows.Where(x => x.State is TransferState.Waiting or TransferState.Running or TransferState.Cancelling))
            row.UpdateLabel(TransferState.Paused, () => Ui.T("连接已断开，重连后可继续。"));
        current?.Cancel();
    }

    public async Task EnqueueAsync(IEnumerable<TransferPlan> plans, CancellationToken token)
    {
        var pending = Rows.Where(x => x.State is not (TransferState.Cancelled or TransferState.Finished)).Select(x => x.Plan).ToArray();
        var uploads = pending.Where(p => p.Upload).Select(p => p.Remote).ToHashSet(StringComparer.Ordinal);
        var downloads = pending.Where(p => !p.Upload).Select(p => p.Local).ToHashSet(StringComparer.OrdinalIgnoreCase);
        long last = Environment.TickCount64;
        try
        {
            foreach (var plan in plans)
            {
                token.ThrowIfCancellationRequested();
                ObjectDisposedException.ThrowIf(disposed, this);
                if (plan.Upload ? !uploads.Add(plan.Remote) : !downloads.Add(plan.Local)) continue;
                Rows.Add(journal.Save(plan));
                if (Environment.TickCount64 - last < 25) continue;
                await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);
                last = Environment.TickCount64;
            }
        }
        finally { Start(); }
    }

    public void Pause(TransferItem row)
    {
        if (row.State is not (TransferState.Waiting or TransferState.Running)) return;
        row.Update(TransferState.Paused);
        if (row == running) current?.Cancel();
        Notify(row);
    }

    public void Resume(TransferItem row)
    {
        if (row.State is not (TransferState.Paused or TransferState.Failed)) return;
        if (remote is null || lifetime.IsCancellationRequested) { row.UpdateLabel(TransferState.Paused, () => Ui.T("请先重新连接 SFTP。")); return; }
        row.Update(TransferState.Waiting);
        Start();
    }

    public void Cancel(TransferItem row)
    {
        if (row.State is TransferState.Cancelled or TransferState.Finished) return;
        if (remote is null || lifetime.IsCancellationRequested) { row.UpdateLabel(TransferState.Paused, () => Ui.T("请重连 SFTP 后再清理临时文件。")); return; }
        row.Update(TransferState.Cancelling);
        if (row == running) current?.Cancel();
        Start();
    }

    public void Clear()
    {
        foreach (var row in Rows.Where(x => x.State is TransferState.Finished or TransferState.Cancelled).ToArray()) Rows.Remove(row);
        Changed?.Invoke(() => Ui.T("已清除结束的传输记录。"));
    }

    private void Notify(TransferItem row) => Changed?.Invoke(() => $"{row.Status}  ·  {row.Title}  {row.Detail}");

    private async void Start()
    {
        if (pumping || disposed) return;
        pumping = true;
        bool refresh = false;
        try
        {
            while (!disposed && remote is { } files && !lifetime.IsCancellationRequested &&
                   (Rows.FirstOrDefault(x => x.State == TransferState.Cancelling) ?? Rows.FirstOrDefault(x => x.State == TransferState.Waiting)) is { } item)
            {
                running = item;
                using var work = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
                current = work;
                bool cancelling = item.State == TransferState.Cancelling;
                try
                {
                    if (cancelling)
                    {
                        await files.DiscardPartialAsync(item.Plan, work.Token);
                        item.Update(TransferState.Cancelled);
                    }
                    else
                    {
                        item.Update(TransferState.Running);
                        Notify(item);
                        var progress = new Progress<long>(item.Report);
                        await Task.Run(() => files.TransferAsync(item.Plan, progress, work.Token), work.Token);
                        item.Update(TransferState.Finished);
                        refresh |= item.Plan.Upload;
                    }
                    try { journal.Forget(item); }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException) { item.UpdateLabel(item.State, () => Ui.T("无法清理本机传输记录。")); }
                }
                catch (Exception ex) when (work.IsCancellationRequested)
                {
                    if (item.State == TransferState.Running) item.Update(TransferState.Paused, ex is OperationCanceledException ? "" : ex.Message);
                }
                catch (Exception ex) { item.Update(TransferState.Failed, ex.Message); }
                finally { current = null; running = null; Notify(item); }
            }
        }
        finally
        {
            pumping = false;
            if (disposed) journal.Dispose();
            else if (refresh) Uploaded?.Invoke();
        }
    }

    public void Dispose()
    {
        disposed = true;
        Disconnect();
        if (!pumping) journal.Dispose();
    }
}
