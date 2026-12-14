using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;

namespace Knack.Zones;

/// <summary>One vertical strip of a layout. Width is a share of the screen; Rows splits it evenly top to bottom.</summary>
public sealed class ZoneColumn
{
    public double Width { get; set; } = 1;
    public int Rows { get; set; } = 1;
    public ZoneColumn() { }
    public ZoneColumn(double width, int rows = 1) { Width = width; Rows = rows; }
}

/// <summary>A named zone layout. Stored as fractions so it fits any screen size.</summary>
public sealed class ZoneLayout
{
    public string Name { get; set; } = "Layout";
    public List<ZoneColumn> Columns { get; set; } = new();

    public ZoneLayout Clone(string? name = null) => new()
    {
        Name = name ?? Name,
        Columns = Columns.Select(c => new ZoneColumn(c.Width, c.Rows)).ToList(),
    };

    public int ZoneCount => Columns.Sum(c => Math.Max(1, c.Rows));

    /// <summary>Zones as fractions of the screen (0..1), numbered left to right, top to bottom.</summary>
    public List<Rect> Fractions()
    {
        var list = new List<Rect>();
        double total = Columns.Sum(c => Math.Max(0.01, c.Width));
        if (total <= 0) return list;
        double x = 0;
        foreach (var col in Columns)
        {
            double w = Math.Max(0.01, col.Width) / total;
            int rows = Math.Clamp(col.Rows, 1, 4);
            for (int r = 0; r < rows; r++)
                list.Add(new Rect(x, (double)r / rows, w, 1.0 / rows));
            x += w;
        }
        return list;
    }

    public static List<ZoneLayout> Presets() => new()
    {
        new() { Name = "Center focus", Columns = { new(1), new(2), new(1) } },
        new() { Name = "Focus + stacked sides", Columns = { new(1, 2), new(2), new(1, 2) } },
        new() { Name = "Thirds", Columns = { new(1), new(1), new(1) } },
        new() { Name = "Quarters", Columns = { new(1), new(1), new(1), new(1) } },
        new() { Name = "Main + side", Columns = { new(2), new(1) } },
        new() { Name = "Side + main + stack", Columns = { new(1), new(2), new(1, 3) } },
        new() { Name = "Halves", Columns = { new(1), new(1) } },
    };
}
