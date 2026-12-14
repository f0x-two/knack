using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace Knack.Tools;

/// <summary>
/// Boost: "boost" shows, live, what's using the PC: total CPU and memory, then the apps using the most (all of an
/// app's processes added up). Enter closes an app the normal way (it can still ask to save); Ctrl+Enter force quits
/// it. Also: switch the power plan to High performance and back, jump to the startup cleaner, and restart Windows
/// Explorer when the taskbar or Start gets stuck. Windows' own processes are never offered for closing.
/// </summary>
internal static class Boost
{
    public static readonly Palette.Source Source = new(t => Palette.After(t, "boost") is "" ? "" : null, _ => "Looking at what's running…",
        Fill, Live: true);

    const int Shown = 8;

    /// <summary>Never closed from here: Windows itself (closing these logs you out or crashes the PC) and Knack.</summary>
    static readonly HashSet<string> Protected = new(StringComparer.OrdinalIgnoreCase)
    {
        "System", "Idle", "Registry", "smss", "csrss", "wininit", "winlogon", "services", "lsass", "lsaiso", "svchost", "dwm",
        "fontdrvhost", "Memory Compression", "explorer", "sihost", "ctfmon", "audiodg", "spoolsv", "MsMpEng", "NisSrv",
        "SecurityHealthService", "SearchIndexer", "SearchHost", "StartMenuExperienceHost", "ShellExperienceHost", "RuntimeBroker",
        "TextInputHost", "conhost", "dllhost", "taskhostw", "WmiPrvSE", "WUDFHost", "LsaIso", "Secure System", "Knack",
    };

    sealed record Proc(int Pid, string Name, TimeSpan Cpu, long Ram);
    sealed record Snapshot(long Tick, long Idle, long Busy, Dictionary<int, Proc> Procs);
    public sealed record Group(string Name, string Label, double CpuPct, long Ram, int Count, int[] Pids);

    // ---- sampling ----

    static Snapshot Take()
    {
        GetSystemTimes(out var idle, out var kernel, out var user);
        var procs = new Dictionary<int, Proc>();
        foreach (var p in Process.GetProcesses())
        {
            try
            {
                TimeSpan cpu = TimeSpan.Zero;
                try { cpu = p.TotalProcessorTime; } catch { }
                procs[p.Id] = new Proc(p.Id, p.ProcessName, cpu, p.WorkingSet64);
            }
            catch { }
            finally { p.Dispose(); }
        }
        return new Snapshot(Environment.TickCount64, idle, kernel + user, procs);
    }

