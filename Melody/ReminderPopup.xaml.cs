using System.Windows;

namespace Melody;

public partial class ReminderPopup : Window
{
    internal int? SnoozeMinutes { get; private set; }

    internal ReminderPopup(string message, int otherPopups)
    {
        InitializeComponent();
        ReminderText.Text = message;
        Delay.ItemsSource = new[] { 1, 5, 10, 15, 30, 60 };
        Delay.SelectedItem = 5;

        var work = SystemParameters.WorkArea;
        var inset = 16 + otherPopups % 6 * 28;
        Left = Math.Max(work.Left, work.Right - Width - inset);
        Top = Math.Max(work.Top, work.Bottom - Height - inset);
    }

    private void SnoozeClick(object sender, RoutedEventArgs e)
    {
        SnoozeMinutes = (int)Delay.SelectedItem;
        Close();
    }

    private void DismissClick(object sender, RoutedEventArgs e) => Close();
}
