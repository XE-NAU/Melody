using System.Windows;

namespace Melody;

public partial class App : Application
{
    private EventWaitHandle? activation;
    private RegisteredWaitHandle? listener;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        activation = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\Melody.Desktop.Activate", out var first);
        if (!first)
        {
            activation.Set();
            Shutdown();
            return;
        }

        var settingsPath = Settings.ExistingPath(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "settings.json");
        try
        {
            var home = new MainWindow(Settings.Load(settingsPath));
            MainWindow = home;
            ShutdownMode = ShutdownMode.OnMainWindowClose;
            listener = ThreadPool.RegisterWaitForSingleObject(activation,
                (_, _) => Dispatcher.InvokeAsync(() => home.OpenApp()), null, Timeout.Infinite, false);
            SessionEnding += (_, _) => home.EndSession();
            home.Start(e.Args.Contains("--widget"));
        }
        catch (Exception error) when (Settings.IsFileError(error))
        {
            MessageBox.Show($"Cannot load {settingsPath}.\n{error.Message}", "Melody", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        listener?.Unregister(null);
        activation?.Dispose();
        base.OnExit(e);
    }
}
