using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using SshWorkbench.Core;
using SshWorkbench.Core.Importing;
using SshWorkbench.Desktop;

internal static partial class Program
{
    private static async Task CheckImportCenter(Window owner, string data, string destination)
    {
        var root = Directory.CreateDirectory(Path.Combine(data,"client-import")).FullName;
        string Write(string name,string text, Encoding? encoding = null)
        {
            var path = Path.Combine(root,name);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path,text,encoding ?? Encoding.UTF8);
            return path;
        }
        var current = new Workspace();
        var config = Write("config","Host alpha beta\n HostName %h.example.org\n Port 2202\n IdentityFile ~/.ssh/ignored\nHost *\n User demo\n");
        var openssh = ConnectionImport.Read(ConnectionSource.OpenSsh,config,current);
        if (openssh.Rows.Count != 2 || openssh.Rows[0] is not { Host:"alpha.example.org", User:"demo", Port:2202, Key:true })
            throw new Exception("OpenSSH defaults and aliases failed.");
        var proxy = ConnectionImport.Read(ConnectionSource.OpenSsh, Write("other.conf","Host app\n ProxyCommand not-executed\nUser test"),current);
        if (!proxy.Rows.Single().Proxy) throw new Exception("Proxy requirement lost.");
        var reg = Write("sessions.reg","""
            Windows Registry Editor Version 5.00
            [HKEY_CURRENT_USER\Software\SimonTatham\PuTTY\Sessions\Prod%20A]
            "HostName"="reg.example.org"
            "UserName"="demo"
            "Protocol"="ssh"
            "PortNumber"=dword:000008ae
            "Password"="fixture-ignored"
            """,Encoding.Unicode);
        if (ConnectionImport.Read(ConnectionSource.PuTTY,reg,current).Rows.Single() is not { Name:"Prod A",Port:2222 })
            throw new Exception("PuTTY registry export failed.");
        var ini = Write("WinSCP.ini","[Sessions\\ops%2Fhost]\nHostName=win.example.org\nUserName=demo\nPortNumber=2223\nPassword=fixture-ignored\n[Sessions\\ftp]\nFSProtocol=5\nHostName=ftp.example.org\n");
        var win = ConnectionImport.Read(ConnectionSource.WinScp,ini,current);
        if (win.Rows.Single() is not { Folder:"ops", Port:2223 } || win.Unsupported != 1)
            throw new Exception("WinSCP protocol or grouping mismatch.");
        Write("group/test.xsh","[CONNECTION]\nHost=x.example.org\nPort=23\nProtocol=SSH\n[CONNECTION:AUTHENTICATION]\nUserName=dev\nPassword=fixture-ignored",Encoding.Unicode);
        if (ConnectionImport.Read(ConnectionSource.Xshell,root,current).Rows.Single() is not { Folder:"group",User:"dev", Port:23 })
            throw new Exception("Xshell folder mismatch.");
        Write("group/desk.rdp","full address:s:[2001:db8::12]:3391\nusername:s:demo\n",Encoding.Unicode);
        if (ConnectionImport.Read(ConnectionSource.RemoteDesktop,root,current).Rows.Single() is not { Protocol:ProtocolKind.Rdp,Port:3391,Host:"2001:db8::12" })
            throw new Exception("RDP IPv6 mismatch.");
        var displayFile = Write("display.rdp","full address:s:desk.example.org\ndesktopwidth:i:1024\ndesktopwidth:i:1830\ndesktopheight:i:1020\nscreen mode id:i:2\n");
        var displayRows = ConnectionImport.Read(ConnectionSource.RemoteDesktop,displayFile,current).Rows;
        var displayWorkspace = ConnectionImport.Merge(current,ConnectionSource.RemoteDesktop,displayRows);
        if (displayWorkspace.Servers.Single(p => p.Host == "desk.example.org").RdpDisplay != new RdpDisplaySettings(1830,1020,true))
            throw new Exception("RDP import dropped display settings.");
        var invalidSize = Write("invalid-size.rdp","full address:s:desk2.example.org\ndesktopwidth:i:9000\ndesktopheight:i:1080\n");
        if (ConnectionImport.Read(ConnectionSource.RemoteDesktop,invalidSize,current).Rows.Single().RdpDisplay != null)
            throw new Exception("Out-of-range RDP size should use system defaults.");
        var csv = Write("servers.csv","名称,主机,端口,用户名,分组,协议,密码\n\"测试,主机\",demo.example.org,22,demo,亚洲/开发,SSH,fixture-ignored\n另一个,demo.example.org,22,demo,,SSH,\n桌面,desktop.example.org,,guest,办公,RDP,\n无效,x,70000,,,SSH,\n其他,abc,21,,,FTP,");
        var read = ConnectionImport.Read(ConnectionSource.Csv,csv,current);
        if (read is not { Duplicates:1, Invalid:1, Unsupported:1 } || read.Rows.Count != 2 || read.Rows[1].Port != 3389)
            throw new Exception("CSV counts mismatch.");
        var window = new ImportCenter(owner,current,root) { ShowInTaskbar=false };
        window.Show();
        try
        {
            await window.LoadSource(root);
            if (!window.Confirm.IsEnabled || window.Sources.Items.Count != 7) throw new Exception("FinalShell picker unavailable.");
            window.Sources.SelectedIndex = 6;
            if (window.Confirm.IsEnabled) throw new Exception("Selection leaked across sources.");
            await window.LoadSource(csv);
            await Task.Delay(120);
            Capture(window,Path.Combine(destination,"import-center.png"));
            window.AllRows.IsChecked=false;
            window.AllRows.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent,window.AllRows));
            if (window.Confirm.IsEnabled) throw new Exception("Empty selection accepted.");
            window.AllRows.IsChecked=true;
            window.AllRows.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent,window.AllRows));
            window.Candidates.ScrollIntoView(window.Candidates.Items[1]);
            window.Candidates.UpdateLayout();
            await window.Dispatcher.InvokeAsync(() => {},System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            var second = (DataGridRow)window.Candidates.ItemContainerGenerator.ContainerFromIndex(1);
            var check = Visuals<CheckBox>(second).Single();
            check.IsChecked = false;
            check.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent,check));
            if (window.AllRows.IsChecked != null) throw new Exception("Partial selection missing.");
            var merged = window.ApplyTo(current);
            if (merged.Servers.Single().Name != "测试,主机" || merged.Groups.Count != 2 || current.Servers.Count != 0 ||
                window.ApplyTo(merged).Servers.Count != 1 || System.Text.Json.JsonSerializer.Serialize(merged).Contains("fixture-ignored"))
                throw new Exception("Selective merge or non-destructive repeat mismatch.");
            merged.MoveToDeleted(new HashSet<Guid>{merged.Servers.Single().Id},new HashSet<Guid>());
            if (window.ApplyTo(merged).Servers.Count != 0) throw new Exception("Deleted connection reappeared.");
        }
        finally { window.Close(); }
        if (current.Servers.Count != 0) throw new Exception("Cancelled preview wrote data.");
        var configure = owner.Dispatcher.InvokeAsync(() =>
        {
            var editor = owner.OwnedWindows.OfType<Window>().Single(w => w.Title == "双边 TCP 加速");
            try
            {
                var form = (StackPanel)((ScrollViewer)editor.Content).Content;
                var boxes = form.Children.OfType<StackPanel>().Where(p => p.IsVisible).SelectMany(p => p.Children.OfType<TextBox>()).ToArray();
                if (boxes.Length != 2) throw new Exception("Expected TCP address and port fields.");
                boxes[0].Text="127.0.0.1";
                boxes[1].Text="10022";
                Capture(editor,Path.Combine(destination,"custom-relay.png"));
                var ok = Visuals<Button>(form).Single(b => b.IsDefault);
                ok.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,ok));
            }
            finally { if (editor.IsVisible) editor.Close(); }
        }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        var saved = Dialogs.EditNetwork(owner,new(null,null),[],null,"双边 TCP 加速","destination.example.org:22");
        await configure;
        if (saved?.Route is not { Kind:RouteKind.TcpRelay, Host:"127.0.0.1", Port:10022 }) throw new Exception("TCP endpoint was not preserved.");
        Console.WriteLine("PASS user-configured TCP relay editor, target display, host and port.");
        Console.WriteLine("PASS seven source picker, UTF-16 PuTTY and Xshell, OpenSSH aliases and proxy, WinSCP, RDP IPv6, quoted Chinese CSV, invalid/unsupported rows, preview, selection, cancel, duplicate and deleted hosts, ignored passwords.");
    }

    private static async Task CheckRelay(ServerProfile target, string phrase, string fingerprint, string data)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var pins = new HostPins(data);
        var profile = target with {EnableExecChannel = false, Host="original.invalid",Port=22,Route=new RouteSettings(RouteKind.TcpRelay,"127.0.0.1",target.Port)};
        profile.ValidateForConnection();
        var transport = new SshTransport(pins);
        bool seen = false;
        using var terminal = await transport.OpenTerminalAsync(profile,phrase,
            id => seen = id.Host=="original.invalid" && id.Port==22 && id.Fingerprint==fingerprint,TerminalSize.Default,timeout.Token);
        using var sftp = await transport.OpenSftpAsync(profile,phrase,timeout.Token);
        if (!seen || !(await sftp.ListAsync("/",timeout.Token)).Any(f=>f.Name=="sample.txt")) throw new Exception("TCP endpoint or pin identity was incorrect.");
        try { await terminal.ReadSystemAsync(timeout.Token); throw new Exception("Disabled Exec Channel still accepted a request."); }
        catch (InvalidOperationException ex) when (ex.Message.Contains("Exec Channel")) { }
        Console.WriteLine("PASS disabled Exec Channel blocks monitoring while SSH and SFTP remain available.");
        Console.WriteLine("PASS configured TCP entry point used for SSH and SFTP with the original destination fingerprint and no direct DNS lookup.");
    }
}
