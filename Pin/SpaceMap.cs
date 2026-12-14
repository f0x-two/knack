using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Enumeration;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Knack.Tools;

/// <summary>
/// Space map: a folder or drive drawn as boxes, like WinDirStat. Each box is a folder or file, sized by what it holds,
/// three levels deep, coloured by the top-level folder it's in. Click a box to go into it, right-click opens it in File
/// Explorer, Backspace (or the mouse's back button) goes up. Measuring runs in the background and the map fills in as
/// each folder finishes; it's remembered for ten minutes (and the space finder in the palette reuses the sizes).
/// Read-only: nothing is deleted from here.
/// </summary>
internal sealed class SpaceMap : ToolWindow
{
    static SpaceMap? open;

    public static void Open(string? dir)
    {
        dir ??= SettingsStore.Demo ? @"C:\" : System.IO.Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\";
        if (open != null) { open.Go(dir); open.Activate(); return; }
        open = new SpaceMap(dir);
        open.Closed += (_, _) => open = null;
        open.Show();
        open.Activate();
    }

    // ---- the tree ----

    internal sealed class Node
    {
        public required string Path, Name;
        public bool Folder, Rest;
        public long Bytes;
        public List<Node> Kids = new();
        public Node? Parent;
    }

    sealed record Scanned(Node Node, int Levels, DateTime When);
    static readonly ConcurrentDictionary<string, Scanned> trees = new(StringComparer.OrdinalIgnoreCase);
    static readonly TimeSpan Fresh = TimeSpan.FromMinutes(10);
    const int Levels = 3; // boxes inside boxes inside boxes
    const int MaxKids = 150; // per folder; the rest become one "smaller items" box
    const long MinFile = 4L << 20; // files smaller than this are drawn together as "other files"

    static readonly EnumerationOptions Deep = new()
    {
        RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint, ReturnSpecialDirectories = false,
    };
    static readonly EnumerationOptions Shallow = new() { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };

    static string NameOf(string path) { var n = System.IO.Path.GetFileName(path.TrimEnd('\\')); return n.Length > 0 ? n : path; }

    internal static string SizeText(long bytes) => SpaceFinder.Size(bytes);

    /// <summary>One folder, with <paramref name="levels"/> levels of boxes inside it, from a single pass over every file under it.</summary>
    internal static Node ScanFolder(string dir, int levels, CancellationToken cancel)
    {
        var root = new Node { Path = dir, Name = NameOf(dir), Folder = true };
        var dirs = new Dictionary<string, Node>(StringComparer.OrdinalIgnoreCase) { [dir.TrimEnd('\\')] = root };
        int baseLen = dir.TrimEnd('\\').Length + 1;
        var files = new FileSystemEnumerable<(string Dir, string Name, long Len)>(dir,
            (ref FileSystemEntry e) => (e.Directory.ToString(), e.FileName.ToString(), e.Length), Deep) { ShouldIncludePredicate = (ref FileSystemEntry e) => !e.IsDirectory };
        Node DirNode(string path)
        {
            if (dirs.TryGetValue(path, out var n)) return n;
            var parent = DirNode(System.IO.Path.GetDirectoryName(path)!);
            n = new Node { Path = path, Name = NameOf(path), Folder = true, Parent = parent };
            parent.Kids.Add(n);
            return dirs[path] = n;
        }
        foreach (var (d, name, len) in files)
        {
            cancel.ThrowIfCancellationRequested();
            // The folder this file counts towards: its own, or its ancestor at the deepest level drawn.
            string key = d.TrimEnd('\\');
            int depth = key.Length < baseLen ? 0 : key[(baseLen - 1)..].Count(c => c == '\\');
            if (depth > levels)
            {
                int cut = key.Length, seen = 0;
                for (int i = baseLen - 1; i < key.Length; i++) if (key[i] == '\\' && ++seen == levels + 1) { cut = i; break; }
                key = key[..cut];
                depth = levels;
            }
            var node = DirNode(key);
            for (var n = node; n != null; n = n.Parent) n.Bytes += len;
            if (depth < levels && len >= MinFile && key == d.TrimEnd('\\'))
                node.Kids.Add(new Node { Path = System.IO.Path.Combine(d, name), Name = name, Bytes = len, Parent = node });
        }
        // Empty folders still show up (as nothing) and folders with files too small to draw get an "other files" box.
        Tidy(root);
        return root;
    }

