using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;

namespace Knack.Tools;

/// <summary>
/// Palette search over open windows ("disc" → switch to Discord) and installed apps ("note" → open Notepad).
/// Windows are listed fresh each time the palette opens; apps come from the Windows apps folder (Start menu apps
/// and Store apps alike), read on a background thread and refreshed every few minutes.
/// </summary>
public static class WindowSearch
{
    public sealed record Win(IntPtr Hwnd, string App, string Title);
    public sealed record InstalledApp(string Name, string Id);

    static readonly HashSet<string> ShellClasses = new() { "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "Windows.UI.Core.CoreWindow" };
    static readonly Dictionary<string, string> NameCache = new(StringComparer.OrdinalIgnoreCase);
    // Helper processes that own the windows of a better-known app.
    static readonly Dictionary<string, string> KnownNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["steamwebhelper"] = "Steam", ["WindowsTerminal"] = "Terminal", ["OpenConsole"] = "Terminal",
        ["mspaint"] = "Paint", ["notepad"] = "Notepad", ["opera"] = "Opera", ["msedge"] = "Edge",
    };

    /// <summary>What the palette shows for a window: the title, with the app in front unless the title names it.</summary>
    public static string Label(Win w)
    {
        var t = w.Title.Length > 70 ? w.Title[..70] + "…" : w.Title;
        return w.App.Length == 0 || w.Title.Contains(w.App, StringComparison.OrdinalIgnoreCase) ? t : $"{w.App}: {t}";
    }

    /// <summary>Windows you could Alt+Tab to, top of the stack first. Looser than App homes: frameless apps
    /// (Discord, Spotify), File Explorer and Store apps count too.</summary>
    public static List<Win> OpenWindows()
    {
        var list = new List<Win>();
        uint me = (uint)Environment.ProcessId;
        Native.EnumWindows((h, _) =>
        {
            if (!Native.IsWindowVisible(h) || Native.GetWindow(h, Native.GW_OWNER) != IntPtr.Zero) return true;
            long ex = Native.GetWindowLongPtr(h, Native.GWL_EXSTYLE).ToInt64();
            if ((ex & Native.WS_EX_TOOLWINDOW) != 0) return true;
            if (Native.DwmGetWindowAttributeInt(h, Native.DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0) return true;
            if (ShellClasses.Contains(Native.ClassOf(h))) return true;
            var title = Native.TitleOf(h);
            if (title.Length == 0) return true;
            Native.GetWindowThreadProcessId(h, out uint pid);
            if (pid == me) return true;
            list.Add(new Win(h, AppName(h, title), title));
            return true;
        }, IntPtr.Zero);
        return list;
    }

    static string AppName(IntPtr hwnd, string title)
    {
        var path = Native.ExePathOf(hwnd);
        var exe = path != null ? Path.GetFileNameWithoutExtension(path) : "";
        if (exe.Equals("ApplicationFrameHost", StringComparison.OrdinalIgnoreCase)) return title; // Store app: its title is its name
        if (exe.Equals("explorer", StringComparison.OrdinalIgnoreCase)) return "File Explorer";
        if (exe.Length == 0) return "";
        if (KnownNames.TryGetValue(exe, out var known)) return known;
        if (!NameCache.TryGetValue(exe, out var name))
        {
            try { name = FileVersionInfo.GetVersionInfo(path!).FileDescription; } catch { name = null; }
            if (name != null && name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) name = null; // Store apps: "Notepad.exe"
            // Descriptions can be long ("Google Chrome", fine; "Microsoft Edge WebView2 …", not): keep them short.
            if (string.IsNullOrWhiteSpace(name) || name.Length > 30) name = char.ToUpper(exe[0]) + exe[1..];
            NameCache[exe] = name!.Trim();
        }
        return NameCache[exe];
    }

    /// <summary>Bring a window to the front, restoring it if it was minimized. Call while Knack has focus.</summary>
    public static void SwitchTo(IntPtr hwnd)
    {
        if (!Native.IsWindow(hwnd)) return;
        if (Native.IsIconic(hwnd)) Native.ShowWindow(hwnd, Native.SW_RESTORE);
        SetForegroundWindow(hwnd);
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hwnd);

    // ---------------- installed apps ----------------

    static List<InstalledApp> apps = new();
    static DateTime appsRead = DateTime.MinValue;
    static int reading;

    public static IReadOnlyList<InstalledApp> Apps => apps;

    /// <summary>Re-read the apps list in the background if it's more than a few minutes old.</summary>
    public static void RefreshAppsIfStale()
    {
        if (DateTime.Now - appsRead < TimeSpan.FromMinutes(5) || Interlocked.Exchange(ref reading, 1) == 1) return;
        var t = new Thread(() =>
        {
            try { apps = ReadApps(); appsRead = DateTime.Now; }
            catch { }
            finally { reading = 0; }
        }) { IsBackground = true, Name = "Knack app list" };
        t.SetApartmentState(ApartmentState.STA); // the Shell's COM objects want STA
        t.Start();
    }

    // Start menu clutter that isn't an app you'd want to open.
    static readonly string[] Junk = { "uninstall", "readme", "read me", "release notes", "documentation", "help", "website", "license", "manual" };

    /// <summary>Everything in shell:AppsFolder (what the Start menu's All apps shows). Must run on an STA thread.</summary>
    static List<InstalledApp> ReadApps()
    {
        var list = new List<InstalledApp>();
        var type = Type.GetTypeFromProgID("Shell.Application");
        if (type == null) return list;
        dynamic shell = Activator.CreateInstance(type)!;
        try
        {
            dynamic folder = shell.NameSpace("shell:AppsFolder");
            if (folder == null) return list;
            foreach (dynamic item in folder.Items())
            {
                string name = item.Name ?? "", id = item.Path ?? "";
                if (name.Length == 0 || id.Length == 0) continue;
                if (id.StartsWith("http", StringComparison.OrdinalIgnoreCase)) continue;
                var lower = name.ToLowerInvariant();
                if (Junk.Any(j => lower.Contains(j))) continue;
                list.Add(new InstalledApp(name, id));
            }
        }
        finally { System.Runtime.InteropServices.Marshal.FinalReleaseComObject(shell); }
        return list.GroupBy(a => a.Name, StringComparer.OrdinalIgnoreCase).Select(g => g.First())
                   .OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Open an app the way the Start menu does.</summary>
    public static void Launch(InstalledApp app)
    {
        try { Process.Start(new ProcessStartInfo("explorer.exe", $"shell:AppsFolder\\{app.Id}") { UseShellExecute = true }); }
        catch { }
    }

    /// <summary>Tests only: read the apps list right here (on an STA thread) and wait for it.</summary>
    internal static List<InstalledApp> ReadAppsNow()
    {
        List<InstalledApp> result = new();
        var t = new Thread(() => { try { result = ReadApps(); } catch (Exception e) { result = new() { new("ERROR " + e.Message, "") }; } });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();
        return result;
    }
}
