using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Threading;

namespace Knack.Tools;

/// <summary>
/// Network watch: "net" shows, live, how fast the PC is downloading and uploading (with the last minute as graphs),
/// then the apps talking to the internet: how many connections each has and to how many places. When Knack runs as
/// administrator it also shows each app's own download and upload speed (Windows only gives that to admin, and only
/// for TCP; games and some browser traffic use UDP). Enter on an app lists where it's connected, with host names.
/// Read-only.
/// </summary>
internal static class NetWatch
{
    public static readonly Palette.Source Source = new(QueryOf, q => q.Length == 0 ? "Watching the network…" : $"Looking at {q}'s connections…", Fill, Live: true);

    static string? QueryOf(string text) => Palette.After(text, "net") is { } rest ? rest : null;

    public static bool Admin { get; } = IsAdmin();

    static bool IsAdmin()
    {
        try { return new System.Security.Principal.WindowsPrincipal(System.Security.Principal.WindowsIdentity.GetCurrent()).IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator); }
        catch { return false; }
    }

    public static string Speed(double bytesPerSec) => bytesPerSec switch
    {
        >= 1 << 30 => $"{bytesPerSec / (1 << 30):0.0} GB/s",
        >= 1 << 20 => $"{bytesPerSec / (1 << 20):0.0} MB/s",
        >= 1 << 10 => $"{bytesPerSec / 1024:0} KB/s",
        _ => $"{bytesPerSec:0} B/s",
    };

    // ---- totals ----

    static (long In, long Out) Totals()
    {
        long i = 0, o = 0;
        foreach (var n in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (n.OperationalStatus != OperationalStatus.Up || n.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
            try { var s = n.GetIPStatistics(); i += s.BytesReceived; o += s.BytesSent; } catch { }
        }
        return (i, o);
    }

    // ---- connections ----

    internal sealed record Conn(int Pid, IPEndPoint Local, IPEndPoint Remote, byte[] Row, bool V6);

    /// <summary>Every open TCP connection to somewhere else (not this PC), with the process that owns it.</summary>
    internal static List<Conn> Connections()
    {
        var list = new List<Conn>();
        foreach (var v6 in new[] { false, true })
        {
            int af = v6 ? 23 : 2, size = 0;
            GetExtendedTcpTable(IntPtr.Zero, ref size, false, af, 5 /* OWNER_PID_ALL */, 0);
            var buf = Marshal.AllocHGlobal(size + 4096);
            try
            {
                size += 4096;
                if (GetExtendedTcpTable(buf, ref size, false, af, 5, 0) != 0) continue;
                int count = Marshal.ReadInt32(buf);
                int rowSize = v6 ? 56 : 24;
                for (int k = 0; k < count; k++)
                {
                    var p = buf + 4 + k * rowSize;
                    var row = new byte[rowSize];
                    Marshal.Copy(p, row, 0, rowSize);
                    int state, pid; IPEndPoint local, remote;
                    if (!v6)
                    {
                        state = BitConverter.ToInt32(row, 0);
                        local = new IPEndPoint(new IPAddress(BitConverter.ToUInt32(row, 4)), Port(row, 8));
                        remote = new IPEndPoint(new IPAddress(BitConverter.ToUInt32(row, 12)), Port(row, 16));
                        pid = BitConverter.ToInt32(row, 20);
                    }
                    else
                    {
                        local = new IPEndPoint(new IPAddress(row[0..16], BitConverter.ToUInt32(row, 16)), Port(row, 20));
                        remote = new IPEndPoint(new IPAddress(row[24..40], BitConverter.ToUInt32(row, 40)), Port(row, 44));
                        state = BitConverter.ToInt32(row, 48);
                        pid = BitConverter.ToInt32(row, 52);
                    }
                    if (state != 5 /* ESTABLISHED */ || IPAddress.IsLoopback(remote.Address) || remote.Address.Equals(IPAddress.Any) || remote.Address.Equals(IPAddress.IPv6Any)) continue;
                    list.Add(new Conn(pid, local, remote, row, v6));
                }
            }
            finally { Marshal.FreeHGlobal(buf); }
        }
        return list;
    }

    static int Port(byte[] row, int at) => (row[at] << 8) | row[at + 1];

    // ---- per-connection speeds (admin only) ----

    static readonly ConcurrentDictionary<string, (ulong In, ulong Out)> lastBytes = new();

    static string KeyOf(Conn c) => $"{c.Pid}|{c.Local}|{c.Remote}";

    /// <summary>Bytes moved by this connection since collection was switched on for it (admin only); null otherwise.</summary>
    static (ulong In, ulong Out)? Bytes(Conn c)
    {
        if (!Admin) return null;
        // The ESTATS calls take the row without the owning PID (v4: 20 bytes; v6: state first, then the addresses).
        byte[] row;
        if (!c.V6) row = c.Row[0..20];
        else
        {
            row = new byte[52];
            Array.Copy(c.Row, 48, row, 0, 4); // state
            Array.Copy(c.Row, 0, row, 4, 48); // local addr, scope, port, remote addr, scope, port
        }
        var rw = Marshal.AllocHGlobal(8);
        var ro = Marshal.AllocHGlobal(256);
        var rowPtr = Marshal.AllocHGlobal(row.Length);
        try
        {
            Marshal.Copy(row, 0, rowPtr, row.Length);
            Marshal.WriteByte(rw, 1); // EnableCollection
            uint r = c.V6 ? SetPerTcp6ConnectionEStats(rowPtr, 1, rw, 0, 1, 0) : SetPerTcpConnectionEStats(rowPtr, 1, rw, 0, 1, 0);
            if (r != 0) return null;
            for (int i = 0; i < 256; i++) Marshal.WriteByte(ro, i, 0);
            r = c.V6 ? GetPerTcp6ConnectionEStats(rowPtr, 1, IntPtr.Zero, 0, 0, IntPtr.Zero, 0, 0, ro, 0, 256)
                     : GetPerTcpConnectionEStats(rowPtr, 1, IntPtr.Zero, 0, 0, IntPtr.Zero, 0, 0, ro, 0, 256);
            if (r != 0) return null;
            // TCP_ESTATS_DATA_ROD_v0: DataBytesOut, DataSegsOut, DataBytesIn, …
            return ((ulong)Marshal.ReadInt64(ro, 16), (ulong)Marshal.ReadInt64(ro, 0));
        }
        catch { return null; }
        finally { Marshal.FreeHGlobal(rw); Marshal.FreeHGlobal(ro); Marshal.FreeHGlobal(rowPtr); }
    }

    // ---- apps ----

    internal sealed record App(string Name, string Label, int Connections, int Places, double In, double Out, bool HasSpeed);

    static List<App> Apps(List<Conn> conns, double seconds)
    {
        var names = new Dictionary<int, string>();
        string NameOf(int pid)
        {
            if (names.TryGetValue(pid, out var n)) return n;
            try { using var p = Process.GetProcessById(pid); n = p.ProcessName; } catch { n = pid == 4 ? "System" : "(ended)"; }
            return names[pid] = n;
        }
        var seen = new HashSet<string>();
        var speeds = new Dictionary<Conn, (double In, double Out)>();
        foreach (var c in conns)
        {
            if (Bytes(c) is not { } b) continue;
            var key = KeyOf(c);
            seen.Add(key);
            if (lastBytes.TryGetValue(key, out var before) && seconds > 0)
                speeds[c] = ((b.In - Math.Min(b.In, before.In)) / seconds, (b.Out - Math.Min(b.Out, before.Out)) / seconds);
            lastBytes[key] = b;
        }
        foreach (var k in lastBytes.Keys.Where(k => !seen.Contains(k)).ToList()) lastBytes.TryRemove(k, out _);
        return conns.GroupBy(c => NameOf(c.Pid), StringComparer.OrdinalIgnoreCase).Select(g => new App(g.Key, Boost.Label(g.Key, g.First().Pid), g.Count(),
                g.Select(c => c.Remote.Address).Distinct().Count(), g.Sum(c => speeds.TryGetValue(c, out var s) ? s.In : 0), g.Sum(c => speeds.TryGetValue(c, out var s) ? s.Out : 0),
                g.Any(speeds.ContainsKey)))
            .ToList();
    }

    // ---- rows ----

    static void Fill(string q, Action<List<Palette.Item>> push, CancellationToken cancel)
    {
        if (SettingsStore.Demo) { push(q.Length == 0 ? DemoRows() : new() { Palette.Info($"{q}: 6 connections", "Demo") }); return; }
        if (q.Length > 0) { Detail(q, push, cancel); return; }
        var down = new List<double>(); var upl = new List<double>();
        var (lastIn, lastOut) = Totals();
        long lastTick = Environment.TickCount64;
        Apps(Connections(), 0); // switch collection on so the next reading has speeds
        push(Rows(null, down, upl, Apps(Connections(), 0)));
        while (!cancel.WaitHandle.WaitOne(1000))
        {
            var (i, o) = Totals();
            long now = Environment.TickCount64;
            double secs = Math.Max(0.2, (now - lastTick) / 1000.0);
            double dIn = Math.Max(0, i - lastIn) / secs, dOut = Math.Max(0, o - lastOut) / secs;
            (lastIn, lastOut, lastTick) = (i, o, now);
            down.Add(dIn); upl.Add(dOut);
            if (down.Count > 60) { down.RemoveAt(0); upl.RemoveAt(0); }
            push(Rows((dIn, dOut), down, upl, Apps(Connections(), secs)));
        }
    }

    static List<Palette.Item> Rows((double In, double Out)? now, List<double> down, List<double> up, List<App> apps)
    {
        double[] d = down.ToArray(), u = up.ToArray();
        string head = now is { } n ? $"Down {Speed(n.In)} · up {Speed(n.Out)}" : "Down … · up …";
        var rows = new List<Palette.Item>
        {
            Palette.Info(head, $"{apps.Sum(a => a.Connections)} connections from {apps.Count} apps · Enter on an app shows where it's connected")
                with { Extra = () => Lines(d, u) },
        };
        bool speeds = apps.Any(a => a.HasSpeed);
        var ordered = speeds ? apps.OrderByDescending(a => a.In + a.Out).ThenByDescending(a => a.Connections) : apps.OrderByDescending(a => a.Connections);
        double max = Math.Max(1, apps.Select(a => Math.Max(a.In, a.Out)).DefaultIfEmpty(0).Max());
        int maxConn = Math.Max(1, apps.Select(a => a.Connections).DefaultIfEmpty(0).Max());
        foreach (var a in ordered.Take(40))
        {
            string conn = $"{a.Connections} connection{(a.Connections == 1 ? "" : "s")} to {a.Places} place{(a.Places == 1 ? "" : "s")}";
            var app = a;
            rows.Add(speeds
                ? new Palette.Item(a.Label, $"↓ {Speed(a.In)} · ↑ {Speed(a.Out)} · {conn}", "", () => { }, Fill: "net " + a.Name, Id: Palette.NoPin,
                    Extra: () => Charts.TwoBars("↓", app.In / max, Charts.Series[2], "↑", app.Out / max, Charts.Series[3]))
                : new Palette.Item(a.Label, conn, "", () => { }, Fill: "net " + a.Name, Id: Palette.NoPin, Share: (double)a.Connections / maxConn));
        }
        if (!Admin)
            rows.Add(Palette.Info("Each app's own speed needs Knack running as administrator", "Windows only shares per-app traffic with admin apps · the totals above are always right"));
        return rows;
    }

    static System.Windows.FrameworkElement Lines(double[] down, double[] up)
    {
        double max = Math.Max(64 * 1024, down.Concat(up).DefaultIfEmpty(0).Max());
        var muted = (System.Windows.Media.Brush)System.Windows.Application.Current.FindResource("Muted");
        System.Windows.FrameworkElement One(string label, double[] v, System.Windows.Media.Color c) => new System.Windows.Controls.StackPanel
        {
            Margin = new System.Windows.Thickness(0, 0, 14, 0),
            Children = { new System.Windows.Controls.TextBlock { Text = label, FontSize = 10, Foreground = muted, Margin = new System.Windows.Thickness(0, 0, 0, 2) },
                         Charts.Sparkline(v, 250, 30, c, max) },
        };
        return new System.Windows.Controls.StackPanel
        {
            Orientation = System.Windows.Controls.Orientation.Horizontal, Margin = new System.Windows.Thickness(0, 6, 0, 2),
            Children = { One($"Download, last minute (top {Speed(max)})", down, Charts.Series[2]), One("Upload, last minute", up, Charts.Series[3]) },
        };
    }

    static readonly ConcurrentDictionary<IPAddress, string> hosts = new();

    /// <summary>"net chrome": where that app is connected, with host names (looked up in the background).</summary>
    static void Detail(string app, Action<List<Palette.Item>> push, CancellationToken cancel)
    {
        while (!cancel.IsCancellationRequested)
        {
            var conns = Connections().Where(c => { try { using var p = Process.GetProcessById(c.Pid); return p.ProcessName.Equals(app, StringComparison.OrdinalIgnoreCase); } catch { return false; } }).ToList();
            var rows = new List<Palette.Item> { Palette.Info($"{app}: {conns.Count} connections", "Where it's connected right now · host names fill in as they're found") };
            rows.Add(new Palette.Item("↑ Back to all apps", "", "", () => { }, Fill: "net ", Id: Palette.NoPin));
            foreach (var g in conns.GroupBy(c => c.Remote.Address).OrderByDescending(g => g.Count()))
            {
                var ip = g.Key;
                if (!hosts.ContainsKey(ip))
                {
                    hosts[ip] = "";
                    System.Threading.Tasks.Task.Run(() => { try { hosts[ip] = Dns.GetHostEntry(ip).HostName; } catch { hosts[ip] = "-"; } });
                }
                var name = hosts.TryGetValue(ip, out var h) && h.Length > 1 ? h : ip.ToString();
                var ports = string.Join(", ", g.Select(c => c.Remote.Port).Distinct().OrderBy(p => p).Take(4));
                rows.Add(Palette.Info(name, $"{ip} · port {ports}{(g.Count() > 1 ? $" · {g.Count()} connections" : "")}"));
            }
            push(rows);
            if (cancel.WaitHandle.WaitOne(2000)) return;
        }
    }

    static List<Palette.Item> DemoRows()
    {
        double[] d = { 120, 800, 2400, 5100, 4800, 3900, 5200, 6100, 2100, 400, 300, 900, 4200, 4400, 3800 }, u = { 20, 40, 90, 160, 120, 80, 140, 200, 60, 20, 20, 40, 90, 110, 80 };
        d = d.Select(x => x * 1024).ToArray(); u = u.Select(x => x * 1024).ToArray();
        var rows = new List<Palette.Item> { Palette.Info("Down 3.7 MB/s · up 80 KB/s", "64 connections from 9 apps · Enter on an app shows where it's connected") with { Extra = () => Lines(d, u) } };
        var apps = new[] { ("Steam", 3.1, 0.02, 12, 6), ("Google Chrome", 0.5, 0.05, 31, 18), ("Discord", 0.08, 0.03, 6, 3), ("Spotify", 0.04, 0.0, 4, 2), ("Microsoft OneDrive", 0.0, 0.01, 3, 2) };
        foreach (var (name, i, o, c, p) in apps)
        {
            double din = i * (1 << 20), dout = o * (1 << 20);
            rows.Add(new Palette.Item(name, $"↓ {Speed(din)} · ↑ {Speed(dout)} · {c} connections to {p} places", "", () => { }, Id: Palette.NoPin,
                Extra: () => Charts.TwoBars("↓", din / (3.1 * (1 << 20)), Charts.Series[2], "↑", dout / (3.1 * (1 << 20)), Charts.Series[3])));
        }
        return rows;
    }

    /// <summary>Tests: read-only readings of this PC.</summary>
    internal static List<string> TestLines()
    {
        var lines = new List<string>();
        var (i, o) = Totals();
        lines.Add($"admin={Admin} totals in={i} out={o}");
        var conns = Connections();
        lines.Add($"connections={conns.Count} v6={conns.Count(c => c.V6)}");
        Apps(conns, 0);
        Thread.Sleep(1500);
        var apps = Apps(Connections(), 1.5);
        foreach (var a in apps.OrderByDescending(a => a.Connections).Take(8))
            lines.Add($"   {a.Label}: {a.Connections} conns, {a.Places} places{(a.HasSpeed ? $", in {Speed(a.In)} out {Speed(a.Out)}" : "")}");
        return lines;
    }

    [DllImport("iphlpapi.dll")] static extern uint GetExtendedTcpTable(IntPtr table, ref int size, bool order, int af, int tableClass, uint reserved);
    [DllImport("iphlpapi.dll")] static extern uint SetPerTcpConnectionEStats(IntPtr row, int type, IntPtr rw, uint rwVersion, uint rwSize, uint offset);
    [DllImport("iphlpapi.dll")] static extern uint GetPerTcpConnectionEStats(IntPtr row, int type, IntPtr rw, uint rwVersion, uint rwSize, IntPtr ros, uint rosVersion, uint rosSize, IntPtr rod, uint rodVersion, uint rodSize);
    [DllImport("iphlpapi.dll")] static extern uint SetPerTcp6ConnectionEStats(IntPtr row, int type, IntPtr rw, uint rwVersion, uint rwSize, uint offset);
    [DllImport("iphlpapi.dll")] static extern uint GetPerTcp6ConnectionEStats(IntPtr row, int type, IntPtr rw, uint rwVersion, uint rwSize, IntPtr ros, uint rosVersion, uint rosSize, IntPtr rod, uint rodVersion, uint rodSize);
}