    static void Tidy(Node n)
    {
        if (!n.Folder) return;
        foreach (var k in n.Kids) Tidy(k);
        long kids = n.Kids.Sum(k => k.Bytes);
        if (n.Kids.Count > 0 && n.Bytes - kids > 0)
            n.Kids.Add(new Node { Path = n.Path, Name = "Other files", Bytes = n.Bytes - kids, Rest = true, Parent = n });
        n.Kids.Sort((a, b) => b.Bytes.CompareTo(a.Bytes));
        if (n.Kids.Count > MaxKids)
        {
            var small = n.Kids.Skip(MaxKids - 1).ToList();
            n.Kids = n.Kids.Take(MaxKids - 1).ToList();
            n.Kids.Add(new Node { Path = n.Path, Name = $"{small.Count} smaller items", Bytes = small.Sum(s => s.Bytes), Rest = true, Parent = n });
        }
        n.Kids.RemoveAll(k => k.Bytes <= 0);
    }

    // ---- the window ----

    string dir;
    Node? root;
    CancellationTokenSource? scan;
    string progress = "";
    readonly TreemapView view = new();
    readonly Canvas overlay = new() { IsHitTestVisible = false };
    readonly Rectangle hover = new() { Stroke = Brushes.White, StrokeThickness = 2, Visibility = Visibility.Collapsed };
    readonly TextBlock where = new() { FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis };
    readonly TextBlock status = new() { FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis };
    readonly Button up = new() { Content = "↑ Up", Padding = new Thickness(10, 3, 10, 3), Margin = new Thickness(0, 0, 8, 0), ToolTip = "Up a folder (Backspace)" };

    internal SpaceMap(string dir, bool demo = false) : base("Space map", 1180, 760)
    {
        this.dir = dir;
        status.Foreground = (Brush)Application.Current.FindResource("Muted");
        overlay.Children.Add(hover);
        var drives = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var d in DriveNames())
        {
            var b = new Button { Content = d.TrimEnd('\\'), Padding = new Thickness(10, 3, 10, 3), Margin = new Thickness(4, 0, 0, 0), ToolTip = $"Map {d}" };
            b.Click += (_, _) => Go(d);
            drives.Children.Add(b);
        }
        var explorer = new Button { Content = "Open in File Explorer", Padding = new Thickness(10, 3, 10, 3), Margin = new Thickness(12, 0, 0, 0) };
        explorer.Click += (_, _) => OpenInExplorer(this.dir, false);
        HeaderExtras.Children.Add(drives);
        HeaderExtras.Children.Add(explorer);
        up.Click += (_, _) => GoUp();

        var top = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        DockPanel.SetDock(up, Dock.Left);
        top.Children.Add(up);
        top.Children.Add(where);
        where.VerticalAlignment = VerticalAlignment.Center;
        var mapArea = new Grid { ClipToBounds = true, Children = { view, overlay } };
        status.Margin = new Thickness(0, 8, 0, 0);
        var body = new DockPanel();
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(status, Dock.Bottom);
        body.Children.Add(top);
        body.Children.Add(status);
        body.Children.Add(mapArea);
        Body.Content = body;

