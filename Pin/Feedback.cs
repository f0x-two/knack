using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Knack.Zones;

namespace Knack.Tools;

/// <summary>
/// Send feedback: a small form for a bug report or a feature idea. "Send on GitHub" opens a new issue on Knack's page,
/// already filled in (it needs a free GitHub account); "Copy" puts the same text on the clipboard to send any other
/// way. Optionally adds the Knack and Windows versions and the last error, with user and PC names taken out.
/// </summary>
internal sealed class Feedback : ToolWindow
{
    public const string Repo = "https://github.com/f0x-two/knack";
    static Feedback? open;

    public static void Open(bool bug = true)
    {
        if (open != null) { open.Activate(); return; }
        open = new Feedback(bug);
        open.Closed += (_, _) => open = null;
        open.Show();
        open.Activate();
    }

    readonly RadioButton bugKind = new() { Content = "Something's broken", Margin = new Thickness(0, 0, 18, 0), GroupName = "kind" };
    readonly RadioButton ideaKind = new() { Content = "An idea or a request", GroupName = "kind" };
    readonly TextBox title = new() { FontSize = 14, Padding = new Thickness(10, 8, 10, 8) };
    readonly TextBox details = new() { FontSize = 13, Padding = new Thickness(10, 8, 10, 8), AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
                                       VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MinHeight = 150 };
    readonly CheckBox withInfo = new() { Content = "Add Knack and Windows versions and the last error (no names or personal files)", IsChecked = true, Margin = new Thickness(0, 10, 0, 0) };
    readonly TextBlock note = new() { FontSize = 12, Margin = new Thickness(0, 10, 0, 0), TextWrapping = TextWrapping.Wrap };

    internal Feedback(bool bug) : base("Send feedback", 620, 560)
    {
        note.Foreground = (Brush)Application.Current.FindResource("Muted");
        (bug ? bugKind : ideaKind).IsChecked = true;
        bugKind.Checked += (_, _) => Hints();
        ideaKind.Checked += (_, _) => Hints();
        var send = new Button { Content = "Send on GitHub", Padding = new Thickness(14, 6, 14, 6), IsDefault = false };
        var copy = new Button { Content = "Copy instead", Padding = new Thickness(14, 6, 14, 6), Margin = new Thickness(8, 0, 0, 0) };
        send.Click += (_, _) => Send();
        copy.Click += (_, _) => Copy();
        Body.Content = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = new StackPanel
            {
                Children =
                {
                    new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 12), Children = { bugKind, ideaKind } },
                    Label("In a few words"), Space(4), title, Space(12),
                    Label("Tell me more"), Space(4), details,
                    withInfo, note,
                    new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 14, 0, 0), Children = { send, copy } },
                },
            },
        };
        Hints();
        Loaded += (_, _) => title.Focus();
    }

    static FrameworkElement Space(double h) => new Border { Height = h };

    bool IsBug => bugKind.IsChecked == true;

    void Hints()
    {
        title.Tag = IsBug ? "e.g. Space map shows nothing for D:" : "e.g. A colour picker";
        details.Tag = IsBug ? "What did you do, what happened, and what did you expect?" : "What should it do? When would you use it?";
        note.Text = "Send on GitHub opens Knack's issue page with this filled in: press Submit there (a free GitHub account is needed). " +
                    "No account? Copy instead and send it however you usually reach me.";
    }

    /// <summary>The report as Markdown.</summary>
    internal string Report()
    {
        var body = details.Text.Trim();
        if (body.Length == 0) body = "(no details)";
        if (withInfo.IsChecked == true) body += "\n\n---\n" + SystemInfo();
        return body;
    }

    string Title()
    {
        var t = title.Text.Trim();
        if (t.Length == 0) t = details.Text.Trim().Split('\n')[0];
        if (t.Length > 80) t = t[..80] + "…";
        return (IsBug ? "[Bug] " : "[Idea] ") + (t.Length > 0 ? t : (IsBug ? "Something's broken" : "An idea"));
    }

    void Send()
    {
        if (!Ready()) return;
        var body = Report();
        if (body.Length > 5000) body = body[..5000] + "\n…(cut short)";
        var url = $"{Repo}/issues/new?title={Uri.EscapeDataString(Title())}&body={Uri.EscapeDataString(body)}";
        if (!SettingsStore.Demo)
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
        Close();
    }

    void Copy()
    {
        if (!Ready()) return;
        try { Clipboard.SetText($"Knack feedback: {Title()}\n\n{Report()}"); } catch { }
        Palette.Tell("Copied your feedback", "Paste it into a message to send it");
        Close();
    }

    bool Ready()
    {
        if (title.Text.Trim().Length > 0 || details.Text.Trim().Length > 0) return true;
        note.Text = "Write a few words first.";
        title.Focus();
        return false;
    }

    /// <summary>Versions and the last error, with the user's name, PC name and home folder taken out.</summary>
    internal static string SystemInfo()
    {
        var os = Environment.OSVersion.Version;
        var lines = $"Knack {Updater.Current.ToString(3)} · Windows {os.Major}.{os.Minor}.{os.Build} · {(Environment.Is64BitOperatingSystem ? "64-bit" : "32-bit")}" +
                    $" · {Screens.All().Count} screen(s)";
        var error = LastError();
        if (error.Length > 0) lines += "\n\nLast error:\n```\n" + error + "\n```";
        return lines;
    }

    static string LastError()
    {
        try
        {
            var log = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Knack", "errors.log");
            if (!File.Exists(log)) return "";
            var text = File.ReadAllText(log).TrimEnd();
            var starts = Regex.Matches(text, @"^\d{4}-\d\d-\d\d \d\d:\d\d:\d\d ", RegexOptions.Multiline);
            if (starts.Count == 0) return "";
            var last = text[starts[^1].Index..];
            if (last.Length > 1500) last = last[..1500] + "\n…";
            return Scrub(last);
        }
        catch { return ""; }
    }

    internal static string Scrub(string s)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (home.Length > 3) s = s.Replace(home, "%USERPROFILE%", StringComparison.OrdinalIgnoreCase);
        foreach (var name in new[] { Environment.UserName, Environment.MachineName }.Where(n => n.Length >= 3))
            s = Regex.Replace(s, Regex.Escape(name), "…", RegexOptions.IgnoreCase);
        s = Regex.Replace(s, @"\b(?:\d{1,3}\.){3}\d{1,3}\b", "x.x.x.x"); // addresses
        return s;
    }
}
