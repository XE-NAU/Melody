using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using Playlist = Melody.PlaylistCollection.Playlist;
using Track = Melody.GuestCatalog.Track;

namespace Melody;

public partial class MainWindow : Window
{
    private readonly Settings settings;
    private readonly Widget widget;
    private readonly Tray tray;
    private readonly Notch notch;
    private bool widgetShown;
    private readonly Player player = new();
    private readonly DispatcherTimer progress = new() { Interval = TimeSpan.FromMilliseconds(400) };
    private readonly DispatcherTimer noticeTimer = new() { Interval = TimeSpan.FromSeconds(6) };
    private readonly Dictionary<string, Task<IReadOnlyList<Track>?>> mixes = [];
    private Track? pickerTrack;
    private string page = "";
    private string queueShown = "";
    private string? shownId;
    private double lastVolume = .8;
    private int saveTicks;
    private bool radio, seeking, updating, closing, dirty, applying, sceneChosen;

    internal bool Quitting => closing;

    internal MainWindow(Settings settings)
    {
        this.settings = settings;
        InitializeComponent();
        Library.Use(() => settings.DownloadFolder ?? AudioEngine.DefaultFolder);
        widget = new Widget(this, settings, Save);
        notch = new Notch(this, settings);

        player.FindFile = track => Library.Playable(track.Id);
        player.Repeat = settings.Repeat;
        player.Shuffle = settings.Shuffle;
        player.Changed += RenderPlayer;
        player.Started += TrackStarted;
        player.Failed += ShowNotice;
        Library.Changed += LibraryChanged;
        Library.Failed += ShowNotice;

        Catalog.PlayRequested += PlayMix;
        Catalog.QueueRequested += PlayNext;
        Catalog.PlaylistRequested += OpenPicker;
        Downloads.PlayRequested += index => PlayList(Downloads.Tracks, index, "Downloads");
        Downloads.QueueRequested += PlayNext;
        Downloads.PlaylistRequested += OpenPicker;
        Downloads.DeleteRequested += DeleteSong;
        Lists.PlayRequested += PlayList;
        Lists.Changed += ShowPlaylistLinks;
        Lists.Initialize(settings.Playlists, Save);
        Upcoming.PlayRequested += player.PlayAt;
        Upcoming.RemoveRequested += player.RemoveAt;
        Related.PlayRequested += index => PlayMix(Related.Tracks[index]);
        Related.QueueRequested += PlayNext;
        Related.PlaylistRequested += OpenPicker;

        widget.Play.Click += PlayClick;
        widget.Previous.Click += PreviousClick;
        widget.Next.Click += NextClick;
        widget.Loop.Click += LoopClick;
        widget.CountdownToggle.Click += (_, _) => ClockTools.ToggleTimer();
        widget.Art.Failed += ArtFailed;
        notch.ArtFailed += ArtFailed;
        void ArtFailed(string message)
        {
            if (settings.Scene == "Cover") return;
            settings.Scene = "Cover";
            ApplyAppearance();
            ShowNotice(message);
        }
        ClockTools.Changed += (time, countdown) =>
        {
            string? left = ClockTools.CanToggle ? countdown : null;
            widget.ShowClock(time, left, ClockTools.IsPaused);
            notch.ShowClock(time, left, ClockTools.IsPaused);
        };
        Sports.CardChanged += card =>
        {
            widget.ScoreView.Show(card);
            notch.ShowScore(card);
        };
        Sports.CommentaryChanged += ShowCommentary;
        widget.Voice.Click += (_, _) => Sports.SetCommentary(!Sports.Commentary);

        notch.Play.Click += PlayClick;
        notch.Previous.Click += PreviousClick;
        notch.Next.Click += NextClick;
        notch.Loop.Click += LoopClick;
        notch.Voice.Click += (_, _) => Sports.SetCommentary(!Sports.Commentary);
        notch.TimerRequested += minutes => ClockTools.StartFor(TimeSpan.FromMinutes(minutes));
        notch.TimerToggleRequested += ClockTools.ToggleTimer;
        notch.TimerCancelRequested += ClockTools.CancelTimer;
        notch.VolumeRequested += value => VolumeSlider.Value = value;
        notch.MuteRequested += () => MuteClick(this, new RoutedEventArgs());
        notch.SeekRequested += player.Seek;
        ReminderCenter.Fired += ReminderFired;

        VolumeSlider.Value = settings.Volume;
        // The slider starts at zero, so a saved volume of zero raises no change and has to be applied here.
        ApplyVolume();
        Glass.Value = settings.WidgetOpacity;
        Glass.ValueChanged += (_, e) =>
        {
            settings.WidgetOpacity = e.NewValue;
            widget.ApplyAppearance();
            dirty = true;
        };
        Scale.Value = settings.WidgetScale;
        Scale.ValueChanged += (_, e) =>
        {
            settings.WidgetScale = e.NewValue;
            ApplyAppearance();
            dirty = true;
        };
        tray = new Tray(() => OpenApp(), () => PlayClick(this, new RoutedEventArgs()), player.Next,
            () => SetWidgetVisible(!widgetShown), Quit);
        NotchGlass.Value = settings.NotchOpacity;
        NotchGlass.ValueChanged += (_, e) =>
        {
            settings.NotchOpacity = e.NewValue;
            notch.ApplyAppearance();
            dirty = true;
        };
        WallpaperStrength.Value = settings.WindowPictureStrength;
        WallpaperStrength.ValueChanged += (_, e) =>
        {
            Wallpaper.Opacity = settings.WindowPictureStrength = e.NewValue;
            dirty = true;
        };
        var version = Assembly.GetExecutingAssembly().GetName().Version;
        VersionLabel.Text = $"Melody {version?.Major}.{version?.Minor}";
        progress.Tick += Tick;
        noticeTimer.Tick += (_, _) => ShowNotice("");
        SourceInitialized += (_, _) => TintTitleBar();

        ShowPlaylistLinks();
        ShowLibrary();
        ApplyAppearance();
        ApplyPictures();
        RenderPlayer();
    }

