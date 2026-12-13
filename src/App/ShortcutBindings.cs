using System.Windows.Input;
using SshWorkbench.Core;

namespace SshWorkbench.Desktop;

public readonly record struct ShortcutChord(int VirtualKey, ModifierKeys Modifiers)
{
    internal int Code => (int)Modifiers * 256 + VirtualKey;
    internal static ShortcutChord From(KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        return new(KeyInterop.VirtualKeyFromKey(key), Keyboard.Modifiers);
    }

    internal string Label
    {
        get
        {
            if (VirtualKey == 0) return Ui.T("未设置");
            var parts = new List<string>(4);
            if (Modifiers.HasFlag(ModifierKeys.Control)) parts.Add("Ctrl");
            if (Modifiers.HasFlag(ModifierKeys.Alt)) parts.Add("Alt");
            if (Modifiers.HasFlag(ModifierKeys.Shift)) parts.Add("Shift");
            parts.Add(VirtualKey switch
            {
                13 => "Enter", 189 => "-", 187 => "=", 219 => "[", 221 => "]", 220 => "\\",
                186 => ";", 222 => "'", 188 => ",", 190 => ".", 191 => "/", 192 => "`",
                >= 48 and <= 57 => ((char)VirtualKey).ToString(), _ => KeyInterop.KeyFromVirtualKey(VirtualKey).ToString()
            });
            return string.Join(" + ", parts);
        }
    }
}

internal sealed record ShortcutDefinition(string Id, string NameKey, ShortcutChord Default)
{
    public string Name => Ui.T(NameKey);
}

internal static class ShortcutBindings
{
    private const ModifierKeys CtrlShift = ModifierKeys.Control | ModifierKeys.Shift;
    internal static readonly ShortcutDefinition[] All =
    [
        new("copy", "终端 - 复制", new(0x43, CtrlShift)), new("paste", "终端 - 粘贴", new(0x56, CtrlShift)),
        new("find", "终端 - 查找", new(0x46, CtrlShift)), new("fullscreen", "终端 - 全屏", new(13, ModifierKeys.Alt)),
        new("reconnect", "终端 - 重连", new(13, ModifierKeys.None)), new("previous", "上一标签", new(0x30, ModifierKeys.Alt)),
        new("next", "下一标签", new(0xDD, ModifierKeys.Alt)), new("close", "关闭标签", new(0x51, ModifierKeys.Alt)),
        new("manager", "连接管理器", new(0x41, ModifierKeys.Alt)), new("quick", "快速连接", new(0x4B, CtrlShift)),
        new("newWindow", "新建窗口", new(0x4E, CtrlShift))
    ];

    internal static ShortcutChord Get(ShortcutDefinition action, Dictionary<string, ShortcutChord>? overrides) =>
        overrides is not null && overrides.TryGetValue(action.Id, out var chord) && Problem(action, chord) is null ? chord : action.Default;

    private static string? Problem(ShortcutDefinition action, ShortcutChord chord)
    {
        if (chord == default) return null;
        var vk = chord.VirtualKey;
        if (vk < 8 || vk >= 255 || vk is 16 or 17 or 18 or 20 or 27 or 91 or 92 or 93 or 229 or >= 160 and <= 165 ||
            (chord.Modifiers & ~(CtrlShift | ModifierKeys.Alt)) != 0)
            return Ui.T("请按一个可用的按键组合。");
        if (chord.Modifiers is ModifierKeys.None or ModifierKeys.Shift && vk is not (>= 112 and <= 135) &&
            !(action.Id == "reconnect" && vk == 13 && chord.Modifiers == ModifierKeys.None))
            return Ui.T("请加上 Ctrl 或 Alt，也可以使用功能键。");
        if (chord.Modifiers == ModifierKeys.Control && vk == 0x43)
            return Ui.T("Ctrl + C 用于中断当前终端命令，请选择其他组合。");
        if (chord.Modifiers == ModifierKeys.Alt && vk is >= 49 and <= 57)
            return Ui.T("Alt + 1 至 9 用于按编号切换标签。");
        if (chord.Modifiers == ModifierKeys.Alt && vk is 9 or 115 ||
            chord.Modifiers == ModifierKeys.Control && vk == 27 || chord.Modifiers == (ModifierKeys.Alt | ModifierKeys.Control) && vk == 46)
            return Ui.T("该组合由 Windows 使用。");
        return null;
    }

