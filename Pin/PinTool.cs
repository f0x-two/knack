using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Interop;

namespace Knack.Tools;

/// <summary>
/// Pin & fade: the pin shortcut (Ctrl+Win+Alt+P by default) keeps the active window on top of everything (with an orange edge on Windows 11);
/// holding the fade keys (Ctrl+Win+Alt) and scrolling over any window fades it between 100% and 20%.
/// Everything is put back when the window is unpinned/restored or Knack quits.
/// </summary>
internal sealed class PinTool : IDisposable
{
    const int IdPin = 1;
    const int Accent = 0x00288CF2; // #F28C28 as COLORREF 0x00BBGGRR
    const byte MinAlpha = 51;      // 20 %
    const int Step = 26;           // about 10 % per wheel notch

    readonly HwndSource hotkeys;
    readonly object gate = new();
    readonly HashSet<IntPtr> pinned = new();
    /// <summary>Faded windows → (current alpha, whether Knack added WS_EX_LAYERED and must take it off again).</summary>
    readonly Dictionary<IntPtr, (byte Alpha, bool AddedLayered)> faded = new();
    Thread? hookThread;
    uint hookThreadId;
    Native.LowLevelMouseProc? mouseProc;

    public bool HotkeyProblem { get; private set; }
    public event Action? Changed;

    public PinTool()
    {
        var p = new HwndSourceParameters("KnackPin") { Width = 0, Height = 0, WindowStyle = 0, ParentWindow = new IntPtr(-3) };
        hotkeys = new HwndSource(p);
        hotkeys.AddHook(WndProc);
        SettingsStore.Changed += Apply;
        Apply();
    }

    void Apply()
    {
        bool on = SettingsStore.Current.PinEnabled;
        Native.UnregisterHotKey(hotkeys.Handle, IdPin);
        HotkeyProblem = false;
        if (on)
        {
            var b = Shortcuts.Get("pin");
            if (b.Key != 0 && !Shortcuts.Suspended)
                HotkeyProblem = !Native.RegisterHotKey(hotkeys.Handle, IdPin, b.Mods | Native.MOD_NOREPEAT, b.Key);
            StartMouseHook();
        }
        else StopMouseHook();
    }

    IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == Native.WM_HOTKEY && wParam.ToInt32() == IdPin)
        {
            handled = true;
            var fg = Native.GetAncestor(Native.GetForegroundWindow(), Native.GA_ROOT);
            if (IsTarget(fg))
            {
                Toggle(fg);
                Hud.ShowMessage(fg, "Pin", IsPinned(fg) ? "Pinned on top" : "Unpinned");
            }
        }
        return IntPtr.Zero;
    }

    PinHud? hud;
    PinHud Hud => hud ??= new PinHud();

    static bool IsTarget(IntPtr hwnd) =>
        hwnd != IntPtr.Zero && Native.IsWindowVisible(hwnd) &&
        Native.ClassOf(hwnd) is not ("Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd");

    // ---------------- pin ----------------

    public bool IsPinned(IntPtr hwnd) { lock (gate) return pinned.Contains(hwnd); }

    public List<IntPtr> Pinned()
    {
        lock (gate)
        {
            pinned.RemoveWhere(h => !Native.IsWindow(h));
            return pinned.ToList();
        }
    }

    public void Toggle(IntPtr hwnd)
    {
        if (IsPinned(hwnd)) Unpin(hwnd); else Pin(hwnd);
    }

    public void Pin(IntPtr hwnd)
    {
        Native.SetWindowPos(hwnd, Native.HWND_TOPMOST, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
        int color = Accent;
        Native.DwmSetWindowAttribute(hwnd, Native.DWMWA_BORDER_COLOR, ref color, sizeof(int));
        lock (gate) pinned.Add(hwnd);
        Changed?.Invoke();
    }

    public void Unpin(IntPtr hwnd)
    {
        if (Native.IsWindow(hwnd))
        {
            Native.SetWindowPos(hwnd, Native.HWND_NOTOPMOST, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
            int color = Native.DWMWA_COLOR_DEFAULT;
            Native.DwmSetWindowAttribute(hwnd, Native.DWMWA_BORDER_COLOR, ref color, sizeof(int));
        }
        lock (gate) pinned.Remove(hwnd);
        Changed?.Invoke();
    }

    /// <summary>Unpin everything and bring every faded window back to full strength.</summary>
    public void ResetAll()
    {
        foreach (var h in Pinned()) Unpin(h);
        List<IntPtr> list;
        lock (gate) list = faded.Keys.ToList();
        foreach (var h in list) SetAlpha(h, 255);
        Changed?.Invoke();
    }

    // ---------------- fade ----------------

    public List<IntPtr> Faded()
    {
        lock (gate)
        {
            foreach (var h in faded.Keys.Where(h => !Native.IsWindow(h)).ToList()) faded.Remove(h);
            return faded.Keys.ToList();
        }
    }

    public byte AlphaOf(IntPtr hwnd) { lock (gate) return faded.TryGetValue(hwnd, out var f) ? f.Alpha : (byte)255; }

    public void SetAlpha(IntPtr hwnd, int alpha)
    {
        alpha = Math.Clamp(alpha, MinAlpha, 255);
        if (!Native.IsWindow(hwnd)) { lock (gate) faded.Remove(hwnd); return; }
        lock (gate)
        {
            if (!faded.TryGetValue(hwnd, out var state))
            {
                if (alpha == 255) return;
                long ex = Native.GetWindowLongPtr(hwnd, Native.GWL_EXSTYLE).ToInt64();
                bool add = (ex & Native.WS_EX_LAYERED) == 0;
                if (add) Native.SetWindowLongPtr(hwnd, Native.GWL_EXSTYLE, new IntPtr(ex | Native.WS_EX_LAYERED));
                state = (255, add);
            }
            Native.SetLayeredWindowAttributes(hwnd, 0, (byte)alpha, Native.LWA_ALPHA);
            if (alpha == 255)
            {
                if (state.AddedLayered)
                {
                    long ex = Native.GetWindowLongPtr(hwnd, Native.GWL_EXSTYLE).ToInt64();
                    Native.SetWindowLongPtr(hwnd, Native.GWL_EXSTYLE, new IntPtr(ex & ~(long)Native.WS_EX_LAYERED));
                }
                faded.Remove(hwnd);
            }
            else faded[hwnd] = ((byte)alpha, state.AddedLayered);
        }
    }

    void StartMouseHook()
    {
        if (hookThread != null) return;
        var ready = new ManualResetEventSlim();
        hookThread = new Thread(() =>
        {
            hookThreadId = Native.GetCurrentThreadId();
            mouseProc = OnMouse;
            var hook = Native.SetWindowsHookEx(Native.WH_MOUSE_LL, mouseProc, Native.GetModuleHandle(null), 0);
            ready.Set();
            while (Native.GetMessage(out var m, IntPtr.Zero, 0, 0) > 0) { }
            if (hook != IntPtr.Zero) Native.UnhookWindowsHookEx(hook);
        }) { IsBackground = true, Name = "Knack fade wheel" };
        hookThread.Start();
        ready.Wait(2000);
    }

    void StopMouseHook()
    {
        if (hookThread == null) return;
        Native.PostThreadMessage(hookThreadId, Native.WM_QUIT, IntPtr.Zero, IntPtr.Zero);
        hookThread.Join(1000);
        hookThread = null;
    }

    IntPtr OnMouse(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0 && wParam.ToInt32() == Native.WM_MOUSEWHEEL && !Shortcuts.Suspended && Shortcuts.FadeModsHeld())
        {
            var info = Marshal.PtrToStructure<Native.MSLLHOOKSTRUCT>(lParam);
            var win = Native.GetAncestor(Native.WindowFromPoint(info.pt), Native.GA_ROOT);
            Native.GetWindowThreadProcessId(win, out uint pid);
            if (IsTarget(win) && pid != (uint)Environment.ProcessId)
            {
                int delta = (short)(info.mouseData >> 16);
                SetAlpha(win, AlphaOf(win) + Math.Sign(delta) * Step);
                System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
                {
                    Hud.ShowOpacity(win, AlphaOf(win));
                    Changed?.Invoke();
                });
                return new IntPtr(1); // swallow the scroll so the window underneath doesn't scroll too
            }
        }
        return Native.CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
    }

    public void Dispose()
    {
        SettingsStore.Changed -= Apply;
        StopMouseHook();
        ResetAll();
        Native.UnregisterHotKey(hotkeys.Handle, IdPin);
        hotkeys.Dispose();
        hud?.Close();
    }
}
