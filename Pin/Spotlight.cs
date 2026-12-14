using System;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace Knack.Tools;

/// <summary>
/// Spotlight: the spotlight shortcut (Ctrl+Win+Alt+S by default) dims everything except the active window.
/// One black, click-through layer covers every screen and is kept in the window stack just below the active window,
/// so that window (and anything pinned on top) stays bright and the dim follows focus. Clicks pass straight through
/// to the dimmed windows underneath.
/// </summary>
internal sealed class Spotlight : IDisposable
{
    const int IdSpot = 1;
    const uint EVENT_SYSTEM_FOREGROUND = 0x0003;

    readonly HwndSource hotkeys;
    readonly Native.WinEventProc proc;
    readonly IntPtr hook;
    readonly DispatcherTimer fade;
    IntPtr shadeHwnd;
    IntPtr target;
    double alpha, goal;

    public bool On { get; private set; }
    public bool HotkeyProblem { get; private set; }
    public event Action? Changed;

    public Spotlight()
    {
        var p = new HwndSourceParameters("KnackSpotlight") { Width = 0, Height = 0, WindowStyle = 0, ParentWindow = new IntPtr(-3) };
        hotkeys = new HwndSource(p);
        hotkeys.AddHook(WndProc);
        proc = OnForeground;
        hook = Native.SetWinEventHook(EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND, IntPtr.Zero, proc, 0, 0, Native.WINEVENT_OUTOFCONTEXT);
        fade = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(15) };
        fade.Tick += (_, _) => Step();
        SettingsStore.Changed += Apply;
        Apply();
    }

    void Apply()
    {
        Native.UnregisterHotKey(hotkeys.Handle, IdSpot);
        HotkeyProblem = false;
        var b = Shortcuts.Get("spotlight");
        if (b.Key != 0 && !Shortcuts.Suspended)
            HotkeyProblem = !Native.RegisterHotKey(hotkeys.Handle, IdSpot, b.Mods | Native.MOD_NOREPEAT, b.Key);
        if (On) { goal = DimAlpha; fade.Start(); }
    }

    static double DimAlpha => Math.Clamp(SettingsStore.Current.SpotlightDim, 10, 90) / 100.0 * 255;

    IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == Native.WM_HOTKEY && wParam.ToInt32() == IdSpot) { handled = true; Toggle(); }
        return IntPtr.Zero;
    }

    public void Toggle() { if (On) TurnOff(); else TurnOn(); }

    public void TurnOn() => TurnOn(Native.GetForegroundWindow());

    internal void TurnOn(IntPtr window)
    {
        if (On) return;
        var fg = Native.GetAncestor(window, Native.GA_ROOT);
        if (!IsTarget(fg)) return;
        EnsureShade();
        if (shadeHwnd == IntPtr.Zero) return;
        On = true;
        goal = DimAlpha;
        CoverAllScreens();
        target = fg;
        if (!PlaceUnder(target)) return;
        fade.Start();
        Changed?.Invoke();
    }

    public void TurnOff()
    {
        if (!On) return;
        On = false;
        goal = 0;
        fade.Start();
        Changed?.Invoke();
    }

    /// <summary>Tests only: the layer's window handle.</summary>
    internal IntPtr ShadeHandle => shadeHwnd;

    void OnForeground(IntPtr h, uint ev, IntPtr hwnd, int obj, int child, uint thread, uint time) => Follow(hwnd);

    /// <summary>Move the light to this window (called when the active window changes).</summary>
    internal void Follow(IntPtr hwnd)
    {
        if (!On || shadeHwnd == IntPtr.Zero) return;
        var root = Native.GetAncestor(hwnd, Native.GA_ROOT);
        if (root == shadeHwnd || !IsTarget(root)) return; // desktop, taskbar, Start: keep the last window lit
        target = root;
        PlaceUnder(target);
    }

    static bool IsTarget(IntPtr hwnd) =>
        hwnd != IntPtr.Zero && Native.IsWindowVisible(hwnd) &&
        Native.ClassOf(hwnd) is not ("Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd"
            or "Windows.UI.Core.CoreWindow" or "XamlExplorerHostIslandWindow" or "ForegroundStaging" or "MultitaskingViewFrame");

    /// <summary>
    /// A raw Win32 popup with a black class brush, no WPF: WPF (Window and HwndSource alike) strips WS_EX_LAYERED
    /// from its windows, which would leave a solid black layer. Created hidden and fully clear; shown by PlaceUnder.
    /// </summary>
    void EnsureShade()
    {
        if (shadeHwnd != IntPtr.Zero) return;
        if (!classRegistered)
        {
            var wc = new WNDCLASSEX
            {
                cbSize = System.Runtime.InteropServices.Marshal.SizeOf<WNDCLASSEX>(),
                lpfnWndProc = shadeProc, hInstance = Native.GetModuleHandle(null),
                hbrBackground = GetStockObject(4 /* BLACK_BRUSH */), lpszClassName = ShadeClass,
            };
            RegisterClassEx(ref wc);
            classRegistered = true;
        }
        const uint WS_POPUP = 0x80000000;
        shadeHwnd = CreateWindowEx(Native.WS_EX_LAYERED | Native.WS_EX_TRANSPARENT | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE,
            ShadeClass, "Knack spotlight", WS_POPUP, -32000, -32000, 10, 10, IntPtr.Zero, IntPtr.Zero, Native.GetModuleHandle(null), IntPtr.Zero);
        if (shadeHwnd != IntPtr.Zero) Native.SetLayeredWindowAttributes(shadeHwnd, 0, 0, Native.LWA_ALPHA);
    }

    void DestroyShade()
    {
        if (shadeHwnd != IntPtr.Zero) DestroyWindow(shadeHwnd);
        shadeHwnd = IntPtr.Zero;
    }

    const string ShadeClass = "KnackSpotlightShade";
    static bool classRegistered;
    static readonly WndProcDelegate shadeProc = DefWindowProc; // kept in a field so it isn't garbage collected

    delegate IntPtr WndProcDelegate(IntPtr hwnd, uint msg, IntPtr w, IntPtr l);
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential, CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    struct WNDCLASSEX
    {
        public int cbSize; public uint style; public WndProcDelegate lpfnWndProc; public int cbClsExtra, cbWndExtra;
        public IntPtr hInstance, hIcon, hCursor, hbrBackground; public string? lpszMenuName; public string lpszClassName; public IntPtr hIconSm;
    }
    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    static extern ushort RegisterClassEx(ref WNDCLASSEX wc);
    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    static extern IntPtr CreateWindowEx(int ex, string cls, string title, uint style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr inst, IntPtr param);
    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    static extern IntPtr DefWindowProc(IntPtr hwnd, uint msg, IntPtr w, IntPtr l);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool DestroyWindow(IntPtr hwnd);
    [System.Runtime.InteropServices.DllImport("gdi32.dll")] static extern IntPtr GetStockObject(int i);

    void CoverAllScreens()
    {
        int x = Native.GetSystemMetrics(76), y = Native.GetSystemMetrics(77);
        int w = Native.GetSystemMetrics(78), h = Native.GetSystemMetrics(79);
        Native.SetWindowPos(shadeHwnd, IntPtr.Zero, x, y, w, h, Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
    }

    /// <summary>Put the layer right below the window, as a topmost window if that window is one (a pinned window).</summary>
    bool PlaceUnder(IntPtr hwnd)
    {
        if (shadeHwnd == IntPtr.Zero || !Native.IsWindow(hwnd)) return false;
        // Never show the layer unless it's see-through: without WS_EX_LAYERED it would be solid black.
        if ((Native.GetWindowLongPtr(shadeHwnd, Native.GWL_EXSTYLE).ToInt64() & Native.WS_EX_LAYERED) == 0)
        {
            fade.Stop();
            DestroyShade();
            alpha = goal = 0;
            On = false;
            Changed?.Invoke();
            return false;
        }
        const uint flags = Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW;
        bool topmost = (Native.GetWindowLongPtr(hwnd, Native.GWL_EXSTYLE).ToInt64() & Native.WS_EX_TOPMOST) != 0;
        Native.SetWindowPos(shadeHwnd, topmost ? Native.HWND_TOPMOST : Native.HWND_NOTOPMOST, 0, 0, 0, 0, flags);
        Native.SetWindowPos(shadeHwnd, hwnd, 0, 0, 0, 0, flags);
        return true;
    }

    void Step()
    {
        double speed = 255 / 10.0; // about 150 ms from clear to fully dark
        alpha = goal > alpha ? Math.Min(goal, alpha + speed) : Math.Max(goal, alpha - speed);
        if (shadeHwnd != IntPtr.Zero) Native.SetLayeredWindowAttributes(shadeHwnd, 0, (byte)alpha, Native.LWA_ALPHA);
        if (alpha == goal)
        {
            fade.Stop();
            if (goal == 0) DestroyShade();
        }
    }

    /// <summary>
    /// Tests only (tools\spotlight-test.ps1): lights the throwaway window "KnackSceneTest" (by handle, without taking
    /// focus), checks the layer sits right under it, follows "KnackCloseTest", turns off, and quits.
    /// </summary>
    internal static async void RunTest(string outFile)
    {
        var log = new System.Collections.Generic.List<string>();
        // Light the throwaway window by handle: the user may be busy in another window, which keeps focus.
        var fg = FindWindow(null, "KnackSceneTest");
        if (fg == IntPtr.Zero)
        {
            System.IO.File.WriteAllText(outFile, "refused: KnackSceneTest isn't open");
            Application.Current.Shutdown();
            return;
        }
        var spot = new Spotlight();
        spot.TurnOn(fg);
        await System.Threading.Tasks.Task.Delay(600);
        string Report(IntPtr lit)
        {
            Native.GetWindowRect(spot.ShadeHandle, out var r);
            bool got = GetLayeredWindowAttributes(spot.ShadeHandle, out _, out byte a, out uint fl);
            long ex = Native.GetWindowLongPtr(spot.ShadeHandle, Native.GWL_EXSTYLE).ToInt64();
            bool under = Native.GetWindow(lit, 2 /* GW_HWNDNEXT */) == spot.ShadeHandle;
            return $"on={spot.On} layerRightUnder({Native.TitleOf(lit)})={under} alpha={a} got={got} flags={fl} layered={(ex & Native.WS_EX_LAYERED) != 0} " +
                   $"internalAlpha={spot.alpha:0} goal={spot.goal:0} bounds={r} z: scene={ZOf(fg)} close={ZOf(FindWindow(null, "KnackCloseTest"))} layer={ZOf(spot.ShadeHandle)}";
        }
        log.Add("first: " + Report(fg));
        var other = FindWindow(null, "KnackCloseTest");
        if (other != IntPtr.Zero)
        {
            // Activation raises a window to the top; do that without taking focus, then follow it like the hook does.
            Native.SetWindowPos(other, IntPtr.Zero, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
            Native.SetWindowPos(fg, other, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
            spot.Follow(other);
            await System.Threading.Tasks.Task.Delay(300);
            log.Add("after switching: " + Report(other));
            log.Add("first window now dimmed (below layer): " + IsBelow(fg, spot.ShadeHandle));
        }
        spot.TurnOff();
        await System.Threading.Tasks.Task.Delay(600);
        log.Add($"after off: on={spot.On} layerGone={spot.ShadeHandle == IntPtr.Zero}");
        spot.Dispose();
        System.IO.File.WriteAllLines(outFile, log);
        Application.Current.Shutdown();
    }

    static int ZOf(IntPtr hwnd)
    {
        int i = 0;
        for (var h = Native.GetWindow(Native.GetForegroundWindow(), 0 /* GW_HWNDFIRST */); h != IntPtr.Zero; h = Native.GetWindow(h, 2), i++)
            if (h == hwnd) return i;
        return -1;
    }

    static bool IsBelow(IntPtr hwnd, IntPtr layer)
    {
        for (var h = Native.GetWindow(layer, 2); h != IntPtr.Zero; h = Native.GetWindow(h, 2))
            if (h == hwnd) return true;
        return false;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern bool GetLayeredWindowAttributes(IntPtr hwnd, out uint key, out byte alpha, out uint flags);
    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    static extern IntPtr FindWindow(string? cls, string title);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern bool SetForegroundWindow(IntPtr hwnd);

    public void Dispose()
    {
        SettingsStore.Changed -= Apply;
        fade.Stop();
        Native.UnhookWinEvent(hook);
        Native.UnregisterHotKey(hotkeys.Handle, IdSpot);
        hotkeys.Dispose();
        DestroyShade();
    }
}
