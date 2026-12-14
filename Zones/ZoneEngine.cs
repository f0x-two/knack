using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace Knack.Zones;

/// <summary>
/// Watches every window move across the desktop. While the user drags a window with Shift held (or always, per
/// settings), zones appear on every screen; letting go over a zone moves and sizes the window to fill it.
/// Hold Ctrl as well to stretch across several zones. Also owns the keyboard shortcuts.
/// </summary>
internal sealed class ZoneEngine : IDisposable
{
    readonly Native.WinEventProc proc;
    readonly IntPtr hook;
    readonly Dictionary<string, ZoneOverlay> overlays = new();
    HwndSource? hotkeySource;

    IntPtr dragHwnd;
    List<(ScreenInfo Screen, List<Native.RECT> Zones)> zoneMap = new();
    Native.RECT? target;
    string? targetDevice;
    (string Device, Native.RECT Zone)? spanAnchor;

    public List<string> HotkeyProblems { get; } = new();
    public bool Dragging => dragHwnd != IntPtr.Zero;

    public ZoneEngine()
    {
        proc = OnWinEvent; // keep the delegate alive for the life of the hook
        hook = Native.SetWinEventHook(Native.EVENT_SYSTEM_MOVESIZESTART, Native.EVENT_SYSTEM_MOVESIZEEND, IntPtr.Zero,
            proc, 0, 0, Native.WINEVENT_OUTOFCONTEXT | Native.WINEVENT_SKIPOWNPROCESS);
        SettingsStore.Changed += RegisterHotkeys;
        RegisterHotkeys();
        // Create the overlay windows up front so the first drag shows them without a hitch.
        foreach (var s in Screens.All()) OverlayFor(s);
    }

    // ---------------- dragging ----------------

