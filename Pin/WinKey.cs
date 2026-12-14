using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;

namespace Knack.Tools;

/// <summary>
/// Optional: tapping the Windows key on its own opens Knack's palette instead of Start. Win + any other key (Win+E,
/// Win+L, Win+Shift+S…) works as usual, and Ctrl+Esc still opens Start. On a lone tap Knack holds back the key-up and
/// sends an unused key first (the trick AutoHotkey uses), so Windows sees a "combination" and keeps Start shut.
/// The keyboard hook runs on its own thread so typing never waits on Knack's window.
/// </summary>
internal sealed class WinKey : IDisposable
{
    Thread? thread;
    uint threadId;
    Native.LowLevelMouseProc? proc; // same signature as a keyboard hook proc; kept alive here
    readonly WinTap logic = new();

    public bool HookProblem { get; private set; }

    public WinKey()
    {
        SettingsStore.Changed += Apply;
        Apply();
    }

    void Apply()
    {
        if (SettingsStore.Current.WinKeyOpensPalette) Start(); else Stop();
    }

    void Start()
    {
        if (thread != null) return;
        var ready = new ManualResetEventSlim();
        thread = new Thread(() =>
        {
            threadId = Native.GetCurrentThreadId();
            proc = OnKey;
            var hook = Native.SetWindowsHookEx(WH_KEYBOARD_LL, proc, Native.GetModuleHandle(null), 0);
            HookProblem = hook == IntPtr.Zero;
            ready.Set();
            while (Native.GetMessage(out _, IntPtr.Zero, 0, 0) > 0) { }
            if (hook != IntPtr.Zero) Native.UnhookWindowsHookEx(hook);
        }) { IsBackground = true, Name = "Knack Windows key" };
        thread.Start();
        ready.Wait(2000);
    }

    void Stop()
    {
        if (thread == null) return;
        Native.PostThreadMessage(threadId, Native.WM_QUIT, IntPtr.Zero, IntPtr.Zero);
        thread.Join(1000);
        thread = null;
    }

    const int WH_KEYBOARD_LL = 13;
    const int WM_KEYDOWN = 0x100, WM_KEYUP = 0x101, WM_SYSKEYDOWN = 0x104, WM_SYSKEYUP = 0x105;
    const uint LLKHF_INJECTED = 0x10;

    [StructLayout(LayoutKind.Sequential)]
    struct KBDLLHOOKSTRUCT { public uint vkCode, scanCode, flags, time; public IntPtr extra; }

    IntPtr OnKey(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0)
        {
            var k = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);
            int msg = wParam.ToInt32();
            bool down = msg is WM_KEYDOWN or WM_SYSKEYDOWN, up = msg is WM_KEYUP or WM_SYSKEYUP;
            if (down || up)
            {
                bool otherMods = Native.KeyDown(Native.VK_CONTROL) || Native.KeyDown(Native.VK_MENU) || Native.KeyDown(Native.VK_SHIFT);
                bool tap = logic.Feed(k.vkCode, down, (k.flags & LLKHF_INJECTED) != 0, otherMods, Shortcuts.Suspended);
                if (tap)
                {
                    // Hold back this key-up; send the mask key, then the key-up, so Start doesn't open.
                    SendKeys((ushort)WinTap.MaskKey, false, (ushort)WinTap.MaskKey, true, (ushort)k.vkCode, true);
                    Application.Current?.Dispatcher.BeginInvoke(() => App.Palette?.Open());
                    return new IntPtr(1);
                }
            }
        }
        return Native.CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
    }

    /// <summary>Opens Start the other way (Ctrl+Esc), for the palette's "Open the Start menu" row.</summary>
    public static void OpenStart() => SendKeys(0x11, false, 0x1B, false, 0x1B, true, 0x11, true);

    public static void TapMaskKey() => SendKeys((ushort)WinTap.MaskKey, false, (ushort)WinTap.MaskKey, true);

    static void SendKeys(params object[] seq)
    {
        var inputs = new INPUT[seq.Length / 2];
        for (int i = 0; i < inputs.Length; i++)
            inputs[i] = new INPUT { type = 1, u = new InputUnion { ki = new KEYBDINPUT { wVk = (ushort)seq[i * 2], dwFlags = (bool)seq[i * 2 + 1] ? 2u : 0u } } };
        SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
    }

    [StructLayout(LayoutKind.Sequential)] struct INPUT { public uint type; public InputUnion u; }
    [StructLayout(LayoutKind.Explicit)] struct InputUnion { [FieldOffset(0)] public MOUSEINPUT mi; [FieldOffset(0)] public KEYBDINPUT ki; }
    [StructLayout(LayoutKind.Sequential)] struct MOUSEINPUT { public int dx, dy; public uint mouseData, dwFlags, time; public IntPtr extra; }
    [StructLayout(LayoutKind.Sequential)] struct KEYBDINPUT { public ushort wVk, wScan; public uint dwFlags, time; public IntPtr extra; }
    [DllImport("user32.dll")] static extern uint SendInput(uint n, INPUT[] inputs, int size);

    public void Dispose()
    {
        SettingsStore.Changed -= Apply;
        Stop();
    }
}

/// <summary>Decides when a Windows key press was a lone tap (no other key, no Ctrl/Alt/Shift held).</summary>
internal sealed class WinTap
{
    public const uint LWin = 0x5B, RWin = 0x5C;
    /// <summary>An unassigned virtual key: tells Windows "a combination happened" without doing anything.</summary>
    public const uint MaskKey = 0xE8;

    bool winDown, combo;

    /// <summary>Feed one key event; true means "this is the key-up of a lone Windows key tap: open the palette".</summary>
    public bool Feed(uint vk, bool down, bool injected, bool otherModsHeld, bool suspended)
    {
        if (injected) return false; // our own keys, and remote-desktop tools, pass straight through
        bool isWin = vk is LWin or RWin;
        if (down)
        {
            if (isWin)
            {
                if (!winDown) { winDown = true; combo = otherModsHeld; }
            }
            else if (winDown) combo = true;
            return false;
        }
        if (!isWin) return false;
        bool tap = winDown && !combo && !otherModsHeld && !suspended;
        winDown = false;
        combo = false;
        return tap;
    }
}
