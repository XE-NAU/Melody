using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;

namespace Melody;

public partial class Widget : Window
{
    private readonly Settings settings;
    private readonly MainWindow home;
    private readonly Action save;

    internal Widget(MainWindow home, Settings settings, Action save)
    {
        this.home = home;
        this.settings = settings;
        this.save = save;
        InitializeComponent();
        UpdatePin();
        GlassBrush.Opacity = settings.WidgetOpacity;
        SizeChanged += (_, _) =>
        {
            if (IsLoaded && double.IsFinite(Left) && double.IsFinite(Top)) FitWindow();
        };
    }

    private void PositionWidget(object sender, RoutedEventArgs e)
    {
        var work = SystemParameters.WorkArea;
        Left = settings.Left ?? work.Right - Width - 24;
        Top = settings.Top ?? work.Top + 32;
        FitWindow();
        if (!Topmost) LowerWindow();
    }

    private void FitWindow()
    {
        var work = SystemParameters.WorkArea;
        Left = Math.Clamp(Left, work.Left, Math.Max(work.Left, work.Right - Width));
        Top = Math.Clamp(Top, work.Top, Math.Max(work.Top, work.Bottom - ActualHeight));
    }

    private void DragHeader(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed) return;
        DragMove();
        FitWindow();
        settings.Left = Left;
        settings.Top = Top;
        save();
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(nint window, nint after, int x, int y, int cx, int cy, uint flags);

    private void LowerWindow()
    {
        // HWND_BOTTOM without moving, resizing or activating the window.
        if (!SetWindowPos(new WindowInteropHelper(this).Handle, 1, 0, 0, 0, 0, 0x13))
            SetMessage(new Win32Exception(Marshal.GetLastWin32Error()).Message);
    }

    private void WidgetDeactivated(object? sender, EventArgs e)
    {
        if (!Topmost && IsVisible && IsLoaded) LowerWindow();
    }

    private void UpdatePin()
    {
        Topmost = settings.Pinned;
        PinButton.Content = Topmost ? "\uE77A" : "\uE718";
        PinButton.ToolTip = Topmost ? "Send behind other apps" : "Keep on top";
        PinButton.SetResourceReference(ForegroundProperty, Topmost ? "Accent" : "Ink");
    }

    private void PinClick(object sender, RoutedEventArgs e)
    {
        settings.Pinned = !settings.Pinned;
        UpdatePin();
        save();
        if (!Topmost) LowerWindow();
    }

    private void WidgetClosing(object? sender, CancelEventArgs e)
    {
        if (home.Quitting) return;
        e.Cancel = true;
        home.OpenApp();
        home.SetWidgetVisible(false);
    }

    private void OpenClick(object sender, RoutedEventArgs e) => home.OpenApp((string?)((Button)sender).Tag);

    private void ScoreClick(object sender, RoutedEventArgs e)
    {
        if (settings.Scores.Enabled) home.Sports.NextCard();
        else home.OpenApp("SportsPanel");
    }

    internal void SetMessage(string text)
    {
        Message.Text = text;
        Message.ToolTip = text;
        Message.Visibility = text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    internal void SetRoutines(Action<Routine> start)
    {
        Shortcuts.Children.Clear();
        foreach (var routine in settings.Routines)
        {
            var shortcut = new Button
            {
                Content = new TextBlock { Text = routine.Name, TextTrimming = TextTrimming.CharacterEllipsis },
                MaxWidth = 150, ToolTip = routine.Name, Margin = new Thickness(0, 0, 6, 0)
            };
            shortcut.Click += (_, _) => start(routine);
            Shortcuts.Children.Add(shortcut);
        }
        var edit = new Button { Content = settings.Routines.Count == 0 ? "+ Create routine" : "+", ToolTip = "Manage routines" };
        edit.Click += (_, _) => home.OpenApp("RoutinePanel");
        Shortcuts.Children.Add(edit);
    }
}
