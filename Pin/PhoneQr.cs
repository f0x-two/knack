using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using QRCoder;

namespace Knack.Tools;

/// <summary>
/// Send to phone: "qr" in the palette shows what's on the clipboard (a link, an address, a Wi-Fi password) as a big
/// QR code; "qr some text" shows that text instead. Point the phone's camera at it. Nothing leaves the PC.
/// </summary>
internal static class PhoneQr
{
    const int MaxChars = 1200; // still scans easily from a screen at this size

    /// <summary>"qr" → "" (use the clipboard); "qr hello" → "hello"; otherwise null.</summary>
    public static string? QueryOf(string text)
    {
        var t = text.TrimStart();
        if (t.Equals("qr", StringComparison.OrdinalIgnoreCase)) return "";
        if (t.StartsWith("qr ", StringComparison.OrdinalIgnoreCase)) return t[3..].Trim();
        return null;
    }

    public static Palette.Item Item(string query)
    {
        if (query.Length > 0)
            return new Palette.Item($"Send \"{Trim(query, 50)}\" to your phone", "Shows it as a QR code to scan with your phone's camera", "",
                () => Show(query), Id: Palette.NoPin);
        return new Palette.Item("Send the clipboard to your phone", "Shows what you copied as a QR code · copy a link first", "",
            ShowClipboard);
    }

    /// <summary>For the empty palette and searches like "phone".</summary>
    public static Palette.Item HelpItem() =>
        new("Send the clipboard to your phone", "Shows what you copied as a QR code · or type \"qr \" and some text", "", ShowClipboard,
            "qr code phone send share scan link mobile transfer copy camera");

    static string Trim(string s, int n) => s.Length > n ? s[..n] + "…" : s;

    public static void ShowClipboard()
    {
        string text = "";
        try { if (Clipboard.ContainsText()) text = Clipboard.GetText().Trim(); } catch { }
        if (text.Length == 0)
        {
            (Application.Current as App)?.Notify("Nothing to send", "Copy a link or some text first, then try again.");
            return;
        }
        Show(text);
    }

    public static QrWindow? Show(string text)
    {
        if (text.Length > MaxChars)
        {
            (Application.Current as App)?.Notify("Too long for a QR code", $"Keep it under {MaxChars} characters (that's {text.Length}).");
            return null;
        }
        var w = new QrWindow(text);
        w.ShowCentered();
        return w;
    }

    /// <summary>The QR code as black squares on white, with the usual quiet border.</summary>
    public static DrawingImage Render(string text)
    {
        using var gen = new QRCodeGenerator();
        using var data = gen.CreateQrCode(text, QRCodeGenerator.ECCLevel.M);
        var m = data.ModuleMatrix; // already includes a 4-module quiet zone
        int n = m.Count;
        var g = new GeometryGroup { FillRule = FillRule.Nonzero };
        for (int y = 0; y < n; y++)
            for (int x = 0; x < n; x++)
                if (m[y][x]) g.Children.Add(new RectangleGeometry(new Rect(x, y, 1, 1)));
        var dg = new DrawingGroup();
        dg.Children.Add(new GeometryDrawing(Brushes.White, null, new RectangleGeometry(new Rect(0, 0, n, n))));
        dg.Children.Add(new GeometryDrawing(Brushes.Black, null, g));
        dg.Freeze();
        var img = new DrawingImage(dg);
        img.Freeze();
        return img;
    }
}

internal sealed class QrWindow : Window
{
    bool closing;

    public QrWindow(string text)
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.WidthAndHeight;
        Title = "Knack: send to phone";
        Left = -32000; Top = -32000;
        FontFamily = (FontFamily)Application.Current.FindResource("UiFont");
        var muted = (Brush)Application.Current.FindResource("Muted");
        bool link = Uri.TryCreate(text, UriKind.Absolute, out var u) && u.Scheme is "http" or "https";
        var image = new Image { Source = PhoneQr.Render(text), Width = 340, Height = 340, Stretch = Stretch.Uniform };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.NearestNeighbor);
        RenderOptions.SetEdgeMode(image, EdgeMode.Aliased);
        Content = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0xF2, 0x0A, 0x0A, 0x0A)),
            BorderBrush = (Brush)Application.Current.FindResource("HairlineStrong"),
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(14), Padding = new Thickness(20),
            Child = new StackPanel
            {
                Width = 340,
                Children =
                {
                    new TextBlock { Text = "Scan with your phone's camera", FontSize = 16, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 12) },
                    new Border { CornerRadius = new CornerRadius(8), ClipToBounds = true, Child = image },
                    new TextBlock { Text = text, FontSize = 12, Foreground = muted, Margin = new Thickness(0, 12, 0, 0), TextWrapping = TextWrapping.Wrap,
                                    MaxHeight = 34, TextTrimming = TextTrimming.CharacterEllipsis },
                    new TextBlock { Text = (link ? "Your phone opens the link" : "Your phone shows the text to copy") + " · Esc or click to close",
                                    FontSize = 12, Foreground = muted, Margin = new Thickness(0, 6, 0, 0) },
                },
            },
        };
        KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
        MouseLeftButtonUp += (_, _) => { if (!closing) Close(); };
        Closing += (_, _) => closing = true;
        Deactivated += (_, _) => { if (!closing) Close(); };
    }

    public void ShowCentered()
    {
        Show();
        var hwnd = new WindowInteropHelper(this).Handle;
        Native.GetCursorPos(out var p);
        var info = new Native.MONITORINFOEX { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<Native.MONITORINFOEX>() };
        if (Native.GetMonitorInfo(Native.MonitorFromPoint(p, Native.MONITOR_DEFAULTTONEAREST), ref info))
        {
            var w = info.rcWork;
            Native.SetWindowPos(hwnd, IntPtr.Zero, w.Left + w.Width / 3, w.Top + w.Height / 4, 0, 0, Native.SWP_NOSIZE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
            UpdateLayout();
            Native.GetWindowRect(hwnd, out var r);
            Native.SetWindowPos(hwnd, IntPtr.Zero, w.Left + (w.Width - r.Width) / 2, w.Top + (w.Height - r.Height) / 2, 0, 0,
                Native.SWP_NOSIZE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
        }
        Activate();
    }
}
