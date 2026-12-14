using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using Knack.Zones;

namespace Knack;

/// <summary>A connected screen, in physical pixels.</summary>
public sealed record ScreenInfo(IntPtr Handle, string Device, Native.RECT Bounds, Native.RECT Work, bool Primary, int Index)
{
    public double AspectRatio => Bounds.Height == 0 ? 1 : (double)Bounds.Width / Bounds.Height;
    public string Label => $"Screen {Index}" + (Primary ? " (main)" : "");
    public string Size => $"{Bounds.Width} × {Bounds.Height}";
}

public static class Screens
{
    public static List<ScreenInfo> All()
    {
        var raw = new List<(IntPtr h, Native.MONITORINFOEX info)>();
        Native.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr h, IntPtr hdc, ref Native.RECT r, IntPtr d) =>
        {
            var info = new Native.MONITORINFOEX { cbSize = Marshal.SizeOf<Native.MONITORINFOEX>() };
            if (Native.GetMonitorInfo(h, ref info)) raw.Add((h, info));
            return true;
        }, IntPtr.Zero);

        return raw
            .OrderBy(m => m.info.rcMonitor.Left).ThenBy(m => m.info.rcMonitor.Top)
            .Select((m, i) => new ScreenInfo(m.h, m.info.szDevice, m.info.rcMonitor, m.info.rcWork, (m.info.dwFlags & 1) != 0, i + 1))
            .ToList();
    }

    public static ScreenInfo? FromHandle(IntPtr hMon) => All().FirstOrDefault(s => s.Handle == hMon);

    /// <summary>Pixel rectangles of every zone on a screen's work area, with the gap applied.</summary>
    public static List<Native.RECT> ZoneRects(ScreenInfo screen, ZoneLayout layout, int gap)
    {
        var w = screen.Work;
        var list = new List<Native.RECT>();
        double half = gap / 2.0;
        foreach (var f in layout.Fractions())
        {
            double l = w.Left + f.Left * w.Width, t = w.Top + f.Top * w.Height;
            double r = w.Left + f.Right * w.Width, b = w.Top + f.Bottom * w.Height;
            // Half a gap on inner edges, a full gap against the screen edge, so all gaps look equal.
            l += f.Left <= 0.0001 ? gap : half;
            t += f.Top <= 0.0001 ? gap : half;
            r -= f.Right >= 0.9999 ? gap : half;
            b -= f.Bottom >= 0.9999 ? gap : half;
            list.Add(new Native.RECT((int)Math.Round(l), (int)Math.Round(t), (int)Math.Round(r), (int)Math.Round(b)));
        }
        return list;
    }
}