        view.MouseMove += (_, e) => Hover(e.GetPosition(view));
        view.MouseLeave += (_, _) => { hover.Visibility = Visibility.Collapsed; ShowStatus(null); };
        view.MouseLeftButtonUp += (_, e) => { if (view.HitAt(e.GetPosition(view)) is { } n) Enter(n); };
        view.MouseRightButtonUp += (_, e) => { if (view.HitAt(e.GetPosition(view)) is { } n) OpenInExplorer(n.Path, !n.Folder); e.Handled = true; };
        MouseUp += (_, e) => { if (e.ChangedButton == MouseButton.XButton1) GoUp(); };
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Back) { GoUp(); e.Handled = true; } };
        Closed += (_, _) => scan?.Cancel();

        if (demo || SettingsStore.Demo) { ShowTree(Demo(dir), ""); return; }
        Go(dir);
    }

    static IEnumerable<string> DriveNames() => SettingsStore.Demo ? new[] { @"C:\", @"D:\" }
        : DriveInfo.GetDrives().Where(d => d.DriveType is DriveType.Fixed or DriveType.Removable && d.IsReady).Select(d => d.Name);

    void GoUp()
    {
        var parent = System.IO.Path.GetDirectoryName(dir.TrimEnd('\\'));
        if (parent != null) Go(parent.Length == 2 ? parent + "\\" : parent);
    }

    /// <summary>Click: go into a folder; a file or an "other files" box goes into the folder it's in.</summary>
    void Enter(Node n)
    {
        var target = n.Folder && !n.Rest ? n : n.Parent;
        if (target == null || target.Path.Equals(dir, StringComparison.OrdinalIgnoreCase)) return;
        if (SettingsStore.Demo) { dir = target.Path; ShowTree(target, ""); return; }
        Go(target.Path, target);
    }

    /// <summary>Show a folder: straight away from what's known (a box already measured, or the last scan), then
    /// measured properly in the background.</summary>
    internal void Go(string path, Node? known = null)
    {
        dir = path.Length == 2 ? path + "\\" : path;
        scan?.Cancel();
        if (SettingsStore.Demo) { ShowTree(Demo(dir), ""); return; }
        if (!Directory.Exists(dir)) { where.Text = $"There's no folder {dir}"; return; }
        if (trees.TryGetValue(dir, out var s) && DateTime.Now - s.When < Fresh && s.Levels >= Levels) { ShowTree(s.Node, ""); return; }
        ShowTree(known ?? new Node { Path = dir, Name = NameOf(dir), Folder = true }, "measuring…");
        var cts = scan = new CancellationTokenSource();
        string scanning = dir;
        Task.Run(() => Scan(scanning, cts.Token));
    }

    /// <summary>Each folder inside is scanned on its own (four at a time), so the map fills in as they finish.</summary>
    void Scan(string folder, CancellationToken cancel)
    {
        List<string> subs;
        List<FileInfo> files;
        try
        {
            subs = Directory.EnumerateDirectories(folder, "*", Shallow).ToList();
            files = new DirectoryInfo(folder).EnumerateFiles("*", Shallow).ToList();
        }
        catch { Dispatcher.BeginInvoke(() => where.Text = $"Knack can't look inside {folder}"); return; }

        var done = new ConcurrentDictionary<string, Node>(StringComparer.OrdinalIgnoreCase);
        long last = 0;
        void Publish(bool final)
        {
            long now = Environment.TickCount64;
            if (!final && now - Interlocked.Read(ref last) < 350) return;
            Interlocked.Exchange(ref last, now);
            var tree = new Node { Path = folder, Name = NameOf(folder), Folder = true };
            foreach (var n in done.Values) { var copy = n; copy.Parent = tree; tree.Kids.Add(copy); }
            foreach (var f in files)
                if (f.Length > 0) tree.Kids.Add(new Node { Path = f.FullName, Name = f.Name, Bytes = f.Length, Parent = tree });
            tree.Bytes = tree.Kids.Sum(k => k.Bytes);
            // Root-level small files: together, like everywhere else.
            var small = tree.Kids.Where(k => !k.Folder && k.Bytes < MinFile).ToList();
            if (small.Count > 1)
            {
                tree.Kids.RemoveAll(small.Contains);
                tree.Kids.Add(new Node { Path = folder, Name = "Other files", Bytes = small.Sum(k => k.Bytes), Rest = true, Parent = tree });
            }
            tree.Kids.Sort((a, b) => b.Bytes.CompareTo(a.Bytes));
            string note = final ? "" : $"measuring {done.Count} of {subs.Count} folders…";
            if (final) trees[folder] = new Scanned(tree, Levels, DateTime.Now);
            Dispatcher.BeginInvoke(() => { if (!cancel.IsCancellationRequested && dir.Equals(folder, StringComparison.OrdinalIgnoreCase)) ShowTree(tree, note); });
        }
        try
        {
            Parallel.ForEach(subs, new ParallelOptions { MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount / 2, 4, 8), CancellationToken = cancel }, s =>
            {
                Node n;
                try { n = ScanFolder(s, Levels - 1, cancel); } catch (OperationCanceledException) { throw; } catch { n = new Node { Path = s, Name = NameOf(s), Folder = true }; }
                done[s] = n;
                trees[s] = new Scanned(n, Levels - 1, DateTime.Now);
                SpaceFinder.Remember(s, n.Bytes);
                foreach (var k in n.Kids.Where(k => k.Folder && !k.Rest)) SpaceFinder.Remember(k.Path, k.Bytes);
                Publish(false);
            });
        }
        catch (OperationCanceledException) { return; }
        catch (AggregateException) when (cancel.IsCancellationRequested) { return; }
        SpaceFinder.Remember(folder, done.Values.Sum(n => n.Bytes) + files.Sum(f => f.Length));
        Publish(true);
    }

    void ShowTree(Node tree, string note)
    {
        root = tree;
        progress = note;
        up.IsEnabled = System.IO.Path.GetDirectoryName(dir.TrimEnd('\\')) != null;
        where.Text = $"{dir}   ·   {SpaceFinder.Size(tree.Bytes)}{(note.Length > 0 ? "   ·   " + note : "")}";
        hover.Visibility = Visibility.Collapsed;
        view.Show(tree);
        ShowStatus(null);
    }

    void Hover(Point p)
    {
        var n = view.HitAt(p);
        if (n == null || view.RectOf(n) is not { } r) { hover.Visibility = Visibility.Collapsed; ShowStatus(null); return; }
        hover.Visibility = Visibility.Visible;
        Canvas.SetLeft(hover, r.X); Canvas.SetTop(hover, r.Y);
        hover.Width = Math.Max(2, r.Width); hover.Height = Math.Max(2, r.Height);
        ShowStatus(n);
    }

    void ShowStatus(Node? n)
    {
        const string help = "Click goes in · right-click opens it in File Explorer · Backspace goes up";
        if (n == null || root == null) { status.Text = help; return; }
        double pct = root.Bytes > 0 ? 100.0 * n.Bytes / root.Bytes : 0;
        string what = n.Rest ? $"{n.Name} in {n.Path}" : n.Path;
        status.Text = $"{what}   ·   {SpaceFinder.Size(n.Bytes)}   ·   {pct:0.#}% of this map   ·   {help}";
    }

    static void OpenInExplorer(string path, bool select)
    {
        if (SettingsStore.Demo) return;
        try
        {
            var args = select ? $"/select,\"{path}\"" : $"\"{path}\"";
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", args) { UseShellExecute = false });
        }
        catch { }
    }

    /// <summary>A made-up drive for screenshots and --demo: nothing from this PC.</summary>
    internal static Node Demo(string dir)
    {
        var rnd = new Random(dir.Length * 31 + dir.Sum(c => c));
        var top = new (string Name, long GB)[] { ("Games", 520), ("Users", 210), ("Windows", 38), ("Program Files", 44), ("Program Files (x86)", 18), ("ProgramData", 12), ("Videos", 96) };
        string[] words = { "Steam", "Library", "Cache", "Projects", "Photos", "Backups", "Mods", "Downloads", "Music", "Shaders", "Saves", "Logs", "Assets", "Builds" };
        Node Make(string path, long bytes, int depth, Node? parent)
        {
            var n = new Node { Path = path, Name = NameOf(path), Folder = true, Bytes = bytes, Parent = parent };
            if (depth == 0) return n;
            long left = bytes;
            int count = rnd.Next(3, 9);
            for (int i = 0; i < count && left > 0; i++)
            {
                long b = i == count - 1 ? left : (long)(left * (0.25 + rnd.NextDouble() * 0.35));
                left -= b;
                bool file = depth == 1 && rnd.NextDouble() < 0.3;
                var name = file ? $"{words[rnd.Next(words.Length)].ToLowerInvariant()}{i}.pak" : $"{words[rnd.Next(words.Length)]} {i + 1}";
                n.Kids.Add(file ? new Node { Path = System.IO.Path.Combine(path, name), Name = name, Bytes = b, Parent = n } : Make(System.IO.Path.Combine(path, name), b, depth - 1, n));
            }
            n.Kids.Sort((a, b) => b.Bytes.CompareTo(a.Bytes));
            return n;
        }
        var root = new Node { Path = dir, Name = NameOf(dir), Folder = true };
        foreach (var (name, gb) in top) root.Kids.Add(Make(System.IO.Path.Combine(dir, name), gb << 30, 2, root));
        root.Kids.Add(new Node { Path = System.IO.Path.Combine(dir, "pagefile.sys"), Name = "pagefile.sys", Bytes = 24L << 30, Parent = root });
        root.Kids.Sort((a, b) => b.Bytes.CompareTo(a.Bytes));
        root.Bytes = root.Kids.Sum(k => k.Bytes);
        return root;
    }
}

