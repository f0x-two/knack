using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Knack.Tools;

/// <summary>
/// Boost's live graphs: CPU and memory over the last few minutes, stacked by app so the hogs stand out, and what's
/// using the most right now as ranked bars. Read-only (closing apps stays in the palette's Boost rows). Updates every
/// 1.5 seconds while it's open.
/// </summary>
internal sealed class BoostGraphs : ToolWindow
{
    static BoostGraphs? open;

    public static void Open()
    {
        if (open != null) { open.Activate(); return; }
        open = new BoostGraphs();
        open.Closed += (_, _) => open = null;
        open.Show();
        open.Activate();
    }

    const int Keep = 120; // samples: 3 minutes
    const int Stacked = 6; // apps drawn in their own colour; the rest is "everything else"
    readonly Boost.Sampler sampler = new();
    readonly List<Boost.Reading> history = new();
    readonly Dictionary<string, int> colourOf = new(StringComparer.OrdinalIgnoreCase);
    readonly System.Windows.Threading.DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(1500) };
    bool sampling;

    internal BoostGraphs(bool demo = false) : base("Boost · live graphs", 1040, 720)
    {
        Closed += (_, _) => timer.Stop();
        SizeChanged += (_, _) => Draw();
        if (demo || SettingsStore.Demo) { LoadDemo(); return; }
        Body.Content = Label("Taking the first readings…");
        timer.Tick += (_, _) => Sample();
        Sample();
        timer.Start();
    }

    void Sample()
    {
        if (sampling) return;
        sampling = true;
        System.Threading.Tasks.Task.Run(() =>
        {
            try { return sampler.Next(); } catch { return null; }
        }).ContinueWith(t => Dispatcher.BeginInvoke(() =>
        {
            sampling = false;
            if (t.Result is not { } r || !IsLoaded && !IsVisible) return;
            if (r.Cpu < 0) return; // the first reading only sets the baseline for CPU
            history.Add(r);
            if (history.Count > Keep) history.RemoveAt(0);
            Draw();
        }));
    }

    /// <summary>The apps drawn in colour: the biggest users over the whole window of time, by CPU or memory.
    /// Each keeps its colour while it stays on the chart.</summary>
    List<string> Top(Func<Boost.Group, double> measure)
    {
        var sums = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in history)
            foreach (var g in r.Apps) sums[g.Name] = sums.GetValueOrDefault(g.Name) + measure(g);
        var top = sums.OrderByDescending(kv => kv.Value).Where(kv => kv.Value > 0).Take(Stacked).Select(kv => kv.Key).ToList();
        foreach (var n in top)
            if (!colourOf.ContainsKey(n))
            {
                var used = colourOf.Values.ToHashSet();
                int free = Enumerable.Range(0, Charts.Series.Length).FirstOrDefault(i => !used.Contains(i), colourOf.Count % Charts.Series.Length);
                colourOf[n] = free;
            }
        return top;
    }

    Color ColourFor(string name) => colourOf.TryGetValue(name, out var i) ? Charts.Series[i] : Charts.Other;

    string LabelFor(string name)
    {
        for (int i = history.Count - 1; i >= 0; i--)
            if (history[i].Apps.FirstOrDefault(g => g.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) is { } g) return g.Label;
        return name;
    }

    void Draw()
    {
        if (history.Count == 0) return;
        var now = history[^1];
        double width = Math.Max(400, ActualWidth > 0 ? ActualWidth - 30 : Width - 30);
        double half = (width - 24) / 2;
        double chartH = Math.Max(120, (ActualHeight > 0 ? ActualHeight : Height) - 470);

        var cpuTop = Top(g => g.CpuPct);
        var memTop = Top(g => g.Ram);
        // Drop colours of apps no longer on either chart, so the palette doesn't run out.
        foreach (var n in colourOf.Keys.Where(n => !cpuTop.Contains(n, StringComparer.OrdinalIgnoreCase) && !memTop.Contains(n, StringComparer.OrdinalIgnoreCase)).ToList())
            colourOf.Remove(n);

        int samples = Math.Max(2, history.Count);
        List<(Color, double[])> Series(List<string> top, Func<Boost.Group, double> m, Func<Boost.Reading, double> total)
        {
            var list = top.Select(n => (ColourFor(n), history.Select(r => r.Apps.Where(g => g.Name.Equals(n, StringComparison.OrdinalIgnoreCase)).Sum(m)).ToArray())).ToList();
            var other = history.Select((r, i) => Math.Max(0, total(r) - list.Sum(s => s.Item2[i]))).ToArray();
            list.Add((Charts.Other, other));
            return list;
        }
        var cpuSeries = Series(cpuTop, g => g.CpuPct, r => r.Cpu);
        var memSeries = Series(memTop, g => g.Ram / (double)(1L << 30), r => r.MemUsed / (double)(1L << 30));
        double memMax = now.MemTotal / (double)(1L << 30);

        FrameworkElement Panel(string title, string big, FrameworkElement chart, List<string> top, string scale)
        {
            var keys = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
            foreach (var n in top) keys.Children.Add(Charts.Key(LabelFor(n), ColourFor(n)));
            keys.Children.Add(Charts.Key("Everything else", Charts.Other));
            var head = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
            var bigText = Label(big, 22, muted: false);
            DockPanel.SetDock(bigText, Dock.Right);
            head.Children.Add(bigText);
            head.Children.Add(new StackPanel { Children = { Label(title, 13, muted: false), Label(scale, 11) } });
            return new StackPanel { Width = half, Children = { head, chart, keys } };
        }

        string span = history.Count * 1.5 >= 60 ? $"last {history.Count * 1.5 / 60:0.#} min" : $"last {history.Count * 1.5:0} s";
        var charts = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Children =
            {
                Panel("CPU by app", $"{now.Cpu:0}%", Charts.StackedArea(cpuSeries, samples, half, chartH, 100), cpuTop, $"{span} · 0–100% of all cores"),
                new Border { Width = 24 },
                Panel("Memory by app", $"{now.MemPct:0}%", Charts.StackedArea(memSeries, samples, half, chartH, memMax), memTop,
                    $"{span} · {SpaceFinder.Size(now.MemUsed)} of {SpaceFinder.Size(now.MemTotal)} in use"),
            },
        };

        FrameworkElement Ranking(string title, IEnumerable<(string Name, string Label, string Value, double Share)> items)
        {
            var p = new StackPanel { Width = half, Children = { Label(title, 13, muted: false) } };
            p.Children[0].SetValue(MarginProperty, new Thickness(0, 0, 0, 6));
            foreach (var x in items) p.Children.Add(Charts.RankBar(x.Label, x.Value, x.Share, ColourFor(x.Name)));
            return p;
        }
        var apps = now.Apps;
        double maxCpu = Math.Max(1, apps.Select(g => g.CpuPct).DefaultIfEmpty(0).Max());
        long maxRam = Math.Max(1, apps.Select(g => g.Ram).DefaultIfEmpty(0).Max());
        var rankings = new StackPanel
        {
            Orientation = Orientation.Horizontal, Margin = new Thickness(0, 18, 0, 0),
            Children =
            {
                Ranking("Using the most CPU right now", apps.OrderByDescending(g => g.CpuPct).Take(8)
                    .Select(g => (g.Name, g.Label, g.CpuPct >= 0.5 ? $"{g.CpuPct:0}%" : "idle", g.CpuPct / maxCpu))),
                new Border { Width = 24 },
                Ranking("Using the most memory right now", apps.OrderByDescending(g => g.Ram).Take(8)
                    .Select(g => (g.Name, g.Label, SpaceFinder.Size(g.Ram), g.Ram / (double)maxRam))),
            },
        };
        var foot = Label($"{now.Processes} processes · updates every 1.5 s · to close an app, type boost in the palette", 11);
        foot.Margin = new Thickness(0, 14, 0, 0);
        Body.Content = new StackPanel { Children = { charts, rankings, foot } };
    }

    /// <summary>Made-up readings for screenshots and --demo.</summary>
    void LoadDemo()
    {
        var rnd = new Random(7);
        var apps = new (string Name, string Label, double Cpu, long Ram)[]
        {
            ("chrome", "Google Chrome", 9, 3L << 30), ("Game", "Some Game", 31, 6L << 30), ("Discord", "Discord", 2, 900L << 20),
            ("Spotify", "Spotify", 1, 450L << 20), ("obs64", "OBS Studio", 6, 700L << 20), ("Code", "Visual Studio Code", 3, 1200L << 20),
            ("OneDrive", "Microsoft OneDrive", 0.3, 120L << 20), ("Steam", "Steam", 0.8, 380L << 20),
        };
        for (int i = 0; i < 90; i++)
        {
            var groups = apps.Select(a =>
            {
                double cpu = a.Name == "Game" ? (i < 30 ? 2 : a.Cpu + rnd.NextDouble() * 12) : Math.Max(0, a.Cpu + (rnd.NextDouble() - 0.5) * a.Cpu);
                long ram = a.Name == "Game" && i < 30 ? 1L << 30 : a.Ram;
                return new Boost.Group(a.Name, a.Label, cpu, ram, 3, Array.Empty<int>());
            }).ToList();
            double total = Math.Min(100, groups.Sum(g => g.CpuPct) + 4 + rnd.NextDouble() * 3);
            long used = groups.Sum(g => g.Ram) + (5L << 30);
            history.Add(new Boost.Reading(total, 100.0 * used / (32L << 30), used, 32L << 30, groups, 214));
        }
        Draw();
    }
}
