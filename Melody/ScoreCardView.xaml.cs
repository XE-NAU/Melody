using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace Melody;

// The compact match card shown on the desktop widget.
public partial class ScoreCardView : UserControl
{
    public ScoreCardView() => InitializeComponent();

    internal void Show(ScoreCard? card)
    {
        Hint.Visibility = card is null ? Visibility.Visible : Visibility.Collapsed;
        Match.Visibility = card is null ? Visibility.Collapsed : Visibility.Visible;
        HintText.Text = ScoreBoard.Empty;
        AutomationProperties.SetName(this, card is null ? ScoreBoard.Empty
            : $"{card.HomeName} {card.HomeScore}, {card.AwayName} {card.AwayScore}, {(card.Live ? "live " : "")}{card.Status} {card.Detail}".TrimEnd());
        if (card is null) return;

        HomeLogo.Logo = card.HomeLogo;
        HomeLogo.Label = card.HomeName;
        HomeName.Text = card.HomeName;
        HomeScore.Text = card.HomeScore;
        HomeMark.Visibility = card.Facts?.Batting == "home" ? Visibility.Visible : Visibility.Collapsed;
        AwayLogo.Logo = card.AwayLogo;
        AwayLogo.Label = card.AwayName;
        AwayName.Text = card.AwayName;
        AwayScore.Text = card.AwayScore;
        AwayMark.Visibility = card.Facts?.Batting == "away" ? Visibility.Visible : Visibility.Collapsed;
        LiveTag.Visibility = card.Live ? Visibility.Visible : Visibility.Collapsed;
        Status.Text = card.Status;
        League.Text = card.League;
        Position.Text = card.Count > 1 ? $"{card.Position}/{card.Count}" : "";
        Position.Visibility = card.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        Detail.Text = card.Detail;
        Detail.ToolTip = card.Detail == "" ? null : card.Detail;
        Detail.Visibility = card.Detail == "" ? Visibility.Collapsed : Visibility.Visible;
    }
}

// A team or league badge: the logo once it has loaded, otherwise the initials on a neutral tile.
public sealed class ScoreLogo : Grid
{
    public static readonly DependencyProperty LogoProperty = DependencyProperty.Register(
        nameof(Logo), typeof(string), typeof(ScoreLogo), new PropertyMetadata(null, (logo, _) => ((ScoreLogo)logo).Load()));
    public static readonly DependencyProperty LabelProperty = DependencyProperty.Register(
        nameof(Label), typeof(string), typeof(ScoreLogo), new PropertyMetadata(null,
            (logo, change) => ((ScoreLogo)logo).initials.Text = Initials(change.NewValue as string)));

    private readonly SmoothBorder tile = new() { Radius = 8 };
    private readonly TextBlock initials = new()
    {
        FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center
    };
    private readonly Image picture = new();

    public ScoreLogo()
    {
        tile.SetResourceReference(SmoothBorder.BackgroundProperty, "Inset");
        initials.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        RenderOptions.SetBitmapScalingMode(picture, BitmapScalingMode.HighQuality);
        tile.Child = initials;
        Children.Add(tile);
        Children.Add(picture);
        SizeChanged += (_, change) =>
        {
            tile.Radius = change.NewSize.Height * .3;
            initials.FontSize = Math.Max(8, change.NewSize.Height * .36);
        };
    }

    public string? Logo { get => (string?)GetValue(LogoProperty); set => SetValue(LogoProperty, value); }
    public string? Label { get => (string?)GetValue(LabelProperty); set => SetValue(LabelProperty, value); }

    private async void Load()
    {
        picture.Source = null;
        tile.Visibility = Visibility.Visible;
        string? logo = Logo;
        if (!Uri.TryCreate(logo, UriKind.Absolute, out var address)) return;
        int height = double.IsFinite(Height) && Height > 0 ? (int)(Height * 2) : 64;
        var themed = ForTheme(address);
        ImageSource? image;
        try
        {
            image = await Pictures.LoadAsync(themed, height);
            if (image is null && themed != address) image = await Pictures.LoadAsync(address, height);
        }
        catch (Exception error) when (error is FormatException or InvalidOperationException)
        {
            return;
        }
        if (image is null || Logo != logo) return;
        picture.Source = image;
        tile.Visibility = Visibility.Collapsed;
    }

    // ESPN keeps a second drawing of every football logo for dark backgrounds, where dark crests would vanish.
    private Uri ForTheme(Uri address) =>
        address.AbsolutePath.Contains("/soccer/500/") &&
        TryFindResource("Surface") is SolidColorBrush { Color: var surface } && surface.R + surface.G + surface.B < 384
            ? new Uri(address.AbsoluteUri.Replace("/soccer/500/", "/soccer/500-dark/")) : address;

    // "Manchester United" gives "MU"; a single word gives its first two letters.
    private static string Initials(string? name)
    {
        var words = (name ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(word => char.IsLetterOrDigit(word[0])).ToList();
        string letters = words.Count > 1 ? $"{words[0][0]}{words[1][0]}" : words.Count == 1 ? words[0][..Math.Min(2, words[0].Length)] : "";
        return letters.ToUpperInvariant();
    }
}