/// <summary>Draws the boxes (squarified, so they stay close to square) with a soft cushion shading, and finds the box
/// under the mouse.</summary>
internal sealed class TreemapView : FrameworkElement
{
    SpaceMap.Node? root;
    readonly List<(Rect Rect, SpaceMap.Node Node)> boxes = new(); // drawn order: parents before children
    static readonly Typeface Face = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
    static readonly Typeface Bold = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
    static readonly Dictionary<(int, int), Brush> cushions = new();

    public TreemapView() { SizeChanged += (_, _) => InvalidateVisual(); }

    public void Show(SpaceMap.Node node) { root = node; InvalidateVisual(); }

    public SpaceMap.Node? HitAt(Point p)
    {
        for (int i = boxes.Count - 1; i >= 0; i--)
            if (boxes[i].Rect.Contains(p) && boxes[i].Node != root) return boxes[i].Node;
        return null;
    }

    public Rect? RectOf(SpaceMap.Node n) { foreach (var b in boxes) if (b.Node == n) return b.Rect; return null; }

    /// <summary>Lit from the top left, darker at the edges: the WinDirStat look.</summary>
    static Brush Cushion(int colour, int shade)
    {
        if (cushions.TryGetValue((colour, shade), out var b)) return b;
        var c = colour < 0 ? Charts.Other : Charts.Series[colour % Charts.Series.Length];
        double k = shade switch { 0 => 1.0, 1 => 0.82, 2 => 0.68, _ => 0.55 };
        Color Scale(double f) => Color.FromRgb((byte)Math.Clamp(c.R * k * f, 0, 255), (byte)Math.Clamp(c.G * k * f, 0, 255), (byte)Math.Clamp(c.B * k * f, 0, 255));
        var g = new RadialGradientBrush { GradientOrigin = new Point(0.3, 0.25), Center = new Point(0.4, 0.35), RadiusX = 0.9, RadiusY = 0.9 };
        g.GradientStops.Add(new GradientStop(Scale(1.35), 0));
        g.GradientStops.Add(new GradientStop(Scale(0.95), 0.55));
        g.GradientStops.Add(new GradientStop(Scale(0.45), 1));
        g.Freeze();
        return cushions[(colour, shade)] = g;
    }

