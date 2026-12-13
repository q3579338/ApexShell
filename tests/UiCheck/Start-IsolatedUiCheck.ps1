param(
    [Parameter(Mandatory)][string]$Executable,
    [Parameter(Mandatory)][string]$OutputDirectory,
    [ValidateRange(30,90000)][int]$TimeoutSeconds = 210,
    [switch]$ClipboardOnly
)

$ErrorActionPreference = 'Stop'
$root = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..'))
$verifiedRoot = $root.TrimEnd('\') + '\'
$target = [IO.Path]::GetFullPath($Executable)
$output = [IO.Path]::GetFullPath($OutputDirectory)
if (-not $target.StartsWith($verifiedRoot, [StringComparison]::OrdinalIgnoreCase) -or
    [IO.Path]::GetFileName($target) -ne 'UiCheck.exe' -or -not [IO.File]::Exists($target) -or
    -not $output.StartsWith($verifiedRoot + 'artifacts\', [StringComparison]::OrdinalIgnoreCase)) {
    throw 'The UI test executable and output path must belong to this workbench.'
}

Add-Type -TypeDefinition @'
using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
public static class WorkbenchUiDesktop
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
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWindowStation(string name, uint flags, uint access, IntPtr security);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool SetProcessWindowStation(IntPtr station);
    [DllImport("user32.dll")] private static extern IntPtr GetProcessWindowStation();
    [DllImport("user32.dll")] private static extern bool CloseWindowStation(IntPtr station);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetUserObjectInformation(IntPtr handle, int index, StringBuilder text, int bytes, out int required);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateProcess(string application, StringBuilder args, IntPtr processSecurity, IntPtr threadSecurity,
        bool inheritHandles, uint flags, IntPtr environment, string workingDirectory, ref Startup startup, out ProcessInfo process);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GetExitCodeProcess(IntPtr handle, out uint code);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool TerminateProcess(IntPtr handle, uint code);
    private static string Quote(string value) { return "\"" + value + "\""; }

    public static int Run(string app, string folder, bool clipboardOnly, int timeoutSeconds)
    {
        var name = "SshWorkbenchTest-" + Guid.NewGuid().ToString("N").Substring(0, 12);
        string stationName = "WinSta0";
        IntPtr station = IntPtr.Zero, desktop;
        var previous = GetProcessWindowStation();
        if (clipboardOnly)
        {
            // Windows generates a name for an ordinary user. CREATE_ONLY excludes an existing station and its clipboard.
            station = CreateWindowStation(null, 1, 0x37F, IntPtr.Zero);
            if (station == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error(), "Cannot create a private clipboard station.");
            var generated = new StringBuilder(256);
            int required;
            if (!GetUserObjectInformation(station, 2, generated, generated.Capacity * 2, out required))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Cannot identify the private station.");
            stationName = generated.ToString();
            if (stationName.Length == 0 || stationName.Equals("WinSta0", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("A separate clipboard station is required.");
            if (!SetProcessWindowStation(station)) throw new Win32Exception(Marshal.GetLastWin32Error(), "Cannot select the private clipboard station.");
        }
        try { desktop = CreateDesktop(name, IntPtr.Zero, IntPtr.Zero, 0, 0x000F01FF, IntPtr.Zero); }
        finally { if (clipboardOnly && !SetProcessWindowStation(previous)) throw new Win32Exception(Marshal.GetLastWin32Error(), "Cannot restore the launcher station."); }
        if (desktop == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error(), "Cannot create the isolated test desktop.");
        try
        {
            var startup = new Startup { Size = (uint)Marshal.SizeOf(typeof(Startup)), Desktop = stationName + @"\" + name };
            var args = new StringBuilder(Quote(app) + " " + Quote(folder) + " --desktop " + name + (clipboardOnly ? " " + Quote("--clipboard=" + stationName) : ""));
            ProcessInfo process;
            if (!CreateProcess(app, args, IntPtr.Zero, IntPtr.Zero, false, 0x08000000, IntPtr.Zero,
                System.IO.Path.GetDirectoryName(app), ref startup, out process))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Cannot start the isolated UI test.");
            try
            {
                if (WaitForSingleObject(process.Process, checked((uint)timeoutSeconds * 1000)) != 0)
                {
                    TerminateProcess(process.Process, 124);
                    return 124;
                }
                uint code;
                if (!GetExitCodeProcess(process.Process, out code))
                    throw new Win32Exception(Marshal.GetLastWin32Error());
                return (int)code;
            }
            finally { CloseHandle(process.Thread); CloseHandle(process.Process); }
        }
        finally { CloseDesktop(desktop); if (station != IntPtr.Zero) CloseWindowStation(station); }
    }
}
'@

$exitCode = [WorkbenchUiDesktop]::Run($target, $output, $ClipboardOnly.IsPresent, $TimeoutSeconds)
$log = Join-Path $output $(if ($ClipboardOnly) { 'clipboard-check.log' } else { 'ui-check.log' })
if (Test-Path -LiteralPath $log -PathType Leaf) { Get-Content -LiteralPath $log }
exit $exitCode
