using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Microsoft.Win32;

namespace Knack.Tools;

/// <summary>
/// Startup cleaner: "startup" lists everything that starts with Windows (the Run keys and Startup folders, the same
/// list as Task Manager's Startup apps) with one Enter to turn each off or on. It flips the same switch Task Manager
/// does (the StartupApproved flag), so nothing is deleted and Task Manager shows the same state. Entries for all
/// users need admin rights: for those Knack opens Task Manager's Startup apps instead.
/// </summary>
internal static class StartupApps
{
    public static readonly Palette.Source Source = new(t => Palette.After(t, "startup"), _ => "Reading what starts with Windows…",
        (q, push, _) => push(Items(q)));

    /// <summary>Where an entry lives and where its on/off switch is kept.</summary>
    public sealed record Place(RegistryKey Hive, string? RunKey, string? Folder, string ApprovedKey, string Label);

    public sealed record Entry(string Name, string Command, Place Place, bool Enabled)
    {
        public bool ForAllUsers => Place.Hive == Registry.LocalMachine;
    }

    const string Approved = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\";

    static Place[] RealPlaces() => new[]
    {
        new Place(Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Run", null, Approved + "Run", "you"),
        new Place(Registry.LocalMachine, @"Software\Microsoft\Windows\CurrentVersion\Run", null, Approved + "Run", "all users"),
        new Place(Registry.LocalMachine, @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run", null, Approved + "Run32", "all users"),
        new Place(Registry.CurrentUser, null, Environment.GetFolderPath(Environment.SpecialFolder.Startup), Approved + "StartupFolder", "your Startup folder"),
        new Place(Registry.LocalMachine, null, Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup), Approved + "StartupFolder", "all users' Startup folder"),
    };

    /// <summary>Tests point this at a throwaway key.</summary>
    internal static Func<Place[]> Places = RealPlaces;

    public static List<Entry> Load()
    {
        var list = new List<Entry>();
        foreach (var place in Places())
        {
            try
            {
                using var approved = place.Hive.OpenSubKey(place.ApprovedKey);
                IEnumerable<(string Name, string Command)> found = Enumerable.Empty<(string, string)>();
                if (place.RunKey != null)
                {
                    using var run = place.Hive.OpenSubKey(place.RunKey);
                    if (run != null) found = run.GetValueNames().Where(n => n.Length > 0).Select(n => (n, run.GetValue(n)?.ToString() ?? "")).ToList();
                }
                else if (place.Folder is { Length: > 0 } dir && Directory.Exists(dir))
                    found = Directory.EnumerateFiles(dir).Where(f => !Path.GetFileName(f).Equals("desktop.ini", StringComparison.OrdinalIgnoreCase))
                        .Select(f => (Path.GetFileName(f), f)).ToList();
                foreach (var (name, cmd) in found)
                    list.Add(new Entry(name, cmd, place, IsOn(approved?.GetValue(name) as byte[])));
            }
            catch { }
        }
        return list;
    }

    /// <summary>No flag = on. The first byte is even when on (2, 6) and odd when off (3, 7).</summary>
    internal static bool IsOn(byte[]? flag) => flag is not { Length: > 0 } || flag[0] % 2 == 0;

    /// <summary>Turn an entry on or off the way Task Manager does. False if it needs admin rights.</summary>
    public static bool Set(Entry e, bool on)
    {
        try
        {
            using var key = e.Place.Hive.CreateSubKey(e.Place.ApprovedKey, true);
            var flag = new byte[12];
            flag[0] = (byte)(on ? 2 : 3);
            if (!on) BitConverter.GetBytes(DateTime.Now.ToFileTime()).CopyTo(flag, 4); // when it was turned off
            key.SetValue(e.Name, flag, RegistryValueKind.Binary);
            return true;
        }
        catch (Exception x) when (x is UnauthorizedAccessException or System.Security.SecurityException) { return false; }
    }

    static string Pretty(Entry e)
    {
        var n = e.Place.Folder != null ? Path.GetFileNameWithoutExtension(e.Name) : e.Name;
        if (n.StartsWith("electron.app.", StringComparison.OrdinalIgnoreCase)) n = n["electron.app.".Length..];
        if (n.StartsWith("MicrosoftEdgeAutoLaunch", StringComparison.OrdinalIgnoreCase)) n = "Microsoft Edge";
        return n;
    }

    static string Program(Entry e)
    {
        var c = e.Command.Trim();
        string exe = c.StartsWith('"') && c.IndexOf('"', 1) is int end and > 0 ? c[1..end] : c.Split(' ')[0];
        return Path.GetFileName(Environment.ExpandEnvironmentVariables(exe));
    }

    static bool IsKnack(Entry e) => e.Name.Equals("Knack", StringComparison.OrdinalIgnoreCase) && e.Place.RunKey != null;

    public static List<Palette.Item> Items(string filter)
    {
        var entries = SettingsStore.Demo ? DemoEntries() : Load();
        var words = filter.ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        entries = entries.Where(e => words.All(w => (Pretty(e) + " " + e.Command).ToLowerInvariant().Contains(w)))
            .OrderByDescending(e => e.Enabled).ThenBy(e => Pretty(e), StringComparer.OrdinalIgnoreCase).ToList();
        int on = entries.Count(e => e.Enabled);
        var rows = new List<Palette.Item>
        {
            Palette.Info($"{on} of {entries.Count} start with Windows", "Enter turns one off or back on · nothing is deleted · Ctrl+Enter shows the program"),
        };
        foreach (var e in entries)
        {
            var entry = e;
            string name = Pretty(e), prog = Program(e);
            string state = e.Enabled ? "On" : "Off";
            string where = e.ForAllUsers ? " · for all users (needs admin)" : "";
            if (IsKnack(e))
            {
                rows.Add(new Palette.Item(name, $"{state} · this is Knack · change it in Knack's settings", "",
                    () => (System.Windows.Application.Current as App)?.OpenPage("settings"), Id: Palette.NoPin));
                continue;
            }
            rows.Add(new Palette.Item(name, $"{state} · {prog}{where}", "", () => Toggle(entry), Id: Palette.NoPin, Stay: true,
                Alt: () => ShowProgram(entry)));
        }
        rows.Add(new Palette.Item("Open Task Manager's Startup apps", "Shows how much each one slows startup", "", OpenTaskManager, Id: Palette.NoPin));
        return rows;
    }

    static void Toggle(Entry e)
    {
        if (SettingsStore.Demo) return;
        if (!Set(e, !e.Enabled))
        {
            Palette.Tell($"{Pretty(e)} needs admin rights", "It starts for every user · Task Manager can change it (Startup apps)");
            OpenTaskManager();
        }
    }

    static void ShowProgram(Entry e)
    {
        var c = e.Command.Trim();
        string exe = Environment.ExpandEnvironmentVariables(c.StartsWith('"') && c.IndexOf('"', 1) is int end and > 0 ? c[1..end] : c.Split(' ')[0]);
        if (e.Place.Folder != null) exe = e.Command;
        FileSearch.ShowInFolder(exe);
    }

    static void OpenTaskManager()
    {
        try { Process.Start(new ProcessStartInfo("taskmgr.exe", "/0 /startup") { UseShellExecute = true }); } catch { }
    }

    static List<Entry> DemoEntries()
    {
        var you = new Place(Registry.CurrentUser, "demo", null, "demo", "you");
        var all = new Place(Registry.LocalMachine, "demo", null, "demo", "all users");
        return new()
        {
            new("Steam", "\"C:\\Program Files (x86)\\Steam\\steam.exe\" -silent", you, true),
            new("Discord", "C:\\Users\\you\\AppData\\Local\\Discord\\Update.exe --processStart Discord.exe", you, true),
            new("Spotify", "C:\\Users\\you\\AppData\\Roaming\\Spotify\\Spotify.exe /minimized", you, false),
            new("SecurityHealth", "%windir%\\system32\\SecurityHealthSystray.exe", all, true),
            new("Knack", "\"C:\\Users\\you\\AppData\\Local\\Knack\\Knack.exe\" --tray", you, true),
        };
    }
}
