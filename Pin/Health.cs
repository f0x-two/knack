using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Microsoft.Win32;

namespace Knack.Tools;

/// <summary>
/// "health": one report card for the PC. Drives, memory, startup apps, app updates, Downloads, the Recycle Bin and
/// a pending restart each get a green, amber or red light; Enter on a row opens the tool that fixes it. Worst first.
/// Read-only until you pick a fix. Once a week Knack checks quietly and nudges you if something is red.
/// </summary>
internal static class Health
{
    public static readonly Palette.Source Source = new(t => Palette.After(t, "health") is "" ? "" : null, _ => "Checking your PC…", Fill);

    internal enum Level { Good, Look, Fix, Checking }

    /// <summary>One line of the report: what, how it is, and what Enter does about it.</summary>
    internal sealed record Check(string Key, Level Level, string Name, string Detail, string? Fill = null, Action? Run = null,
        string? Confirm = null, double Share = -1);

    static void Fill(string q, Action<List<Palette.Item>> push, CancellationToken cancel)
    {
        if (SettingsStore.Demo) { push(Rows(DemoChecks())); return; }
        // The quick ones first, with the slow ones (winget, Downloads) shown as "checking", then filled in.
        var checks = QuickChecks();
        checks.Add(new Check("updates", Level.Checking, "App updates", "Asking winget… (a few seconds)"));
        checks.Add(new Check("downloads", Level.Checking, "Downloads", "Measuring…"));
        push(Rows(checks));
        void Swap(Check c) { checks[checks.FindIndex(x => x.Key == c.Key)] = c; if (!cancel.IsCancellationRequested) push(Rows(checks)); }
        try { Swap(Downloads(cancel)); } catch (OperationCanceledException) { return; } catch { Swap(new Check("downloads", Level.Good, "Downloads", "Couldn't look inside")); }
        try { Swap(Updates(cancel)); } catch (OperationCanceledException) { return; } catch { Swap(new Check("updates", Level.Good, "App updates", "Couldn't ask winget")); }
    }

    // ---- the checks ----

