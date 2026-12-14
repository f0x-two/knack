using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Knack.Zones;

namespace Knack;

public partial class MainWindow : Window
{
    string? screenDevice;
    bool loading;

    public MainWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) => Native.UseDarkTitleBar(new WindowInteropHelper(this).Handle);
        Editor.LayoutChanged += () => { SettingsStore.Save(); BuildLayoutList(); };
        VersionText.Text = "Version " + (typeof(MainWindow).Assembly.GetName().Version?.ToString(3) ?? "0.1.0");
        Activated += (_, _) => Refresh();
        Updater.StatusChanged += () => Dispatcher.BeginInvoke(ShowUpdateStatus);
        Refresh();
    }

    void ShowUpdateStatus()
    {
        UpdateStatus.Text = $"Version {Updater.Current.ToString(3)} · {Updater.Status}";
        InstallUpdateButton.Visibility = Updater.ReadyVersion != null ? Visibility.Visible : Visibility.Collapsed;
        if (Updater.ReadyVersion != null) InstallUpdateButton.Content = $"Install {Updater.ReadyVersion}";
    }

    async void CheckUpdates_Click(object sender, RoutedEventArgs e) => await Updater.CheckAsync(manual: false);

    void InstallUpdate_Click(object sender, RoutedEventArgs e) => Updater.TryApply(force: true);

    void AutoUpdate_Click(object sender, RoutedEventArgs e)
    {
        SettingsStore.Current.AutoUpdate = AutoUpdateOn.IsChecked == true;
        SettingsStore.Save();
    }

    /// <summary>Re-read screens and settings into the page.</summary>
    public void Refresh()
    {
        loading = true;
        var s = SettingsStore.Current;
        SnapOn.IsChecked = !s.SnappingPaused;
        ActShift.IsChecked = s.Activation == ZoneActivation.HoldShift;
        ActAlways.IsChecked = s.Activation == ZoneActivation.Always;
        GapSlider.Value = s.Gap;
        GapLabel.Text = $"{s.Gap} px";
        HotkeysOn.IsChecked = s.HotkeysEnabled;
        StartupOn.IsChecked = SettingsStore.StartWithWindows;
        AutoUpdateOn.IsChecked = s.AutoUpdate;
        ShowUpdateStatus();
        HowTo.Text = s.Activation == ZoneActivation.HoldShift
            ? "Drag a window and hold Shift to see the zones, then let go over one. Add Ctrl to stretch across zones."
            : "Drag a window and the zones appear; let go over one. Hold Shift to skip snapping, Ctrl to stretch across zones.";
        BuildHotkeyList();
        BuildScreenList();
        loading = false;
    }

    ScreenInfo? CurrentScreen()
    {
        var all = Screens.All();
        return all.FirstOrDefault(x => x.Device == screenDevice) ?? all.FirstOrDefault(x => x.Primary) ?? all.FirstOrDefault();
    }

    void BuildScreenList()
    {
        ScreenList.Children.Clear();
        var screens = Screens.All();
        var current = CurrentScreen();
        screenDevice = current?.Device;
        foreach (var sc in screens)
        {
            var rb = new RadioButton
            {
                GroupName = "screens", IsChecked = sc.Device == screenDevice, Margin = new Thickness(0, 0, 8, 8),
                Content = new StackPanel
                {
                    Children =
                    {
                        new TextBlock { Text = sc.Label, FontWeight = FontWeights.SemiBold },
                        new TextBlock { Text = sc.Size, FontSize = 12, Foreground = (Brush)FindResource("Muted") },
                    },
                },
            };
            rb.SetResourceReference(StyleProperty, "Segment");
            var device = sc.Device;
            rb.Checked += (_, _) => { if (loading) return; screenDevice = device; BuildLayoutList(); ShowEditor(); };
            ScreenList.Children.Add(rb);
        }
        BuildLayoutList();
        ShowEditor();
    }

    void BuildLayoutList()
    {
        LayoutList.Children.Clear();
        var screen = CurrentScreen();
        if (screen == null) return;
        var active = SettingsStore.LayoutFor(screen);
        double aspect = Math.Clamp(screen.AspectRatio, 1.2, 3.6);
        foreach (var layout in SettingsStore.Current.Layouts)
        {
            bool on = ReferenceEquals(layout, active);
            var card = new Border
            {
                Width = 176, Margin = new Thickness(0, 0, 10, 10), Padding = new Thickness(10), CornerRadius = new CornerRadius(10),
                BorderThickness = new Thickness(1), Cursor = Cursors.Hand,
                Background = (Brush)FindResource(on ? "AccentSoft" : "Glass"),
                BorderBrush = (Brush)FindResource(on ? "Accent" : "Hairline"),
                Child = new StackPanel
                {
                    Children =
                    {
                        new LayoutThumb { Layout = layout, Selected = on, Height = 156 / aspect, Margin = new Thickness(0, 0, 0, 8) },
                        new TextBlock { Text = layout.Name, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis },
                        new TextBlock { Text = $"{layout.ZoneCount} zones", FontSize = 12, Foreground = (Brush)FindResource("Muted") },
                    },
                },
            };
            var picked = layout;
            card.MouseLeftButtonUp += (_, _) =>
            {
                SettingsStore.Current.ScreenLayouts[screen.Device] = picked.Name;
                SettingsStore.Save();
                BuildLayoutList();
                ShowEditor();
            };
            LayoutList.Children.Add(card);
        }
    }

    void ShowEditor()
    {
        var screen = CurrentScreen();
        if (screen == null) return;
        var layout = SettingsStore.LayoutFor(screen);
        LayoutName.Text = layout.Name;
        Editor.Show(layout, screen.Work.Height == 0 ? screen.AspectRatio : (double)screen.Work.Width / screen.Work.Height);
        RemoveColumnButton.IsEnabled = layout.Columns.Count > 1;
        DeleteButton.IsEnabled = SettingsStore.Current.Layouts.Count > 1;
    }

    ZoneLayout? EditingLayout() => CurrentScreen() is { } s ? SettingsStore.LayoutFor(s) : null;

    void Changed()
    {
        SettingsStore.Save();
        BuildLayoutList();
        ShowEditor();
    }

    // ---- layout editing ----

    void AddColumn_Click(object sender, RoutedEventArgs e)
    {
        var l = EditingLayout();
        if (l == null || l.Columns.Count >= 8) return;
        double avg = l.Columns.Count == 0 ? 1 : l.Columns.Average(c => c.Width);
        l.Columns.Add(new ZoneColumn(avg));
        Changed();
    }

    void RemoveColumn_Click(object sender, RoutedEventArgs e)
    {
        var l = EditingLayout();
        if (l == null || l.Columns.Count <= 1) return;
        l.Columns.RemoveAt(l.Columns.Count - 1);
        Changed();
    }

    void Duplicate_Click(object sender, RoutedEventArgs e)
    {
        var l = EditingLayout();
        var screen = CurrentScreen();
        if (l == null || screen == null) return;
        var copy = l.Clone(UniqueName(l.Name + " copy"));
        SettingsStore.Current.Layouts.Add(copy);
        SettingsStore.Current.ScreenLayouts[screen.Device] = copy.Name;
        Changed();
        LayoutName.Focus();
        LayoutName.SelectAll();
    }

    void Delete_Click(object sender, RoutedEventArgs e)
    {
        var l = EditingLayout();
        var s = SettingsStore.Current;
        if (l == null || s.Layouts.Count <= 1) return;
        s.Layouts.Remove(l);
        foreach (var key in s.ScreenLayouts.Where(kv => kv.Value == l.Name).Select(kv => kv.Key).ToList())
            s.ScreenLayouts.Remove(key);
        Changed();
    }

    static string UniqueName(string wanted)
    {
        var names = SettingsStore.Current.Layouts.Select(x => x.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (!names.Contains(wanted)) return wanted;
        for (int i = 2; ; i++) if (!names.Contains($"{wanted} {i}")) return $"{wanted} {i}";
    }

    void LayoutName_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) LayoutName_Commit(sender, e);
    }

    void LayoutName_Commit(object sender, RoutedEventArgs e)
    {
        var l = EditingLayout();
        var name = LayoutName.Text.Trim();
        if (l == null || name.Length == 0 || name == l.Name) { if (l != null) LayoutName.Text = l.Name; return; }
        name = UniqueName(name);
        var s = SettingsStore.Current;
        foreach (var key in s.ScreenLayouts.Where(kv => kv.Value == l.Name).Select(kv => kv.Key).ToList())
            s.ScreenLayouts[key] = name;
        // A screen without an explicit pick was using this layout by default: pin it so the rename doesn't switch it.
        if (CurrentScreen() is { } screen) s.ScreenLayouts[screen.Device] = name;
        l.Name = name;
        Changed();
    }

    // ---- behaviour ----

    void SnapOn_Click(object sender, RoutedEventArgs e)
    {
        SettingsStore.Current.SnappingPaused = SnapOn.IsChecked != true;
        SettingsStore.Save();
    }

    void Activation_Click(object sender, RoutedEventArgs e)
    {
        SettingsStore.Current.Activation = ActAlways.IsChecked == true ? ZoneActivation.Always : ZoneActivation.HoldShift;
        SettingsStore.Save();
        Refresh();
    }

    void Gap_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (loading || GapLabel == null) return;
        SettingsStore.Current.Gap = (int)GapSlider.Value;
        GapLabel.Text = $"{SettingsStore.Current.Gap} px";
        SettingsStore.Save();
    }

    void Hotkeys_Click(object sender, RoutedEventArgs e)
    {
        SettingsStore.Current.HotkeysEnabled = HotkeysOn.IsChecked == true;
        SettingsStore.Save();
        BuildHotkeyList();
    }

    void BuildHotkeyList()
    {
        HotkeyList.Children.Clear();
        bool on = SettingsStore.Current.HotkeysEnabled;
        HotkeyList.Opacity = on ? 1 : 0.4;
        void Row(string keys, string what)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
            foreach (var k in keys.Split('+'))
            {
                var kbd = new Border { Child = new TextBlock { Text = k.Trim(), FontSize = 12 } };
                kbd.SetResourceReference(StyleProperty, "Kbd");
                row.Children.Add(kbd);
            }
            row.Children.Add(new TextBlock { Text = what, Foreground = (Brush)FindResource("Muted"), FontSize = 13, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) });
            HotkeyList.Children.Add(row);
        }
        Row($"{ZoneEngine.HotkeyPrefix} + 1…9", "Put the active window in that zone");
        Row($"{ZoneEngine.HotkeyPrefix} + ← / →", "Move it to the previous / next zone (carries on to the next screen)");

        var problems = App.Engine?.HotkeyProblems;
        if (on && problems is { Count: > 0 })
        {
            HotkeyProblems.Text = "Another app already uses: " + string.Join(", ", problems);
            HotkeyProblems.Visibility = Visibility.Visible;
        }
        else HotkeyProblems.Visibility = Visibility.Collapsed;
    }

    // ---- settings page ----

    void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (ZonesPage == null || SettingsPage == null) return;
        ZonesPage.Visibility = NavZones.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        SettingsPage.Visibility = NavSettings.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
    }

    void Startup_Click(object sender, RoutedEventArgs e)
    {
        try { SettingsStore.StartWithWindows = StartupOn.IsChecked == true; }
        catch { StartupOn.IsChecked = SettingsStore.StartWithWindows; }
    }

    void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        System.IO.Directory.CreateDirectory(SettingsStore.Folder);
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{SettingsStore.Folder}\"") { UseShellExecute = true });
    }

    void ResetLayouts_Click(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(this, "Put back the built-in layouts? Your own layouts will be removed.", "Knack",
                MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        SettingsStore.Current.Layouts = ZoneLayout.Presets();
        SettingsStore.Current.ScreenLayouts.Clear();
        Changed();
    }

    void Quit_Click(object sender, RoutedEventArgs e) => ((App)Application.Current).Quit();

    protected override void OnClosing(CancelEventArgs e)
    {
        // Closing the window keeps the tools running in the tray.
        if (!((App)Application.Current).Quitting)
        {
            e.Cancel = true;
            Hide();
            ((App)Application.Current).ShowTrayHintOnce();
            Updater.OnWindowClosed();
        }
        base.OnClosing(e);
    }
}