    // The owner's own logo and backgrounds, read from the pictures folder each time they change.
    private void ApplyPictures()
    {
        string? logoFile = Pictures.Chosen("logo");
        var logo = Pictures.LoadFile(logoFile, 128);
        var wallpaper = Pictures.LoadFile(Pictures.Chosen("window"), 1920);
        var backdrop = Pictures.LoadFile(Pictures.Chosen("widget"), 900);

        LogoImage.Source = logo;
        LogoBox.Visibility = logo == null ? Visibility.Collapsed : Visibility.Visible;
        LogoMark.Visibility = logo == null ? Visibility.Visible : Visibility.Collapsed;
        Icon = logo;
        tray.SetIcon(logo == null ? null : logoFile);
        WallpaperBrush.ImageSource = wallpaper;
        Wallpaper.Opacity = settings.WindowPictureStrength;
        Wallpaper.Visibility = wallpaper == null ? Visibility.Collapsed : Visibility.Visible;
        widget.ShowPictures(logo, backdrop);
        notch.ShowLogo(logo);

        LogoLabel.Text = logo == null ? "Melody’s own logo" : "Your picture, shown in the app, the taskbar and beside the clock";
        WallpaperLabel.Text = wallpaper == null ? "None" : "Your picture, behind the Melody window";
        BackdropLabel.Text = backdrop == null ? "None" : "Your picture, behind the widget";
        LogoClear.Visibility = logo == null ? Visibility.Collapsed : Visibility.Visible;
        WallpaperClear.Visibility = WallpaperStrengthRow.Visibility = wallpaper == null ? Visibility.Collapsed : Visibility.Visible;
        BackdropClear.Visibility = backdrop == null ? Visibility.Collapsed : Visibility.Visible;
        PicturesLabel.Text = $"Kept in {Pictures.Folder}. You can also put files named logo, window or widget there yourself.";
    }

