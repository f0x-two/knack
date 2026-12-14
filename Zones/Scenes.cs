using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows.Interop;
using System.Xml.Linq;

namespace Knack.Zones;

/// <summary>
/// Scenes: save which apps sit in which zones, then bring the whole setup back with one shortcut. Apps that aren't
/// running are started and snapped into place as their window appears.
/// </summary>
internal sealed class Scenes : IDisposable
{
    const int FirstId = 100;
    readonly HwndSource hotkeys;

    public List<string> HotkeyProblems { get; } = new();

    public Scenes()
    {
        var p = new HwndSourceParameters("KnackScenes") { Width = 0, Height = 0, WindowStyle = 0, ParentWindow = new IntPtr(-3) };
        hotkeys = new HwndSource(p);
        hotkeys.AddHook(WndProc);
        SettingsStore.Changed += Register;
        Register();
    }

    public static string ShortcutId(Scene s) => "scene:" + s.Id;

    void Register()
    {
        for (int i = 0; i < 50; i++) Native.UnregisterHotKey(hotkeys.Handle, FirstId + i);
        HotkeyProblems.Clear();
        if (Shortcuts.Suspended) return;
        var list = SettingsStore.Current.Scenes;
        for (int i = 0; i < list.Count && i < 50; i++)
        {
            var b = Shortcuts.Get(ShortcutId(list[i]));
            if (b.Key == 0) continue;
            if (!Native.RegisterHotKey(hotkeys.Handle, FirstId + i, b.Mods | Native.MOD_NOREPEAT, b.Key))
                HotkeyProblems.Add(Shortcuts.Label(b));
        }
    }

    IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg != Native.WM_HOTKEY) return IntPtr.Zero;
        int i = wParam.ToInt32() - FirstId;
        var list = SettingsStore.Current.Scenes;
        if (i < 0 || i >= list.Count) return IntPtr.Zero;
        handled = true;
        Run(list[i]);
        return IntPtr.Zero;
    }

    /// <summary>Make a scene from every open app window that sits in a zone. Null if none do.</summary>
    public static Scene? FromScreen(string name)
    {
        var apps = Capture();
        if (apps.Count == 0) return null;
        var scene = new Scene { Name = name, Apps = apps };
        return scene;
    }

    public static List<AppHome> Capture()
    {
        var list = new List<AppHome>();
        foreach (var w in AppHomes.OpenWindows())
        {
            if (list.Any(a => a.App.Equals(w.App, StringComparison.OrdinalIgnoreCase))) continue; // one window per app
            if (AppHomes.SpotOf(w.Hwnd) is not { } spot) continue;
            list.Add(new AppHome
            {
                App = w.App, Name = w.Name, ExePath = w.ExePath, Screen = spot.Screen.Device, ScreenIndex = spot.Screen.Index,
                Zone = spot.Zone, ZoneTo = spot.ZoneTo,
            });
        }
        return list;
    }

    /// <summary>Snap every app in the scene into its zone, starting the ones that aren't running.</summary>
    public static (int Moved, int Started, List<string> Failed) Run(Scene scene)
    {
        if (scene.CloseOthers) CloseOthers(scene);
        var open = AppHomes.OpenWindows();
        int moved = 0, started = 0;
        var failed = new List<string>();
        foreach (var item in scene.Apps)
        {
            var w = open.FirstOrDefault(o => o.App.Equals(item.App, StringComparison.OrdinalIgnoreCase));
            if (w != null)
            {
                if (AppHomes.RectOf(item) is { } r) { WindowMover.Place(w.Hwnd, r); moved++; }
                continue;
            }
            AppHomes.Expect(item);
            if (Launch(item.ExePath)) started++;
            else failed.Add(item.Name);
        }
        return (moved, started, failed);
    }

    /// <summary>
    /// Ask every normal app window that isn't in the scene (or on the never-close list) to close, the same way its
    /// close button would, so apps with unsaved work still ask first. Fullscreen games and shell windows aren't
    /// touched (<see cref="AppHomes.OpenWindows"/> skips them). Returns the app names asked to close.
    /// </summary>
    /// <param name="onlyApp">Tests only: really close just this app; every other match is only listed.</param>
    public static List<string> CloseOthers(Scene scene, bool test = false, string? onlyApp = null)
    {
        var keep = new HashSet<string>(scene.Apps.Select(a => a.App), StringComparer.OrdinalIgnoreCase);
        keep.UnionWith(SettingsStore.Current.KeepOpen);
        var closed = new List<string>();
        foreach (var w in AppHomes.OpenWindows())
        {
            if (keep.Contains(w.App)) continue;
            if (!test || string.Equals(w.App, onlyApp, StringComparison.OrdinalIgnoreCase))
                Native.PostMessage(w.Hwnd, Native.WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
            if (!closed.Contains(w.Name)) closed.Add(w.Name);
        }
        return closed;
    }

    /// <summary>Start an app from its exe path, coping with Store apps and apps that move folders when they update.</summary>
    public static bool Launch(string? exe)
    {
        if (string.IsNullOrEmpty(exe)) return false;
        try
        {
            if (exe.Contains(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase) && StoreAppId(exe) is { } aumid)
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"shell:AppsFolder\\{aumid}") { UseShellExecute = true });
                return true;
            }
            if (!File.Exists(exe)) exe = NewestSibling(exe);
            if (exe == null) return false;
            Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(exe)! });
            return true;
        }
        catch { return false; }
    }

    /// <summary>Store app exe path → "PackageFamilyName!AppId" from the package's manifest.</summary>
    public static string? StoreAppId(string exe)
    {
        int at = exe.IndexOf(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase) + @"\WindowsApps\".Length;
        int slash = exe.IndexOf('\\', at);
        if (slash < 0) return null;
        string folder = exe[at..slash];                    // Name_Version_Arch_Resource_PublisherId
        string pkgDir = exe[..slash];
        string rel = exe[(slash + 1)..];
        var parts = folder.Split('_');
        if (parts.Length < 5) return null;
        string family = parts[0] + "_" + parts[^1];
        var manifest = Path.Combine(pkgDir, "AppxManifest.xml");
        if (!File.Exists(manifest)) return null;
        var doc = XDocument.Load(manifest);
        var app = doc.Descendants().Where(e => e.Name.LocalName == "Application")
            .FirstOrDefault(e => string.Equals((string?)e.Attribute("Executable"), rel, StringComparison.OrdinalIgnoreCase))
            ?? doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "Application");
        var id = (string?)app?.Attribute("Id");
        return id == null ? null : $"{family}!{id}";
    }

    /// <summary>Apps like Discord live in app-1.2.3 folders that change on update: find the newest one.</summary>
    static string? NewestSibling(string exe)
    {
        var dir = Path.GetDirectoryName(exe);
        var parent = dir == null ? null : Path.GetDirectoryName(dir);
        if (parent == null || !Directory.Exists(parent)) return null;
        var name = Path.GetFileName(exe);
        return Directory.GetDirectories(parent)
            .Select(d => Path.Combine(d, name)).Where(File.Exists)
            .OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();
    }

    public void Dispose()
    {
        SettingsStore.Changed -= Register;
        for (int i = 0; i < 50; i++) Native.UnregisterHotKey(hotkeys.Handle, FirstId + i);
        hotkeys.Dispose();
    }
}
