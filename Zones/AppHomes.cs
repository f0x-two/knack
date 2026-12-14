using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;

namespace Knack.Zones;

/// <summary>A top-level app window the user could give a home.</summary>
public sealed record OpenWindow(IntPtr Hwnd, string App, string Name, string Title, string? ExePath);

/// <summary>Where a window sits: a zone, or a stretch from one zone to another, on a screen.</summary>
public sealed record ZoneSpot(ScreenInfo Screen, int Zone, int ZoneTo)
{
    public string Label => $"{Screen.Label} · " + (Zone == ZoneTo ? $"zone {Zone + 1}" : $"zones {Math.Min(Zone, ZoneTo) + 1}–{Math.Max(Zone, ZoneTo) + 1}");
}

/// <summary>
/// App homes: remembers which zone each app belongs in, puts its windows there when they open, and puts every open
/// app back on request (Ctrl+Win+Alt+0 or the tray).
/// </summary>
internal sealed class AppHomes : IDisposable
{
    readonly Native.WinEventProc proc;
    readonly IntPtr hook;
    readonly HashSet<IntPtr> handled = new();

    public AppHomes()
    {
        proc = OnShow;
        hook = Native.SetWinEventHook(Native.EVENT_OBJECT_SHOW, Native.EVENT_OBJECT_SHOW, IntPtr.Zero, proc, 0, 0,
            Native.WINEVENT_OUTOFCONTEXT | Native.WINEVENT_SKIPOWNPROCESS);
        // Windows already open when Knack starts keep their place; only new ones are moved.
        foreach (var w in OpenWindows()) handled.Add(w.Hwnd);
    }

    // Scenes: apps Knack just started, waiting for their window to appear → where it should go, and until when.
    static readonly Dictionary<string, (AppHome Spot, DateTime Until)> pending = new(StringComparer.OrdinalIgnoreCase);
    static readonly HashSet<IntPtr> placedForScene = new();

    /// <summary>Place the next resizable window(s) this app shows in the next <paramref name="seconds"/> seconds.</summary>
    public static void Expect(AppHome spot, int seconds = 30) => pending[spot.App] = (spot, DateTime.Now.AddSeconds(seconds));

