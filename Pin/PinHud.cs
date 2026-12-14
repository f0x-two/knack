using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace Knack.Tools;

/// <summary>
/// A small ring dial shown next to the mouse while a window is faded or pinned: the orange ring fills with the
/// opacity and the % sits in the middle; pinning shows a pin icon with a full (pinned) or empty (unpinned) ring.
/// Click-through, never takes focus, and fades away about a second after the last change.
/// </summary>
internal sealed class PinHud : Window
{
    const double Dial = 64, Stroke = 5;
    readonly Path arc = new() { StrokeThickness = Stroke, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };
    readonly Ellipse full = new() { Width = Dial, Height = Dial, StrokeThickness = Stroke };
    readonly TextBlock center = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    readonly FontFamily ui, icons = new("Segoe Fluent Icons, Segoe MDL2 Assets");
    readonly DispatcherTimer hideTimer = new() { Interval = TimeSpan.FromMilliseconds(1000) };

    public PinHud()
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.WidthAndHeight;
        Left = -32000; Top = -32000;

        ui = (FontFamily)Application.Current.FindResource("UiFont");
        var accent = (Brush)Application.Current.FindResource("Accent");
        arc.Stroke = accent;
        full.Stroke = accent;
        center.Foreground = (Brush)Application.Current.FindResource("Fg");

        var track = new Ellipse { Width = Dial, Height = Dial, StrokeThickness = Stroke, Stroke = new SolidColorBrush(Color.FromArgb(0x2E, 0xFF, 0xFF, 0xFF)) };
        var dial = new Grid { Width = Dial, Height = Dial, Children = { track, full, arc, center } };
        Content = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0xE6, 0x0A, 0x0A, 0x0A)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius((Dial + 18) / 2),
            Padding = new Thickness(8),
            Child = dial,
        };

        SourceInitialized += (_, _) =>
        {
            var h = new WindowInteropHelper(this).Handle;
            long ex = Native.GetWindowLongPtr(h, Native.GWL_EXSTYLE).ToInt64();
            Native.SetWindowLongPtr(h, Native.GWL_EXSTYLE,
                new IntPtr(ex | Native.WS_EX_TRANSPARENT | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE));
        };
        hideTimer.Tick += (_, _) =>
        {
            hideTimer.Stop();
            var anim = new DoubleAnimation(0, TimeSpan.FromMilliseconds(200));
            anim.Completed += (_, _) => { if (Opacity == 0) Hide(); };
            BeginAnimation(OpacityProperty, anim);
        };
    }

    /// <summary>Show a window's opacity (51–255) as a filled ring with the % in the middle.</summary>
    public void ShowOpacity(int alpha)
    {
        int pct = (int)Math.Round(alpha / 255.0 * 100);
        SetRing(pct / 100.0);
        center.FontFamily = ui;
        center.FontSize = 16;
        center.FontWeight = FontWeights.SemiBold;
        center.Text = $"{pct}%";
        Pop();
    }

    /// <summary>Pin icon; a full ring when pinned, an empty one when unpinned.</summary>
    public void ShowPin(bool pinned)
    {
        SetRing(pinned ? 1 : 0);
        center.FontFamily = icons;
        center.FontSize = 22;
        center.FontWeight = FontWeights.Normal;
        center.Text = pinned ? "" : ""; // Pin / Unpin
        Pop();
    }

    void SetRing(double p)
    {
        full.Visibility = p >= 0.999 ? Visibility.Visible : Visibility.Collapsed;
        arc.Visibility = p > 0.001 && p < 0.999 ? Visibility.Visible : Visibility.Collapsed;
        if (arc.Visibility != Visibility.Visible) return;
        double r = (Dial - Stroke) / 2, c = Dial / 2, a = p * 2 * Math.PI;
        var start = new Point(c, c - r);
        var end = new Point(c + r * Math.Sin(a), c - r * Math.Cos(a));
        var fig = new PathFigure { StartPoint = start, IsClosed = false };
        fig.Segments.Add(new ArcSegment(end, new Size(r, r), 0, p > 0.5, SweepDirection.Clockwise, true));
        arc.Data = new PathGeometry { Figures = { fig } };
    }

    void Pop()
    {
        BeginAnimation(OpacityProperty, null);
        Opacity = 1;
        if (!IsVisible) Show();
        UpdateLayout();
        // Just below-right of the mouse, kept on the screen (physical pixels; the app is per-monitor DPI aware).
        var h = new WindowInteropHelper(this).Handle;
        Native.GetCursorPos(out var p);
        Native.GetWindowRect(h, out var me);
        int x = p.X + 24, y = p.Y + 24;
        var screen = Screens.FromHandle(Native.MonitorFromPoint(p, Native.MONITOR_DEFAULTTONEAREST));
        if (screen != null)
        {
            var w = screen.Work;
            if (x + me.Width > w.Right) x = p.X - 24 - me.Width;
            if (y + me.Height > w.Bottom) y = p.Y - 24 - me.Height;
        }
        Native.SetWindowPos(h, Native.HWND_TOPMOST, x, y, 0, 0, Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
        hideTimer.Stop();
        hideTimer.Start();
    }
}
