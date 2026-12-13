using System;
using System.IO;
using System.Reflection;
static class Probe
{
    static void Main(string[] args)
    {
        var assembly = Assembly.LoadFile(args[0]);
        var type = assembly.GetType("Installer",true);
        const BindingFlags flags=BindingFlags.Static|BindingFlags.NonPublic;
        Console.WriteLine("Local WebView2 detected: "+type.GetMethod("Installed",flags).Invoke(null,null));
        var ensure = (Action<Func<bool>, Func<int>>)Delegate.CreateDelegate(typeof(Action<Func<bool>, Func<int>>),type.GetMethod("EnsureRuntime",flags));
        int requests=0;
        Func<int> simulate = () => {requests++; return 0;};
        ensure(()=>true,simulate);
        if(requests!=0) throw new Exception("Installer ran despite existing runtime.");
        ensure(()=>requests>0,simulate);
        if(requests!=1) throw new Exception("Install count incorrect.");
        try {ensure(()=>false,simulate); throw new Exception("Missing runtime ignored.");} catch(IOException){}
        var sha=(string)assembly.GetType("Package",true).GetField("WebView",flags).GetRawConstantValue();
        using(var stream=(Stream)type.GetMethod("Payload",flags).Invoke(null,new object[]{"WebView",sha}))
        using(var output=File.Create(Path.Combine(args[1],"setup-check.exe"))) stream.CopyTo(output);
        var extract=(Func<string,string>)Delegate.CreateDelegate(typeof(Func<string,string>),type.GetMethod("Extract",flags));
        var target=Path.Combine(args[1],"ApexShell");
        if (!File.Exists(extract(target))) throw new Exception("Failed to extract");
        try {extract(target);throw new Exception("Existing directory overwritten.");} catch(IOException){}
        Console.WriteLine("PASS simulated detection, installation, failure, payload hash, extraction and existing folder protection.");
    }
}