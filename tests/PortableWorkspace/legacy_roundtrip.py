"""Compile the unmodified v0.8.0 core separately and exchange only encrypted archives.

Run in a checkout containing v0.8.0. The argument is a built 1.0 bridge command.
Only synthetic data in a temporary folder, no SSH or network operations in the test.
"""
import io
import json
import subprocess
import sys
import tempfile
import zipfile
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
V08 = "6e68f852642e65df15ed0ad2b108b97d76cf3623"
PROJECT = """<Project Sdk="Microsoft.NET.Sdk">
<PropertyGroup>
  <OutputType>Exe</OutputType><TargetFramework>net10.0</TargetFramework>
  <ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable>
</PropertyGroup>
<ItemGroup><ProjectReference Include="../src/Core/SshWorkbench.Core.csproj"/></ItemGroup>
</Project>"""
SOURCE = r'''
using SshWorkbench.Core;
using System.Text.Json;
const string Master = "example-workspace", Backup = "example-transfer";
var root = args[1];
var directory = Path.Combine(root, "Data");
if (args[0] == "create")
{
    using var vault = PortableVault.Create(directory, Master);
    var cred = PortableCredentials.Create(directory, vault);
    var top = new ServerGroup(Guid.NewGuid(), "示例");
    var child = new ServerGroup(Guid.NewGuid(), "演示环境", top.Id);
    var ws = new Workspace { Groups = [top, child] };
    for (int i = 0; i < 57; ++i)
    {
        bool rdp = i >= 40;
        var server = new ServerProfile(Guid.NewGuid(), $"Demo {i}", $"example-{i}.invalid", rdp ? 3389 : 22,
            "demo", child.Id, Protocol: rdp ? ProtocolKind.Rdp : ProtocolKind.Ssh, Notes: "测试",
            RdpDisplay: rdp ? new RdpDisplaySettings(1680, 1050, false) : null);
        ws.Servers.Add(server);
        cred.Save(server, "fixture-" + server.Id);
    }
    const string sample = "vless://demo-legacy@127.0.0.1:32001?type=tcp&security=none";
    var route = new RouteSettings(RouteKind.Vless, "127.0.0.1", 32001,
        ProtectedNode: Convert.ToBase64String(vault.Protect(System.Text.Encoding.UTF8.GetBytes(sample), "vless-node")));
    var node = new SavedVlessNode("演示节点", route);
    ws.ApplyVlessNode(new HashSet<Guid>{ws.Servers[0].Id, ws.Servers[40].Id}, node);
    ws.Servers[0] = ws.Servers[0] with { Forwards = [new(false, 42001, "127.0.0.1", 1234)] };
    new WorkspaceStore(directory, vault).Save(ws);
    File.WriteAllBytes(Path.Combine(directory, "window.apx"),
        vault.Protect(JsonSerializer.SerializeToUtf8Bytes(new { Width = 995 }), "window.apx"));
    WorkspaceBackup.Export(directory, Path.Combine(root, "original.apexbak"), Backup, new(57, 2, 0, 0));
    return;
}
var target = Path.Combine(root, "Restored");
using var backup = WorkspaceBackup.Open(Path.Combine(root, "returned.apexbak"), Backup);
backup.RestoreNew(target);
using var opened = PortableVault.Open(target, Master);
var workspace = new WorkspaceStore(target, opened).Load();
var saved = new PortableCredentials(target, opened);
if (workspace.Servers.Count != 57 || workspace.Groups.Count != 2 ||
    workspace.Groups[1].ParentId != workspace.Groups[0].Id ||
    workspace.Servers.Count(s => s.Protocol == ProtocolKind.Rdp && s.RdpDisplay?.Width == 1680) != 17 ||
    workspace.Servers.Any(s => s.GroupId != workspace.Groups[1].Id || saved.Read(s) != "fixture-" + s.Id) ||
    !workspace.Servers.Any(s => s.Name == "新版本修改"))
    throw new InvalidDataException("Legacy profile round trip failed");
var savedNode = workspace.VlessNodes.Single();
var savedLink = System.Text.Encoding.UTF8.GetString(opened.Unprotect(
    Convert.FromBase64String(savedNode.Route.ProtectedNode!), "vless-node"));
if (workspace.VlessUsage(savedNode) != 4 || savedNode.Name != "共享节点" ||
    !savedLink.StartsWith("vless://demo-legacy@127.0.0.1:32001?", StringComparison.Ordinal) ||
    !savedLink.Contains("security=tls") || !savedLink.Contains("type=ws") ||
    workspace.Servers[0].Forwards?.Single() != new PortMapping(false, 42001, "127.0.0.1", 1234) ||
    workspace.Servers[1].Forwards?.Single() != new PortMapping(true, 42002, "localhost", 2345) ||
    workspace.Servers[2].Route?.JumpId != workspace.Servers[3].Id ||
    !new[]{0, 1, 40, 41}.All(i => workspace.Servers[i].Route == savedNode.Route))
    throw new InvalidDataException("Node, jump or tunnel mismatch");
JsonElement Slot(string name) => JsonSerializer.Deserialize<JsonElement>(opened.Unprotect(
    File.ReadAllBytes(Path.Combine(target, name)), name));
if (Slot("window.apx").GetProperty("Width").GetInt32() != 995 ||
    Slot("command-library.apx").GetProperty("Items")[0].GetProperty("Text").GetString() != "date")
    throw new InvalidDataException("Legacy optional slot mismatch");
Console.WriteLine("PASS v0.8.0 -> 1.0 -> v0.8.0: 40 SSH, 17 RDP, 57 synthetic passwords, two nested groups, dimensions, settings, command, encrypted shared VLESS node, jump host and two tunnels");
'''


