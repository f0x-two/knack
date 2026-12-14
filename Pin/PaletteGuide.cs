using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Knack.Tools;

/// <summary>
/// The guide beside the palette: every word the palette understands (f, :, install, space, boost, net…) and its keys,
/// grouped, so nobody has to remember them. Clicking a word types it into the search box. Ctrl+H hides or shows it.
/// </summary>
internal static class PaletteGuide
{
    public sealed record Entry(string Word, string What, string? Fill);

    public static readonly (string Section, Entry[] Entries)[] Sections =
    {
        ("Find", new Entry[]
        {
            new("f budget", "Find a file by name", "f "),
            new(":fire", "Emoji", ":"),
            new("sym deg", "Symbols: ° © → ½…", "sym "),
            new("qr text", "Send text or a link to your phone", "qr "),
            new("send budget", "Send a file to your phone", "send "),
            new("yt  w  r  a  m", "Search YouTube, Wikipedia, Reddit, Amazon, Maps", "yt "),
            new("gh  img  g", "GitHub, images, your search engine", "g "),
        }),
        ("PC care", new Entry[]
        {
            new("health", "PC report card with fix buttons", "health "),
            new("uninstall", "Apps by size, remove + clear leftovers", "uninstall "),
            new("boost", "What's slowing the PC, close apps", "boost "),
            new("graphs", "Live CPU and memory graphs by app", "graphs"),
            new("net", "What's using your internet", "net "),
            new("space", "What's filling your drives", "space "),
            new("space map", "Your drive as boxes, like WinDirStat", "space map"),
            new("dupes", "Duplicate files you can clear", "dupes "),
            new("tidy", "Clean up Downloads", "tidy "),
            new("install vlc", "Install an app", "install "),
            new("updates", "Update your apps", "updates "),
            new("startup", "What starts with Windows", "startup "),
            new("bluetooth", "Jump to any Settings page", "bluetooth"),
            new("theme", "Change Knack's colours", "theme "),
        }),
        ("In the list", new Entry[]
        {
            new("Enter", "Run it (some ask for a second Enter)", null),
            new("Ctrl+Enter", "The other action: show in folder, force quit…", null),
            new("Ctrl+P", "Pin a row to the top", null),
            new("↑ ↓  PgUp PgDn", "Move through the list (it scrolls)", null),
            new("Ctrl+H", "Hide or show this guide", null),
            new("Esc", "Close", null),
        }),
    };

    public static FrameworkElement Build(Action<string> fill, Action feedback)
    {
        var muted = (Brush)Application.Current.FindResource("Muted");
        var accent = (Brush)Application.Current.FindResource("Accent");
        var hover = (Brush)Application.Current.FindResource("AccentSoft");
        var mono = new FontFamily("Cascadia Mono, Consolas");
        var panel = new StackPanel { Margin = new Thickness(4, 2, 6, 6) };
        panel.Children.Add(new TextBlock { Text = "What you can type", FontSize = 13, FontWeight = FontWeights.SemiBold, Margin = new Thickness(8, 4, 0, 6) });
        foreach (var (section, entries) in Sections)
        {
            panel.Children.Add(new TextBlock { Text = section.ToUpperInvariant(), FontSize = 10, Foreground = muted, Margin = new Thickness(8, 10, 0, 3) });
            foreach (var e in Keys(entries))
            {
                var word = new TextBlock { Text = e.Word, FontFamily = mono, FontSize = 12, Foreground = e.Fill != null ? accent : Themes.Ink(), TextTrimming = TextTrimming.CharacterEllipsis };
                var what = new TextBlock { Text = e.What, FontSize = 11, Foreground = muted, TextWrapping = TextWrapping.Wrap };
                var row = new Border
                {
                    CornerRadius = new CornerRadius(7), Padding = new Thickness(8, 4, 8, 4), Background = Brushes.Transparent,
                    Child = new StackPanel { Children = { word, what } },
                };
                if (e.Fill != null)
                {
                    var text = e.Fill;
                    row.Cursor = Cursors.Hand;
                    row.ToolTip = "Click to type it";
                    row.MouseEnter += (_, _) => row.Background = hover;
                    row.MouseLeave += (_, _) => row.Background = Brushes.Transparent;
                    row.MouseLeftButtonUp += (_, _) => fill(text);
                }
                panel.Children.Add(row);
            }
        }
        var send = new TextBlock { Text = "Found a bug or have an idea? Send feedback", FontSize = 11, Foreground = accent, Cursor = Cursors.Hand,
                                   TextWrapping = TextWrapping.Wrap, Margin = new Thickness(8, 14, 0, 4), TextDecorations = TextDecorations.Underline };
        send.MouseLeftButtonUp += (_, _) => feedback();
        panel.Children.Add(send);
        return panel;
    }

    /// <summary>The section's entries, plus Knack's own global shortcuts in the keys section.</summary>
    static IEnumerable<Entry> Keys(Entry[] entries)
    {
        foreach (var e in entries) yield return e;
        if (entries[0].Word != "Enter") yield break;
        foreach (var (id, what) in new[] { ("palette", "Open this palette from anywhere"), ("forcequit", "Force quit a frozen app") })
        {
            var b = Shortcuts.Get(id);
            if (b.Key != 0) yield return new Entry(Shortcuts.Label(b), what, null);
        }
        if (SettingsStore.Current.WinKeyOpensPalette) yield return new Entry("Win", "Tap it on its own to open this palette", null);
    }
}