    internal static string? Validate(ShortcutDefinition action, ShortcutChord chord, Dictionary<string, ShortcutChord> overrides)
    {
        if (Problem(action, chord) is { } problem) return problem;
        if (chord != default && All.FirstOrDefault(a => a != action && Get(a, overrides) == chord) is { } other)
            return Ui.F($"该组合已用于「{other.Name}」。");
        return null;
    }

    internal static Dictionary<string, ShortcutChord>? ImportFinalShell(IReadOnlyDictionary<string, LegacyKeyStroke> keys,
        Dictionary<string, ShortcutChord>? local)
    {
        var merged = new Dictionary<string, ShortcutChord>(local ?? []);
        var added = new List<ShortcutDefinition>();
        foreach (var action in All)
        {
            if (merged.ContainsKey(action.Id) || !keys.TryGetValue(action.Id, out var key) ||
                FromJava(key) is not { } chord || chord == action.Default || Problem(action, chord) != null) continue;
            merged.Add(action.Id, chord);
            added.Add(action);
        }
        // Validate the final assignments together so a legitimate swap (e.g. two function keys) survives.
        // Falling back to a default can expose another conflict on that default.
        while (added.Count > 0)
        {
            var conflicts = added.Where(a => Validate(a, merged[a.Id], merged) != null).ToArray();
            if (conflicts.Length == 0) break;
            foreach (var action in conflicts) { merged.Remove(action.Id); added.Remove(action); }
        }
        return merged.Count == 0 ? null : merged;
    }

    private static ShortcutChord? FromJava(LegacyKeyStroke key)
    {
        // AWT's extended masks and its older SHIFT/CTRL/ALT_MASK values.
        const int shift = 64 | 1, ctrl = 128 | 2, alt = 512 | 8;
        if ((key.Modifiers & ~(shift | ctrl | alt)) != 0) return null;
        if (key.KeyCode == 0) return key.Modifiers == 0 ? new ShortcutChord() : null;
        int vk = key.KeyCode switch
        {
            10 => 13, 127 => 46, 155 => 45, 44 => 188, 45 => 189, 46 => 190, 47 => 191,
            59 => 186, 61 => 187, 91 => 219, 92 => 220, 93 => 221, 192 => 192, 222 => 222,
            >= 0xF000 and <= 0xF00B => key.KeyCode - 0xF000 + 124,
            8 or 9 or 12 or 19 or 27 or >= 32 and <= 40 or >= 48 and <= 57 or >= 65 and <= 90 or
                >= 96 and <= 123 or 144 or 145 => key.KeyCode,
            _ => 0
        };
        if (vk == 0) return null;
        var modifiers = ModifierKeys.None;
        if ((key.Modifiers & shift) != 0) modifiers |= ModifierKeys.Shift;
        if ((key.Modifiers & ctrl) != 0) modifiers |= ModifierKeys.Control;
        if ((key.Modifiers & alt) != 0) modifiers |= ModifierKeys.Alt;
        return new ShortcutChord(vk, modifiers);
    }

    internal static Dictionary<int, string> Map(DesktopPreferences preferences)
    {
        var map = new Dictionary<int, string>();
        foreach (var action in All)
        {
            var chord = Get(action, preferences.Shortcuts);
            if (chord.VirtualKey == 0 || !preferences.ClipboardKeys && action.Id is ("copy" or "paste")) continue;
            map.TryAdd(chord.Code, action.Id);
        }
        for (int i = 1; i <= 9; i++) map[new ShortcutChord(48 + i, ModifierKeys.Alt).Code] = "tab" + i;
        if (map.GetValueOrDefault(new ShortcutChord(0xDD, ModifierKeys.Alt).Code) == "next")
            map.TryAdd(new ShortcutChord(9, ModifierKeys.Control).Code, "next");
        return map;
    }
}
