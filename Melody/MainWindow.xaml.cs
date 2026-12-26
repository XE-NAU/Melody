using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace Melody;

public partial class MainWindow : Window
{
    private readonly Settings settings;
    private readonly Widget widget;
    private readonly List<string> selectedApps = [];
    private readonly Wallpaper wallpaper;
    private readonly DispatcherTimer clock = new() { Interval = TimeSpan.FromSeconds(1) };
    private Routine? active;
    private string? picturePath;
    private bool closing;
    internal bool Quitting => closing;

    internal MainWindow(Settings settings)
    {
        this.settings = settings;
        wallpaper = new(settings, Desktop.Current, Desktop.Set, settings.Save);
        InitializeComponent();
        widget = new Widget(this, settings, Save);
        StateChanged += (_, _) =>
        {
            if (WindowState == WindowState.Minimized && onlinePlayer != null) _ = OnlineCommand("pause");
        };
        widget.Play.Click += (_, e) => TransportClick(Play, e);
        widget.Previous.Click += (_, e) => TransportClick(Previous, e);
        widget.Next.Click += (_, e) => TransportClick(Next, e);
        widget.Loop.Click += LoopClick;
        widget.CountdownToggle.Click += (_, _) => ClockTools.ToggleTimer();
        ClockTools.Changed += (time, countdown) =>
        {
            ClockLabel.Text = time;
            widget.Time.Content = time;
            widget.CountdownLabel.Content = ClockTools.CanToggle ? countdown : "Set timer";
            widget.CountdownToggle.Content = ClockTools.IsPaused ? "Resume" : "Pause";
            widget.CountdownToggle.Visibility = ClockTools.CanToggle ? Visibility.Visible : Visibility.Collapsed;
        };
        widget.End.Click += EndClick;
        Shelf.Failed += ShowNotice;
        Shelf.PlayRequested += (link, activate) =>
        {
            int index = settings.Shelf.Queue.FindIndex(item => item.Link == link);
            PlaySelection(settings.Shelf.Queue, index, fromShelf: true);
        };
        Shelf.Initialize(settings.Shelf, Save);
        Shelf.ListChanged += RefreshQueue;
        Lists.Failed += ShowNotice;
        Lists.Initialize(settings.Playlists, Save);
        Catalog.PlayRequested += (tracks, position) => PlaySelection(tracks, position);
        Catalog.PlaylistRequested += AddToPlaylist;
        Lists.PlayRequested += (tracks, position) => PlaySelection(tracks, position);
        Catalog.QueueRequested += Enqueue;
        Lists.QueueRequested += Enqueue;
        Sports.CardChanged += text => widget.ScoreLine.Text = text;
        Reminders.CardChanged += text => widget.ReminderLine.Text = text;
        Glass.Value = settings.WidgetOpacity;
        Glass.ValueChanged += (_, e) =>
        {
            settings.WidgetOpacity = e.NewValue;
            widget.GlassBrush.Opacity = e.NewValue;
            Save();
        };
        Art.Failed += ClipFailed;
        widget.Art.Failed += ClipFailed;
        void ClipFailed(string message)
        {
            if (active is null) settings.Scene = "Vinyl";
            else active = active with { Scene = "Vinyl" };
            ShowNotice(message);
        }
        RoutineScene.ItemsSource = new[] { "Vinyl", "Buddy", "Clip" };
        RoutineTone.ItemsSource = new[] { "Soft charcoal", "Warm stone" };
        RoutineScene.SelectedItem = settings.Scene;
        RoutineTone.SelectedIndex = settings.Light ? 1 : 0;
        SetPicture(null);
        ShowRoutines();
        ApplyAppearance();
        InitializePlayback();
        RenderPlayback();
        UpdateTimer();
        clock.Tick += Tick;
    }

    internal async void Start(bool widgetOnly)
    {
        Height = Math.Min(Height, SystemParameters.WorkArea.Height - 30);
        if (!widgetOnly) OpenApp();
        SetWidgetVisible(settings.WidgetVisible || widgetOnly, persist: false);
        ReadStartup();
        ClockTools.StartClock();
        Sports.Initialize(settings.Scores, Save);
        Reminders.Initialize(settings.Reminders, Save);
        if (settings.PendingRestore != null) EndRoutine();
        clock.Start();
        await RefreshMedia();
    }