    void OnWinEvent(IntPtr h, uint ev, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
    {
        if (idObject != 0 || hwnd == IntPtr.Zero) return;
        if (ev == Native.EVENT_SYSTEM_MOVESIZESTART) BeginDrag(hwnd);
        else if (ev == Native.EVENT_SYSTEM_MOVESIZEEND) EndDrag();
    }

    void BeginDrag(IntPtr hwnd)
    {
        EndDrag(apply: false);
        if (SettingsStore.Current.SnappingPaused) return;

        // The same event fires for resizing. A drag that starts on the window's edge is a resize: leave it alone.
        Native.GetCursorPos(out var p);
        var f = Native.FrameOf(hwnd);
        const int edge = 10;
        bool onEdge = !Native.IsZoomed(hwnd) &&
            (p.X - f.Left < edge || f.Right - p.X < edge || f.Bottom - p.Y < edge || p.Y - f.Top < 5);
        if (onEdge) return;

        dragHwnd = hwnd;
        var s = SettingsStore.Current;
        zoneMap = Screens.All().Select(sc => (sc, Screens.ZoneRects(sc, SettingsStore.LayoutFor(sc), s.Gap))).ToList();
        StartPolling();
    }

    void Tick()
    {
        if (dragHwnd == IntPtr.Zero) { StopPolling(); return; }

        bool shift = Native.KeyDown(Native.VK_SHIFT);
        bool active = SettingsStore.Current.Activation == ZoneActivation.HoldShift ? shift : !shift;
        if (!active)
        {
            target = null; spanAnchor = null;
            HideOverlays();
            return;
        }

        ShowOverlays();
        Native.GetCursorPos(out var p);
        var hit = HitTest(p);
        if (hit == null)
        {
            target = null; targetDevice = null;
        }
        else if (Native.KeyDown(Native.VK_CONTROL))
        {
            // Ctrl: stretch from the zone where Ctrl went down to the zone under the cursor.
            spanAnchor ??= (hit.Value.Device, hit.Value.Zone);
            target = spanAnchor.Value.Device == hit.Value.Device
                ? Native.RECT.Union(spanAnchor.Value.Zone, hit.Value.Zone)
                : hit.Value.Zone;
            targetDevice = hit.Value.Device;
        }
        else
        {
            spanAnchor = null;
            target = hit.Value.Zone;
            targetDevice = hit.Value.Device;
        }

        foreach (var (device, overlay) in overlays)
            overlay.Highlight(device == targetDevice ? target : null);
    }

    (string Device, Native.RECT Zone)? HitTest(Native.POINT p)
    {
        foreach (var (screen, zones) in zoneMap)
        {
            if (!screen.Bounds.Contains(p) || zones.Count == 0) continue;
            var inside = zones.Where(z => z.Contains(p)).ToList();
            if (inside.Count > 0) return (screen.Device, inside[0]);
            // In a gap or the taskbar: take the nearest zone so there is never a dead spot.
            var nearest = zones.OrderBy(z => Distance(z, p)).First();
            return (screen.Device, nearest);
        }
        return null;
    }

    static double Distance(Native.RECT r, Native.POINT p)
    {
        double dx = Math.Max(Math.Max(r.Left - p.X, 0), p.X - r.Right);
        double dy = Math.Max(Math.Max(r.Top - p.Y, 0), p.Y - r.Bottom);
        return dx * dx + dy * dy;
    }

    void EndDrag(bool apply = true)
    {
        StopPolling();
        var hwnd = dragHwnd;
        var t = target;
        dragHwnd = IntPtr.Zero; target = null; targetDevice = null; spanAnchor = null;
        HideOverlays();
        if (apply && hwnd != IntPtr.Zero && t is { } rect)
            Application.Current.Dispatcher.BeginInvoke(() => WindowMover.Place(hwnd, rect), DispatcherPriority.Background);
    }

    void ShowOverlays()
    {
        foreach (var (screen, zones) in zoneMap)
        {
            var o = OverlayFor(screen);
            if (!o.Showing) o.ShowFor(screen, zones);
        }
    }

    ZoneOverlay OverlayFor(ScreenInfo screen)
    {
        if (!overlays.TryGetValue(screen.Device, out var o))
        {
            overlays[screen.Device] = o = new ZoneOverlay(screen);
            o.WarmUp();
        }
        return o;
    }

    void HideOverlays()
    {
        foreach (var o in overlays.Values) o.FadeOut();
    }

    // Poll the cursor once per display frame while a window is being dragged (smoother than a 15 ms timer).
    bool polling;

    void StartPolling()
    {
        if (polling) return;
        polling = true;
        CompositionTarget.Rendering += OnRendering;
    }

    void StopPolling()
    {
        if (!polling) return;
        polling = false;
        CompositionTarget.Rendering -= OnRendering;
    }

    void OnRendering(object? sender, EventArgs e) => Tick();

    // ---------------- keyboard shortcuts ----------------

    public const string HotkeyPrefix = "Ctrl + Win + Alt";
    const int IdLeft = 20, IdRight = 21, IdHome = 22;

    void RegisterHotkeys()
    {
        if (hotkeySource == null)
        {
            var p = new HwndSourceParameters("KnackHotkeys") { Width = 0, Height = 0, WindowStyle = 0, ParentWindow = new IntPtr(-3) };
            hotkeySource = new HwndSource(p);
            hotkeySource.AddHook(WndProc);
        }
        var h = hotkeySource.Handle;
        for (int i = 1; i <= 9; i++) Native.UnregisterHotKey(h, i);
        Native.UnregisterHotKey(h, IdLeft);
        Native.UnregisterHotKey(h, IdRight);
        Native.UnregisterHotKey(h, IdHome);
        HotkeyProblems.Clear();
        if (!SettingsStore.Current.HotkeysEnabled) return;

        uint mods = Native.MOD_CONTROL | Native.MOD_WIN | Native.MOD_ALT | Native.MOD_NOREPEAT;
        for (int i = 1; i <= 9; i++)
            if (!Native.RegisterHotKey(h, i, mods, (uint)('0' + i))) HotkeyProblems.Add($"{HotkeyPrefix} + {i}");
        if (!Native.RegisterHotKey(h, IdLeft, mods, Native.VK_LEFT)) HotkeyProblems.Add($"{HotkeyPrefix} + Left");
        if (!Native.RegisterHotKey(h, IdRight, mods, Native.VK_RIGHT)) HotkeyProblems.Add($"{HotkeyPrefix} + Right");
        if (!Native.RegisterHotKey(h, IdHome, mods, '0')) HotkeyProblems.Add($"{HotkeyPrefix} + 0");
    }

    IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg != Native.WM_HOTKEY) return IntPtr.Zero;
        handled = true;
        if (SettingsStore.Current.SnappingPaused) return IntPtr.Zero;
        if (wParam.ToInt32() == IdHome) { AppHomes.PutAllHome(); return IntPtr.Zero; }
        var win = ForegroundAppWindow();
        if (win == IntPtr.Zero) return IntPtr.Zero;
        int id = wParam.ToInt32();
        if (id >= 1 && id <= 9) SnapToZone(win, id - 1);
        else if (id == IdLeft) Cycle(win, -1);
        else if (id == IdRight) Cycle(win, +1);
        return IntPtr.Zero;
    }

    static IntPtr ForegroundAppWindow()
    {
        var fg = Native.GetAncestor(Native.GetForegroundWindow(), Native.GA_ROOT);
        if (fg == IntPtr.Zero || !Native.IsWindowVisible(fg)) return IntPtr.Zero;
        var cls = Native.ClassOf(fg);
        return cls is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" ? IntPtr.Zero : fg;
    }

    public static void SnapToZone(IntPtr hwnd, int index)
    {
        var screen = Screens.FromHandle(Native.MonitorFromWindow(hwnd, Native.MONITOR_DEFAULTTONEAREST));
        if (screen == null) return;
        var zones = Screens.ZoneRects(screen, SettingsStore.LayoutFor(screen), SettingsStore.Current.Gap);
        if (index < zones.Count) WindowMover.Place(hwnd, zones[index]);
    }

    /// <summary>Move the window to the next/previous zone, carrying on to the next screen at the end.</summary>
    static void Cycle(IntPtr hwnd, int dir)
    {
        int gap = SettingsStore.Current.Gap;
        var all = Screens.All()
            .SelectMany(s => Screens.ZoneRects(s, SettingsStore.LayoutFor(s), gap).Select(z => (Screen: s, Zone: z)))
            .ToList();
        if (all.Count == 0) return;

        var f = Native.FrameOf(hwnd);
        int current = all.FindIndex(z => Math.Abs(z.Zone.Left - f.Left) <= 6 && Math.Abs(z.Zone.Top - f.Top) <= 6 &&
                                         Math.Abs(z.Zone.Right - f.Right) <= 6 && Math.Abs(z.Zone.Bottom - f.Bottom) <= 6);
        int next;
        if (current >= 0)
        {
            next = ((current + dir) % all.Count + all.Count) % all.Count;
        }
        else
        {
            // Not in a zone yet: go to the zone nearest the window's centre.
            var c = new Native.POINT { X = (f.Left + f.Right) / 2, Y = (f.Top + f.Bottom) / 2 };
            next = all.Select((z, i) => (i, d: Distance(z.Zone, c))).OrderBy(t => t.d).First().i;
        }
        WindowMover.Place(hwnd, all[next].Zone);
    }

    public void Dispose()
    {
        StopPolling();
        Native.UnhookWinEvent(hook);
        foreach (var o in overlays.Values) o.Close();
        hotkeySource?.Dispose();
    }
}

internal static class WindowMover
{
    /// <summary>Move and size a window so its visible frame fills <paramref name="target"/>.</summary>
    public static void Place(IntPtr hwnd, Native.RECT target)
    {
        if (Native.IsZoomed(hwnd) || Native.IsIconic(hwnd)) Native.ShowWindow(hwnd, Native.SW_RESTORE);
        Apply(hwnd, target);
        // Moving to a screen with a different scale makes some apps resize themselves; set it again once they settle.
        _ = Task.Delay(80).ContinueWith(_ => Application.Current.Dispatcher.BeginInvoke(() => Apply(hwnd, target)));
    }

    static void Apply(IntPtr hwnd, Native.RECT target)
    {
        Native.GetWindowRect(hwnd, out var win);
        var frame = Native.FrameOf(hwnd);
        int l = frame.Left - win.Left, t = frame.Top - win.Top, r = win.Right - frame.Right, b = win.Bottom - frame.Bottom;
        Native.SetWindowPos(hwnd, IntPtr.Zero, target.Left - l, target.Top - t, target.Width + l + r, target.Height + t + b,
            Native.SWP_NOZORDER | Native.SWP_NOACTIVATE | Native.SWP_NOOWNERZORDER);
    }
}
