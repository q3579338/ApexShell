param([Parameter(Mandatory)][string]$Executable)

$ErrorActionPreference='Stop'
$root=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..'))
$target=[IO.Path]::GetFullPath($Executable)
if (-not $target.StartsWith($root.TrimEnd('\')+'\',[StringComparison]::OrdinalIgnoreCase) -or
    [IO.Path]::GetFileName($target) -ne 'ApexShell.exe' -or -not [IO.File]::Exists($target)) {
    throw 'Unexpected release executable.'
}
$targetDir = [IO.Path]::GetDirectoryName($target)
if (-not [IO.File]::Exists((Join-Path $targetDir 'app/ApexShell.dll')) -or [IO.Directory]::Exists((Join-Path $targetDir 'Data'))) {
    throw 'This check requires a fresh portable distribution without personal data.'
}
if (Get-Process -Name ApexShell -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $target }) {
    throw 'This copy is already in use.'
}

Add-Type -TypeDefinition @'
using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
public static class PublishedUiDesktop
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Startup
    {
        public uint Size;
        public string Reserved, Desktop, Title;
        public uint X, Y, XSize, YSize, XChars, YChars, Fill, Flags;
        public ushort ShowWindow, Reserved2;
        public IntPtr ReservedPointer, Stdin, Stdout, Stderr;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInfo { public IntPtr Process, Thread; public uint ProcessId, ThreadId; }
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateDesktop(string name, IntPtr device, IntPtr mode, uint flags, uint access, IntPtr security);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool CloseDesktop(IntPtr desktop);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateProcess(string application, StringBuilder args, IntPtr processSecurity, IntPtr threadSecurity,
        bool inheritHandles, uint flags, IntPtr environment, string workingDirectory, ref Startup startup, out ProcessInfo process);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GetExitCodeProcess(IntPtr handle, out uint code);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool TerminateProcess(IntPtr handle, uint code);
    private static string Quote(string value) { return "\"" + value + "\""; }

    private delegate bool WindowVisitor(IntPtr window, IntPtr parameter);
    [DllImport("user32.dll")] private static extern bool EnumDesktopWindows(IntPtr desktop, WindowVisitor visitor, IntPtr argument);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr window, StringBuilder text, int max);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr window, uint message, IntPtr w, IntPtr l);
    public static int Run(string app)
    {
        var name = "SshWorkbenchTest-" + Guid.NewGuid().ToString("N").Substring(0, 12);
        var desktop = CreateDesktop(name, IntPtr.Zero, IntPtr.Zero, 0, 0x000F01FF, IntPtr.Zero);
        if (desktop == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
        try
        {
            var startup = new Startup { Size = (uint)Marshal.SizeOf(typeof(Startup)), Desktop = @"WinSta0\" + name };
            ProcessInfo process;
            if (!CreateProcess(app, new StringBuilder(Quote(app)), IntPtr.Zero, IntPtr.Zero, false, 0x08000000, IntPtr.Zero,
                System.IO.Path.GetDirectoryName(app), ref startup, out process))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            try
            {
                IntPtr main = IntPtr.Zero;
                for (var i = 0; i < 180 && main == IntPtr.Zero; ++i)
                {
                    if (WaitForSingleObject(process.Process, 100) == 0) return 2;
                    EnumDesktopWindows(desktop, (window, unused) => {
                        uint pid;
                        GetWindowThreadProcessId(window, out pid);
                        if (pid != process.ProcessId || !IsWindowVisible(window)) return true;
                        var title = new StringBuilder(100);
                        GetWindowText(window, title, 100);
                        if (title.ToString() == "创建 ApexShell 便携工作区") main = window;
                        return true;
                    }, IntPtr.Zero);
                }
                if (main == IntPtr.Zero || WaitForSingleObject(process.Process, 800) == 0) return 3;
                string libraries = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(app), "app");
                using (var running = System.Diagnostics.Process.GetProcessById((int)process.ProcessId))
                {
                    bool localRuntime = false, localHost = false;
                    foreach (System.Diagnostics.ProcessModule module in running.Modules)
                    {
                        if (String.Equals(module.FileName, System.IO.Path.Combine(libraries, "coreclr.dll"), StringComparison.OrdinalIgnoreCase)) localRuntime = true;
                        if (String.Equals(module.FileName, System.IO.Path.Combine(libraries, "hostfxr.dll"), StringComparison.OrdinalIgnoreCase)) localHost = true;
                    }
                    if (!localRuntime || !localHost) return 6;
                }
                if (!PostMessage(main, 0x0010, IntPtr.Zero, IntPtr.Zero)) return 4;
                if (WaitForSingleObject(process.Process, 6000) != 0) return 5;
                uint code;
                if (!GetExitCodeProcess(process.Process, out code)) throw new Win32Exception(Marshal.GetLastWin32Error());
                return (int)code;
            }
            finally
            {
                if (WaitForSingleObject(process.Process, 0) != 0) TerminateProcess(process.Process, 124);
                CloseHandle(process.Thread);
                CloseHandle(process.Process);
            }
        }
        finally { CloseDesktop(desktop); }
    }
}
'@

$code = [PublishedUiDesktop]::Run($target)
if ($code -ne 0) { throw "Isolated application launch failed ($code)." }
if ([IO.Directory]::Exists((Join-Path $targetDir 'Data'))) { throw 'Cancelling setup created a workspace.' }
Write-Output 'PASS packaged launcher loaded hostfxr and CoreCLR from its app folder, opened setup and cancelled cleanly on an isolated desktop.'
