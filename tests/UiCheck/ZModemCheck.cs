using System.Diagnostics;
using System.IO;
using System.Text;
using SshWorkbench.Core;

internal static partial class Program
{
    private static async Task CheckZModemAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var token = timeout.Token;
        var dir = Directory.CreateTempSubdirectory("apex-z-test-").FullName;
        var original = Path.Combine(dir,"source");
        var received = Path.Combine(dir,"received");
        Directory.CreateDirectory(original);
        Directory.CreateDirectory(received);
        var paths = new[] { "alpha.bin", "empty.bin", "test space.txt" };
        var bytes = new byte[201735];
        new Random(422).NextBytes(bytes);
        for (int i = 0; i < 256; i++) bytes[i] = (byte)i;
        File.WriteAllBytes(Path.Combine(original,paths[0]),bytes);
        File.WriteAllBytes(Path.Combine(original,paths[1]),[]);
        File.WriteAllText(Path.Combine(original,paths[2]),"ApexShell 测试\r\n");
        try
        {
            var replies = new Queue<byte[]>();
            var output = new MemoryStream();
            int choices = 0;
            ZProgress? progress = null;
            var dialog = new ZDialogs(() =>
            {
                choices++;
                return Task.FromResult(paths.Select(p => Path.Combine(original,p)).ToArray());
            },(file,_) => Task.FromResult<string?>(Path.Combine(received,file)),p => progress = p);
            using var local = new ZModem(dialog,b => { replies.Enqueue(b); return Task.CompletedTask; }, b => output.WriteAsync(b,token).AsTask(),token);
            var bad = ZWire.Hex(0);
            bad[8] = (byte)'1';
            await local.FeedAsync(bad);
            await local.FeedAsync("ordinary *"u8.ToArray());
            await local.TickAsync();
            if (choices != 0 || local.Active || !output.ToArray().SequenceEqual(bad.Concat("ordinary *"u8.ToArray())))
                throw new Exception("Non-handshake output changed.");
            var ready = ZWire.Hex(1,0x23000000);
            if (Convert.ToHexString(ready.AsSpan(4,14)) != Convert.ToHexString("0100000023be50"u8)) throw new Exception("ZMODEM CRC.");
            foreach (var b in ready) await local.FeedAsync(new byte[]{b});
            if (choices != 1 || !local.Active) throw new Exception("Split handshake.");
            local.Abort();
            await local.TickAsync();
            if (progress?.State != ZState.Cancelled || !replies.Last().SequenceEqual(ZWire.Cancel)) throw new Exception("ZMODEM cancellation.");
            long beforeDrain = output.Length;
            await local.FeedAsync(bytes.AsMemory(0, 128));
            await local.TickAsync();
            if (local.Active || output.Length != beforeDrain) throw new Exception("Leaked cancelled transfer bytes.");
            await local.FeedAsync(ZWire.Hex(0));
            var invalid = new List<byte>();
            ZWire.Binary(invalid,ZWire.FileInfo,0x01000000);
            ZWire.Packet(invalid,"../bad\u00003 0 0\0"u8,ZWire.AckEnd);
            await local.FeedAsync(invalid.ToArray());
            await local.TickAsync();
            if (progress?.State != ZState.Failed || local.Active) throw new Exception("Unsafe remote path.");
            var offer = new List<byte>();
            ZWire.Binary(offer,ZWire.FileInfo,0x01000000);
            ZWire.Packet(offer,"check.bin\u00003 0 0\0"u8,ZWire.AckEnd);
            await local.FeedAsync(ZWire.Hex(0));
            await local.FeedAsync(offer.ToArray());
            await local.FeedAsync(offer.ToArray());
            if (!local.Active || progress?.State != ZState.Transferring) throw new Exception("Repeated file offer.");
            var existing = Path.Combine(received,"check.bin");
            File.WriteAllText(existing,"original");
            var payload = new List<byte>();
            ZWire.Binary(payload,ZWire.Data,0);
            ZWire.Packet(payload,"new"u8,ZWire.End);
            ZWire.Binary(payload,ZWire.Eof,3);
            await local.FeedAsync(payload.ToArray());
            await local.TickAsync();
            if (local.Active || progress?.State != ZState.Failed || File.ReadAllText(existing) != "original" ||
                Directory.EnumerateFiles(received,"*.partial").Any()) throw new Exception("Destination race or partial file leak.");
            File.Delete(existing);
            Console.WriteLine("PASS ZMODEM repeated offer, destination race and incomplete file cleanup.");
            Console.WriteLine("PASS ZMODEM handshake in fragments, invalid CRC, terminal passthrough, cancellation and unsafe path.");
            var bin = Environment.GetEnvironmentVariable("APEXSHELL_TEST_LRZSZ");
            if (string.IsNullOrEmpty(bin)) return;
            foreach (bool upload in new[]{true,false})
            {
                var command = new ProcessStartInfo(Path.Combine(bin,upload ? "rz.exe" : "sz.exe"))
                {
                    UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true,
                    RedirectStandardError = true, RedirectStandardInput = true,
                    WorkingDirectory = upload ? received : original
                };
                command.ArgumentList.Add("-b");
                if (!upload) foreach (var p in paths) command.ArgumentList.Add(p);
                using var peer = Process.Start(command)!;
                var errors = peer.StandardError.ReadToEndAsync(token);
                progress = null;
                using var client = new ZModem(dialog, async b =>
                {
                    await peer.StandardInput.BaseStream.WriteAsync(b,token);
                    await peer.StandardInput.BaseStream.FlushAsync(token);
                }, _ => Task.CompletedTask, token);
                try
                {
                    var buffer = new byte[1973];
                    while (true)
                    {
                        int n = await peer.StandardOutput.BaseStream.ReadAsync(buffer,token);
                        if (n == 0) break;
                        await client.FeedAsync(buffer.AsMemory(0,n));
                        if (progress?.State is ZState.Failed or ZState.Cancelled) throw new Exception("ZMODEM exchange: " + progress);
                    }
                    await peer.WaitForExitAsync(token);
                    if (peer.ExitCode != 0 || progress?.State != ZState.Done || progress.Completed != paths.Length)
                        throw new Exception($"lrzsz {upload} {peer.ExitCode} {progress} {await errors}");
                    foreach (var file in paths)
                    {
                        var path = Path.Combine(received,file);
                        if (!File.ReadAllBytes(path).SequenceEqual(File.ReadAllBytes(Path.Combine(original,file)))) throw new Exception("File mismatch.");
                        File.Delete(path);
                    }
                    Console.WriteLine($"PASS lrzsz {(upload ? "rz" : "sz")} batch, empty file, spaces, Unicode contents, 201735-byte binary exact match.");
                }
                finally { if (!peer.HasExited) peer.Kill(); }
            }
        }
        finally { Directory.Delete(dir,true); }
    }
}
