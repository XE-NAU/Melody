using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Melody;

public partial class Artwork : System.Windows.Controls.UserControl
{
    private string _scene = "Vinyl";
    private string? _clipPath;
    private bool _playing;
    private Storyboard? _motion;
    private MediaElement? _clip;

    public event Action<string>? Failed;

    public Artwork()
    {
        InitializeComponent();

        var grooves = new GeometryGroup();
        var gaps = new GeometryGroup();
        for (int radius = 61; radius < 129; radius += 2)
        {
            var group = radius is 69 or 87 or 105 or 119 ? gaps : grooves;
            group.Children.Add(new EllipseGeometry(new System.Windows.Point(136, 136), radius, radius));
        }
        grooves.Freeze();
        gaps.Freeze();
        FineGrooves.Data = grooves;
        TrackGaps.Data = gaps;

        Loaded += (_, _) => UpdatePlayback();
        Unloaded += (_, _) => ReleaseScene();
        IsVisibleChanged += (_, _) => UpdatePlayback();
    }

    public void SetScene(string scene, string? clipPath)
    {
        if (scene is not ("Buddy" or "Clip"))
            scene = "Vinyl";
        if (scene != "Clip")
            clipPath = null;
        if (_scene == scene && _clipPath == clipPath)
            return;

        ReleaseScene();
        _scene = scene;
        _clipPath = clipPath;
        Vinyl.Visibility = scene == "Vinyl" ? Visibility.Visible : Visibility.Collapsed;
        Buddy.Visibility = scene == "Buddy" ? Visibility.Visible : Visibility.Collapsed;
        UpdatePlayback();
    }

    public void SetPlaying(bool playing)
    {
        if (_playing == playing)
            return;

        _playing = playing;
        UpdatePlayback();
    }

    private void UpdatePlayback()
    {
        if (!IsLoaded)
            return;

        bool run = _playing && IsVisible;
        if (_scene == "Clip")
        {
            if (_clip is null && IsVisible)
                OpenClip();
            else if (run)
                _clip?.Play();
            else
                _clip?.Pause();
            return;
        }

        if (!run)
            _motion?.Pause(this);
        else if (_motion is not null)
            _motion.Resume(this);
        else
        {
            _motion = (Storyboard)Resources[_scene == "Buddy" ? "Groove" : "Spin"];
            _motion.Begin(this, true);
        }
    }

    private void OpenClip()
    {
        if (!Uri.TryCreate(_clipPath, UriKind.Absolute, out var uri) ||
            !uri.IsFile || uri.IsUnc || !File.Exists(uri.LocalPath))
        {
            FailClip("Choose a local video file that still exists.");
            return;
        }

        var clip = new MediaElement
        {
            LoadedBehavior = MediaState.Manual,
            UnloadedBehavior = MediaState.Close,
            Stretch = Stretch.UniformToFill,
            IsMuted = true,
            Volume = 0,
            ScrubbingEnabled = true
        };
        _clip = clip;
        clip.MediaOpened += OnMediaOpened;
        clip.MediaEnded += OnMediaEnded;
        clip.MediaFailed += OnMediaFailed;
        ClipHost.Children.Add(clip);
        clip.Source = uri;
        if (_playing)
            clip.Play();
        else
            clip.Pause();
    }

    private void OnMediaOpened(object sender, RoutedEventArgs e)
    {
        if (_clip is { HasVideo: false } && sender == _clip)
            FailClip("This file has no playable video track.");
    }

    private void OnMediaEnded(object sender, RoutedEventArgs e)
    {
        if (_clip is null || sender != _clip)
            return;

        _clip.Position = TimeSpan.Zero;
        UpdatePlayback();
    }

    private void OnMediaFailed(object? sender, ExceptionRoutedEventArgs e)
    {
        if (_clip is not null && sender == _clip)
            FailClip("Windows couldn't play this clip. Try another video or format.");
    }

    private void FailClip(string message)
    {
        SetScene("Vinyl", null);
        Failed?.Invoke(message);
    }

    private void ReleaseScene()
    {
        _motion?.Remove(this);
        _motion = null;
        if (_clip is null)
            return;

        _clip.MediaOpened -= OnMediaOpened;
        _clip.MediaEnded -= OnMediaEnded;
        _clip.MediaFailed -= OnMediaFailed;
        _clip.Close();
        ClipHost.Children.Remove(_clip);
        _clip = null;
    }
}
