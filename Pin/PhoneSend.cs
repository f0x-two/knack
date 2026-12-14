using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace Knack.Tools;

/// <summary>
/// Send a file to your phone: "send budget" finds files, Enter shows a QR code, and the phone's camera opens a download
/// straight from this PC over your Wi-Fi. No cloud, no app, no account. Knack serves only the files you picked, at a
/// random secret address, and stops when the window closes (or after 15 quiet minutes). Also in File Explorer's
/// right-click → Send to → Phone (Knack).
/// </summary>
internal static class PhoneSend
{
    public static readonly Palette.Source Source = new(QueryOf,
        q => q.Length == 0 ? "Recent files…" : $"Looking for files called \"{q}\"…", Fill, PauseMs: 120);

    /// <summary>"send budget" → "budget"; but "send feedback", "send the clipboard", "send a file" stay normal searches.</summary>
    internal static string? QueryOf(string text)
    {
        var rest = Palette.After(text, "send");
        if (rest == null) return null;
        var first = rest.Split(' ', 2)[0].ToLowerInvariant();
        return first is "feedback" or "the" or "clipboard" or "a" or "to" or "file" or "files" ? null : rest;
    }

    static void Fill(string q, Action<List<Palette.Item>> push, CancellationToken cancel)
    {
        var hits = (q.Length == 0 ? FileSearch.Recent() : FileSearch.Find(q, cancel)).Where(h => !h.Folder).Take(40).ToList();
        var rows = new List<Palette.Item>
        {
            Palette.Info(q.Length == 0 ? "Send a file to your phone · recent files" : $"Send a file to your phone · \"{q}\"",
                "Enter shows a QR code · your phone downloads it over Wi-Fi, straight from this PC"),
        };
        foreach (var h in hits)
        {
            var path = h.Path;
            long size = 0;
            try { size = new FileInfo(path).Length; } catch { }
            var dir = Path.GetDirectoryName(path) ?? "";
            rows.Add(new Palette.Item(Path.GetFileName(path), $"{SpaceFinder.Size(size)} · {dir} · {FileSearch.Ago(h.Modified)}", "",
                () => Open(new[] { path }), "send phone " + path, Id: Palette.NoPin, Alt: () => FileSearch.ShowInFolder(path)));
        }
        if (hits.Count == 0) rows.Add(Palette.Info(q.Length == 0 ? "No recent files" : $"No files called \"{q}\"", "Or right-click a file in File Explorer → Send to → Phone (Knack)"));
        push(rows);
    }

    // ---- serving ----

    static SendWindow? open;

    /// <summary>Show the QR window for these files (a second call while one is open replaces it).</summary>
    public static void Open(IReadOnlyList<string> paths)
    {
        var files = paths.Where(File.Exists).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (files.Count == 0) { Palette.Tell("Nothing to send", paths.Any(Directory.Exists) ? "Folders can't be sent: zip it first, then send the zip" : "That file isn't there any more"); return; }
        var ip = LanAddress();
        if (ip == null) { Palette.Tell("No Wi-Fi or network", "Connect this PC to the same network as your phone"); return; }
        open?.Close();
        Server server;
        try { server = new Server(files, ip); }
        catch (Exception e) { Palette.Tell("Couldn't start sending", e.Message); return; }
        open = new SendWindow(server);
        open.Closed += (_, _) => { server.Dispose(); open = null; };
        open.ShowCentered();
    }

