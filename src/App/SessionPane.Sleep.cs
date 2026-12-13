using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;

namespace SshWorkbench.Desktop;

public partial class SessionPane
{
    // Keep the PTY and its reader live. Suspend only an idle WebView with no unacknowledged writes.
    private DispatcherTimer? sleepTimer;
    private const int IdleMs = 5000;
    private int queries;
    private long lastActivity;
    private bool suspending;
    internal bool RendererSleeping { get; private set; }
    private static bool RendererError(Exception e) =>
        e is COMException or NotSupportedException or NotImplementedException or InvalidOperationException;

    private void ScheduleSleep()
    {
        if (closed || IsVisible || RendererSleeping || suspending || !terminalConfigured) return;
        if (sleepTimer == null)
        {
            sleepTimer = new DispatcherTimer(DispatcherPriority.Background);
            sleepTimer.Tick += async (_, _) =>
            {
                sleepTimer.Stop();
                if (Environment.TickCount64 - lastActivity >= IdleMs)
                {
                    if (!await SleepRendererAsync() && !closed && !IsVisible && !RendererSleeping && !suspending)
                    {
                        lastActivity = Environment.TickCount64;
                        ScheduleSleep();
                    }
                }
                else ScheduleSleep();
            };
        }
        if (sleepTimer.IsEnabled) return;
        sleepTimer.Interval = TimeSpan.FromMilliseconds(Math.Max(100,IdleMs - (Environment.TickCount64 - lastActivity)));
        sleepTimer.Start();
    }

    private void WakeRenderer()
    {
        lastActivity = Environment.TickCount64;
        if (closed) return;
        if (RendererSleeping || suspending)
        {
            RendererSleeping = false;
            try { TerminalWeb.CoreWebView2?.Resume(); }
            catch (Exception e) when (RendererError(e)) { }
        }
        if (IsVisible) sleepTimer?.Stop();
        else ScheduleSleep();
    }

    internal async Task<bool> SleepRendererAsync()
    {
        if (closed || IsVisible || connecting || suspending || queries != 0 || !terminalConfigured ||
            !ready.Task.IsCompletedSuccessfully || terminalOutput is { Idle:false } ||
            TerminalWeb.CoreWebView2 is not { } browser) return false;
        if (RendererSleeping) return true;
        var before = lastActivity;
        sleepTimer?.Stop();
        suspending = true;
        try
        {
            if (!await browser.TrySuspendAsync() || closed) return false;
            if (IsVisible || before != lastActivity || terminalOutput is { Idle:false })
            {
                browser.Resume();
                return false;
            }
            return RendererSleeping = true;
        }
        catch (Exception e) when (RendererError(e)) { return false; }
        finally
        {
            suspending = false;
            if (!RendererSleeping && !closed && !IsVisible)
            {
                lastActivity = Environment.TickCount64;
                ScheduleSleep();
            }
        }
    }

    internal async Task<string?> QueryTerminalAsync(string script)
    {
        if (closed || !ready.Task.IsCompletedSuccessfully || TerminalWeb.CoreWebView2 == null) return null;
        queries++;
        try
        {
            WakeRenderer();
            return await TerminalWeb.ExecuteScriptAsync(script).WaitAsync(TimeSpan.FromSeconds(4));
        }
        catch (Exception e) when (RendererError(e) || e is TimeoutException or OperationCanceledException) { return null; }
        finally
        {
            queries--;
            if (!closed && !IsVisible) ScheduleSleep();
        }
    }
}