    private void PictureClick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = "Choose a picture", Filter = "Pictures|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.ico;*.webp" };
        if (dialog.ShowDialog(this) != true) return;
        if (Pictures.Choose((string)((Button)sender).Tag, dialog.FileName)) ApplyPictures();
        else ShowNotice("That file couldn’t be used. Choose a PNG, JPG, BMP, GIF, ICO or WebP picture.");
    }

    private void PictureClearClick(object sender, RoutedEventArgs e)
    {
        Pictures.Clear((string)((Button)sender).Tag);
        ApplyPictures();
    }

    private void OpenPicturesClick(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(Pictures.Folder);
            Process.Start(new ProcessStartInfo("explorer.exe") { ArgumentList = { Pictures.Folder } })?.Dispose();
        }
        catch (Exception error) when (Settings.IsFileError(error) || error is Win32Exception)
        {
            ShowNotice($"Couldn’t open the folder: {error.Message}");
        }
    }

    internal void Start(bool widgetOnly)
    {
        Height = Math.Min(Height, SystemParameters.WorkArea.Height - 30);
        if (!widgetOnly) OpenApp();
        SetWidgetVisible(settings.WidgetVisible || widgetOnly, persist: false);
        ReadStartup();
        ClockTools.StartClock();
        Sports.Initialize(settings.Scores, Save);
        VoiceOptions.Initialize(settings.Scores, Save);
        ShowCommentary(Sports.Commentary);
        ReminderCenter.Initialize(settings.Reminders, Save);
        ClipboardHistory.Initialize(settings.Clipboard, Save);
        progress.Start();
        Task.Run(() => AudioEngine.TrimCache(0));
        PrepareEngine();
    }

    // Fetches the audio engine in the background on first run so the first song starts sooner.
    private static async void PrepareEngine()
    {
        try
        {
            await AudioEngine.EnsureAsync(null, CancellationToken.None);
        }
        catch (Exception error) when (error is AudioException or OperationCanceledException)
        {
        }
    }

    internal void OpenApp(string? target = null)
    {
        if (closing) return;
        if (target != null || page.Length == 0) SelectPanel(target ?? "SearchPanel");
        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    private void PageChecked(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is RadioButton { CommandParameter: string target } && target != page) SelectPanel(target);
    }

    private void SelectPanel(string target)
    {
        page = target;
        ShowNowPlaying(false);
        foreach (RadioButton button in Navigation.Children)
        {
            bool selected = (string)button.CommandParameter == target;
            button.IsChecked = selected;
            if (selected) PageTitle.Text = (string)button.Content;
        }
        foreach (FrameworkElement panel in Panels.Children)
            panel.Visibility = (string)panel.Tag == target ? Visibility.Visible : Visibility.Collapsed;
        Drawer.ScrollToHome();
        if (target == "SearchPanel") Catalog.FocusSearch();
        if (target == "LibraryPanel") Library.Refresh();
    }

    private void WindowKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && NowPlaying.IsVisible) ShowNowPlaying(false);
        else if (e.Key is Key.F or Key.K && Keyboard.Modifiers == ModifierKeys.Control) SelectPanel("SearchPanel");
        else if (e.Key == Key.Space && player.Current != null &&
                 Keyboard.FocusedElement is not (TextBoxBase or ButtonBase)) player.Toggle();
        else return;
        e.Handled = true;
    }

    private void PlayMix(Track track)
    {
        if (Player.IsFile(track))
        {
            PlayList([track], 0, "Downloads");
            return;
        }
        radio = true;
        player.Play([track], 0, $"{track.Title} mix");
        ShowNowPlaying(true);
        ExtendMix(track);
    }

    private void PlayList(IReadOnlyList<Track> tracks, int index, string source)
    {
        if (tracks.Count == 0) return;
        radio = false;
        player.Play(tracks, index, source);
        ShowNowPlaying(true);
    }

    private void PlayNext(Track track)
    {
        if (player.Current == null) PlayMix(track);
        else ShowNotice(player.PlayNext(track) ? $"“{track.Title}” plays next." : "That song is playing now.");
    }

    private async void ExtendMix(Track seed)
    {
        var mix = await LoadMix(seed.Id);
        if (mix != null && radio && player.Queue.Any(track => track.Id == seed.Id)) player.Extend(mix);
    }

    // One request per song, shared by the queue and the Related tab. Each request returns a different mix.
    private Task<IReadOnlyList<Track>?> LoadMix(string id)
    {
        if (id.Length != 11) return Task.FromResult<IReadOnlyList<Track>?>(null);
        if (mixes.TryGetValue(id, out var known)) return known;
        if (mixes.Count > 40) mixes.Clear();
        return mixes[id] = Fetch();

        async Task<IReadOnlyList<Track>?> Fetch()
        {
            try
            {
                return await GuestCatalog.RadioAsync(id, CancellationToken.None);
            }
            catch (Exception error) when (error is AudioException or HttpRequestException or OperationCanceledException
                or JsonException or IOException)
            {
                mixes.Remove(id);
                return null;
            }
        }
    }

    private void TrackStarted(Track track)
    {
        // Songs fetched for playing are temporary: only this one and the next stay until the queue moves on.
        Task.Run(() => AudioEngine.TrimCache(2));
        if (radio && player.Index >= player.Queue.Count - 2) ExtendMix(track);
        if (RelatedTab.IsChecked == true) ShowRelated();
    }

    private void RenderPlayer()
    {
        var track = player.Current;
        TitleLine.Text = track?.Title ?? "Nothing playing";
        ArtistLine.Text = track == null ? "Search for a song to begin"
            : player.Status.Length > 0 ? player.Status : player.Loading ? "Loading…" : track.Artist;
        BigTitle.Text = track?.Title ?? "";
        BigArtist.Text = track?.Artist ?? "";
        Play.Content = player.Playing ? "\uE769" : "\uE768";
        AutomationProperties.SetName(Play, player.Playing ? "Pause" : "Play");
        Previous.IsEnabled = Next.IsEnabled = track != null;

        if (track?.Id != shownId)
        {
            shownId = track?.Id;
            Pictures.SetUrl(Thumb, track?.Thumbnail);
            Pictures.SetUrl(Cover, Pictures.Large(track?.Thumbnail));
            Catalog.SetCurrent(shownId);
            Downloads.SetCurrent(shownId);
            Lists.SetCurrent(shownId);
            Related.SetCurrent(shownId);
        }
        string order = string.Join(',', player.Queue.Select(item => item.Id));
        if (order != queueShown)
        {
            queueShown = order;
            Upcoming.Show(player.Queue);
        }
        Upcoming.SetCurrent(track?.Id);
        if (RelatedTab.IsChecked != true) SourceLabel.Text = player.Source;
        SaveQueue.IsEnabled = player.Queue.Any(item => item.Id.Length == 11);
        RenderSave();
        RenderModes();
        widget.ShowTrack(track, player.Playing, player.Loading ? "Loading…" : null);
        notch.ShowTrack(track, player.Playing, player.Loading ? "Loading…" : null);
        tray.Update(track?.Title, player.Playing, widgetShown);
    }

    private void RenderSave()
    {
        var track = player.Current;
        bool online = track is { Id.Length: 11 };
        double? running = online ? Library.Progress(track!.Id) : null;
        bool saved = online && Library.PathOf(track!.Id) != null;
        SaveCurrent.IsEnabled = online && !saved && running == null;
        SaveCurrent.Content = saved ? "\uE73E" : "\uE896";
        SaveState.Text = running is { } value ? $"{value:P0}" : saved ? "Saved" : "";
        AddCurrent.IsEnabled = online;
    }

    private void RenderModes()
    {
        Loop.Content = widget.Loop.Content = notch.Loop.Content = player.Repeat == RepeatMode.One ? "\uE8ED" : "\uE8EE";
        string repeat = player.Repeat switch
        {
            RepeatMode.All => "Repeat all: on",
            RepeatMode.One => "Repeat this song: on",
            _ => "Repeat: off"
        };
        foreach (var button in new[] { Loop, widget.Loop, notch.Loop })
        {
            button.ToolTip = repeat;
            AutomationProperties.SetName(button, repeat);
            button.SetResourceReference(ForegroundProperty, player.Repeat == RepeatMode.Off ? "Muted" : "Accent");
        }
        ShuffleButton.ToolTip = player.Shuffle ? "Shuffle: on" : "Shuffle: off";
        AutomationProperties.SetName(ShuffleButton, (string)ShuffleButton.ToolTip);
        ShuffleButton.SetResourceReference(ForegroundProperty, player.Shuffle ? "Accent" : "Muted");
    }

    internal static string Clock(TimeSpan time) =>
        time.TotalHours >= 1 ? $"{(int)time.TotalHours}:{time:mm\\:ss}" : $"{time.Minutes}:{time.Seconds:00}";

    private void Tick(object? sender, EventArgs e)
    {
        var track = player.Current;
        var total = player.Duration;
        bool known = track != null && !player.Loading && total > TimeSpan.Zero;
        Seek.IsEnabled = known;
        if (!seeking)
        {
            updating = true;
            Seek.Maximum = known ? total.TotalSeconds : 1;
            Seek.Value = known ? player.Position.TotalSeconds : 0;
            updating = false;
            Elapsed.Text = Clock(known ? player.Position : TimeSpan.Zero);
        }
        Total.Text = known ? Clock(total) : track is { Duration.Length: > 0 } ? track.Duration : "0:00";
        notch.ShowProgress(known ? player.Position : TimeSpan.Zero, total, known, Total.Text);
        if (dirty && ++saveTicks >= 5)
        {
            dirty = false;
            saveTicks = 0;
            Save();
        }
    }

    private void SeekPressed(object sender, MouseButtonEventArgs e) => seeking = true;

    private void SeekReleased(object sender, MouseEventArgs e)
    {
        if (!seeking) return;
        seeking = false;
        player.Seek(TimeSpan.FromSeconds(Seek.Value));
    }

    private void SeekChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (updating) return;
        Elapsed.Text = Clock(TimeSpan.FromSeconds(e.NewValue));
        if (!seeking) player.Seek(TimeSpan.FromSeconds(e.NewValue));
    }

    private void PlayClick(object sender, RoutedEventArgs e)
    {
        if (player.Current == null) OpenApp("SearchPanel");
        else player.Toggle();
    }

    private void PreviousClick(object sender, RoutedEventArgs e) => player.Previous();
    private void NextClick(object sender, RoutedEventArgs e) => player.Next();

    private void LoopClick(object sender, RoutedEventArgs e)
    {
        settings.Repeat = player.Repeat = (RepeatMode)(((int)player.Repeat + 1) % 3);
        RenderModes();
        Save();
    }

    private void ShuffleClick(object sender, RoutedEventArgs e)
    {
        settings.Shuffle = player.Shuffle = !player.Shuffle;
        RenderModes();
        Save();
    }

    private void VolumeChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        settings.Volume = e.NewValue;
        ApplyVolume();
        dirty = true;
    }

    private void ApplyVolume()
    {
        player.Volume = settings.Volume;
        Mute.Content = settings.Volume == 0 ? "\uE74F" : "\uE767";
        AutomationProperties.SetName(Mute, settings.Volume == 0 ? "Unmute" : "Mute");
        notch.ShowVolume(settings.Volume);
    }

    private void MuteClick(object sender, RoutedEventArgs e)
    {
        if (VolumeSlider.Value > 0)
        {
            lastVolume = VolumeSlider.Value;
            VolumeSlider.Value = 0;
        }
        else VolumeSlider.Value = lastVolume > 0 ? lastVolume : .8;
    }

    private void SaveCurrentClick(object sender, RoutedEventArgs e)
    {
        if (player.Current is { } track) Library.Save(track);
    }

    private void AddCurrentClick(object sender, RoutedEventArgs e)
    {
        if (player.Current is { } track) OpenPicker(track, AddCurrent);
    }

    private void ShowNowPlaying(bool show)
    {
        NowPlaying.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        Expand.Content = show ? "\uE70D" : "\uE70E";
        Expand.ToolTip = show ? "Back to browsing" : "Now playing";
        if (show) Dispatcher.BeginInvoke(Upcoming.BringCurrentIntoView, DispatcherPriority.Loaded);
    }

    private void ToggleNowPlayingClick(object sender, RoutedEventArgs e)
    {
        if (player.Current == null && !NowPlaying.IsVisible) OpenApp("SearchPanel");
        else ShowNowPlaying(!NowPlaying.IsVisible);
    }

    private void CloseNowPlayingClick(object sender, RoutedEventArgs e) => ShowNowPlaying(false);

    private void CoverAreaSizeChanged(object sender, SizeChangedEventArgs e) =>
        CoverBox.Width = CoverBox.Height = Math.Clamp(Math.Min(e.NewSize.Width, e.NewSize.Height), 120, 580);

    private void QueueTabChecked(object sender, RoutedEventArgs e)
    {
        if (!IsInitialized) return;
        bool related = RelatedTab.IsChecked == true;
        Upcoming.Visibility = related ? Visibility.Collapsed : Visibility.Visible;
        Related.Visibility = related ? Visibility.Visible : Visibility.Collapsed;
        SaveQueue.Visibility = related ? Visibility.Collapsed : Visibility.Visible;
        SourceCaption.Text = related ? "More like" : "Playing from";
        QueueNote.Visibility = Visibility.Collapsed;
        QueueScroll.ScrollToHome();
        if (related) ShowRelated();
        else SourceLabel.Text = player.Source;
    }

    private async void ShowRelated()
    {
        var track = player.Current;
        SourceLabel.Text = track?.Title ?? "";
        Related.Show([]);
        QueueNote.Visibility = Visibility.Visible;
        if (track is not { Id.Length: 11 })
        {
            QueueNote.Text = "Related songs appear for songs found through search.";
            return;
        }
        QueueNote.Text = "Finding related songs…";
        var mix = await LoadMix(track.Id);
        if (player.Current?.Id != track.Id || RelatedTab.IsChecked != true) return;
        var others = mix?.Where(item => item.Id != track.Id).ToArray() ?? [];
        if (others.Length == 0)
        {
            QueueNote.Text = "Couldn’t load related songs. Check your connection.";
            return;
        }
        QueueNote.Visibility = Visibility.Collapsed;
        Related.Show(others);
    }

    private void SaveQueueClick(object sender, RoutedEventArgs e)
    {
        var songs = player.Queue.Where(track => track.Id.Length == 11).ToArray();
        if (songs.Length == 0) return;
        string name = player.Source.Length > 70 ? player.Source[..70] : player.Source.Length > 0 ? player.Source : "Queue";
        var playlist = settings.Playlists.Create(name);
        for (int copy = 2; playlist == null && copy < 100; copy++) playlist = settings.Playlists.Create($"{name} {copy}");
        if (playlist == null) return;
        foreach (var song in songs) settings.Playlists.Add(playlist, GuestCatalog.ToEntry(song));
        PlaylistsChanged();
        ShowNotice($"Saved {songs.Length} songs as “{playlist.Name}”.");
    }

    private void PlaylistsChanged()
    {
        Save();
        Lists.Refresh();
        ShowPlaylistLinks();
    }

    private void ShowPlaylistLinks()
    {
        PlaylistLinks.Children.Clear();
        foreach (var playlist in settings.Playlists.Items)
        {
            var link = new Button
            {
                Style = (Style)FindResource("Row"), Padding = new Thickness(14, 9, 14, 9),
                Content = new TextBlock { Text = playlist.Name, TextTrimming = TextTrimming.CharacterEllipsis },
                ToolTip = playlist.Name
            };
            link.SetResourceReference(ForegroundProperty, "Muted");
            link.Click += (_, _) =>
            {
                SelectPanel("PlaylistPanel");
                Lists.Open(playlist);
            };
            PlaylistLinks.Children.Add(link);
        }
        if (settings.Playlists.Items.Count > 0) return;
        PlaylistLinks.Children.Add(new TextBlock
        {
            Text = "Playlists you make appear here.", Style = (Style)FindResource("Detail"), Margin = new Thickness(14, 4, 8, 0)
        });
    }

    private void NewPlaylistClick(object sender, RoutedEventArgs e)
    {
        SelectPanel("PlaylistPanel");
        Lists.BeginCreate();
    }

    private void OpenPicker(Track track, FrameworkElement anchor)
    {
        if (track.Id.Length != 11)
        {
            ShowNotice("Only songs found through search can go in a playlist.");
            return;
        }
        pickerTrack = track;
        PickerRows.Children.Clear();
        foreach (var playlist in settings.Playlists.Items)
        {
            var row = new Button
            {
                Style = (Style)FindResource("Row"), Padding = new Thickness(10, 9, 10, 9),
                Content = new TextBlock { Text = playlist.Name, TextTrimming = TextTrimming.CharacterEllipsis }
            };
            AutomationProperties.SetAutomationId(row, "PickerPlaylist");
            row.Click += (_, _) => AddToPlaylist(playlist);
            PickerRows.Children.Add(row);
        }
        PickerName.Clear();
        Picker.PlacementTarget = anchor;
        Picker.IsOpen = true;
        if (settings.Playlists.Items.Count == 0) PickerName.Focus();
    }

    private void AddToPlaylist(Playlist playlist)
    {
        Picker.IsOpen = false;
        if (pickerTrack == null) return;
        bool added = settings.Playlists.Add(playlist, GuestCatalog.ToEntry(pickerTrack));
        ShowNotice(added ? $"Added to “{playlist.Name}”." : $"Already in “{playlist.Name}”.");
        if (added) PlaylistsChanged();
    }

    private void PickerCreateClick(object sender, RoutedEventArgs e)
    {
        if (settings.Playlists.Create(PickerName.Text) is { } playlist) AddToPlaylist(playlist);
        else PickerName.Focus();
    }

    private void PickerKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        PickerCreateClick(sender, e);
    }

    private void LibraryChanged(string id)
    {
        RenderSave();
        if (id.Length == 0) ShowLibrary();
    }

    private void ShowLibrary()
    {
        var songs = Library.Songs;
        Downloads.Show(songs.Select(Library.ToTrack));
        Downloads.SetCurrent(shownId);
        LibraryCount.Text = songs.Count == 1 ? "1 song saved on this PC" : $"{songs.Count} songs saved on this PC";
        LibraryEmpty.Visibility = songs.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        FolderLabel.Text = Library.Folder;
    }

    private void OpenFolderClick(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(Library.Folder);
            Process.Start(new ProcessStartInfo("explorer.exe") { ArgumentList = { Library.Folder } })?.Dispose();
        }
        catch (Exception error) when (Settings.IsFileError(error) || error is Win32Exception)
        {
            ShowNotice($"Couldn’t open the folder: {error.Message}");
        }
    }

    private void ChooseFolderClick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "Choose where Melody saves songs" };
        if (Directory.Exists(Library.Folder)) dialog.InitialDirectory = Library.Folder;
        if (dialog.ShowDialog(this) != true || !Settings.ValidFolder(dialog.FolderName)) return;
        settings.DownloadFolder = dialog.FolderName;
        Save();
        Library.Refresh();
    }

    private void ViewChecked(object sender, RoutedEventArgs e)
    {
        if (applying || !IsInitialized || e.OriginalSource is not RadioButton { Tag: string view }) return;
        SetWidgetView(view);
    }

    internal void SetWidgetView(string view)
    {
        settings.WidgetView = view;
        ApplyAppearance();
        UpdateScoreWatch();
        Save();
    }

    private void DeleteSong(Track track)
    {
        string? file = Library.FileOf(track);
        if (file != null && string.Equals(file, player.PlayingFile, StringComparison.OrdinalIgnoreCase))
            ShowNotice("That song is playing from this file. Play something else, then delete it.");
        else if (Library.Delete(track)) ShowNotice($"Deleted “{track.Title}” from this PC.");
    }

    private void ThemeChecked(object sender, RoutedEventArgs e)
    {
        if (applying || !IsInitialized) return;
        settings.Light = LightTheme.IsChecked == true;
        ApplyAppearance();
        Save();
    }

    private void SceneChecked(object sender, RoutedEventArgs e)
    {
        if (applying || !IsInitialized || e.OriginalSource is not RadioButton { Tag: string scene }) return;
        sceneChosen = true;
        if (scene == "Clip" && !File.Exists(settings.Clip) && !ChooseClip()) scene = settings.Scene;
        settings.Scene = scene;
        ApplyAppearance();
        Save();
    }

    // Choosing Clip again while it is already selected picks a different video.
    private void SceneClick(object sender, RoutedEventArgs e)
    {
        bool chosen = sceneChosen;
        sceneChosen = false;
        if (chosen || e.OriginalSource is not RadioButton { Tag: "Clip" } || !ChooseClip()) return;
        ApplyAppearance();
        Save();
    }

    private bool ChooseClip()
    {
        var dialog = new OpenFileDialog { Title = "Choose an animated GIF or a looping video", Filter = "GIF or video|*.gif;*.mp4;*.wmv;*.m4v;*.mov;*.avi" };
        if (dialog.ShowDialog(this) != true) return false;
        settings.Clip = dialog.FileName;
        return true;
    }

    private void ApplyAppearance()
    {
        bool light = settings.Light;
        var palette = Application.Current.Resources;
        void Set(string name, string dark, string bright) =>
            palette[name] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(light ? bright : dark));
        Set("Surface", "#0F1113", "#F2F4F1");
        Set("Rail", "#181B1E", "#FFFFFF");
        Set("Inset", "#272B2F", "#E7EAE6");
        Set("Line", "#2B3035", "#DCE1DC");
        Set("Ink", "#F3F5F4", "#17201D");
        Set("Muted", "#A3ABA9", "#5B6865");
        Set("Accent", "#7FE3B2", "#0F7A53");
        Set("OnAccent", "#0C2A1F", "#FFFFFF");
        applying = true;
        DarkTheme.IsChecked = !light;
        LightTheme.IsChecked = light;
        foreach (RadioButton chip in Scenes.Children) chip.IsChecked = (string)chip.Tag == settings.Scene;
        foreach (RadioButton chip in Views.Children) chip.IsChecked = (string)chip.Tag == settings.WidgetView;
        foreach (RadioButton chip in Styles.Children) chip.IsChecked = (string)chip.Tag == settings.WidgetStyle;
        foreach (RadioButton chip in NotchFocus.Children) chip.IsChecked = (string)chip.Tag == settings.NotchFocus;
        NotchRow.Visibility = NotchGlassRow.Visibility = settings.WidgetStyle == "Notch" ? Visibility.Visible : Visibility.Collapsed;
        ScaleLabel.Text = $"{settings.WidgetScale:P0}";
        applying = false;
        widget.ApplyAppearance();
        notch.ApplyAppearance();
        TintTitleBar();
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint window, int attribute, ref int value, int size);

    // Matches the Windows title bar to the theme. Older Windows versions ignore these and keep their own colours.
    private void TintTitleBar()
    {
        nint handle = new WindowInteropHelper(this).Handle;
        if (handle == 0) return;
        int dark = settings.Light ? 0 : 1;
        _ = DwmSetWindowAttribute(handle, 20, ref dark, sizeof(int));
        var surface = ((SolidColorBrush)Application.Current.Resources["Surface"]).Color;
        int caption = surface.R | surface.G << 8 | surface.B << 16;
        _ = DwmSetWindowAttribute(handle, 35, ref caption, sizeof(int));
    }

    // The widget is either a card on the desktop or a notch at the top of the screen; only one shows at a time.
    internal void SetWidgetVisible(bool visible, bool persist = true)
    {
        widgetShown = visible;
        bool asNotch = settings.WidgetStyle == "Notch";
        if (visible && !asNotch) widget.Show();
        else widget.Hide();
        notch.SetShown(visible && asNotch);
        ShowWidget.IsChecked = visible;
        string name = asNotch ? "notch" : "desktop widget";
        WidgetToggle.Content = visible ? $"Hide {name}" : $"Show {name}";
        tray.Update(player.Current?.Title, player.Playing, visible);
        UpdateScoreWatch();
        if (!persist) return;
        settings.WidgetVisible = visible;
        Save();
    }

    // Tells the scores whether a score card is on screen, so match details are only fetched while someone can see them.
    internal void UpdateScoreWatch() => Sports.SetWatched(widgetShown &&
        (settings.WidgetStyle == "Notch" ? notch.IsVisible : settings.WidgetView != "Music"));

    internal void SetWidgetStyle(string style)
    {
        settings.WidgetStyle = style;
        ApplyAppearance();
        SetWidgetVisible(true);
    }

    private void StyleChecked(object sender, RoutedEventArgs e)
    {
        if (!applying && IsInitialized && e.OriginalSource is RadioButton { Tag: string style }) SetWidgetStyle(style);
    }

    // What the notch's pill shows: "Auto" for whatever started last, or always "Music", "Timer" or "Score".
    internal void SetNotchFocus(string focus)
    {
        settings.NotchFocus = focus;
        ApplyAppearance();
        Save();
    }

    private void NotchFocusChecked(object sender, RoutedEventArgs e)
    {
        if (!applying && IsInitialized && e.OriginalSource is RadioButton { Tag: string focus }) SetNotchFocus(focus);
    }

    // Pinned, the notch stays above other windows; unpinned, it shows on the desktop only.
    internal void SetNotchPinned(bool pinned)
    {
        settings.NotchPinned = pinned;
        notch.ApplyAppearance();
        Save();
    }

    private void ShowCommentary(bool on)
    {
        widget.ShowCommentary(on);
        notch.ShowCommentary(on);
    }

    private void ReminderFired(Reminder reminder) => notch.ShowReminder(reminder.Message);

    private void ToggleWidgetClick(object sender, RoutedEventArgs e) => SetWidgetVisible(!widgetShown);
    private void ShowWidgetClick(object sender, RoutedEventArgs e) => SetWidgetVisible(ShowWidget.IsChecked == true);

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
            ShowNotice($"Couldn’t change the startup setting: {error.Message}");
        }
    }

    private void ShowNotice(string text)
    {
        noticeTimer.Stop();
        Notice.Text = text;
        NoticeBox.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        widget.SetMessage(text);
        if (text.Length > 0) noticeTimer.Start();
    }

    private void Save()
    {
        try
        {
            settings.Save();
        }
        catch (Exception error) when (Settings.IsFileError(error))
        {
            ShowNotice($"Couldn’t save settings: {error.Message}");
        }
    }

    private void QuitClick(object sender, RoutedEventArgs e) => Quit();

    internal void Quit()
    {
        EndSession();
        Application.Current.Shutdown();
    }

    // Stops everything and saves. Also used when Windows signs out or shuts down.
    internal void EndSession()
    {
        if (closing) return;
        closing = true;
        progress.Stop();
        noticeTimer.Stop();
        Catalog.Stop();
        ClockTools.Stop();
        Sports.Stop();
        ReminderCenter.Fired -= ReminderFired;
        ReminderCenter.Stop();
        ClipboardHistory.Stop();
        Library.Stop();
        player.Dispose();
        tray.Dispose();
        AudioEngine.TrimCache(0);
        try
        {
            settings.Save();
        }
        catch (Exception error) when (Settings.IsFileError(error))
        {
            MessageBox.Show($"Melody couldn’t save its settings.\n{error.Message}", "Melody");
        }
    }

    // Closing the window only puts it away. Melody keeps playing and stays reachable from the icon beside the clock.
    private void WindowClosing(object? sender, CancelEventArgs e)
    {
        if (closing) return;
        e.Cancel = true;
        Hide();
        if (settings.TrayHintShown) return;
        settings.TrayHintShown = true;
        Save();
        tray.Hint("Melody is still running. Click this icon to open it, or right-click it to quit.");
    }
}
