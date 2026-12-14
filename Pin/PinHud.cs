using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace Knack.Tools;

/// <summary>
/// A small glass pill shown in the middle of a window while it is faded or pinned: "Opacity 60%" with a bar, or
/// "Pinned on top". Click-through, never takes focus, and fades away about a second after the last change.
/// </summary>
internal sealed class PinHud : Window
{
    const double BarWidth = 180;
    readonly TextBlock title = new() { FontSize = 13 };
    readonly TextBlock value = new() { FontSize = 30, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 2, 0, 8) };
    readonly Border fill = new() { Height = 6, CornerRadius = new CornerRadius(3), HorizontalAlignment = HorizontalAlignment.Left };
    readonly Grid bar = new() { Width = BarWidth, Height = 6 };
    readonly DispatcherTimer hideTimer = new() { Interval = TimeSpan.FromMilliseconds(1100) };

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

        var fg = (Brush)Application.Current.FindResource("Fg");
        var accent = (Brush)Application.Current.FindResource("Accent");
        title.Foreground = (Brush)Application.Current.FindResource("Muted");
        value.Foreground = fg;
        fill.Background = accent;
        bar.Children.Add(new Border { Background = new SolidColorBrush(Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF)), CornerRadius = new CornerRadius(3) });
        bar.Children.Add(fill);

        FontFamily = (FontFamily)Application.Current.FindResource("UiFont");
        Content = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0xE6, 0x0A, 0x0A, 0x0A)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(22, 14, 22, 18),
            Child = new StackPanel { Children = { title, value, bar } },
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
            var anim = new DoubleAnimation(0, TimeSpan.FromMilliseconds(220));
            anim.Completed += (_, _) => { if (Opacity == 0) Hide(); };
            BeginAnimation(OpacityProperty, anim);
        };
    }

    /// <summary>Show the window's opacity (51–255) in the middle of it.</summary>
    public void ShowOpacity(IntPtr target, int alpha)
    {
        int pct = (int)Math.Round(alpha / 255.0 * 100);
        title.Text = "Opacity";
        value.Text = $"{pct}%";
        fill.Width = BarWidth * pct / 100.0;
        bar.Visibility = Visibility.Visible;
        Pop(target);
    }

    public void ShowMessage(IntPtr target, string heading, string text)
    {
        title.Text = heading;
        value.Text = text;
        bar.Visibility = Visibility.Collapsed;
        Pop(target);
    }

    void Pop(IntPtr target)
    {
        BeginAnimation(OpacityProperty, null);
        Opacity = 1;
        if (!IsVisible) Show();
        UpdateLayout();
        // Centre on the target window, in physical pixels (the app is per-monitor DPI aware).
        var h = new WindowInteropHelper(this).Handle;
        var f = Native.FrameOf(target);
        Native.GetWindowRect(h, out var me);
        Native.SetWindowPos(h, Native.HWND_TOPMOST,
            (f.Left + f.Right) / 2 - me.Width / 2, (f.Top + f.Bottom) / 2 - me.Height / 2, 0, 0,
            Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
        hideTimer.Stop();
        hideTimer.Start();
    }
}
