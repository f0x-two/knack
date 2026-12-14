using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Input;

namespace Knack;

/// <summary>A key combination. Key is a virtual-key code; 0 means the shortcut is turned off.</summary>
public sealed class KeyBinding
{
    public uint Mods { get; set; }
    public uint Key { get; set; }
    public KeyBinding() { }
    public KeyBinding(uint mods, uint key) { Mods = mods; Key = key; }
    public KeyBinding Clone() => new(Mods, Key);
    public bool Same(KeyBinding o) => Mods == o.Mods && Key == o.Key;
}

/// <summary>Every Knack shortcut: ids, names, defaults, and the user's choices (stored in settings.json).</summary>
public static class Shortcuts
{
    public const uint All3 = Native.MOD_CONTROL | Native.MOD_WIN | Native.MOD_ALT;

    public sealed record Action(string Id, string Name, string Group, KeyBinding Default, bool ModsOnly = false);

    static readonly List<Action> Fixed = BuildActions();

    /// <summary>Every shortcut: the fixed ones, then one per scene (Ctrl+Win+Alt+F1, F2… by default).</summary>
    public static IReadOnlyList<Action> Actions
    {
        get
        {
            var list = new List<Action>(Fixed);
            var scenes = SettingsStore.Current.Scenes;
            for (int i = 0; i < scenes.Count; i++)
                list.Add(new($"scene:{scenes[i].Id}", $"Set up the \"{scenes[i].Name}\" scene", "Scenes",
                    new(All3, i < 12 ? (uint)(0x70 + i) : 0)));
            return list;
        }
    }

    static List<Action> BuildActions()
    {
        var list = new List<Action>();
        for (int i = 1; i <= 9; i++)
            list.Add(new($"zone{i}", $"Put the active window in zone {i}", "Window zones", new(All3, (uint)('0' + i))));
        list.Add(new("prev", "Move it to the previous zone", "Window zones", new(All3, Native.VK_LEFT)));
        list.Add(new("next", "Move it to the next zone (carries on to the next screen)", "Window zones", new(All3, Native.VK_RIGHT)));
        list.Add(new("home", "Put every app back in its home", "App homes", new(All3, '0')));
        list.Add(new("pin", "Pin or unpin the active window", "Pin & fade", new(All3, 'P')));
        list.Add(new("fade", "Hold these and scroll over a window to fade it", "Pin & fade", new(All3, 0), ModsOnly: true));
        list.Add(new("miniview", "Live mini-view of the active window (again to close it)", "Mini-view", new(All3, 'V')));
        list.Add(new("forcequit", "Force quit: click frozen windows to close their apps (Esc when done)", "Force quit", new(All3, 'Q')));
        list.Add(new("palette", "Open the quick palette (search actions, windows, apps and the web)", "Quick palette", new(All3, 0x20)));
        list.Add(new("media", "Show the media controls (what's playing, skip, volume)", "Media", new(All3, 'M')));
        list.Add(new("spotlight", "Spotlight: dim everything but the active window", "Spotlight", new(All3, 'S')));
        list.Add(new("update", "Update Knack now (get the latest version)", "Updates", new(All3, 'U')));
        return list;
    }

    /// <summary>While the user is typing a new shortcut, Knack lets go of all its hotkeys so it can see the keys.</summary>
    public static bool Suspended { get; set; }

    public static KeyBinding Get(string id)
    {
        if (SettingsStore.Current.Shortcuts.TryGetValue(id, out var b)) return b;
        return Actions.FirstOrDefault(a => a.Id == id)?.Default ?? new KeyBinding(All3, 0);
    }

    public static void Set(string id, KeyBinding b) => SettingsStore.Current.Shortcuts[id] = b;

    public static void ResetAll() => SettingsStore.Current.Shortcuts.Clear();

    /// <summary>Other actions already using this combination.</summary>
    public static IEnumerable<Action> ClashesWith(string id, KeyBinding b) =>
        b.Key == 0 ? Enumerable.Empty<Action>() :
        Actions.Where(a => a.Id != id && !a.ModsOnly && Get(a.Id).Same(b));

    public static string Label(KeyBinding b, bool modsOnly = false)
    {
        var parts = ModNames(b.Mods);
        if (!modsOnly)
        {
            if (b.Key == 0) return "Off";
            parts.Add(KeyName(b.Key));
        }
        else parts.Add("scroll");
        return string.Join(" + ", parts);
    }

    public static List<string> ModNames(uint mods)
    {
        var parts = new List<string>();
        if ((mods & Native.MOD_CONTROL) != 0) parts.Add("Ctrl");
        if ((mods & Native.MOD_WIN) != 0) parts.Add("Win");
        if ((mods & Native.MOD_ALT) != 0) parts.Add("Alt");
        if ((mods & Native.MOD_SHIFT) != 0) parts.Add("Shift");
        return parts;
    }

    public static string KeyName(uint vk)
    {
        if (vk >= '0' && vk <= '9') return ((char)vk).ToString();
        if (vk >= 'A' && vk <= 'Z') return ((char)vk).ToString();
        var key = KeyInterop.KeyFromVirtualKey((int)vk);
        return key switch
        {
            Key.Left => "←", Key.Right => "→", Key.Up => "↑", Key.Down => "↓",
            Key.OemMinus => "-", Key.OemPlus => "=", Key.OemComma => ",", Key.OemPeriod => ".",
            Key.Oem1 => ";", Key.Oem2 => "/", Key.Oem3 => "`", Key.Oem4 => "[", Key.Oem5 => "\\", Key.Oem6 => "]", Key.Oem7 => "'",
            Key.Prior => "Page Up", Key.Next => "Page Down", Key.Return => "Enter", Key.Back => "Backspace",
            >= Key.NumPad0 and <= Key.NumPad9 => "Num " + (key - Key.NumPad0),
            _ => key.ToString(),
        };
    }

    /// <summary>Is the fade modifier combination held right now?</summary>
    public static bool FadeModsHeld()
    {
        uint m = Get("fade").Mods;
        if (m == 0) return false;
        if ((m & Native.MOD_CONTROL) != 0 && !Native.KeyDown(Native.VK_CONTROL)) return false;
        if ((m & Native.MOD_ALT) != 0 && !Native.KeyDown(Native.VK_MENU)) return false;
        if ((m & Native.MOD_SHIFT) != 0 && !Native.KeyDown(Native.VK_SHIFT)) return false;
        if ((m & Native.MOD_WIN) != 0 && !Native.KeyDown(Native.VK_LWIN) && !Native.KeyDown(Native.VK_RWIN)) return false;
        return true;
    }
}
