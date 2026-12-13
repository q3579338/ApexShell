using SshWorkbench.Core;

namespace ApexShell.Bridge;

internal sealed partial class WorkspaceHost
{
    // Keep in sync with Desktop/options.js and the Windows ShortcutBindings defaults.
    private static readonly Dictionary<string, Binding> ShortcutDefaults = new(StringComparer.Ordinal)
    {
        ["copy"] = new(67, 6), ["paste"] = new(86, 6), ["find"] = new(70, 6),
        ["fullscreen"] = new(13, 1), ["reconnect"] = new(13, 0), ["previous"] = new(48, 1),
        ["next"] = new(221, 1), ["close"] = new(81, 1), ["manager"] = new(65, 1),
        ["quick"] = new(75, 6), ["newWindow"] = new(78, 6)
    };

    private Preferences? PreviewPreferences(LegacyUiOptions? incoming)
    {
        if (incoming == null || ReadOptions() is not { } current) return null;
        var next = current with
        {
            Font = incoming.Font ?? current.Font, Size = incoming.Size ?? current.Size,
            ConfirmClose = incoming.ConfirmClose ?? current.ConfirmClose,
            AutoSelect = incoming.AutoSelect ?? current.AutoSelect,
            CloseToTray = incoming.CloseToTray ?? current.CloseToTray
        };
        if (incoming.Hotkeys is { Count: > 0 } keys)
        {
            var merged = new Dictionary<string, Binding>(current.Shortcuts ?? [], StringComparer.Ordinal);
            var added = new HashSet<string>(StringComparer.Ordinal);
            foreach (var (action, fallback) in ShortcutDefaults)
            {
                if (merged.ContainsKey(action) || !keys.TryGetValue(action, out var key) ||
                    FromFinalShellKey(action, key) is not { } chord || chord == fallback) continue;
                merged.Add(action, chord);
                added.Add(action);
            }

            // A simultaneous swap is valid. Removing a conflicting candidate can reoccupy
            // its default chord, so validate again until all remaining assignments agree.
            Binding Effective(string action) => merged.TryGetValue(action, out var value) &&
                value is not { VirtualKey: 67, Modifiers: 2 } ? value : ShortcutDefaults[action];
            while (added.Count > 0)
            {
                var conflicts = added.Where(action => merged[action].VirtualKey != 0 &&
                    ShortcutDefaults.Keys.Any(other => other != action && Effective(other) == merged[action])).ToArray();
                if (conflicts.Length == 0) break;
                foreach (var action in conflicts) { merged.Remove(action); added.Remove(action); }
            }
            if (added.Count > 0) next = next with { Shortcuts = merged };
        }
        return next == current ? null : next;
    }

    private static Binding? FromFinalShellKey(string action, LegacyKeyStroke key)
    {
        // Both the original and extended AWT modifier masks occur in FinalShell exports.
        const int shift = 1 | 64, ctrl = 2 | 128, alt = 8 | 512;
        if ((key.Modifiers & ~(shift | ctrl | alt)) != 0) return null;
        if (key.KeyCode == 0) return key.Modifiers == 0 ? new(0, 0) : null;
        int vk = key.KeyCode switch
        {
            10 => 13, 127 => 46, 155 => 45, 44 => 188, 45 => 189, 46 => 190, 47 => 191,
            59 => 186, 61 => 187, 91 => 219, 92 => 220, 93 => 221, 192 => 192, 222 => 222,
            >= 0xF000 and <= 0xF00B => key.KeyCode - 0xF000 + 124,
            8 or 9 or 12 or 19 or >= 32 and <= 40 or >= 48 and <= 57 or >= 65 and <= 90 or
                >= 96 and <= 123 or 144 or 145 => key.KeyCode,
            _ => 0
        };
        int modifiers = ((key.Modifiers & alt) != 0 ? 1 : 0) | ((key.Modifiers & ctrl) != 0 ? 2 : 0) |
            ((key.Modifiers & shift) != 0 ? 4 : 0);
        if (vk == 0 || modifiers == 2 && vk == 67 || modifiers == 1 && vk is 9 or 115 or >= 49 and <= 57 ||
            modifiers == 3 && vk == 46) return null;
        if (modifiers is 0 or 4 && vk is not (>= 112 and <= 135) &&
            !(action == "reconnect" && vk == 13 && modifiers == 0)) return null;
        return new(vk, modifiers);
    }
}
