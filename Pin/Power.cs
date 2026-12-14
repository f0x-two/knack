using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Knack.Tools;

/// <summary>
/// Power commands in the palette: lock, sleep, screens off, sign out, restart, shut down, empty the Recycle Bin.
/// The ones that end the session or delete things need Enter twice (the row asks first).
/// </summary>
internal static class Power
{
    public static IEnumerable<Palette.Item> Items()
    {
        yield return new("Lock the PC", "Back to the sign-in screen; everything keeps running", "", () => LockWorkStation(),
            "lock screen away secure win l power", Id: "power:lock");
        yield return new("Sleep", "Low power; wakes where you left off", "", Sleep,
            "sleep suspend standby power night", Id: "power:sleep");
        yield return new("Turn the screens off", "Move the mouse or press a key to wake them", "", ScreensOff,
            "screen monitor display off blank dark power", Id: "power:screens");
        yield return new("Sign out", "Closes all your apps", "", () => Shutdown("/l"),
            "sign out log off logoff logout power", Id: "power:signout", Confirm: "Press Enter again to sign out (unsaved work is lost)");
        yield return new("Restart", "Restarts the PC now", "", () => Shutdown("/r /t 0"),
            "restart reboot power", Id: "power:restart", Confirm: "Press Enter again to restart now");
        yield return new("Shut down", "Turns the PC off now", "", () => Shutdown("/s /t 0"),
            "shut down shutdown power off turn off", Id: "power:shutdown", Confirm: "Press Enter again to shut down now");
        yield return new("Empty the Recycle Bin", "Deletes everything in it for good", "", EmptyBin,
            "recycle bin trash empty delete clean", Id: "power:bin", Confirm: "Press Enter again to empty the Recycle Bin");
    }

    static void Shutdown(string args)
    {
        try { Process.Start(new ProcessStartInfo("shutdown.exe", args) { UseShellExecute = false, CreateNoWindow = true }); } catch { }
    }

    static void Sleep() => SetSuspendState(false, false, false);

    static void ScreensOff()
    {
        // Give the key-up from Enter a moment, or it wakes the screens straight back up.
        var t = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        t.Tick += (_, _) => { t.Stop(); PostMessage(new IntPtr(0xFFFF), 0x0112 /* WM_SYSCOMMAND */, new IntPtr(0xF170 /* SC_MONITORPOWER */), new IntPtr(2)); };
        t.Start();
    }

    internal static void EmptyBin() => SHEmptyRecycleBin(IntPtr.Zero, null, 0x1 | 0x2 /* no confirmation, no progress */);

    [DllImport("user32.dll")] static extern bool LockWorkStation();
    [DllImport("powrprof.dll")] static extern bool SetSuspendState(bool hibernate, bool force, bool disableWake);
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr hwnd, int msg, IntPtr w, IntPtr l);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern int SHEmptyRecycleBin(IntPtr hwnd, string? root, uint flags);
}