    /// <summary>This PC's address on the home network: an up, non-virtual adapter with a gateway, private range first.</summary>
    internal static IPAddress? LanAddress()
    {
        var found = new List<(IPAddress Ip, int Rank)>();
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
            var desc = (nic.Description + " " + nic.Name).ToLowerInvariant();
            if (new[] { "virtual", "vmware", "hyper-v", "vethernet", "tailscale", "wireguard", "vpn", "bluetooth", "loopback", "zerotier" }.Any(desc.Contains)) continue;
            var props = nic.GetIPProperties();
            bool gateway = props.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any));
            foreach (var u in props.UnicastAddresses.Where(u => u.Address.AddressFamily == AddressFamily.InterNetwork))
            {
                var b = u.Address.GetAddressBytes();
                bool priv = b[0] == 192 && b[1] == 168 || b[0] == 10 || b[0] == 172 && b[1] >= 16 && b[1] <= 31;
                if (b[0] == 169 || b[0] == 127) continue;
                found.Add((u.Address, (priv ? 0 : 2) + (gateway ? 0 : 1) + (nic.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 ? 0 : 0)));
            }
        }
        return found.OrderBy(f => f.Rank).Select(f => f.Ip).FirstOrDefault();
    }

    /// <summary>A tiny download server: one secret address, only the picked files, GET only, stops when disposed.</summary>
    internal sealed class Server : IDisposable
    {
        readonly TcpListener listener;
        readonly CancellationTokenSource stop = new();
        public readonly List<string> Files;
        public readonly string Token = Convert.ToHexString(RandomNumberGenerator.GetBytes(12)).ToLowerInvariant();
        public string Url { get; }
        /// <summary>(file index, bytes sent, total, finished) as a download goes; from a background thread.</summary>
        public event Action<int, long, long, bool>? Progress;
        public DateTime LastActivity { get; private set; } = DateTime.Now;

        /// <param name="bind">Where to listen: every network by default (the phone is on Wi-Fi); tests use loopback.</param>
        public Server(List<string> files, IPAddress ip, int port = 0, IPAddress? bind = null)
        {
            Files = files;
            listener = new TcpListener(bind ?? IPAddress.Any, port);
            listener.Start();
            int p = ((IPEndPoint)listener.LocalEndpoint).Port;
            Url = files.Count == 1 ? $"http://{ip}:{p}/{Token}/{Uri.EscapeDataString(Path.GetFileName(files[0]))}" : $"http://{ip}:{p}/{Token}/";
            _ = Task.Run(Accept);
        }

        async Task Accept()
        {
            while (!stop.IsCancellationRequested)
            {
                TcpClient client;
                try { client = await listener.AcceptTcpClientAsync(stop.Token); } catch { return; }
                _ = Task.Run(() => Handle(client));
            }
        }

        async Task Handle(TcpClient client)
        {
            using var _ = client;
            try
            {
                client.ReceiveTimeout = 15000;
                var stream = client.GetStream();
                var head = await ReadHead(stream);
                if (head == null) return;
                var first = head.Split("\r\n")[0].Split(' ');
                if (first.Length < 2 || first[0] is not ("GET" or "HEAD")) { await Reply(stream, 405, "text/plain", "Only downloads here"); return; }
                LastActivity = DateTime.Now;
                var parts = first[1].Split('?')[0].Trim('/').Split('/', 2);
                if (parts.Length == 0 || !CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(parts[0]), Encoding.ASCII.GetBytes(Token)))
                { await Reply(stream, 404, "text/plain", "Not here"); return; }
                if (parts.Length == 1 || parts[1].Length == 0) { await Reply(stream, 200, "text/html; charset=utf-8", Page(), first[0] == "HEAD"); return; }
                var name = Uri.UnescapeDataString(parts[1]);
                int index = Files.FindIndex(f => Path.GetFileName(f).Equals(name, StringComparison.OrdinalIgnoreCase));
                if (index < 0) { await Reply(stream, 404, "text/plain", "Not here"); return; }
                await SendFile(stream, index, first[0] == "HEAD");
            }
            catch { }
        }

        static async Task<string?> ReadHead(NetworkStream s)
        {
            var buf = new byte[8192];
            int n = 0;
            while (n < buf.Length)
            {
                int r = await s.ReadAsync(buf.AsMemory(n, buf.Length - n));
                if (r == 0) return null;
                n += r;
                var text = Encoding.ASCII.GetString(buf, 0, n);
                if (text.Contains("\r\n\r\n")) return text;
            }
            return null;
        }

        string Page()
        {
            var sb = new StringBuilder("<!doctype html><meta name=viewport content='width=device-width,initial-scale=1'><title>From your PC</title>" +
                "<body style='font-family:system-ui;background:#000;color:#eee;padding:20px'><h2>From your PC</h2>");
            foreach (var f in Files)
            {
                long size = 0; try { size = new FileInfo(f).Length; } catch { }
                var n = Path.GetFileName(f);
                sb.Append($"<p><a style='color:#F28C28;font-size:20px' href='/{Token}/{Uri.EscapeDataString(n)}'>{WebUtility.HtmlEncode(n)}</a><br><small>{SpaceFinder.Size(size)}</small></p>");
            }
            return sb.ToString();
        }

        static async Task Reply(NetworkStream s, int code, string type, string body, bool headOnly = false)
        {
            var bytes = Encoding.UTF8.GetBytes(body);
            var head = $"HTTP/1.1 {code} {(code == 200 ? "OK" : code == 404 ? "Not Found" : "Method Not Allowed")}\r\nContent-Type: {type}\r\nContent-Length: {bytes.Length}\r\nConnection: close\r\n\r\n";
            await s.WriteAsync(Encoding.ASCII.GetBytes(head));
            if (!headOnly) await s.WriteAsync(bytes);
        }

        async Task SendFile(NetworkStream s, int index, bool headOnly)
        {
            var path = Files[index];
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16, useAsync: true);
            long total = fs.Length;
            var name = Path.GetFileName(path);
            var ascii = new string(name.Select(c => c < 128 && c != '"' && c != '\\' ? c : '_').ToArray());
            var head = "HTTP/1.1 200 OK\r\nContent-Type: application/octet-stream\r\n" +
                       $"Content-Disposition: attachment; filename=\"{ascii}\"; filename*=UTF-8''{Uri.EscapeDataString(name)}\r\n" +
                       $"Content-Length: {total}\r\nCache-Control: no-store\r\nConnection: close\r\n\r\n";
            await s.WriteAsync(Encoding.ASCII.GetBytes(head));
            if (headOnly) return;
            var buf = new byte[1 << 16];
            long sent = 0;
            var tick = DateTime.MinValue;
            int r;
            while ((r = await fs.ReadAsync(buf, stop.Token)) > 0)
            {
                await s.WriteAsync(buf.AsMemory(0, r), stop.Token);
                sent += r;
                LastActivity = DateTime.Now;
                if (DateTime.Now - tick > TimeSpan.FromMilliseconds(200)) { tick = DateTime.Now; Progress?.Invoke(index, sent, total, false); }
            }
            Progress?.Invoke(index, sent, total, sent == total);
        }

        public void Dispose()
        {
            stop.Cancel();
            try { listener.Stop(); } catch { }
        }
    }

    // ---- Explorer's Send to ----

    const string SendToName = "Phone (Knack).lnk";

    /// <summary>Adds "Phone (Knack)" to File Explorer's right-click → Send to (kept up to date with the exe path).</summary>
    public static void RegisterSendTo(string exe)
    {
        try
        {
            var lnk = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.SendTo), SendToName);
            Installer.CreateShortcut(lnk, exe, "Send to your phone with a QR code", "--send");
        }
        catch { }
    }

    public static void RemoveSendTo()
    {
        try { File.Delete(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.SendTo), SendToName)); } catch { }
    }
}

