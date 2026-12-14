using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace Knack.Zones;

/// <summary>A small drawing of a layout, used on the layout picker cards.</summary>
internal sealed class LayoutThumb : FrameworkElement
{
    public static readonly DependencyProperty LayoutProperty = DependencyProperty.Register(nameof(Layout), typeof(ZoneLayout),
        typeof(LayoutThumb), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty SelectedProperty = DependencyProperty.Register(nameof(Selected), typeof(bool),
        typeof(LayoutThumb), new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    public ZoneLayout? Layout { get => (ZoneLayout?)GetValue(LayoutProperty); set => SetValue(LayoutProperty, value); }
    public bool Selected { get => (bool)GetValue(SelectedProperty); set => SetValue(SelectedProperty, value); }

    static readonly Brush Fill = Frozen(Color.FromArgb(0x1F, 0xFF, 0xFF, 0xFF));
    static readonly Brush HotFill = Frozen(Color.FromArgb(0x55, 0xF2, 0x8C, 0x28));

    static Brush Frozen(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }

    protected override void OnRender(DrawingContext dc)
    {
        if (Layout == null) return;
        double w = ActualWidth, h = ActualHeight, g = 2;
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h));
        foreach (var f in Layout.Fractions())
        {
            var r = new Rect(f.X * w + g, f.Y * h + g, Math.Max(1, f.Width * w - 2 * g), Math.Max(1, f.Height * h - 2 * g));
            dc.DrawRoundedRectangle(Selected ? HotFill : Fill, null, r, 3, 3);
        }
    }
}

/// <summary>
/// Interactive editor for a layout, drawn in the shape of the chosen screen. Drag the bars between columns to
/// resize them; use − and + under a column to split it into rows.
/// </summary>
internal sealed class LayoutEditor : Grid
{
    readonly Canvas canvas = new() { ClipToBounds = false };
    ZoneLayout? layout;
    double aspect = 32.0 / 9;
    public event Action? LayoutChanged;