    /// <summary>The checks that take a blink (no winget, no folder sizes): also what the weekly nudge looks at.</summary>
    internal static List<Check> QuickChecks()
    {
        var list = new List<Check>();
        foreach (var d in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady))
        {
            try { list.Add(Drive(d.Name, d.VolumeLabel, d.TotalSize, d.AvailableFreeSpace)); } catch { }
        }
        try { list.Add(Memory()); } catch { }
        try { list.Add(Startup()); } catch { }
        try { list.Add(Bin()); } catch { }
        try { list.Add(Restart()); } catch { }
        return list;
    }

    internal static Check Drive(string name, string label, long size, long free)
    {
        double used = size > 0 ? 1 - (double)free / size : 0;
        var level = used >= 0.95 || free < 10L << 30 ? Level.Fix : used >= 0.85 ? Level.Look : Level.Good;
        var letter = name.TrimEnd('\\');
        var what = level switch { Level.Fix => "nearly full: Windows and games slow down", Level.Look => "getting full", _ => "plenty of room" };
        return new Check("drive:" + letter, level, $"Drive {letter}{(label.Length > 0 ? " " + label : "")}",
            $"{used * 100:0}% full · {SpaceFinder.Size(free)} free · {what}", Fill: "space " + name, Share: used);
    }

    internal static Check Memory()
    {
        var (load, used, total) = Boost.Memory();
        var level = load >= 90 ? Level.Fix : load >= 80 ? Level.Look : Level.Good;
        return new Check("memory", level, "Memory", $"{load:0}% in use · {SpaceFinder.Size(used)} of {SpaceFinder.Size(total)}" +
            (level == Level.Good ? "" : " · close something heavy"), Fill: "boost ", Share: load / 100);
    }

    internal static Check Startup()
    {
        int on = StartupApps.Load().Count(e => e.Enabled);
        return StartupLevel(on);
    }

    internal static Check StartupLevel(int on)
    {
        var level = on > 15 ? Level.Fix : on > 8 ? Level.Look : Level.Good;
        return new Check("startup", level, "Startup apps", $"{on} apps start with Windows" +
            (level == Level.Good ? "" : " · turning off the ones you don't need speeds up sign-in"), Fill: "startup ");
    }

    internal static Check Bin()
    {
        var info = new SHQUERYRBINFO { cbSize = Marshal.SizeOf<SHQUERYRBINFO>() };
        SHQueryRecycleBin(null, ref info);
        return BinLevel(info.i64Size, info.i64NumItems);
    }

    internal static Check BinLevel(long bytes, long items)
    {
        var level = bytes >= 20L << 30 ? Level.Fix : bytes >= 5L << 30 ? Level.Look : Level.Good;
        return new Check("bin", level, "Recycle Bin", items == 0 ? "Empty" : $"{SpaceFinder.Size(bytes)} in {items:N0} item{(items == 1 ? "" : "s")}" +
            (level == Level.Good ? "" : " · Enter twice empties it"), Run: items == 0 ? null : Power.EmptyBin,
            Confirm: items == 0 ? null : $"Press Enter again to empty the Recycle Bin ({SpaceFinder.Size(bytes)}, for good)");
    }

    internal static Check Restart()
    {
        bool pending = false;
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired");
            pending = k != null;
        }
        catch { }
        return RestartLevel(pending, TimeSpan.FromMilliseconds(Environment.TickCount64));
    }

    internal static Check RestartLevel(bool pending, TimeSpan up)
    {
        var level = pending ? Level.Look : up.TotalDays >= 14 ? Level.Look : Level.Good;
        var upText = up.TotalDays >= 1 ? $"on for {up.TotalDays:0} day{(up.TotalDays >= 1.5 ? "s" : "")}" : $"on for {up.TotalHours:0} h";
        var detail = pending ? $"Windows needs a restart to finish updating · {upText}" : up.TotalDays >= 14 ? $"{upText} · a restart clears out slowdowns" : upText;
        return new Check("restart", level, "Restart", detail, Fill: level == Level.Good ? null : "restart");
    }

    static Check Updates(CancellationToken cancel)
    {
        var n = AppStore.UpdateCount(cancel);
        if (n < 0) return new Check("updates", Level.Good, "App updates", "winget isn't on this PC", Fill: "updates ");
        return UpdatesLevel(n);
    }

    internal static Check UpdatesLevel(int n)
    {
        var level = n >= 10 ? Level.Fix : n >= 1 ? Level.Look : Level.Good;
        return new Check("updates", level, "App updates", n == 0 ? "Everything is up to date" : $"{n} app{(n == 1 ? " has" : "s have")} a newer version",
            Fill: n == 0 ? null : "updates ");
    }

    static Check Downloads(CancellationToken cancel)
    {
        var dir = Tidy.DownloadsFolder();
        if (!Directory.Exists(dir)) return new Check("downloads", Level.Good, "Downloads", "No Downloads folder");
        var all = Tidy.Read(dir, cancel);
        var old = DateTime.Now.AddDays(-30);
        long junk = all.Where(e => e.Kind.Key == "installers" && e.Modified < old).Sum(e => e.Bytes)
                  + all.Where(e => Tidy.Unpacked(e, all)).Sum(e => e.Bytes)
                  + all.Where(e => e.Kind.Key == "partial" && e.Modified < DateTime.Now.AddDays(-1)).Sum(e => e.Bytes);
        return DownloadsLevel(all.Sum(e => e.Bytes), junk);
    }

    internal static Check DownloadsLevel(long total, long junk)
    {
        var level = junk >= 10L << 30 || total >= 50L << 30 ? Level.Fix : junk >= 1L << 30 || total >= 10L << 30 ? Level.Look : Level.Good;
        return new Check("downloads", level, "Downloads", $"{SpaceFinder.Size(total)}" +
            (junk > 0 ? $" · {SpaceFinder.Size(junk)} of old installers, unpacked zips and unfinished downloads" : " · nothing obvious to clear"),
            Fill: "tidy ");
    }

    // ---- rows ----

    static readonly Color GreenC = Color.FromRgb(0x3E, 0xCF, 0x8E), AmberC = Color.FromRgb(0xF5, 0xA5, 0x24), RedC = Color.FromRgb(0xE5, 0x48, 0x4D), GreyC = Color.FromRgb(0x6B, 0x6B, 0x6B);
    static Color ColorOf(Level l) => l switch { Level.Good => GreenC, Level.Look => AmberC, Level.Fix => RedC, _ => GreyC };
    static string WordOf(Level l) => l switch { Level.Good => "Good", Level.Look => "Worth a look", Level.Fix => "Needs fixing", _ => "Checking…" };

    internal static List<Palette.Item> Rows(List<Check> checks)
    {
        int fix = checks.Count(c => c.Level == Level.Fix), look = checks.Count(c => c.Level == Level.Look), good = checks.Count(c => c.Level == Level.Good);
        var overall = fix > 0 ? Level.Fix : look > 0 ? Level.Look : checks.Any(c => c.Level == Level.Checking) ? Level.Checking : Level.Good;
        var head = fix + look == 0 ? "Your PC looks healthy" : fix > 0 ? $"{fix} thing{(fix == 1 ? "" : "s")} to fix, {look} worth a look" : $"{look} thing{(look == 1 ? "" : "s")} worth a look";
        var rows = new List<Palette.Item>
        {
            Palette.Info("PC health · " + head, "Enter on a row opens the tool that fixes it · worst first")
                with { Extra = () => Tally(good, look, fix, checks.Count(c => c.Level == Level.Checking), overall) },
        };
        foreach (var c in checks.OrderBy(c => c.Level switch { Level.Fix => 0, Level.Look => 1, Level.Checking => 2, _ => 3 }))
        {
            var check = c;
            var share = c.Share;
            var level = c.Level;
            rows.Add(new Palette.Item(c.Name, c.Detail, "", c.Run ?? (() => { }), "health " + c.Key,
                Fill: c.Run == null ? c.Fill : null, Id: Palette.NoPin, Confirm: c.Confirm, Stay: c.Run != null || c.Fill == null,
                Extra: () => Badge(level, share)));
        }
        rows.Add(new Palette.Item(SettingsStore.Current.HealthNudge ? "Weekly check: on" : "Weekly check: off",
            SettingsStore.Current.HealthNudge ? "Once a week Knack checks quietly and tells you if something needs fixing · Enter turns it off"
                                              : "Enter turns on a quiet weekly check that tells you if something needs fixing", "",
            () => { SettingsStore.Current.HealthNudge = !SettingsStore.Current.HealthNudge; if (!SettingsStore.Demo) SettingsStore.Save(); },
            Id: Palette.NoPin, Stay: true));
        return rows;
    }

    static FrameworkElement Dot(Color c) => new Ellipse { Width = 9, Height = 9, Fill = Charts.Brush(c), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };

    static FrameworkElement Badge(Level level, double share)
    {
        var p = new StackPanel { Margin = new Thickness(0, 4, 0, 1) };
        p.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Children = { Dot(ColorOf(level)), new TextBlock { Text = WordOf(level), FontSize = 11, Foreground = Charts.Brush(ColorOf(level)) } },
        });
        if (share >= 0) { var bar = Charts.Bar(Math.Clamp(share, 0, 1), Charts.Brush(ColorOf(level))); bar.Margin = new Thickness(0, 4, 0, 0); p.Children.Add(bar); }
        return p;
    }

    static FrameworkElement Tally(int good, int look, int fix, int checking, Level overall)
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 5, 0, 1) };
        void Add(int n, Level l, string word)
        {
            if (n == 0) return;
            p.Children.Add(Dot(ColorOf(l)));
            p.Children.Add(new TextBlock { Text = $"{n} {word}", FontSize = 11, Foreground = Charts.Brush(ColorOf(l)), Margin = new Thickness(0, 0, 14, 0) });
        }
        Add(fix, Level.Fix, "to fix");
        Add(look, Level.Look, "worth a look");
        Add(good, Level.Good, "good");
        Add(checking, Level.Checking, "checking");
        return p;
    }

    // ---- weekly nudge ----

    static System.Windows.Threading.DispatcherTimer? nudgeTimer;

    /// <summary>Every few hours: if a week has passed since the last look, check quietly and say so only when something is red.</summary>
    public static void StartNudges()
    {
        nudgeTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMinutes(15) };
        nudgeTimer.Tick += (_, _) =>
        {
            nudgeTimer.Interval = TimeSpan.FromHours(6);
            var s = SettingsStore.Current;
            if (SettingsStore.Demo || !s.HealthNudge || s.LastHealthNudge is { } last && DateTime.Now - last < TimeSpan.FromDays(7)) return;
            s.LastHealthNudge = DateTime.Now;
            SettingsStore.Save();
            new Thread(() =>
            {
                try
                {
                    var red = QuickChecks().Where(c => c.Level == Level.Fix).ToList();
                    if (red.Count > 0)
                        Palette.Tell($"Your PC has {red.Count} thing{(red.Count == 1 ? "" : "s")} to fix", string.Join(", ", red.Select(c => c.Name)) + " · type health in Knack to see");
                }
                catch { }
            }) { IsBackground = true, Name = "Knack health nudge" }.Start();
        };
        nudgeTimer.Start();
    }

    // ---- demo ----

    static List<Check> DemoChecks() => new()
    {
        Drive(@"C:\", "Windows", 1000L << 30, 31L << 30),
        Drive(@"D:\", "Games", 2000L << 30, 412L << 30),
        new Check("memory", Level.Good, "Memory", "54% in use · 17.3 GB of 32.0 GB", Fill: "boost ", Share: 0.54),
        StartupLevel(12),
        UpdatesLevel(3),
        DownloadsLevel(14L << 30, 3L << 30),
        BinLevel(800L << 20, 42),
        RestartLevel(false, TimeSpan.FromDays(3)),
    };

    // ---- Windows ----

    [StructLayout(LayoutKind.Sequential)] // 64-bit Knack: natural packing (only 32-bit Windows packs it to 1)
    struct SHQUERYRBINFO { public int cbSize; public long i64Size; public long i64NumItems; }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern int SHQueryRecycleBin(string? root, ref SHQUERYRBINFO info);
}