    internal void OpenApp(string? page = null)
    {
        if (closing) return;
        if (page != null || string.IsNullOrEmpty(PageTitle.Text)) SelectPanel(page ?? "MusicPanel");
        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        if (MusicPanel.IsVisible) Catalog.FocusSearch();
    }

    internal void SetWidgetVisible(bool visible, bool persist = true)
    {
        if (visible) widget.Show();
        else widget.Hide();
        WidgetToggle.Content = visible ? "Hide widget" : "Show widget";
        if (!persist) return;
        settings.WidgetVisible = visible;
        Save();
    }

    private void ToggleWidgetClick(object sender, RoutedEventArgs e) => SetWidgetVisible(!widget.IsVisible);

    private const string StartupKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private static string StartupCommand => $"\"{Environment.ProcessPath}\" --widget";

    private void ReadStartup()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(StartupKey);
            AutoStart.IsChecked = key?.GetValue("MelodyWidget") as string == StartupCommand;
        }
        catch (Exception error) when (Settings.IsFileError(error) || error is System.Security.SecurityException)
        {
            AutoStart.IsEnabled = false;
            ShowNotice($"Cannot read startup settings: {error.Message}");
        }
    }

    private void AutoStartClick(object sender, RoutedEventArgs e)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(StartupKey);
            if (AutoStart.IsChecked == true)
            {
                key.SetValue("MelodyWidget", StartupCommand);
                SetWidgetVisible(true);
            }
            else key.DeleteValue("MelodyWidget", false);
        }
        catch (Exception error) when (Settings.IsFileError(error) || error is System.Security.SecurityException)
        {
            ReadStartup();
            ShowNotice($"Cannot change startup settings: {error.Message}");
        }
    }

    private void QuitClick(object sender, RoutedEventArgs e)
    {
        closing = true;
        Close();
    }

    private void WindowClosing(object? sender, CancelEventArgs e)
    {
        if (!closing && widget.IsVisible)
        {
            e.Cancel = true;
            if (onlinePlayer != null) _ = OnlineCommand("pause");
            Hide();
            return;
        }
        closing = true;
        clock.Stop();
        Catalog.Stop();
        downloading?.Cancel();
        ClockTools.Stop();
        Sports.Stop();
        Reminders.Stop();
        onlinePlayer?.Close();
        player.Close();
        try
        {
            wallpaper.Restore();
            settings.Save();
        }
        catch (Exception error) when (IsDesktopError(error))
        {
            MessageBox.Show(this, $"Melody could not finish restoring or saving settings.\n{error.Message}", "Melody");
        }
    }

    private void PanelClick(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is Button { Tag: string page }) SelectPanel(page);
    }

    private void OpenPanelClick(object sender, RoutedEventArgs e) => SelectPanel((string)((Button)sender).Tag);

    private void SelectPanel(string page)
    {
        foreach (Button button in Navigation.Children)
        {
            bool selected = (string)button.Tag == page;
            button.SetResourceReference(ForegroundProperty, selected ? "Accent" : "Ink");
            if (selected)
            {
                PageTitle.Text = (string)button.Content;
                button.SetResourceReference(BackgroundProperty, "Inset");
            }
            else button.ClearValue(BackgroundProperty);
            button.FontWeight = selected ? FontWeights.Bold : FontWeights.Normal;
        }
        foreach (StackPanel panel in Panels.Children)
            panel.Visibility = panel.Name == page ? Visibility.Visible : Visibility.Collapsed;
        if (page == "MusicPanel") Catalog.FocusSearch();
        Drawer.ScrollToHome();
        ShowNotice("");
    }

    private void ShowNotice(string text)
    {
        Notice.Text = text;
        Notice.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        widget.SetMessage(text);
    }

    private void Save()
    {
        try { settings.Save(); }
        catch (Exception error) when (Settings.IsFileError(error))
        {
            ShowNotice($"Could not save settings: {error.Message}");
        }
    }

    private void ApplyAppearance()
    {
        bool light = active?.Light ?? settings.Light;
        var palette = Application.Current.Resources;
        void Set(string name, string color) =>
            palette[name] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
        Set("Surface", light ? "#E6E8E4" : "#24282C");
        Set("Rail", light ? "#D5DBD6" : "#191D21");
        Set("Inset", light ? "#F4F6F3" : "#363C41");
        Set("Ink", light ? "#1D302B" : "#F4F7F6");
        Set("Muted", light ? "#455954" : "#BBC4C3");
        Set("Accent", light ? "#116549" : "#88E8B8");
        Set("OnAccent", light ? "#F7FFFC" : "#102B22");
        ClipButton.Content = settings.Clip is null ? "Choose a looping video" : ShortName(settings.Clip);
        widget.GlassBrush.Color = ((SolidColorBrush)palette["Rail"]).Color;
        widget.Art.SetScene(active?.Scene ?? settings.Scene, settings.Clip);
        Art.SetScene(active?.Scene ?? settings.Scene, settings.Clip);
        ActiveBar.Visibility = active != null || settings.PendingRestore != null ? Visibility.Visible : Visibility.Collapsed;
        ActiveName.Text = active?.Name ?? "Wallpaper restore pending";
        widget.End.Visibility = ActiveBar.Visibility;
        widget.End.Content = "End  /  " + (ActiveName.Text.Length > 33 ? ActiveName.Text[..30] + "..." : ActiveName.Text);
    }

    private static string ShortName(string file)
    {
        var name = Path.GetFileName(file);
        return name.Length > 32 ? name[..29] + "..." : name;
    }

    private void StyleClick(object sender, RoutedEventArgs e)
    {
        var scene = (string)((Button)sender).Content;
        if (scene == "Clip" && !File.Exists(settings.Clip))
        {
            ClipClick(sender, e);
            return;
        }
        ChooseStyle(scene);
    }

    private void ChooseStyle(string scene)
    {
        ShowNotice("");
        if (active is null) settings.Scene = scene;
        else active = active with { Scene = scene };
        ApplyAppearance();
        Save();
    }

    private void ToneClick(object sender, RoutedEventArgs e)
    {
        bool light = (string)((Button)sender).Tag == "Light";
        if (active is null) settings.Light = light;
        else active = active with { Light = light };
        ApplyAppearance();
        Save();
    }

    private void ClipClick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = "Local video|*.mp4;*.wmv;*.m4v;*.mov;*.avi" };
        if (dialog.ShowDialog(this) != true) return;
        settings.Clip = dialog.FileName;
        ChooseStyle("Clip");
    }

    private void PictureClick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = "Wallpaper image|*.jpg;*.jpeg;*.png;*.bmp" };
        if (dialog.ShowDialog(this) == true) SetPicture(dialog.FileName);
    }

    private void ClearPictureClick(object sender, RoutedEventArgs e) => SetPicture(null);

    private void SetPicture(string? path)
    {
        picturePath = path;
        Picture.Content = path == null ? "Choose wallpaper (optional)" : ShortName(path);
        ClearPicture.Visibility = path == null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void SaveRoutineClick(object sender, RoutedEventArgs e)
    {
        string name = RoutineName.Text.Trim(), link = RoutineLink.Text.Trim();
        if (name.Length == 0 || link.Length > 0 && !YouTube.ValidLink(link))
        {
            ShowNotice("Enter a name. Leave the link blank or use a full https:// YouTube link.");
            return;
        }
        if (RoutineScene.SelectedItem is not string scene || (scene == "Clip" && !File.Exists(settings.Clip)))
        {
            ShowNotice("Choose a video under Style before using Clip.");
            return;
        }
        settings.Routines.Add(new(name, link, scene, RoutineTone.SelectedIndex == 1, picturePath,
            selectedApps.ToArray(), OpenNotifications.IsChecked == true));
        selectedApps.Clear();
        ChosenApps.Children.Clear();
        OpenNotifications.IsChecked = false;
        RoutineName.Clear();
        RoutineLink.Clear();
        SetPicture(null);
        ShowNotice("");
        ShowRoutines();
        Drawer.ScrollToHome();
        Save();
    }

    private void AddAppsClick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = "Windows applications|*.exe", Multiselect = true };
        if (dialog.ShowDialog(this) != true) return;
        foreach (var path in dialog.FileNames)
        {
            if (selectedApps.Contains(path, StringComparer.OrdinalIgnoreCase)) continue;
            if (selectedApps.Count == 10 || !Routine.IsLocalApp(path))
            {
                ShowNotice("Choose up to 10 local Windows .exe files.");
                break;
            }
            selectedApps.Add(path);
            var row = new DockPanel { Margin = new Thickness(0, 3, 0, 0) };
            var remove = new Button { Content = "Remove" };
            DockPanel.SetDock(remove, Dock.Right);
            remove.Click += (_, _) =>
            {
                selectedApps.Remove(path);
                ChosenApps.Children.Remove(row);
            };
            row.Children.Add(remove);
            row.Children.Add(new TextBlock { Text = path, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = path });
            ChosenApps.Children.Add(row);
        }
    }

    private void ShowRoutines()
    {
        widget.SetRoutines(StartRoutine);
        SavedRoutines.Children.Clear();
        foreach (var routine in settings.Routines)
        {
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
            var remove = new Button { Content = "Remove", Margin = new Thickness(6, 0, 0, 0) };
            DockPanel.SetDock(remove, Dock.Right);
            remove.Click += (_, _) =>
            {
                settings.Routines.Remove(routine);
                ShowRoutines();
                Save();
            };
            row.Children.Add(remove);
            var start = new Button
            {
                Content = new TextBlock { Text = "Start  /  " + routine.Name, TextTrimming = TextTrimming.CharacterEllipsis },
                ToolTip = string.Join("\n", new[] { routine.Scene, routine.Wallpaper, routine.Link,
                    routine.Notifications ? "Windows notification settings" : null }.Concat(routine.Apps ?? [])
                    .Where(line => !string.IsNullOrEmpty(line)))
            };
            start.Click += (_, _) => StartRoutine(routine);
            row.Children.Add(start);
            SavedRoutines.Children.Add(row);
        }
    }

    private static bool IsDesktopError(Exception error) =>
        Settings.IsFileError(error) || error is COMException or InvalidOperationException or InvalidCastException;

    private void StartRoutine(Routine routine)
    {
        if (!EndRoutine()) return;
        if (routine.Scene == "Clip" && !File.Exists(settings.Clip))
        {
            ShowNotice("Choose a replacement video under Style first.");
            return;
        }
        if (routine.Link.Length > 0 && !OpenOnline(routine.Link)) return;
        var errors = new List<string>();
        foreach (string path in routine.Apps ?? [])
        {
            if (!Routine.IsLocalApp(path) || !File.Exists(path))
            {
                errors.Add($"App not found: {Path.GetFileName(path)}");
                continue;
            }
            try
            {
                using var process = Process.Start(new ProcessStartInfo(path)
                {
                    UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(path)!
                });
            }
            catch (Exception error) when (error is Win32Exception or InvalidOperationException or IOException)
            {
                errors.Add($"{Path.GetFileName(path)}: {error.Message}");
            }
        }
        if (routine.Notifications)
        {
            try
            {
                Process.Start(new ProcessStartInfo("ms-settings:notifications") { UseShellExecute = true })?.Dispose();
            }
            catch (Exception error) when (error is Win32Exception or InvalidOperationException)
            {
                errors.Add($"Cannot open Windows settings: {error.Message}");
            }
        }
        active = routine;
        try
        {
            if (routine.Wallpaper != null) wallpaper.Apply(routine.Wallpaper);
        }
        catch (Exception error) when (IsDesktopError(error))
        {
            errors.Add($"Wallpaper not applied: {error.Message}");
        }
        ApplyAppearance();
        if (errors.Count > 0) ShowNotice(string.Join("\n", errors));
    }

    private void EndClick(object sender, RoutedEventArgs e) => EndRoutine();

    private bool EndRoutine()
    {
        try
        {
            wallpaper.Restore();
            active = null;
            ShowNotice("");
            ApplyAppearance();
            return true;
        }
        catch (Exception error) when (IsDesktopError(error))
        {
            ApplyAppearance();
            ShowNotice($"Could not restore wallpaper: {error.Message}");
            return false;
        }
    }
}
