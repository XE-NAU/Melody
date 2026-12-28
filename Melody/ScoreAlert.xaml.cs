using System.Media;
using System.Windows;
using System.Windows.Threading;

namespace Melody;

// A small popup near the bottom-right corner that says a followed match has started.
public partial class ScoreAlert : Window
{
    private const int Slots = 3;
    private static readonly List<ScoreAlert> Open = [];
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(12) };
    private readonly int slot;

    private ScoreAlert(ScoreCard card, int slot)
    {
        InitializeComponent();
        WindowTools.HideFromSwitcher(this);
        this.slot = slot;
        League.Text = card.League;
        HomeLogo.Logo = card.HomeLogo;
        HomeLogo.Label = card.HomeName;
        HomeName.Text = card.HomeName;
        AwayLogo.Logo = card.AwayLogo;
        AwayLogo.Label = card.AwayName;
        AwayName.Text = card.AwayName;

        var work = SystemParameters.WorkArea;
        Left = Math.Max(work.Left, work.Right - Width - 16);
        Top = Math.Max(work.Top, work.Bottom - 16 - (Height + 10) * (slot + 1) + 10);
        timer.Tick += (_, _) => Close();
        timer.Start();
    }

    // Shows one popup per match (a few at most, stacked upwards) and plays a single sound.
    internal static void Announce(IEnumerable<ScoreCard> cards)
    {
        bool shown = false;
        foreach (var card in cards)
        {
            int slot = Enumerable.Range(0, Slots).FirstOrDefault(free => Open.All(alert => alert.slot != free), -1);
            if (slot < 0) break;
            var alert = new ScoreAlert(card, slot);
            Open.Add(alert);
            alert.Show();
            shown = true;
        }
        if (shown) SystemSounds.Asterisk.Play();
    }

    internal static void CloseAll()
    {
        foreach (var alert in Open.ToList()) alert.Close();
    }

    private void CloseClick(object sender, RoutedEventArgs e) => Close();

    protected override void OnClosed(EventArgs e)
    {
        timer.Stop();
        Open.Remove(this);
        base.OnClosed(e);
    }
}
