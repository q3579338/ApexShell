using System.Text.Json;
using ApexShell.Bridge;
using SshWorkbench.Core;

internal static class DesktopToolsChecks
{
    public static void Run()
    {
        static void Expect(bool value) { if (!value) throw new Exception("Desktop tools fixture failed"); }
        static void Reject(Action fn)
        {
            try { fn(); }
            catch (ArgumentException) { return; }
            catch (InvalidOperationException) { return; }
            throw new Exception("Invalid desktop request accepted");
        }
        var rdp = new ServerProfile(Guid.NewGuid(), "Demo", "2001:db8::1", 3390, "demo", Protocol:ProtocolKind.Rdp,
            RdpDisplay:new RdpDisplaySettings(1440, 900));
        const string fake = "fixture only";
        string[] expected = ["/v:[2001:db8::1]:3390", "/u:demo", "/cert:deny", "/size:1440x900", "/p:" + fake];
        Expect(WorkspaceHost.DesktopInput(rdp, fake).SequenceEqual(expected));
        Expect(WorkspaceHost.DesktopInput(rdp with { RdpDisplay = new(FullScreen:true) }, fake).Contains("/f"));
        var runtime = Path.GetFullPath("synthetic-runtime");
        var linux = WorkspaceHost.FindDesktopClient("linux", runtime, _ => true)!;
        var mac = WorkspaceHost.FindDesktopClient("osx", runtime, _ => true)!;
        Expect(linux.Bundled && linux.PrivateLibraries && linux.Path == Path.Combine(runtime, "freerdp", "xfreerdp3"));
        Expect(mac.Bundled && !mac.PrivateLibraries && mac.Path == Path.Combine(runtime, "freerdp", "sdl-freerdp"));
        var oldEnv = Environment.GetEnvironmentVariable("LD_LIBRARY_PATH");
        var embedded = WorkspaceHost.ClientStartInfo(linux.Path, linux.PrivateLibraries);
        Expect(embedded.Environment["LD_LIBRARY_PATH"] == Path.GetDirectoryName(linux.Path));
        Expect(Environment.GetEnvironmentVariable("LD_LIBRARY_PATH") == oldEnv);
        Expect(WorkspaceHost.FindDesktopClient("linux", runtime, p => p == "/usr/bin/xfreerdp")
            is { Bundled:false, PrivateLibraries:false, Path:"/usr/bin/xfreerdp" });
        Expect(WorkspaceHost.FindDesktopClient("osx", runtime, p => p == "/opt/homebrew/bin/sdl-freerdp")
            is { Bundled:false, Path:"/opt/homebrew/bin/sdl-freerdp" });
        Expect(WorkspaceHost.FindDesktopClient("linux", runtime, _ => false) == null);
        Expect(WorkspaceHost.FindDesktopClient("windows", runtime, _ => true) == null);
        var start = WorkspaceHost.ClientStartInfo("/usr/bin/xfreerdp3");
        Expect(start.RedirectStandardInput && !start.UseShellExecute && start.ArgumentList.SequenceEqual(["/args-from:stdin"]));
        if (Environment.ProcessPath is { } exe && Path.GetFileNameWithoutExtension(exe) != "dotnet")
        {
            void RunClient(string[] input) => WorkspaceHost.LaunchDesktopAsync(WorkspaceHost.ClientStartInfo(exe),
                input, CancellationToken.None).GetAwaiter().GetResult();
            RunClient(expected);
            Reject(() => RunClient(["invalid"]));
        }
        Reject(() => WorkspaceHost.DesktopInput(rdp with { Protocol=ProtocolKind.Ssh }, fake));
        Reject(() => WorkspaceHost.DesktopInput(rdp with { Route=new(RouteKind.Vless) }, fake));
        Reject(() => WorkspaceHost.DesktopInput(rdp, fake + "\n/extra"));
        Reject(() => WorkspaceHost.DesktopInput(rdp, null));
        var path = Directory.CreateTempSubdirectory("apx-history-check-").FullName;
        try
        {
            using var host = new WorkspaceHost(path);
            JsonElement Call(string method, object args) => JsonSerializer.SerializeToElement(
                host.Handle(method, JsonSerializer.SerializeToElement(args)), JsonSerializerOptions.Web);
            var workspaceId = Call("workspace.create", new { }).GetProperty("id").GetString();
            var created = Call("server.save", new { name = "test", host = "test.invalid", username = "demo" });
            var server = created.GetProperty("servers")[0];
            var serverId = server.GetProperty("id").GetGuid();
            var expectedVersion = server.GetProperty("version").GetString();
            JsonElement History() => Call("history.files", new { workspaceId, serverId, expectedVersion }).GetProperty("items");
            Expect(History().GetArrayLength() == 0);
            foreach (var entry in new[]{"/docs", "/a/b", "/docs"})
                Call("history.files", new { workspaceId, serverId, expectedVersion, visit = new { path = entry, folder = true } });
            Expect(History().GetArrayLength() == 2 && History()[0].GetProperty("path").GetString() == "/docs");
            Reject(() => Call("history.files", new { workspaceId, serverId, expectedVersion="old" }));
            Reject(() => Call("history.files", new { workspaceId, serverId, expectedVersion, visit = new { path="../demo" } }));
            Call("history.files", new { workspaceId, serverId, expectedVersion, clear=true });
            Expect(History().GetArrayLength() == 0);
            var prefs = Call("settings.save", new { autoSelect=false, clipboardKeys=false });
            Expect(!prefs.GetProperty("settings").GetProperty("autoSelect").GetBoolean()
                && !prefs.GetProperty("settings").GetProperty("clipboardKeys").GetBoolean());
        }
        finally { Directory.Delete(path, true); }
        Console.WriteLine("PASS synthetic direct desktop arguments, input isolation, file history and keyboard settings.");
    }
}
