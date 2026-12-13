using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using SshWorkbench.Core;

internal static partial class Verify
{
    private sealed class InlineProgress(Action<long> callback) : IProgress<long>
    {
        public void Report(long value) => callback(value);
    }

    private static async Task CheckFixtureAsync(int port, string fingerprint, string secret, int forward, int reverse, int proxy)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(100));
        var token = timeout.Token;
        var root = Directory.CreateTempSubdirectory("ssh-workbench-fixture-").FullName;
        var server = new ServerProfile(Guid.NewGuid(), "Fixture", "127.0.0.1", port, "fixture");
        var pins = new HostPins(root);
        var transport = new SshTransport(pins);
        bool Approve(HostIdentity identity) => identity.Fingerprint == fingerprint;
        var forwarding = server with { Forwards = [new(false, forward, server.Host, port), new(true, reverse, server.Host, port)] };
        using var terminal = await transport.OpenTerminalAsync(forwarding, secret, Approve, TerminalSize.Default, token);
        Check(pins.Get(server.Host, port) == fingerprint, "real SSH transport and host pin on loopback");
        foreach (int local in new[] { forward, reverse })
        {
            using var test = new TcpClient();
            await test.ConnectAsync(server.Host, local, token);
            using var reader = new StreamReader(test.GetStream());
            Check((await reader.ReadLineAsync(token))?.StartsWith("SSH-2.0-", StringComparison.Ordinal) == true,
                local == forward ? "local forwarding to fixture" : "remote forwarding to fixture");
        }
        var snapshot = await terminal.ReadSystemAsync(token);
        var sample = await terminal.ReadSystemAsync(token);
        Check(snapshot.Processes.Count == 2 && snapshot.Processes[0].Id == 230 && snapshot.Processes[0].Name == "sample service" &&
            sample.Total > snapshot.Total && sample.Received > snapshot.Received && sample.MemoryBytes == 8589934592L, "monitoring over SSH with simulated Linux counters");
        await terminal.TerminateAsync(snapshot.Processes[0], token);
        bool refused = false;
        try { await terminal.TerminateAsync(snapshot.Processes[1], token); } catch (ArgumentException) { refused = true; }
        Check(refused, "termination request to simulated process only and PID 1 guard");
        using (var jump = await transport.OpenJumpAsync(server with { Route = new(RouteKind.Jump, JumpId: Guid.Parse("00000000-0000-0000-0000-000000000012")) },
                   server with { Id = Guid.Parse("00000000-0000-0000-0000-000000000012") }, secret, Approve, token))
        {
            var destination = server with { Route = new(RouteKind.Jump, JumpId: Guid.Parse("00000000-0000-0000-0000-000000000012")) };
            using var session = await transport.OpenTerminalAsync(destination, secret, Approve, TerminalSize.Default, token, route: jump);
            using var subsystem = await transport.OpenSftpAsync(destination, secret, token, route: jump);
            Check((await subsystem.ListAsync("/", token)).Count == 0 && (await session.ReadSystemAsync(token)).Total > 0, "SSH terminal and SFTP through a jump connection");
        }
        foreach (var protocol in new[] { RouteKind.Http, RouteKind.Socks4, RouteKind.Socks5 })
        {
            var routed = server with { Route = new(protocol, server.Host, proxy) };
            using var via = await transport.OpenTerminalAsync(routed, secret, Approve, TerminalSize.Default, token);
            Check((await via.ReadSystemAsync(token)).Processes.Count == 2, protocol + " via restricted loopback fixture");
        }

        using var files = await transport.OpenSftpAsync(server, secret, token);
        string localRoot = Directory.CreateDirectory(Path.Combine(root, "source")).FullName;
        Directory.CreateDirectory(Path.Combine(localRoot, "empty"));
        var nested = Directory.CreateDirectory(Path.Combine(localRoot, "nested")).FullName;
        string binary = Path.Combine(nested, "中文 文件.bin");
        string file = Path.Combine(localRoot, "test.txt");
        var original = RandomNumberGenerator.GetBytes(657299);
        original[0] = 0;
        await File.WriteAllBytesAsync(binary, original, token);
        await File.WriteAllTextAsync(file, "第一行\n第二行\n", new UTF8Encoding(true), token);
        string download = Path.Combine(root, "roundtrip");

        async Task TestTransferAsync(bool upload, string local)
        {
            var jobs = await files.PlanAsync(upload, local, "/folder", token);
            Check(jobs.Count == 5 && jobs.Count(x => x.Directory) == 3, "recursive plan including empty directories");
            foreach (var job in jobs)
            {
                if (job.Size != original.Length) { await files.TransferAsync(job, null, token); continue; }
                using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
                var pause = new InlineProgress(count => { if (count > 0 && count < original.Length) stop.Cancel(); });
                try { await files.TransferAsync(job, pause, stop.Token); }
                catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
                Check(stop.IsCancellationRequested && (upload ? !await files.ExistsAsync(job.Remote, token) : !File.Exists(job.Local)), "pause keeps final destination unchanged");
                long first = -1;
                var resume = new InlineProgress(count => { if (first < 0) first = count; });
                using var reconnected = await transport.OpenSftpAsync(server, secret, token);
                await reconnected.TransferAsync(job, resume, token);
                Check(first > 0 && first < job.Size, (upload ? "upload" : "download") + " resumes on a fresh SFTP connection");
            }
        }
        await TestTransferAsync(true, localRoot);
        await TestTransferAsync(false, download);
        Check(Directory.Exists(Path.Combine(download, "empty")) && File.ReadAllBytes(Path.Combine(download, "nested", Path.GetFileName(binary))).SequenceEqual(original),
            "folder round trip including Unicode names and exact bytes");
        var doc = await files.OpenTextAsync("/folder/test.txt", "utf-8", token);
        Check(doc.Preamble == 3 && doc.NewLine == "\n" && doc.Text == "第一行\n第二行\n", "open UTF-8 BOM text");
        var saved = await files.SaveTextAsync(doc, "已修改\r\n第二行\r\n", token);
        var reread = await files.OpenTextAsync(doc.Path, "utf-8", token);
        Check(reread.Sha256 == saved.Sha256 && reread.Text == "已修改\n第二行\n" && reread.Preamble == 3, "editor upload, BOM and LF preservation");
        bool conflict = false;
        try { await files.SaveTextAsync(doc, "stale", token); } catch (IOException e) when (e.Message.Contains("修改")) { conflict = true; }
        Check(conflict && (await files.OpenTextAsync(doc.Path, "utf-8", token)).Sha256 == saved.Sha256, "stale editor cannot overwrite new content");
        bool rejected = false;
        try { await files.OpenTextAsync("/folder/nested/中文 文件.bin", "utf-8", token); } catch (IOException) { rejected = true; }
        Check(rejected, "binary edit rejected");
        foreach (string name in new[] { "..", "C:outside", "CON.txt", "x\\escape", "x/y", "LPT1", "trailing." })
        {
            bool blocked = false;
            try { _ = RemoteFiles.LocalChild(download, name); } catch (IOException) { blocked = true; }
            Check(blocked, "unsafe Windows filename rejected");
        }
        var replacement = (await files.PlanAsync(true, file, doc.Path, token)).Single();
        Check(replacement.Replace, "overwrite detected in plan");
        await files.TransferAsync(replacement, null, token);
        Check((await files.OpenTextAsync(doc.Path, "utf-8", token)).Sha256 == doc.Sha256, "confirmed atomic upload replacement");
        var pending = (await files.PlanAsync(true, binary, "/cancel.bin", token)).Single();
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(token);
        try { await files.TransferAsync(pending, new InlineProgress(n => { if (n > 0) cancel.Cancel(); }), cancel.Token); }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
        await files.DiscardPartialAsync(pending, token);
        Check(!await files.ExistsAsync(pending.Partial, token) && !await files.ExistsAsync(pending.Remote, token), "cancel removes partial only");
        Check(!(await files.ListAsync("/folder", token)).Any(x => x.Name.EndsWith(".partial", StringComparison.Ordinal)), "no stray editor staging files");
    }
}