/// <summary>The QR window for a file send: stays up (it's serving) until Esc, Stop or 15 quiet minutes.</summary>
internal sealed class SendWindow : Window
{
    readonly PhoneSend.Server server;
    readonly TextBlock status = new() { FontSize = 13, Margin = new Thickness(0, 10, 0, 0), TextWrapping = TextWrapping.Wrap };
    readonly Border bar = new() { Height = 4, CornerRadius = new CornerRadius(2), HorizontalAlignment = HorizontalAlignment.Left, Width = 0 };
    readonly System.Windows.Threading.DispatcherTimer idle = new() { Interval = TimeSpan.FromSeconds(30) };
    readonly HashSet<int> done = new();
    DateTime started = DateTime.Now;

    public SendWindow(PhoneSend.Server server)
    {
        this.server = server;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = true;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.WidthAndHeight;
        Title = "Knack: send to phone";
        Left = -32000; Top = -32000;
        FontFamily = (FontFamily)Application.Current.FindResource("UiFont");
        var muted = (Brush)Application.Current.FindResource("Muted");
        var accent = (Brush)Application.Current.FindResource("Accent");
        bar.Background = accent;
        var image = new Image { Source = PhoneQr.Render(server.Url), Width = 320, Height = 320, Stretch = Stretch.Uniform };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.NearestNeighbor);
        RenderOptions.SetEdgeMode(image, EdgeMode.Aliased);
        long total = server.Files.Sum(f => { try { return new FileInfo(f).Length; } catch { return 0L; } });
        var what = server.Files.Count == 1 ? Path.GetFileName(server.Files[0]) : $"{server.Files.Count} files";
        status.Text = "Waiting for your phone… (it must be on the same Wi-Fi)";
        status.Foreground = muted;
        var stopButton = new Border
        {
            CornerRadius = new CornerRadius(8), Padding = new Thickness(14, 7, 14, 7), Margin = new Thickness(0, 14, 0, 0), Cursor = Cursors.Hand,
            HorizontalAlignment = HorizontalAlignment.Left, BorderBrush = muted, BorderThickness = new Thickness(1),
            Background = (Brush)Application.Current.FindResource("Glass"),
            Child = new TextBlock { Text = "Stop sending  ·  Esc", FontSize = 13 },
        };
        stopButton.MouseLeftButtonUp += (_, _) => Close();
        Content = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0xF2, 0x0A, 0x0A, 0x0A)),
            BorderBrush = (Brush)Application.Current.FindResource("HairlineStrong"),
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(14), Padding = new Thickness(20),
            Child = new StackPanel
            {
                Width = 320,
                Children =
                {
                    new TextBlock { Text = "Scan to download on your phone", FontSize = 16, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 4) },
                    new TextBlock { Text = $"{what} · {SpaceFinder.Size(total)}", FontSize = 13, Foreground = muted, Margin = new Thickness(0, 0, 0, 12), TextTrimming = TextTrimming.CharacterEllipsis },
                    new Border { CornerRadius = new CornerRadius(8), ClipToBounds = true, Child = image },
                    status,
                    new Border { Margin = new Thickness(0, 8, 0, 0), Height = 4, CornerRadius = new CornerRadius(2), Background = (Brush)Application.Current.FindResource("Glass"), Child = bar },
                    new TextBlock { Text = "Straight from this PC over your network · nothing goes to the cloud · only while this window is open",
                                    FontSize = 11, Foreground = muted, Margin = new Thickness(0, 10, 0, 0), TextWrapping = TextWrapping.Wrap },
                    stopButton,
                },
            },
        };
        server.Progress += (i, sent, size, finished) => Dispatcher.BeginInvoke(() => ShowProgress(i, sent, size, finished));
        KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
        idle.Tick += (_, _) => { if (DateTime.Now - server.LastActivity > TimeSpan.FromMinutes(15) && DateTime.Now - started > TimeSpan.FromMinutes(15)) Close(); };
        idle.Start();
        Closed += (_, _) => idle.Stop();
    }

    DateTime speedFrom = DateTime.Now;
    long speedBytes;

    void ShowProgress(int index, long sent, long size, bool finished)
    {
        var accent = (Brush)Application.Current.FindResource("Accent");
        double share = size > 0 ? (double)sent / size : 1;
        bar.Width = 320 * Math.Clamp(share, 0, 1);
        var name = Path.GetFileName(server.Files[index]);
        if (finished)
        {
            done.Add(index);
            bool all = done.Count == server.Files.Count;
            status.Text = all ? (server.Files.Count == 1 ? "Sent ✓ · it's in your phone's Downloads" : "All sent ✓ · they're in your phone's Downloads")
                              : $"Sent {name} ✓ · {done.Count} of {server.Files.Count}";
            status.Foreground = (Brush)Application.Current.FindResource("Green");
            speedBytes = 0; speedFrom = DateTime.Now;
            return;
        }
        if (sent < speedBytes) { speedBytes = 0; speedFrom = DateTime.Now; } // a new download started (phones sometimes ask twice)
        var secs = (DateTime.Now - speedFrom).TotalSeconds;
        var speed = secs > 0.5 ? (sent - speedBytes) / secs : 0;
        status.Text = $"Sending {(server.Files.Count > 1 ? name + " · " : "")}{share * 100:0}% · {SpaceFinder.Size(sent)} of {SpaceFinder.Size(size)}" +
                      (speed > 0 ? $" · {SpaceFinder.Size((long)speed)}/s" : "");
        status.Foreground = accent;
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