    void OnShow(IntPtr h, uint ev, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
    {
        if (idObject != 0 || hwnd == IntPtr.Zero) return;
        bool waiting = pending.Count > 0;
        if (!waiting && handled.Contains(hwnd)) return;
        if (Native.GetAncestor(hwnd, Native.GA_ROOT) != hwnd) return;
        if (!IsAppWindow(hwnd, needTitle: false)) return;

        if (waiting)
        {
            foreach (var k in pending.Where(p => p.Value.Until < DateTime.Now).Select(p => p.Key).ToList()) pending.Remove(k);
            // Splash screens can't be resized; skip them and wait for the real window.
            long style = Native.GetWindowLongPtr(hwnd, Native.GWL_STYLE).ToInt64();
            if (pending.Count > 0 && (style & Native.WS_THICKFRAME) != 0 && !placedForScene.Contains(hwnd) &&
                pending.TryGetValue(AppOf(hwnd).App, out var want))
            {
                placedForScene.Add(hwnd);
                handled.Add(hwnd);
                PlaceSoon(hwnd, want.Spot);
                return;
            }
        }

        if (handled.Contains(hwnd)) return;
        if (handled.Count > 500) handled.RemoveWhere(x => !Native.IsWindow(x));
        if (placedForScene.Count > 200) placedForScene.RemoveWhere(x => !Native.IsWindow(x));
        handled.Add(hwnd);
        var s = SettingsStore.Current;
        if (!s.AppHomesEnabled || s.SnappingPaused || s.AppHomes.Count == 0) return;
        if (HomeFor(AppOf(hwnd).App) is { } home) PlaceSoon(hwnd, home);
    }

    /// <summary>Many apps restore their own last position right after showing; wait for that, then move them.</summary>
    static void PlaceSoon(IntPtr hwnd, AppHome spot)
    {
        _ = Task.Delay(350).ContinueWith(_ => Application.Current.Dispatcher.BeginInvoke(() =>
        {
            if (Native.IsWindow(hwnd) && Native.IsWindowVisible(hwnd) && !Native.IsIconic(hwnd) && RectOf(spot) is { } r) WindowMover.Place(hwnd, r);
        }, DispatcherPriority.Background));
    }

    /// <summary>Put every open window that has a home back in it. Returns how many moved.</summary>
    public static int PutAllHome()
    {
        int n = 0;
        foreach (var w in OpenWindows())
        {
            if (Native.IsIconic(w.Hwnd) || HomeFor(w.App) is not { } home || RectOf(home) is not { } r) continue;
            WindowMover.Place(w.Hwnd, r);
            n++;
        }
        return n;
    }

    /// <summary>Make the zone this window is in its app's home. Null if it isn't in a zone.</summary>
    public static AppHome? Remember(OpenWindow w)
    {
        if (SpotOf(w.Hwnd) is not { } spot) return null;
        var list = SettingsStore.Current.AppHomes;
        list.RemoveAll(x => x.App.Equals(w.App, StringComparison.OrdinalIgnoreCase));
        var home = new AppHome
        {
            App = w.App, Name = w.Name, Screen = spot.Screen.Device, ScreenIndex = spot.Screen.Index,
            Zone = spot.Zone, ZoneTo = spot.ZoneTo,
        };
        list.Add(home);
        SettingsStore.Save();
        return home;
    }

    public static void Forget(AppHome home)
    {
        SettingsStore.Current.AppHomes.Remove(home);
        SettingsStore.Save();
    }

    public static AppHome? HomeFor(string app) =>
        SettingsStore.Current.AppHomes.FirstOrDefault(x => x.App.Equals(app, StringComparison.OrdinalIgnoreCase));

    /// <summary>The home's screen (by name, else by position) and its zone rectangle under the current layout.</summary>
    public static ZoneSpot? SpotFor(AppHome home)
    {
        var screens = Screens.All();
        var screen = screens.FirstOrDefault(s => s.Device == home.Screen) ?? screens.FirstOrDefault(s => s.Index == home.ScreenIndex);
        if (screen == null) return null;
        int count = SettingsStore.LayoutFor(screen).ZoneCount;
        if (home.Zone >= count || home.ZoneTo >= count) return null;
        return new ZoneSpot(screen, home.Zone, home.ZoneTo);
    }

    public static Native.RECT? RectOf(AppHome home)
    {
        if (SpotFor(home) is not { } spot) return null;
        var zones = Screens.ZoneRects(spot.Screen, SettingsStore.LayoutFor(spot.Screen), SettingsStore.Current.Gap);
        return Native.RECT.Union(zones[spot.Zone], zones[spot.ZoneTo]);
    }

    /// <summary>The zone (or stretch of two zones) a window currently fills, if any.</summary>
    public static ZoneSpot? SpotOf(IntPtr hwnd)
    {
        if (Native.IsIconic(hwnd) || Native.IsZoomed(hwnd)) return null;
        var screen = Screens.FromHandle(Native.MonitorFromWindow(hwnd, Native.MONITOR_DEFAULTTONEAREST));
        if (screen == null) return null;
        var zones = Screens.ZoneRects(screen, SettingsStore.LayoutFor(screen), SettingsStore.Current.Gap);
        var f = Native.FrameOf(hwnd);
        static bool Near(Native.RECT a, Native.RECT b) =>
            Math.Abs(a.Left - b.Left) <= 8 && Math.Abs(a.Top - b.Top) <= 8 && Math.Abs(a.Right - b.Right) <= 8 && Math.Abs(a.Bottom - b.Bottom) <= 8;
        for (int i = 0; i < zones.Count; i++)
            if (Near(zones[i], f)) return new ZoneSpot(screen, i, i);
        for (int i = 0; i < zones.Count; i++)
            for (int j = i + 1; j < zones.Count; j++)
                if (Near(Native.RECT.Union(zones[i], zones[j]), f)) return new ZoneSpot(screen, i, j);
        return null;
    }

    // ---------------- finding app windows ----------------

    static readonly HashSet<string> ShellClasses = new() { "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd" };
    // Hosts that run many different apps under one name; a home for them would catch the wrong windows.
    static readonly HashSet<string> SharedHosts = new(StringComparer.OrdinalIgnoreCase) { "ApplicationFrameHost", "explorer", "TextInputHost", "SystemSettings", "Knack" };

    /// <summary>A normal app window: visible, top-level, with a title bar (so fullscreen games are left alone).</summary>
    static bool IsAppWindow(IntPtr hwnd, bool needTitle = true)
    {
        if (!Native.IsWindowVisible(hwnd) || Native.GetWindow(hwnd, Native.GW_OWNER) != IntPtr.Zero) return false;
        long style = Native.GetWindowLongPtr(hwnd, Native.GWL_STYLE).ToInt64();
        if ((style & Native.WS_CAPTION) != Native.WS_CAPTION || (style & Native.WS_CHILD) != 0) return false;
        long ex = Native.GetWindowLongPtr(hwnd, Native.GWL_EXSTYLE).ToInt64();
        if ((ex & Native.WS_EX_TOOLWINDOW) != 0) return false;
        if (Native.DwmGetWindowAttributeInt(hwnd, Native.DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0) return false;
        return !ShellClasses.Contains(Native.ClassOf(hwnd)) && (!needTitle || Native.TitleOf(hwnd).Length > 0);
    }

    static readonly Dictionary<string, string> NameCache = new(StringComparer.OrdinalIgnoreCase);

    static (string App, string Name) AppOf(IntPtr hwnd) { var (a, n, _) = AppInfo(hwnd); return (a, n); }

    static (string App, string Name, string? Path) AppInfo(IntPtr hwnd)
    {
        var path = Native.ExePathOf(hwnd);
        string app;
        if (path != null) app = Path.GetFileNameWithoutExtension(path);
        else
        {
            Native.GetWindowThreadProcessId(hwnd, out uint pid);
            try { app = Process.GetProcessById((int)pid).ProcessName; } catch { app = ""; }
        }
        if (!NameCache.TryGetValue(app, out var name))
        {
            try { name = path != null ? FileVersionInfo.GetVersionInfo(path).FileDescription : null; } catch { name = null; }
            if (string.IsNullOrWhiteSpace(name)) name = app;
            NameCache[app] = name!.Trim();
        }
        return (app, NameCache[app], path);
    }

    /// <summary>Every normal app window that's open, top of the stack first.</summary>
    public static List<OpenWindow> OpenWindows()
    {
        var list = new List<OpenWindow>();
        uint me = (uint)Environment.ProcessId;
        Native.EnumWindows((h, _) =>
        {
            if (!IsAppWindow(h)) return true;
            Native.GetWindowThreadProcessId(h, out uint pid);
            if (pid == me) return true;
            var (app, name, path) = AppInfo(h);
            if (app.Length > 0 && !SharedHosts.Contains(app)) list.Add(new OpenWindow(h, app, name, Native.TitleOf(h), path));
            return true;
        }, IntPtr.Zero);
        return list;
    }

    public void Dispose() => Native.UnhookWinEvent(hook);
}