    static readonly Brush Frame = Charts.Brush(Colors.White, 0x10);
    static readonly Pen Gap = new(Brushes.Black, 1);
    static readonly Brush Text = Brushes.White;
    static readonly Brush TextShadow = Charts.Brush(Colors.Black, 0xA0);

    protected override void OnRender(DrawingContext dc)
    {
        boxes.Clear();
        var area = new Rect(0, 0, ActualWidth, ActualHeight);
        dc.DrawRectangle(Brushes.Black, null, area);
        if (root == null) return;
        if (root.Bytes <= 0 || root.Kids.Count == 0)
        {
            Label(dc, root.Bytes <= 0 ? "Measuring…" : "Nothing inside to draw", new Rect(10, 10, 400, 30), Bold, 14);
            return;
        }
        boxes.Add((area, root));
        int i = 0;
        foreach (var (kid, r) in Squarify(root.Kids, area)) DrawNode(dc, kid, r, 1, kid.Rest ? -1 : i++);
    }

    void DrawNode(DrawingContext dc, SpaceMap.Node n, Rect r, int depth, int colour)
    {
        if (r.Width < 1 || r.Height < 1) return;
        boxes.Add((r, n));
        bool frame = n.Folder && n.Kids.Count > 0 && r.Width >= 24 && r.Height >= 24;
        if (!frame)
        {
            dc.DrawRectangle(Cushion(n.Rest ? -1 : colour, n.Folder ? depth : depth + 1), Gap, r);
            if (r.Width >= 70 && r.Height >= 30)
            {
                Label(dc, n.Name, new Rect(r.X + 5, r.Y + 3, r.Width - 10, 16), Face, 11);
                Label(dc, SpaceMap.SizeText(n.Bytes), new Rect(r.X + 5, r.Y + 17, r.Width - 10, 16), Face, 10);
            }
            return;
        }
        // A folder with boxes inside: a frame, a title strip when there's room, then its contents.
        dc.DrawRectangle(Cushion(colour, Math.Min(3, depth + 1)), Gap, r);
        dc.DrawRectangle(Frame, null, r);
        double head = r.Width >= 80 && r.Height >= 60 ? 17 : 0;
        if (head > 0) Label(dc, $"{n.Name}  ·  {SpaceMap.SizeText(n.Bytes)}", new Rect(r.X + 5, r.Y + 2, r.Width - 10, 15), depth == 1 ? Bold : Face, 11);
        var inner = new Rect(r.X + 2, r.Y + 2 + head, Math.Max(0, r.Width - 4), Math.Max(0, r.Height - 4 - head));
        foreach (var (kid, kr) in Squarify(n.Kids, inner)) DrawNode(dc, kid, kr, depth + 1, colour);
    }