    static readonly Brush ZoneFill = Frozen(Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF));
    static readonly Brush ZoneLine = Frozen(Color.FromArgb(0x2E, 0xFF, 0xFF, 0xFF));
    static readonly Brush Accent = Frozen(Color.FromRgb(0xF2, 0x8C, 0x28));
    static readonly Brush Muted = Frozen(Color.FromRgb(0x8C, 0x8C, 0x8C));

    static Brush Frozen(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }

    public LayoutEditor()
    {
        Children.Add(canvas);
        SizeChanged += (_, _) => Rebuild();
        MinHeight = 200;
    }

    public void Show(ZoneLayout l, double screenAspect)
    {
        layout = l;
        aspect = screenAspect <= 0 ? 16.0 / 9 : screenAspect;
        Rebuild();
    }

    const double ControlsHeight = 40;

    (double W, double H) ScreenSize()
    {
        double maxW = Math.Max(100, ActualWidth);
        double maxH = 340;
        double w = maxW, h = w / aspect;
        if (h > maxH) { h = maxH; w = h * aspect; }
        return (w, h);
    }

    void Rebuild()
    {
        canvas.Children.Clear();
        if (layout == null || ActualWidth <= 0) return;
        var (W, H) = ScreenSize();
        Height = H + ControlsHeight;
        double ox = (ActualWidth - W) / 2;

        // Screen outline
        var screen = new Border
        {
            Width = W, Height = H, CornerRadius = new CornerRadius(10),
            BorderBrush = ZoneLine, BorderThickness = new Thickness(1), Background = Brushes.Transparent,
        };
        Canvas.SetLeft(screen, ox);
        canvas.Children.Add(screen);

        double total = layout.Columns.Sum(c => Math.Max(0.01, c.Width));
        double x = 0;
        int zoneNo = 1;
        for (int ci = 0; ci < layout.Columns.Count; ci++)
        {
            var col = layout.Columns[ci];
            double cw = Math.Max(0.01, col.Width) / total * W;
            int rows = Math.Clamp(col.Rows, 1, 4);
            for (int r = 0; r < rows; r++)
            {
                double rh = H / rows;
                var zone = new Border
                {
                    Width = Math.Max(1, cw - 8), Height = Math.Max(1, rh - 8), CornerRadius = new CornerRadius(8),
                    Background = ZoneFill, BorderBrush = ZoneLine, BorderThickness = new Thickness(1),
                    Child = new TextBlock
                    {
                        Text = zoneNo.ToString(CultureInfo.InvariantCulture), FontSize = Math.Clamp(rh / 5, 14, 30),
                        FontWeight = FontWeights.SemiBold, Foreground = Muted,
                        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                    },
                };
                Canvas.SetLeft(zone, ox + x + 4);
                Canvas.SetTop(zone, r * rh + 4);
                canvas.Children.Add(zone);
                zoneNo++;
            }

            // Width label and row buttons under the column
            var controls = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
            controls.Children.Add(SmallButton("−", $"Fewer rows", () => { col.Rows = Math.Max(1, col.Rows - 1); Commit(); }, col.Rows > 1));
            controls.Children.Add(new TextBlock
            {
                Text = $"{Math.Round(col.Width / total * 100)}%  ·  {rows} row{(rows == 1 ? "" : "s")}",
                Foreground = Muted, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 8, 0),
            });
            controls.Children.Add(SmallButton("+", "More rows", () => { col.Rows = Math.Min(4, col.Rows + 1); Commit(); }, col.Rows < 4));
            var holder = new Grid { Width = Math.Max(1, cw) };
            holder.Children.Add(controls);
            Canvas.SetLeft(holder, ox + x);
            Canvas.SetTop(holder, H + 8);
            canvas.Children.Add(holder);

            x += cw;

            // Divider between this column and the next
            if (ci < layout.Columns.Count - 1)
            {
                int left = ci;
                var grip = new Border
                {
                    Width = 16, Height = Math.Max(10, H - 24), Background = Brushes.Transparent, Cursor = Cursors.SizeWE,
                    ToolTip = "Drag to resize",
                    Child = new Border { Width = 4, CornerRadius = new CornerRadius(2), Background = Accent, HorizontalAlignment = HorizontalAlignment.Center },
                };
                Canvas.SetLeft(grip, ox + x - 8);
                Canvas.SetTop(grip, 12);
                grip.MouseLeftButtonDown += (_, e) => StartDividerDrag(left, e);
                canvas.Children.Add(grip);
            }
        }
    }

    // Divider dragging is handled on this panel (which never gets rebuilt), so the drag survives each redraw.
    int dragDivider = -1;

    void StartDividerDrag(int leftIndex, MouseButtonEventArgs e)
    {
        dragDivider = leftIndex;
        CaptureMouse();
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (dragDivider < 0 || layout == null) return;
        var (W, _) = ScreenSize();
        double ox = (ActualWidth - W) / 2;
        double pos = Math.Clamp((e.GetPosition(this).X - ox) / W, 0, 1);

        double total = layout.Columns.Sum(c => c.Width);
        foreach (var c in layout.Columns) c.Width /= total;
        double start = layout.Columns.Take(dragDivider).Sum(c => c.Width);
        var a = layout.Columns[dragDivider];
        var b = layout.Columns[dragDivider + 1];
        const double min = 0.05;
        double pair = a.Width + b.Width;
        double newA = Math.Clamp(Math.Round((pos - start) * 100) / 100, min, pair - min);
        if (Math.Abs(newA - a.Width) < 0.001) return;
        a.Width = newA;
        b.Width = pair - newA;
        Rebuild();
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (dragDivider < 0) return;
        dragDivider = -1;
        ReleaseMouseCapture();
        Commit();
    }

    void Commit()
    {
        Rebuild();
        LayoutChanged?.Invoke();
    }

    static Button SmallButton(string text, string tip, Action click, bool enabled)
    {
        var b = new Button { Content = text, ToolTip = tip, IsEnabled = enabled };
        b.SetResourceReference(StyleProperty, "TinyButton");
        b.Click += (_, _) => click();
        return b;
    }
}
