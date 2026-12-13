using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using SshWorkbench.Desktop;

internal static partial class Program
{
    // Dispatch inside this isolated WebView, to its focused element just as Chromium receives the gesture.
    private static Task BrowserKey(SessionPane pane, string type, string key, string code, int vk, int modifiers) =>
        pane.TerminalWeb.CoreWebView2.CallDevToolsProtocolMethodAsync("Input.dispatchKeyEvent",
            JsonSerializer.Serialize(new { type, key, code, windowsVirtualKeyCode = vk, modifiers }));

    private static async Task BrowserCtrlC(SessionPane pane, bool shift = false)
    {
        int modifiers = shift ? 10 : 2;
        await BrowserKey(pane, "rawKeyDown", "Control", "ControlLeft", 17, 2);
        if (shift) await BrowserKey(pane, "rawKeyDown", "Shift", "ShiftLeft", 16, modifiers);
        await BrowserKey(pane, "rawKeyDown", shift ? "C" : "c", "KeyC", 67, modifiers);
        await BrowserKey(pane, "keyUp", shift ? "C" : "c", "KeyC", 67, modifiers);
        if (shift) await BrowserKey(pane, "keyUp", "Shift", "ShiftLeft", 16, 2);
        await BrowserKey(pane, "keyUp", "Control", "ControlLeft", 17, 0);
    }

    private static async Task<bool> TerminalOwnsInput(SessionPane pane)
    {
        for (int i = 0; i < 40; i++)
        {
            // WebView2 hands native focus to a child HWND, which need not be a WPF keyboard-focus descendant.
            var owner = Window.GetWindow(pane);
            if (owner != null && (pane.TerminalWeb.IsKeyboardFocusWithin || FocusManager.GetFocusedElement(owner) == pane.TerminalWeb) &&
                await pane.TerminalWeb.ExecuteScriptAsync("document.hasFocus() && document.activeElement === terminal.textarea") == "true") return true;
            await Task.Delay(25);
        }
        return false;
    }

