using System.Diagnostics;
using System.Windows;
using SshWorkbench.Desktop;

internal static partial class Program
{
    private static string TestInstanceName(string desktop) => @"Local\SshWorkbench-UiCheck-" + desktop;

    private static async Task CheckRelaunch(MainWindow window)
    {
        var desktop = DesktopName();
        var name = TestInstanceName(desktop);
        // Simulate an old information dialog keeping the mutex object alive after a normal exit.
        using var leftover = new Mutex(false, name);
        using (var running = new WorkbenchInstance(name))
        {
            if (!running.IsPrimary) throw new Exception("A stale handle prevented startup.");
            running.Listen(window.Dispatcher, window.RestoreWindow);
            window.Hide();
            await SecondLaunch();
            await WaitRestored();
            window.WindowState = WindowState.Minimized;
            await Task.Delay(90);
            await SecondLaunch();
            await WaitRestored();
            if (!running.IsPrimary) throw new Exception("Lost primary instance while restoring.");
        }
        using (var next = new WorkbenchInstance(name))
            if (!next.IsPrimary) throw new Exception("Could not reopen after disposing the primary instance.");
        Console.WriteLine("PASS unowned mutex, two duplicate launches, hidden and minimized window restoration, clean reopen.");

        // Simulate the original owner disappearing without releasing its lock.
        var oldOwner = new Thread(() => { leftover.WaitOne(); }) { IsBackground = true };
        oldOwner.Start();
        if (!oldOwner.Join(2000)) throw new Exception("Could not establish abandoned state.");
        using var recovered = new WorkbenchInstance(name);
        if (!recovered.IsPrimary) throw new Exception("Abandoned instance was not recovered.");
        Console.WriteLine("PASS abandoned owner recovered while an old dialog still holds the mutex handle.");

        async Task SecondLaunch()
        {
            if (!desktop.StartsWith("SshWorkbenchTest-", StringComparison.Ordinal))
            {
                await Task.Run(() =>
                {
                    using var attempt = new WorkbenchInstance(name);
                    if (attempt.IsPrimary) throw new Exception("Two primary instances.");
                });
                return;
            }
            var start = new ProcessStartInfo(Environment.ProcessPath!)
            {
                UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden,
                ArgumentList = { "--second-instance", "--desktop", desktop }
            };
            using var duplicate = Process.Start(start) ?? throw new Exception("Cannot launch the second instance.");
            await duplicate.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(7));
            if (duplicate.ExitCode != 0) throw new Exception($"Duplicate launch exited with {duplicate.ExitCode}.");
        }

        async Task WaitRestored()
        {
            for (int i = 0; i < 40 && (!window.IsVisible || window.WindowState == WindowState.Minimized); i++)
                await Task.Delay(50);
            if (!window.IsVisible || window.WindowState == WindowState.Minimized)
                throw new Exception("Relaunch did not restore the original window.");
        }
    }
}
