using System.Runtime.InteropServices;
using System.Text;
using static SshWorkbench.Core.ZWire;

namespace SshWorkbench.Core;

internal enum ZState { Transferring, Done, Cancelled, Failed, Skipped }
internal record ZProgress(ZState State, bool Upload, string Name, long Bytes, long Size, int Completed);
internal record ZDialogs(Func<Task<string[]>> ChooseFiles, Func<string,long,Task<string?>> SaveAs,
    Action<ZProgress> Report)
{
    internal Func<bool,bool>? AllowStart { get; init; }
}

// Single consumer on the SSH reader. Never interpret a remote pathname as a local destination.
// No remote commands, no automatic choice of upload sources and no reconnect resume.
internal sealed class ZModem(ZDialogs dialogs, Func<byte[],Task> write, Func<ReadOnlyMemory<byte>,Task> display,
    CancellationToken token) : IDisposable
{
    private enum Phase { Idle, Offer, Sending, AwaitReceipt, FinishUpload, Receiving, WaitOO }
    private Phase phase;
    private readonly List<byte> pending = [];
    private byte[]? decoded, sendBuffer;
    private Frame? packetHeader;
    private readonly Queue<string> uploads = new();
    private FileStream? stream;
    private string? partial, destination;
    private string name = "";
    private long size, position, lastActivity, lastProgress;
    private int completed, skipped, cancelled;
    private bool upload;
    private volatile bool busy, draining;
    internal bool Stopping => Volatile.Read(ref cancelled) != 0 || draining;
    internal bool Active => busy || draining;
    internal bool WaitingPrefix => !busy && pending.Count != 0;
    internal void Abort() { if (busy) Interlocked.Exchange(ref cancelled,1); }
    private void Report(ZState state) => dialogs.Report(new(state, upload, name, position, size, completed));

    private void CloseFile()
    {
        try { stream?.Dispose(); }
        finally
        {
            stream = null;
            if (partial != null)
            {
                try { File.Delete(partial); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
            partial = destination = null;
        }
    }

    private void Reset()
    {
        CloseFile();
        phase = Phase.Idle;
        busy = false;
        packetHeader = null;
        uploads.Clear();
        decoded = sendBuffer = null;
        Interlocked.Exchange(ref cancelled,0);
    }
    public void Dispose() => Reset();

    internal async Task TickAsync()
    {
        if (draining) { draining = false; return; }
        if (WaitingPrefix)
        {
            var tail = pending.ToArray();
            pending.Clear();
            await display(tail);
        }
        else if (busy && (cancelled != 0 || Environment.TickCount64 - lastActivity >= 60000))
            await StopAsync(cancelled == 0 ? ZState.Failed : ZState.Cancelled);
    }

    private async Task StopAsync(ZState reason)
    {
        pending.Clear();
        try { await write(Cancel); }
        finally { draining = true; Reset(); Report(reason); }
    }

    internal async Task FeedAsync(ReadOnlyMemory<byte> bytes)
    {
        // Discard in-flight data until a quiet read interval or a peer cancellation.
        // A terminal must never render trailing binary blocks as escape sequences.
        if (draining)
        {
            int ack = bytes.Span.IndexOf(Cancel.AsSpan(0, 5));
            if (ack < 0) return;
            do { ack++; } while (ack < bytes.Length && bytes.Span[ack] is 24 or 8);
            if (ack == bytes.Length) return;
            draining = false;
            bytes = bytes[ack..];
        }
        if (phase == Phase.Idle && pending.Count == 0)
        {
            int star = bytes.Span.IndexOf((byte)'*');
            if (star < 0) { await display(bytes); return; }
            if (star > 0) { await display(bytes[..star]); bytes = bytes[star..]; }
        }
        pending.AddRange(bytes.Span);
        try
        {
            while (pending.Count != 0)
            {
                token.ThrowIfCancellationRequested();
                if (busy && cancelled != 0) throw new OperationCanceledException();
                if (phase == Phase.Idle)
                {
                    int normal = FindStart(out bool found);
                    if (normal > 0)
                    {
                        var text = pending.GetRange(0,normal).ToArray();
                        pending.RemoveRange(0,normal);
                        await display(text);
                    }
                    if (!found) return;
                }
                if (phase == Phase.WaitOO)
                {
                    if (pending.Count == 1 && pending[0] == 'O') return;
                    if (pending.Count >= 2 && pending[0] == 'O' && pending[1] == 'O')
                        pending.RemoveRange(0,2);
                    Complete();
                    continue;
                }
                if (packetHeader is { } h)
                {
                    decoded ??= new byte[64 * 1024 + 5];
                    int used = Decode(CollectionsMarshal.AsSpan(pending), h.Wide, true, decoded, out int length, out byte end);
                    if (used == 0) break;
                    pending.RemoveRange(0, used);
                    if (end is End or AckEnd) packetHeader = null;
                    await ReceivePacket(h.Type, length, end);
                }
                else
                {
                    int pad = pending.IndexOf((byte)'*');
                    if (pad < 0 && pending.Count < 5 && pending.All(b => b is 17 or 19 or 10 or 13))
                    { pending.Clear(); return; }
                    if (pad < 0 || pad > 128 || pending.Take(pad).Count(b => b == Esc) >= 5)
                        throw new InvalidDataException();
                    if (pad > 0) pending.RemoveRange(0,pad);
                    int used = Header(CollectionsMarshal.AsSpan(pending), out var frame);
                    if (used == 0) break;
                    pending.RemoveRange(0,used);
                    await Handle(frame);
                }
                lastActivity = Environment.TickCount64;
            }
            if (pending.Count > 132 * 1024) throw new InvalidDataException();
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { await StopAsync(ZState.Cancelled); }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException
            or ArgumentException or NotSupportedException or System.ComponentModel.Win32Exception)
        {
            if (busy) await StopAsync(ZState.Failed);
            else throw;
        }
    }

    private int FindStart(out bool found)
    {
        found = false;
        var span = CollectionsMarshal.AsSpan(pending);
        for (int i = 0; i < span.Length; i++)
        {
            if (span[i] != '*') continue;
            var part = span[i..];
            if (part.Length < Prefix.Length && Prefix.StartsWith(part)) return i;
            if (!part.StartsWith(Prefix)) continue;
            int n = TryHex(part,out var frame);
            if (n == 0) return i;
            if (n < 0 || frame.Type is not (Request or Ready)) continue;
            if (part.Length < 20) return i;
            if (part[18] != 13 || part[19] is not (10 or 138)) continue;
            found = true;
            return i;
        }
        return span.Length;
    }

    private void Complete()
    {
        Reset();
        Report(skipped == 0 ? ZState.Done : ZState.Skipped);
    }

    private async Task Handle(Frame h)
    {
        if (phase == Phase.Idle)
        {
            busy = true;
            upload = h.Type == Ready;
            name = "";
            position = size = completed = skipped = 0;
            if (dialogs.AllowStart?.Invoke(upload) == false) throw new OperationCanceledException();
            if (upload)
            {
                foreach (string file in await dialogs.ChooseFiles()) uploads.Enqueue(file);
                token.ThrowIfCancellationRequested();
                if (uploads.Count == 0) throw new OperationCanceledException();
                await Offer();
            }
            else
            {
                phase = Phase.Receiving;
                await write(Hex(Ready, 0x03000000));
            }
            return;
        }
        if (upload)
        {
            switch (h.Type)
            {
                case Ready when phase == Phase.Offer: return; // repeated while the chooser was open
                case Ready when phase == Phase.AwaitReceipt:
                    completed++;
                    await Offer();
                    return;
                case Skip when phase == Phase.Offer:
                    skipped++;
                    await Offer();
                    return;
                case Position when phase is Phase.Offer or Phase.Sending or Phase.AwaitReceipt:
                    if (h.Value > position || stream == null) throw new InvalidDataException();
                    stream.Position = position = h.Value;
                    await SendBlock();
                    return;
                case Ack when phase == Phase.Sending && h.Value == position:
                    await SendBlock();
                    return;
                case Finish when phase == Phase.FinishUpload:
                    await write("OO"u8.ToArray());
                    Complete();
                    return;
            }
        }
        else
        {
            switch (h.Type)
            {
                case Request when stream == null: await write(Hex(Ready, 0x03000000)); return;
                case Init when stream == null:
                case ZWire.FileInfo when stream == null || position == 0:
                case Data when stream != null && h.Value == position:
                    packetHeader = h;
                    return;
                case Eof when stream != null && h.Value == position && position == size:
                    await stream.DisposeAsync();
                    stream = null;
                    File.Move(partial!,destination!,overwrite: false);
                    partial = destination = null;
                    completed++;
                    await write(Hex(Ready,0x03000000));
                    return;
                case Finish when stream == null:
                    await write(Hex(Finish));
                    phase = Phase.WaitOO;
                    return;
            }
        }
        throw new InvalidDataException();
    }

    private void Progress(bool force = false)
    {
        if (!force && Environment.TickCount64 - lastProgress < 125) return;
        lastProgress = Environment.TickCount64;
        Report(ZState.Transferring);
    }

    private async Task Offer()
    {
        CloseFile();
        if (!uploads.TryDequeue(out var path))
        {
            phase = Phase.FinishUpload;
            await write(Hex(Finish));
            return;
        }
        name = Path.GetFileName(path);
        stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, true);
        size = stream.Length;
        if (size > uint.MaxValue) throw new InvalidDataException();
        position = 0;
        Progress(true);
        var data = new List<byte>();
        Binary(data,ZWire.FileInfo,0x01000000);
        Packet(data,Encoding.UTF8.GetBytes(FormattableString.Invariant($"{name}\0{size} 0 0 0 {uploads.Count+1} {size}\0")),AckEnd);
        phase = Phase.Offer;
        await write(data.ToArray());
    }

    private async Task SendBlock()
    {
        sendBuffer ??= new byte[65536];
        int count = (int)Math.Min(sendBuffer.Length,size-position);
        await stream!.ReadExactlyAsync(sendBuffer.AsMemory(0,count),token);
        var data = new List<byte>(count + count / 3 + 128);
        Binary(data,Data,(uint)position);
        int offset = 0;
        do
        {
            int n = Math.Min(1024,count-offset);
            byte end = offset + n < count ? More : position + n == size ? End : AckEnd;
            Packet(data,sendBuffer.AsSpan(offset,n),end);
            offset += n;
            position += n;
        } while (offset < count);
        if (position == size)
        {
            Binary(data,Eof,(uint)position);
            phase = Phase.AwaitReceipt;
        }
        else phase = Phase.Sending;
        if (cancelled != 0) throw new OperationCanceledException();
        await write(data.ToArray());
        Progress();
    }

    private async Task ReceivePacket(byte type, int count, byte end)
    {
        if (type == Init) { await write(Hex(Ack,1)); return; }
        if (type == ZWire.FileInfo)
        {
            if (packetHeader != null || count > 4096) throw new InvalidDataException();
            var fields = new UTF8Encoding(false,true).GetString(decoded!,0,count).Split('\0');
            if (fields.Length < 2 || !uint.TryParse(fields[1].Split(' ')[0],out uint length)) throw new InvalidDataException();
            // A sender can repeat ZFILE while the user is choosing a destination.
            if (stream != null)
            {
                if (name != fields[0] || size != length || position != 0) throw new InvalidDataException();
                await write(Hex(Position));
                return;
            }
            name = fields[0];
            if (name.Length > 255 || name.Any(c => char.IsControl(c) || char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format))
                throw new InvalidDataException();
            RemoteFiles.LocalChild("",name);
            size = length;
            position = 0;
            destination = await dialogs.SaveAs(name,size);
            token.ThrowIfCancellationRequested();
            if (destination == null) throw new OperationCanceledException();
            if (File.Exists(destination)) throw new IOException();
            var temp = Path.Combine(Path.GetDirectoryName(destination)!, $".apex-{Guid.NewGuid():N}.partial");
            stream = new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536,true);
            partial = temp;
            Progress(true);
            await write(Hex(Position));
            return;
        }
        if (stream == null || position + count > size) throw new InvalidDataException();
        await stream.WriteAsync(decoded!.AsMemory(0,count),token);
        position += count;
        Progress();
        if (end is AckMore or AckEnd) await write(Hex(Ack,(uint)position));
    }
}