    private static async Task CheckTerminalInterrupt(MainWindow window, SessionPane pane, SessionPane other)
    {
        var commands = pane.QuickCommands;
        var library = (LocalTools)typeof(SessionPane)
            .GetField("tools", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(pane)!;
        var prefs = library.Preferences;
        library.ApplyOptions(library.Appearance, prefs with { DoubleCtrl = true, ClipboardKeys = true });
        var probe = library.SetSnippet(new SavedCommand("中断测试", "fixture-interrupt", GroupId: library.SelectedGroup));
        commands.Entries.ScrollIntoView(probe);
        window.UpdateLayout();
        var row = (ListBoxItem)commands.Entries.ItemContainerGenerator.ContainerFromItem(probe);
        var name = Visuals<Button>(row).Single(b => b.Name == "CommandName");
        var session = pane.ActiveShell;
        commands.Preview.Text = "unsent editor draft";
        var otherShell = other.ActiveShell;
        commands.Preview.Focus();
        await pane.TerminalWeb.ExecuteScriptAsync("terminal.blur()");
        Press(name);
        for (int i = 0; i < 70 && await TerminalHas(pane, "waiting-without-echo") != "true"; i++) await Task.Delay(30);
        if (await TerminalHas(pane, "waiting-without-echo") != "true") throw new Exception("Remote input probe did not start.");
        if (!await TerminalOwnsInput(pane))
        {
            string dom = await pane.TerminalWeb.ExecuteScriptAsync("({doc:document.hasFocus(),input:document.activeElement===terminal.textarea})");
            throw new Exception($"After shortcut send, terminal focus was missing. WPF={pane.TerminalWeb.IsKeyboardFocusWithin}, logical={FocusManager.GetFocusedElement(window)?.GetType().Name}, DOM={dom}.");
        }
        await pane.TerminalWeb.ExecuteScriptAsync("terminal.clearSelection()");
        await BrowserCtrlC(pane, shift: true);
        await Task.Delay(100);
        if (await TerminalHas(pane, "received-etx-03") == "true" || await TerminalHas(pane, "unexpected-control") == "true")
            throw new Exception("Terminal copy interrupted the foreground application.");
        // A tap followed by the Ctrl+C chord is not a double tap.
        await BrowserKey(pane, "rawKeyDown", "Control", "ControlLeft", 17, 2);
        await BrowserKey(pane, "keyUp", "Control", "ControlLeft", 17, 0);
        await pane.TerminalWeb.ExecuteScriptAsync("terminal.select(0,0,1)");
        await BrowserCtrlC(pane);
        for (int i = 0; i < 60 && await TerminalHas(pane, "received-etx-03") != "true"; i++) await Task.Delay(25);
        if (await TerminalHas(pane, "received-etx-03") != "true" || await TerminalHas(other, "received-etx-03") == "true" ||
            pane.ActiveShell != session || other.ActiveShell != otherShell || commands.Preview.Text != "unsent editor draft" ||
            !await TerminalOwnsInput(pane)) throw new Exception("Ctrl+C failed to reach only the foreground session as ETX with the original draft intact.");
        if (Environment.GetEnvironmentVariable("APEXSHELL_TEST_PTY") == "1")
        {
            var oldBinding = prefs with { Shortcuts = new() { ["copy"] = new(67, ModifierKeys.Control) } };
            library.ApplyOptions(library.Appearance, oldBinding);
            if (ShortcutBindings.Map(oldBinding).ContainsKey(new ShortcutChord(67, ModifierKeys.Control).Code))
                throw new Exception("A saved copy shortcut intercepted Ctrl+C.");
            async Task SendKey(string key, string code, int vk, int mod = 0)
            {
                await BrowserKey(pane,"rawKeyDown",key,code,vk,mod);
                await BrowserKey(pane,"keyUp",key,code,vk,mod);
            }
            foreach (string how in new[] { "browser", "ime", "list", "button", "ignore", "menu", "eof", "suspend", "line" })
            {
                session!.Send("fixture-pty-" + how + "\r");
                async Task WaitFor(string marker)
                {
                    for (int i = 0; i < 100; i++)
                    {
                        if (await TerminalHas(pane, marker) == "true") return;
                        await Task.Delay(30);
                    }
                    foreach (var err in new[] { "missing-tty-modes", "pty-start-failed", "pty-signal-failed", "duplicate-interrupt" })
                        if (await TerminalHas(pane, err) == "true") throw new Exception(how + ": " + err);
                    throw new Exception("No PTY response for " + marker);
                }
                await WaitFor("waiting-" + how);
                if (how == "eof") await SendKey("d","KeyD",68,2);
                if (how == "suspend") await SendKey("z","KeyZ",90,2);
                if (how == "line")
                {
                    await SendKey("Tab","Tab",9);
                    await SendKey("ArrowLeft","ArrowLeft",37);
                    await SendKey("ArrowLeft","ArrowLeft",37);
                    await SendKey("ArrowRight","ArrowRight",39);
                    await SendKey("k","KeyK",75,2);
                    await SendKey("m","KeyM",77,2);
                }
                if (how == "browser") await BrowserCtrlC(pane);
                if (how == "ime")
                {
                    await pane.TerminalWeb.ExecuteScriptAsync(
                        "terminal.textarea.dispatchEvent(new KeyboardEvent('keydown',{code:'KeyC',keyCode:229,key:'Process',isComposing:true,ctrlKey:true,bubbles:true,cancelable:true}))");
                }
                if (how == "list")
                {
                    commands.Preview.Focus();
                    if (pane.TryInterrupt(Key.C, ModifierKeys.Control, false)) throw new Exception("Ctrl+C escaped an editor.");
                    row.Focus();
                    if (!pane.TryInterrupt(Key.C, ModifierKeys.Control, false)) throw new Exception("Shortcut list lost Ctrl+C.");
                }
                if (how == "button") Press(pane.InterruptButton);
                if (how is "ignore" or "menu")
                {
                    async Task Control(string label, string key, int vk)
                    {
                        if (how == "menu")
                            pane.BuildTerminalMenu(false).Items.OfType<MenuItem>().Single(m => (string)m.Header == label)
                                .RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                        else await SendKey(key, "Key" + key.ToUpperInvariant(), vk, 2);
                    }
                    await pane.TerminalWeb.ExecuteScriptAsync("clearControlStatus()");
                    await Control("中断命令", "c", 67);
                    await WaitFor("still-reading-" + how);
                    if (await pane.TerminalWeb.ExecuteScriptAsync("!controlStatus.hidden && controlStatus.textContent.includes('Ctrl+C') && controlStatus.textContent.includes('Ctrl+U') && controlStatus.textContent.includes('Ctrl+D')") != "true")
                        throw new Exception("No confirmation of Ctrl+C write.");
                    await SendKey("u","KeyU",85,2);
                    await Control("结束输入 (EOF)", "d", 68);
                }
                await WaitFor("interrupted-" + how);
                if (!await TerminalOwnsInput(pane) || pane.ActiveShell != session || other.ActiveShell != otherShell ||
                    commands.Preview.Text != "unsent editor draft") throw new Exception("Interrupt changed session, draft or focus.");
            }
            Console.WriteLine("PASS two echo-off foreground programs ignoring SIGINT stayed open after Ctrl+C. Keyboard and menu both showed write status, Ctrl+U removed synthetic input and explicit Ctrl+D delivered EOF without closing the SSH session.");
            Console.WriteLine("PASS Ctrl+D produced EOF and Ctrl+Z delivered SIGTSTP on isolated PTYs; Bash Readline completed the test filename via Tab, moved the cursor, cut to end with Ctrl+K and submitted with Ctrl+M.");
            session!.Send("fixture-navigation\r");
            for (int i=0; i<50 && await TerminalHas(pane, "navigation-ready")!="true"; i++) await Task.Delay(30);
            await pane.TerminalWeb.ExecuteScriptAsync(@"terminal.write('\x1b[?2004h')");
            for (int i=0;i<50 && await pane.TerminalWeb.ExecuteScriptAsync("terminal.modes.bracketedPasteMode")!="true";i++) await Task.Delay(20);
            await SendKey("ArrowUp","ArrowUp",38);
            await SendKey("ArrowDown","ArrowDown",40);
            await SendKey("Home","Home",36);
            await SendKey("End","End",35);
            await SendKey("Backspace","Backspace",8);
            await SendKey("Delete","Delete",46);
            await pane.TerminalWeb.ExecuteScriptAsync("""
                for (const code of ['KeyD','KeyZ','KeyK','KeyM']) {
                    terminal.textarea.dispatchEvent(new KeyboardEvent('keydown', {
                        code, keyCode:229, key:'Process', isComposing:true, ctrlKey:true, bubbles:true, cancelable:true
                    }));
                }
                """);
            pane.TerminalWeb.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(new { type = "paste", data = "one\r\ntwo" }));
            for (int i=0; i<80 && await TerminalHas(pane,"navigation-ok")!="true"; i++) await Task.Delay(30);
            await pane.TerminalWeb.ExecuteScriptAsync(@"terminal.write('\x1b[?2004l')");
            if (await TerminalHas(pane,"navigation-ok")!="true") throw new Exception("Cursor, editing or bracketed paste wire format failed.");
            Console.WriteLine("PASS arrows, Home/End, Backspace/Delete, IME 229 Ctrl+D/Z/K/M and multiline bracketed paste on SSH, without touching the system clipboard.");
            session!.Send("fixture-after-ctrl-c\r");
            for (int i = 0; i < 60 && await TerminalHas(pane, "prompt-works-after-ctrl") != "true"; i++) await Task.Delay(25);
            if (await TerminalHas(pane, "prompt-works-after-ctrl") != "true") throw new Exception("Input after interrupt failed.");
            Console.WriteLine("PASS negotiated VINTR/ISIG, four real MSYS PTY foreground SIGINTs with echo off: old copy override, IME KeyC, WPF command list, toolbar. No duplicate input; editor preserved; subsequent command received.");
        }
        for (int i = 0; i < 2; i++)
        {
            await BrowserKey(pane, "rawKeyDown", "Control", "ControlLeft", 17, 2);
            await BrowserKey(pane, "keyUp", "Control", "ControlLeft", 17, 0);
        }
        for (int i = 0; i < 40 && !pane.CommandInput.IsKeyboardFocusWithin; i++) await Task.Delay(25);
        if (!pane.CommandInput.IsKeyboardFocusWithin) throw new Exception("Two standalone Ctrl taps did not open the command input.");
        library.ApplyOptions(library.Appearance, prefs);
        Console.WriteLine("PASS shortcut click restores native and xterm focus; copy alone produces no PTY input, a prior Ctrl tap plus Ctrl+C sends ETX to the no-echo SSH program, selection and other session do not intercept it.");
    }
}