def run(command):
    if not command:
        raise SystemExit("Pass the bridge executable, or dotnet and the bridge DLL.")
    with tempfile.TemporaryDirectory(prefix="apex-compat-") as temp:
        root = Path(temp)
        data = subprocess.check_output(["git", "archive", "--format=zip", V08, "src/Core", "NuGet.Config"], cwd=ROOT)
        with zipfile.ZipFile(io.BytesIO(data)) as archive:
            archive.extractall(root)
        old = root / "legacy"
        old.mkdir()
        (old / "Old.csproj").write_text(PROJECT, encoding="utf8")
        (old / "Program.cs").write_text(SOURCE, encoding="utf8")
        subprocess.run(["dotnet", "build", "Old.csproj", "-c", "Release", "-v:q"], check=True, cwd=old)
        legacy = ["dotnet", str(old / "bin/Release/net10.0/Old.dll")]
        subprocess.run([*legacy, "create", temp], check=True)
        args = dict(password="example-transfer", path=str(root / "original.apexbak"))
        with subprocess.Popen([*command, str(root / "Preview")], stdin=subprocess.PIPE,
                              stdout=subprocess.PIPE, text=True, encoding="utf8") as proc:
            def call(method, **fields):
                proc.stdin.write(json.dumps(dict(id=1, method=method, args=fields)) + "\n")
                proc.stdin.flush()
                line = proc.stdout.readline()
                assert "fixture-" not in line and "demo-legacy" not in line
                reply = json.loads(line)
                assert "result" in reply, reply.get("error")
                return reply["result"]
            preview = call("workspace.preview", **args)
            assert preview["summary"]["servers"] == 57 and preview["protected"]
            state = call("workspace.restore", **args, digest=preview["digest"], masterPassword="example-workspace")
            assert len(state["servers"]) == 57 and all(s["hasPassword"] for s in state["servers"])
            servers = state["servers"]
            node, = state["nodes"]
            assert node["usage"] == 2 and servers[0]["network"]["nodeId"] == node["id"]
            assert servers[0]["forwards"][0]["port"] == 42001
            details = call("node.details", id=node["id"])
            assert details["options"]["type"] == "tcp"
            state = call("node.save", id=node["id"], confirmedUsage=node["usage"], name="共享节点",
                         details=dict(host="127.0.0.1", port=32001, userId="",
                                      options=dict(type="ws", security="tls", sni="example.invalid")))
            call("node.apply", id=state["nodes"][0]["id"], serverIds=[servers[n]["id"] for n in (1, 41)])
            call("server.save", id=servers[0]["id"], name="新版本修改")
            call("server.save", id=servers[1]["id"],
                 forwards=[dict(remote=True, port=42002, destination="localhost", destinationPort=2345)])
            call("server.save", id=servers[2]["id"], network=dict(kind="jump", jumpId=servers[3]["id"]))
            call("command.save", name="时间", text="date", groupId="personal")
            call("workspace.export", path=str(root / "returned.apexbak"), password=args["password"])
            proc.stdin.close()
            assert proc.wait(timeout=15) == 0
        subprocess.run([*legacy, "verify", temp], check=True)


if __name__ == "__main__":
    run(sys.argv[1:])
