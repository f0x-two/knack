using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32;

namespace Knack;

/// <summary>
/// Knack ships as one exe. The first time it runs from anywhere else (say Downloads) it installs itself for the
/// current user, no admin: copies itself to %LOCALAPPDATA%\Knack, adds a Start menu shortcut, an entry in
/// Settings → Apps (so it can be uninstalled the usual way), and starts with Windows. `--portable` skips this.
/// </summary>
public static class Installer
{
    public const string Name = "Knack";
    public const string QuitEventName = "Knack.Quit.v1";
    const string UninstallRoot = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\";
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    public static string DefaultDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), Name);
    static string ShortcutPath(string name) =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), name + ".lnk");

    public static bool IsInstalledCopy(string? exe) =>
        exe != null && string.Equals(Path.GetDirectoryName(Path.GetFullPath(exe))?.TrimEnd('\\'), DefaultDir.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

    static Version VersionOf(string exe)
    {
        try { var v = FileVersionInfo.GetVersionInfo(exe); return new Version(v.FileMajorPart, v.FileMinorPart, v.FileBuildPart); }
        catch { return new Version(0, 0, 0); }
    }

    /// <summary>
    /// Copy this exe into <paramref name="dir"/> (unless a same-or-newer copy is there) and register it.
    /// Returns the installed exe path and whether this was a fresh install.
    /// </summary>
    public static (string Exe, bool Fresh) Install(string dir, string name = Name)
    {
        var me = Environment.ProcessPath ?? throw new InvalidOperationException("No exe path");
        Directory.CreateDirectory(dir);
        var target = Path.Combine(dir, "Knack.exe");
        bool fresh = !File.Exists(target);
        if (fresh || VersionOf(me) > VersionOf(target)) File.Copy(me, target, overwrite: true);
        Register(target, name, startWithWindows: fresh ? true : null);
        return (target, fresh);
    }

    /// <summary>
    /// Start menu shortcut, Apps entry (kept up to date with the version), and optionally the start-with-Windows
    /// entry (null leaves the user's choice alone). Cheap; the installed copy calls it on every start.
    /// </summary>
    public static void Register(string exe, string name = Name, bool? startWithWindows = null)
    {
        try { if (!File.Exists(ShortcutPath(name))) CreateShortcut(ShortcutPath(name), exe, "Window zones, scenes, spotlight and more"); } catch { }
        if (name == Name) Tools.PhoneSend.RegisterSendTo(exe); // right-click → Send to → Phone (Knack)
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(UninstallRoot + name);
            var v = VersionOf(exe);
            key.SetValue("DisplayName", name);
            key.SetValue("DisplayVersion", v.ToString(3));
            key.SetValue("Publisher", "Knack");
            key.SetValue("DisplayIcon", exe);
            key.SetValue("InstallLocation", Path.GetDirectoryName(exe)!);
            key.SetValue("UninstallString", $"\"{exe}\" --uninstall");
            key.SetValue("QuietUninstallString", $"\"{exe}\" --uninstall --quiet");
            key.SetValue("URLInfoAbout", "https://github.com/f0x-two/knack");
            key.SetValue("NoModify", 1, RegistryValueKind.DWord);
            key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
            key.SetValue("EstimatedSize", (int)(new FileInfo(exe).Length / 1024), RegistryValueKind.DWord);
            if (key.GetValue("InstallDate") == null) key.SetValue("InstallDate", DateTime.Now.ToString("yyyyMMdd"));
        }
        catch { }
        if (startWithWindows is bool on)
        {
            try
            {
                using var run = Registry.CurrentUser.CreateSubKey(RunKey);
                if (on) run.SetValue(name, $"\"{exe}\" --tray"); else run.DeleteValue(name, false);
            }
            catch { }
        }
    }

    /// <summary>
    /// Remove Knack: close the running copy (it puts pinned and faded windows back), then the shortcut, Apps entry,
    /// start-with-Windows entry, optionally settings, and the install folder (deleted just after this exits).
    /// </summary>
    public static void Uninstall(string dir, string name = Name, bool deleteSettings = false, bool closeRunning = true)
    {
        if (closeRunning)
        {
            try
            {
                using var quit = EventWaitHandle.OpenExisting(QuitEventName);
                quit.Set();
                foreach (var p in Process.GetProcessesByName("Knack"))
                    if (p.Id != Environment.ProcessId) p.WaitForExit(5000);
            }
            catch { /* not running */ }
        }
        try { File.Delete(ShortcutPath(name)); } catch { }
        if (name == Name) Tools.PhoneSend.RemoveSendTo();
        try { Registry.CurrentUser.DeleteSubKeyTree(UninstallRoot + name, false); } catch { }
        try { using var run = Registry.CurrentUser.OpenSubKey(RunKey, true); run?.DeleteValue(name, false); } catch { }
        if (deleteSettings) try { Directory.Delete(SettingsStore.Folder, true); } catch { }

        // The exe can't delete its own folder while running: a hidden cmd waits a moment, then removes it.
        if (Directory.Exists(dir))
        {
            var safe = dir.Replace("\"", "");
            Process.Start(new ProcessStartInfo("cmd.exe", $"/c ping -n 3 127.0.0.1 >nul & rmdir /s /q \"{safe}\"")
            {
                CreateNoWindow = true, UseShellExecute = false, WindowStyle = ProcessWindowStyle.Hidden,
            });
        }
    }

    // ---- Start menu shortcut via IShellLink ----

    internal static void CreateShortcut(string lnk, string target, string description, string args = "")
    {
        var link = (IShellLinkW)new ShellLink();
        link.SetPath(target);
        if (args.Length > 0) link.SetArguments(args);
        link.SetWorkingDirectory(Path.GetDirectoryName(target)!);
        link.SetDescription(description);
        link.SetIconLocation(target, 0);
        Directory.CreateDirectory(Path.GetDirectoryName(lnk)!);
        ((IPersistFile)link).Save(lnk, true);
        Marshal.ReleaseComObject(link);
    }

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")] class ShellLink { }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("000214F9-0000-0000-C000-000000000046")]
    interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder f, int cch, IntPtr fd, int flags);
        void GetIDList(out IntPtr ppidl);
        void SetIDList(IntPtr pidl);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder name, int cch);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string name);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder dir, int cch);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string dir);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder args, int cch);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string args);
        void GetHotkey(out short hotkey);
        void SetHotkey(short hotkey);
        void GetShowCmd(out int cmd);
        void SetShowCmd(int cmd);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder path, int cch, out int icon);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string path, int icon);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string path, int reserved);
        void Resolve(IntPtr hwnd, int flags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string file);
    }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("0000010b-0000-0000-C000-000000000046")]
    interface IPersistFile
    {
        void GetClassID(out Guid cls);
        [PreserveSig] int IsDirty();
        void Load([MarshalAs(UnmanagedType.LPWStr)] string file, int mode);
        void Save([MarshalAs(UnmanagedType.LPWStr)] string file, [MarshalAs(UnmanagedType.Bool)] bool remember);
        void SaveCompleted([MarshalAs(UnmanagedType.LPWStr)] string file);
        void GetCurFile([MarshalAs(UnmanagedType.LPWStr)] out string file);
    }
}
