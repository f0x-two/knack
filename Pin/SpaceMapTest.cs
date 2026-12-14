using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;

namespace Knack.Tools;

/// <summary>`--test-spacemap out.txt C:\Some\Folder`: scans a real folder the way the Space map does (read-only) and
/// checks the box layout: every box inside its parent, none overlapping, areas matching sizes.</summary>
internal static class SpaceMapTest
{
    public static void Run(string outFile, string dir)
    {
        var lines = new List<string>();
        int fails = 0;
        void Check(string name, bool ok, string detail = "") { if (!ok) fails++; lines.Add($"{(ok ? "ok  " : "FAIL")} {name}{(detail.Length > 0 ? " · " + detail : "")}"); }

        var sw = System.Diagnostics.Stopwatch.StartNew();
        var tree = SpaceMap.ScanFolder(dir, 3, default);
        lines.Add($"scanned {dir} in {sw.ElapsedMilliseconds} ms · {SpaceFinder.Size(tree.Bytes)}");
        int count = 0, deepest = 0;
        void Walk(SpaceMap.Node n, int d)
        {
            count++; deepest = Math.Max(deepest, d);
            long kids = n.Kids.Sum(k => k.Bytes);
            if (n.Kids.Count > 0 && kids != n.Bytes) Check($"sizes add up in {n.Path}", false, $"{kids} vs {n.Bytes}");
            foreach (var k in n.Kids) Walk(k, d + 1);
        }
        Walk(tree, 0);
        Check("every folder's boxes add up to its size", fails == 0);
        Check("no more than 3 levels of boxes", deepest <= 3, $"deepest {deepest}, {count} boxes");
        foreach (var k in tree.Kids.Take(8))
            lines.Add($"   {k.Name} {SpaceFinder.Size(k.Bytes)} :: " + string.Join(", ", k.Kids.Take(4).Select(g => $"{g.Name} {SpaceFinder.Size(g.Bytes)}")));

        // Layout maths on the real tree and on the made-up one.
        foreach (var (name, root) in new[] { ("real", tree), ("demo", SpaceMap.Demo(@"C:\")) })
        {
            var area = new Rect(0, 0, 1100, 640);
            var boxes = TreemapView.Squarify(root.Kids, area);
            double sum = boxes.Sum(b => b.Item2.Width * b.Item2.Height);
            Check($"{name}: boxes fill the map", root.Bytes == 0 || Math.Abs(sum - area.Width * area.Height) < 2, $"{sum:0} of {area.Width * area.Height:0}");
            Check($"{name}: boxes stay inside", boxes.All(b => b.Item2.Left >= -0.01 && b.Item2.Top >= -0.01 && b.Item2.Right <= area.Right + 0.01 && b.Item2.Bottom <= area.Bottom + 0.01));
            bool overlap = false;
            for (int i = 0; i < boxes.Count; i++)
                for (int j = i + 1; j < boxes.Count; j++)
                {
                    var a = boxes[i].Item2; a.Intersect(boxes[j].Item2);
                    if (!a.IsEmpty && a.Width > 0.01 && a.Height > 0.01) overlap = true;
                }
            Check($"{name}: no boxes overlap", !overlap);
            var worst = boxes.Where(b => b.Item2.Width > 0 && b.Item2.Height > 0).Select(b => Math.Max(b.Item2.Width / b.Item2.Height, b.Item2.Height / b.Item2.Width)).DefaultIfEmpty(1).Take(10).Max();
            Check($"{name}: the big boxes stay roughly square", worst < 6, $"worst aspect of the top 10: {worst:0.0}");
        }
        lines.Insert(0, fails == 0 ? "ALL PASS" : $"{fails} FAILED");
        System.IO.File.WriteAllLines(outFile, lines);
    }
}
