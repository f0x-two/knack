using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Knack.Tools;

/// <summary>Small drawn charts shared by the palette and the Space map / Boost graph windows: sparklines, stacked
/// areas over time, and labelled bars. Plain WPF shapes, no chart library.</summary>
internal static class Charts
{
    /// <summary>Series colours, in order. The last one is for "everything else".</summary>
    public static readonly Color[] Series =
    {
        Color.FromRgb(0xF2, 0x8C, 0x28), Color.FromRgb(0x4C, 0x9A, 0xFF), Color.FromRgb(0x2E, 0xC4, 0xB6), Color.FromRgb(0xA7, 0x7B, 0xF3),
        Color.FromRgb(0xF2, 0x5C, 0x9A), Color.FromRgb(0xE8, 0xC5, 0x47), Color.FromRgb(0x6C, 0xCB, 0x5F), Color.FromRgb(0x5A, 0xC8, 0xE8),
    };
    public static readonly Color Other = Color.FromRgb(0x5C, 0x5C, 0x5C);

    public static Brush Brush(Color c, byte alpha = 0xFF) { var b = new SolidColorBrush(Color.FromArgb(alpha, c.R, c.G, c.B)); b.Freeze(); return b; }

    static Brush Muted => (Brush)Application.Current.FindResource("Muted");

    /// <summary>A line over time, 0–<paramref name="max"/>, with a soft fill under it.</summary>
    public static FrameworkElement Sparkline(IReadOnlyList<double> values, double width, double height, Color color, double max = 100)
    {
        var c = new Canvas { Width = width, Height = height, ClipToBounds = true, Background = Brush(Colors.White, 0x0C) };
        if (values.Count < 2) return c;
        double step = width / (values.Count - 1);
        var pts = new PointCollection(values.Select((v, i) => new Point(i * step, height - Math.Clamp(v / max, 0, 1) * (height - 2) - 1)));
        var fill = new PointCollection(pts) { new Point(width, height), new Point(0, height) };
        c.Children.Add(new Polygon { Points = fill, Fill = Brush(color, 0x38) });
        c.Children.Add(new Polyline { Points = pts, Stroke = Brush(color), StrokeThickness = 1.5, StrokeLineJoin = PenLineJoin.Round });
        return c;
    }

    /// <summary>Several series stacked over time (CPU per app, memory per app). Each series is one value per sample.</summary>
    public static FrameworkElement StackedArea(IReadOnlyList<(Color Color, double[] Values)> series, int samples, double width, double height, double max)
    {
        var c = new Canvas { Width = width, Height = height, ClipToBounds = true, Background = Brush(Colors.White, 0x08) };
        for (int g = 1; g < 4; g++) // quarter lines
            c.Children.Add(new Line { X1 = 0, X2 = width, Y1 = height * g / 4, Y2 = height * g / 4, Stroke = Brush(Colors.White, 0x12), StrokeThickness = 1 });
        if (samples < 2 || max <= 0) return c;
        double step = width / (samples - 1);
        var below = new double[samples];
        double Y(double v) => height - Math.Clamp(v / max, 0, 1) * height;
        foreach (var (color, values) in series)
        {
            var top = new double[samples];
            for (int i = 0; i < samples; i++) top[i] = below[i] + (i < values.Length ? values[i] : 0);
            var poly = new PointCollection();
            for (int i = 0; i < samples; i++) poly.Add(new Point(i * step, Y(top[i])));
            for (int i = samples - 1; i >= 0; i--) poly.Add(new Point(i * step, Y(below[i])));
            c.Children.Add(new Polygon { Points = poly, Fill = Brush(color, 0xB0), Stroke = Brush(color), StrokeThickness = 0.6 });
            below = top;
        }
        return c;
    }