    static List<Group> Groups(Snapshot now, Snapshot? before)
    {
        double wall = before == null ? 0 : (now.Tick - before.Tick) / 1000.0 * Environment.ProcessorCount;
        return now.Procs.Values.GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase).Select(g =>
        {
            double cpu = 0;
            if (before != null && wall > 0)
                foreach (var p in g)
                    if (before.Procs.TryGetValue(p.Pid, out var b) && b.Name == p.Name)
                        cpu += Math.Max(0, (p.Cpu - b.Cpu).TotalSeconds);
            return new Group(g.Key, Label(g.Key, g.First().Pid), wall > 0 ? 100 * cpu / wall : 0, g.Sum(p => p.Ram), g.Count(), g.Select(p => p.Pid).ToArray());
        }).ToList();
    }

    static double TotalCpu(Snapshot now, Snapshot? before)
    {
        if (before == null) return -1;
        long busy = now.Busy - before.Busy, idle = now.Idle - before.Idle; // kernel time includes idle time
        return busy > 0 ? Math.Clamp(100.0 * (busy - idle) / busy, 0, 100) : 0;
    }

    static readonly Dictionary<string, string> labels = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>"Discord" rather than "Discord", "Google Chrome" rather than "chrome": the program's own description.</summary>
    static string Label(string name, int pid)
    {
        lock (labels)
        {
            if (labels.TryGetValue(name, out var l)) return l;
            string label = name;
            try
            {
                var h = OpenProcess(0x1000 /* PROCESS_QUERY_LIMITED_INFORMATION */, false, pid);
                if (h != IntPtr.Zero)
                {
                    var sb = new StringBuilder(1024);
                    int size = sb.Capacity;
                    if (QueryFullProcessImageName(h, 0, sb, ref size))
                    {
                        var d = FileVersionInfo.GetVersionInfo(sb.ToString()).FileDescription?.Trim();
                        if (!string.IsNullOrEmpty(d) && d.Length <= 40) label = d;
                    }
                    CloseHandle(h);
                }
            }
            catch { }
            return labels[name] = label;
        }
    }

    // ---- rows ----

    static void Fill(string q, Action<List<Palette.Item>> push, CancellationToken cancel)
    {
        if (SettingsStore.Demo) { push(DemoRows()); return; }
        var power = PowerRow();
        var startup = StartupRow();
        var before = Take();
        string[]? order = null;
        push(Rows(before, null, power, startup, ref order));
        while (!cancel.WaitHandle.WaitOne(1500))
        {
            var now = Take();
            push(Rows(now, before, power, startup, ref order));
            before = now;
        }
    }

    /// <param name="order">Which apps are listed, fixed after the first CPU reading so rows don't jump about under
    /// the selection while the numbers update.</param>
    static List<Palette.Item> Rows(Snapshot now, Snapshot? before, Palette.Item power, Palette.Item? startup, ref string[]? order)
    {
        var groups = Groups(now, before).Where(g => !Protected.Contains(g.Name)).ToList();
        if (order == null)
        {
            var ranked = groups.OrderByDescending(g => g.CpuPct + g.Ram / (double)(1L << 30) * 4).Take(Shown).Select(g => g.Name).ToArray();
            if (before != null) order = ranked;
            groups = ranked.Select(n => groups.First(g => g.Name == n)).ToList();
        }
        else groups = order.Select(n => groups.FirstOrDefault(g => g.Name == n)).OfType<Group>().ToList();

        var mem = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        GlobalMemoryStatusEx(ref mem);
        long used = (long)(mem.ullTotalPhys - mem.ullAvailPhys);
        double cpu = TotalCpu(now, before);
        var rows = new List<Palette.Item>
        {
            Palette.Info($"CPU {(cpu < 0 ? "…" : $"{cpu:0}%")} · memory {mem.dwMemoryLoad}% ({SpaceFinder.Size(used)} of {SpaceFinder.Size((long)mem.ullTotalPhys)})",
                $"{now.Procs.Count} processes · the apps using the most are below · Enter closes one, Ctrl+Enter force quits"),
        };
        rows.AddRange(groups.Select(AppRow));
        rows.Add(power);
        if (startup != null) rows.Add(startup);
        rows.Add(new Palette.Item("Restart Windows Explorer", "Fixes a stuck taskbar, Start menu or File Explorer · your apps stay open", "", RestartExplorer,
            "explorer taskbar frozen stuck", Id: Palette.NoPin, Confirm: "Press Enter again to restart Explorer (the taskbar blinks)"));
        return rows;
    }

    static Palette.Item AppRow(Group g)
    {
        bool windows = HasWindows(g.Pids);
        string cpu = g.CpuPct >= 0.5 ? $"{g.CpuPct:0}% CPU" : "idle";
        string count = g.Count > 1 ? $" · {g.Count} processes" : "";
        string how = windows ? "" : " · no windows (background) · Ctrl+Enter force quits";
        return new Palette.Item(g.Label, $"{cpu} · {SpaceFinder.Size(g.Ram)} memory{count}{how}", "",
            () => { if (windows) CloseNicely(g.Pids); else Palette.Tell($"{g.Label} has no windows to close", "Ctrl+Enter force quits it"); },
            Id: Palette.NoPin, Stay: true, Alt: () => Kill(g));
    }

    // ---- closing ----

    static bool HasWindows(int[] pids) => Windows(pids).Count > 0;

    static List<IntPtr> Windows(int[] pids)
    {
        var set = new HashSet<int>(pids);
        var list = new List<IntPtr>();
        Native.EnumWindows((h, _) =>
        {
            if (Native.IsWindowVisible(h) && Native.GetWindow(h, Native.GW_OWNER) == IntPtr.Zero)
            {
                Native.GetWindowThreadProcessId(h, out uint pid);
                if (set.Contains((int)pid)) list.Add(h);
            }
            return true;
        }, IntPtr.Zero);
        return list;
    }

    /// <summary>Like clicking each window's X: the app can still ask to save.</summary>
    static void CloseNicely(int[] pids)
    {
        foreach (var h in Windows(pids)) Native.PostMessage(h, Native.WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
        Thread.Sleep(600); // a moment to close before the list refreshes
    }

    static void Kill(Group g)
    {
        if (Protected.Contains(g.Name)) return;
        int killed = 0;
        foreach (var pid in g.Pids)
        {
            try { using var p = Process.GetProcessById(pid); if (p.ProcessName.Equals(g.Name, StringComparison.OrdinalIgnoreCase)) { p.Kill(); killed++; } } catch { }
        }
        if (killed == 0) Palette.Tell($"Knack couldn't force quit {g.Label}", "Windows didn't allow it (it may need admin rights)");
        Thread.Sleep(400);
    }

    static void RestartExplorer()
    {
        foreach (var p in Process.GetProcessesByName("explorer")) { try { p.Kill(); } catch { } p.Dispose(); }
        new Thread(() =>
        {
            Thread.Sleep(2000);
            if (Process.GetProcessesByName("explorer").Length == 0) // Windows usually restarts it by itself
                try { Process.Start(new ProcessStartInfo("explorer.exe") { UseShellExecute = true }); } catch { }
        }) { IsBackground = true }.Start();
    }

    // ---- startup ----

    static Palette.Item? StartupRow()
    {
        try
        {
            int on = StartupApps.Load().Count(e => e.Enabled);
            return new Palette.Item("Speed up startup", $"{on} apps start with Windows · turn off the ones you don't need", "", () => { },
                Fill: "startup ", Id: Palette.NoPin);
        }
        catch { return null; }
    }

    // ---- power plan ----

    static readonly Guid Balanced = new("381b4222-f694-41f0-9685-ff5bb260df2e");
    static readonly Guid High = new("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c");
    static readonly Guid Ultimate = new("e9a42b02-d5df-448d-aa00-03f14749eb61");

    internal static List<(Guid Id, string Name, bool Active)> ParsePlans(string output)
    {
        var list = new List<(Guid, string, bool)>();
        foreach (var line in output.Split('\n'))
        {
            var m = System.Text.RegularExpressions.Regex.Match(line, @"([0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12})\s+\((.+?)\)(\s*\*)?");
            if (m.Success) list.Add((Guid.Parse(m.Groups[1].Value), m.Groups[2].Value.Trim(), m.Groups[3].Success));
        }
        return list;
    }

    static string PowerCfg(string args)
    {
        var psi = new ProcessStartInfo("powercfg.exe", args) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
        using var p = Process.Start(psi)!;
        var s = p.StandardOutput.ReadToEnd();
        p.WaitForExit(5000);
        return s;
    }

    static Palette.Item PowerRow()
    {
        List<(Guid Id, string Name, bool Active)> plans;
        try { plans = ParsePlans(PowerCfg("/list")); } catch { plans = new(); }
        var active = plans.FirstOrDefault(p => p.Active);
        if (active.Id == Guid.Empty) return Palette.Info("Power plan: couldn't read it");
        bool fast = active.Id == High || active.Id == Ultimate;
        var prev = SettingsStore.Current.BoostPreviousPlan;
        if (fast && prev is { } back && plans.FirstOrDefault(p => p.Id == back) is { Id: var id, Name: var name } && id != Guid.Empty)
            return new Palette.Item("Turn Boost off", $"Power plan: {active.Name} now · Enter goes back to {name}", "", () =>
            {
                PowerCfg($"/setactive {id}");
                SettingsStore.Current.BoostPreviousPlan = null;
                SettingsStore.Save();
            }, "power plan performance", Id: Palette.NoPin, Stay: true);
        if (fast) return Palette.Info($"Power plan: {active.Name}", "Already the fastest plan");
        return new Palette.Item("Turn Boost on", $"Power plan: {active.Name} now · Enter switches to High performance (uses more power) · Enter again later goes back",
            "", () =>
            {
                var target = plans.FirstOrDefault(p => p.Id == Ultimate).Id;
                if (target == Guid.Empty) target = plans.FirstOrDefault(p => p.Id == High).Id;
                if (target == Guid.Empty) // some PCs only show Balanced: bring High performance back
                    target = ParsePlans(PowerCfg($"/duplicatescheme {High}")).FirstOrDefault().Id;
                if (target == Guid.Empty) { Palette.Tell("Knack couldn't switch the power plan", "Try Power options in Windows"); return; }
                PowerCfg($"/setactive {target}");
                SettingsStore.Current.BoostPreviousPlan = active.Id;
                SettingsStore.Save();
            }, "power plan performance", Id: Palette.NoPin, Stay: true);
    }

    // ---- demo ----

    static List<Palette.Item> DemoRows()
    {
        var rows = new List<Palette.Item> { Palette.Info("CPU 23% · memory 61% (19.5 GB of 32.0 GB)", "214 processes · the apps using the most are below · Enter closes one, Ctrl+Enter force quits") };
        rows.AddRange(new[]
        {
            new Group("chrome", "Google Chrome", 9, 3L << 30, 24, Array.Empty<int>()),
            new Group("Discord", "Discord", 2, 900L << 20, 6, Array.Empty<int>()),
            new Group("Spotify", "Spotify", 1, 450L << 20, 5, Array.Empty<int>()),
            new Group("OneDrive", "Microsoft OneDrive", 0, 120L << 20, 1, Array.Empty<int>()),
        }.Select(g => new Palette.Item(g.Label, $"{(g.CpuPct >= 0.5 ? $"{g.CpuPct:0}% CPU" : "idle")} · {SpaceFinder.Size(g.Ram)} memory{(g.Count > 1 ? $" · {g.Count} processes" : "")}",
            "", () => { }, Id: Palette.NoPin, Stay: true)));
        rows.Add(new Palette.Item("Turn Boost on", "Power plan: Balanced now · Enter switches to High performance (uses more power) · Enter again later goes back", "", () => { }, Id: Palette.NoPin, Stay: true));
        rows.Add(new Palette.Item("Speed up startup", "4 apps start with Windows · turn off the ones you don't need", "", () => { }, Fill: "startup ", Id: Palette.NoPin));
        return rows;
    }

    // ---- Windows ----

    [StructLayout(LayoutKind.Sequential)]
    struct MEMORYSTATUSEX
    {
        public uint dwLength, dwMemoryLoad;
        public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual;
    }

    [DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX m);
    [DllImport("kernel32.dll")] static extern bool GetSystemTimes(out long idle, out long kernel, out long user);
    [DllImport("kernel32.dll")] static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool QueryFullProcessImageName(IntPtr h, int flags, StringBuilder name, ref int size);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
}