    void Label(DrawingContext dc, string text, Rect r, Typeface face, double size)
    {
        if (r.Width < 12) return;
        var ft = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, face, size, Text, VisualTreeHelper.GetDpi(this).PixelsPerDip)
        { MaxTextWidth = r.Width, MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis };
        dc.PushClip(new RectangleGeometry(r));
        ft.SetForegroundBrush(TextShadow);
        dc.DrawText(ft, new Point(r.X + 1, r.Y + 1));
        ft.SetForegroundBrush(Text);
        dc.DrawText(ft, new Point(r.X, r.Y));
        dc.Pop();
    }

    /// <summary>Squarified treemap (Bruls, Huizing, van Wijk): fills rows along the short side while that keeps the
    /// boxes closer to square. <paramref name="kids"/> are biggest first.</summary>
    internal static List<(SpaceMap.Node, Rect)> Squarify(List<SpaceMap.Node> kids, Rect r)
    {
        var result = new List<(SpaceMap.Node, Rect)>();
        var list = kids.Where(k => k.Bytes > 0).ToList();
        double total = list.Sum(k => (double)k.Bytes);
        if (total <= 0 || r.Width <= 0 || r.Height <= 0) return result;
        double scale = r.Width * r.Height / total;
        int i = 0;
        while (i < list.Count && r.Width > 0.5 && r.Height > 0.5)
        {
            double side = Math.Min(r.Width, r.Height);
            int j = i;
            double sum = 0, best = double.MaxValue;
            while (j < list.Count)
            {
                double a = list[j].Bytes * scale, s2 = sum + a;
                double maxA = list[i].Bytes * scale, minA = a;
                double worst = Math.Max(side * side * maxA / (s2 * s2), s2 * s2 / (side * side * minA));
                if (j > i && worst > best) break;
                best = worst; sum = s2; j++;
            }
            if (r.Width >= r.Height)
            {
                double w = Math.Min(r.Width, sum / r.Height), y = r.Y;
                for (int k = i; k < j; k++) { double h = list[k].Bytes * scale / w; result.Add((list[k], new Rect(r.X, y, w, h))); y += h; }
                r = new Rect(r.X + w, r.Y, Math.Max(0, r.Width - w), r.Height);
            }
            else
            {
                double h = Math.Min(r.Height, sum / r.Width), x = r.X;
                for (int k = i; k < j; k++) { double w = list[k].Bytes * scale / h; result.Add((list[k], new Rect(x, r.Y, w, h))); x += w; }
                r = new Rect(r.X, r.Y + h, r.Width, Math.Max(0, r.Height - h));
            }
            i = j;
        }
        return result;
    }
}