    /// <summary>A thin bar: how much of the whole something is.</summary>
    public static FrameworkElement Bar(double share, Brush fill, double height = 4)
    {
        share = Math.Clamp(share, 0, 1);
        var g = new Grid { Height = height, Background = Brush(Colors.White, 0x1E) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(share, 0.004), GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1 - share + 0.0001, GridUnitType.Star) });
        g.Children.Add(new Border { Background = fill, CornerRadius = new CornerRadius(height / 2) });
        return g;
    }

    /// <summary>"CPU ▬▬▬    RAM ▬▬" under a Boost row: two short labelled bars side by side.</summary>
    public static FrameworkElement TwoBars(string aLabel, double a, Color aColor, string bLabel, double b, Color bColor)
    {
        var grid = new Grid { Margin = new Thickness(0, 5, 0, 1) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        void Add(int col, UIElement e) { Grid.SetColumn(e, col); grid.Children.Add(e); }
        Add(0, new TextBlock { Text = aLabel, FontSize = 10, Foreground = Muted, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center });
        var ba = Bar(a, Brush(aColor)); ba.VerticalAlignment = VerticalAlignment.Center; Add(1, ba);
        Add(3, new TextBlock { Text = bLabel, FontSize = 10, Foreground = Muted, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center });
        var bb = Bar(b, Brush(bColor)); bb.VerticalAlignment = VerticalAlignment.Center; Add(4, bb);
        return grid;
    }

    /// <summary>A labelled ranking bar: "Google Chrome ▬▬▬▬▬▬ 3.1 GB".</summary>
    public static FrameworkElement RankBar(string label, string value, double share, Color color)
    {
        var grid = new Grid { Margin = new Thickness(0, 3, 0, 3) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(70) });
        var name = new TextBlock { Text = label, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        var bar = Bar(share, Brush(color), 8); bar.VerticalAlignment = VerticalAlignment.Center;
        var val = new TextBlock { Text = value, FontSize = 12, Foreground = Muted, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(bar, 1); Grid.SetColumn(val, 2);
        grid.Children.Add(name); grid.Children.Add(bar); grid.Children.Add(val);
        return grid;
    }

    /// <summary>A coloured dot and a name, for chart legends.</summary>
    public static FrameworkElement Key(string label, Color color) => new StackPanel
    {
        Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 14, 4),
        Children =
        {
            new Border { Width = 9, Height = 9, CornerRadius = new CornerRadius(2), Background = Brush(color), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) },
            new TextBlock { Text = label, FontSize = 11, Foreground = Muted, VerticalAlignment = VerticalAlignment.Center },
        },
    };
}

/// <summary>The dark glass frame for Knack's bigger tool windows (Space map, Boost graphs): a title bar you can drag,
/// a close button, Esc closes. Put the content in <see cref="Body"/>.</summary>
internal class ToolWindow : Window
{
    protected readonly ContentControl Body = new();
    protected readonly TextBlock Heading = new() { FontSize = 15, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
    protected readonly StackPanel HeaderExtras = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

    public ToolWindow(string title, double width, double height)
    {
        Title = title;
        Heading.Text = title;
        Width = width; Height = height;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.CanResizeWithGrip;
        MinWidth = 520; MinHeight = 360;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        FontFamily = (FontFamily)Application.Current.FindResource("UiFont");
        Foreground = Brushes.White;
        var close = new Button { Content = new TextBlock { Text = "\uE8BB", FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 11 }, Padding = new Thickness(0), Width = 32, Height = 28, Margin = new Thickness(8, 0, 0, 0), ToolTip = "Close (Esc)" };
        close.Click += (_, _) => Close();
        var header = new DockPanel { Margin = new Thickness(4, 0, 0, 10), Background = Brushes.Transparent };
        DockPanel.SetDock(close, Dock.Right);
        DockPanel.SetDock(HeaderExtras, Dock.Right);
        header.Children.Add(close);
        header.Children.Add(HeaderExtras);
        header.Children.Add(Heading);
        header.MouseLeftButtonDown += (_, e) => { if (e.ButtonState == System.Windows.Input.MouseButtonState.Pressed) try { DragMove(); } catch { } };
        var root = new DockPanel();
        DockPanel.SetDock(header, Dock.Top);
        root.Children.Add(header);
        root.Children.Add(Body);
        Content = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0xF4, 0x0A, 0x0A, 0x0A)),
            BorderBrush = (Brush)Application.Current.FindResource("HairlineStrong"),
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(14), Padding = new Thickness(14, 12, 14, 14),
            Child = root,
        };
        PreviewKeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Escape) { Close(); e.Handled = true; } };
    }

    protected static TextBlock Label(string text, double size = 12, bool muted = true) => new()
    {
        Text = text, FontSize = size, TextTrimming = TextTrimming.CharacterEllipsis,
        Foreground = muted ? (Brush)Application.Current.FindResource("Muted") : Brushes.White,
    };
}
