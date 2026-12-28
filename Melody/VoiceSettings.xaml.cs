using System.IO;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Melody;

// The ElevenLabs part of Settings: the key (kept by VoiceKey, never shown again once saved), the switch for
// using its voice in the score commentary, the voice to use, and a test that says one short sentence.
public partial class VoiceSettings : UserControl
{
    // Short on purpose: every character of it counts against the month's allowance the first time it is said.
    internal const string TestLine = "Four runs! India are 86 for 2 after 12 overs.";
    private static readonly TimeSpan Fresh = TimeSpan.FromMinutes(1);
    private readonly ScoreSpeaker tester = new();
    private ScorePreferences prefs = new();
    private Action? save;
    private CancellationTokenSource? looking;
    private DateTime looked;
    private VoiceProblem account;       // what the last look at the account ran into
    private int? left;                  // characters left this month, when the key lets the app read them
    private string note = "";           // a message about the last click, shown until the next one
    private bool testing, filling;

    public VoiceSettings()
    {
        InitializeComponent();
        tester.Started += _ => Tested();
        tester.Failed += () =>
        {
            note = "Windows could not speak on this PC. Check that a voice and a sound device are available.";
            Tested();
        };
        Loaded += (_, _) =>
        {
            VoiceKey.Changed += KeySwapped;
            CloudVoice.Changed += Redraw;
            Draw();
        };
        Unloaded += (_, _) =>
        {
            VoiceKey.Changed -= KeySwapped;
            CloudVoice.Changed -= Redraw;
        };
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible) _ = LookAsync();
        };
        Dispatcher.ShutdownStarted += (_, _) => tester.Dispose();
        Fill(CloudVoice.Premade);
        Draw();
    }

    // For the checks: the test sentence plays without a sound.
    internal bool Silent { get => tester.Silent; set => tester.Silent = value; }

    internal void Initialize(ScorePreferences preferences, Action save)
    {
        prefs = preferences;
        this.save = save;
        tester.Preferences = preferences;
        Fill(CloudVoice.Premade);
        Draw();
        if (IsVisible) _ = LookAsync();
    }

    // The key

    private void KeyChanged(object sender, RoutedEventArgs e) => Draw();

    private void KeyBoxKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || KeyBox.Password.Length == 0) return;
        e.Handled = true;
        SaveClick(sender, e);
    }

    private void SaveClick(object sender, RoutedEventArgs e)
    {
        note = "";
        try
        {
            VoiceKey.Save(KeyBox.Password);
            KeyBox.Clear();
        }
        catch (ArgumentException)
        {
            note = "That does not look like an ElevenLabs key. Copy the whole key and paste it again.";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or CryptographicException)
        {
            note = "The key could not be stored on this PC.";
        }
        Draw();
    }

    private void RemoveClick(object sender, RoutedEventArgs e)
    {
        note = "";
        try
        {
            VoiceKey.Clear();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            note = "The key file could not be deleted, but Melody has stopped using it.";
        }
        KeyBox.Clear();
        Draw();
    }

    // A key was saved or removed, here or anywhere else: what was known about the old one no longer holds.
    private void KeySwapped() => Dispatcher.InvokeAsync(() =>
    {
        looking?.Cancel();
        looking = null;
        looked = default;
        left = null;
        account = VoiceProblem.None;
        testing = false;
        tester.Stop();
        Fill(CloudVoice.Premade);
        Draw();
        if (IsVisible) _ = LookAsync();
    });

    // Asks ElevenLabs which voices the key may use and how many characters are left. Not more than once a minute.
    private async Task LookAsync()
    {
        if (!VoiceKey.Has || looking is not null || DateTime.UtcNow - looked < Fresh) return;
        var request = looking = new CancellationTokenSource();
        var found = await CloudVoice.AccountAsync(request.Token);
        if (looking != request) return;
        looking = null;
        looked = DateTime.UtcNow;
        account = found.Problem;
        left = found.Left;
        Fill(found.Voices);
        Draw();
    }

    // The switch and the voice

    private void UseClick(object sender, RoutedEventArgs e)
    {
        note = "";
        prefs.CloudVoice = UseBox.IsChecked == true;
        save?.Invoke();
        Draw();
    }

    // Lists the voices and selects the chosen one. A chosen voice that is not in the list stays, under its own name.
    private void Fill(IReadOnlyList<CloudVoiceChoice> voices)
    {
        string chosen = CloudVoice.VoiceId(prefs.VoiceId);
        var list = voices.ToList();
        if (list.All(voice => voice.Id != chosen))
            list.Add(new(chosen, string.IsNullOrWhiteSpace(prefs.VoiceName) ? "Chosen voice" : prefs.VoiceName));
        filling = true;
        VoiceBox.ItemsSource = list;
        VoiceBox.SelectedItem = list.First(voice => voice.Id == chosen);
        filling = false;
    }

    private void VoiceChanged(object sender, SelectionChangedEventArgs e)
    {
        if (filling || VoiceBox.SelectedItem is not CloudVoiceChoice voice || voice.Id == CloudVoice.VoiceId(prefs.VoiceId)) return;
        note = "";
        prefs.VoiceId = voice.Id;
        prefs.VoiceName = voice.Name;
        save?.Invoke();
        // A voice the account could not use may have been the reason ElevenLabs was being left alone.
        CloudVoice.Resume();
        Draw();
    }

    // The test

    private void TestClick(object sender, RoutedEventArgs e)
    {
        note = "";
        tester.Stop();
        testing = true;
        Draw();
        tester.Say(TestLine, true);
    }

    private void Tested()
    {
        testing = false;
        looked = default;
        Draw();
        // A spoken sentence has used characters, so the number left is read again.
        if (IsVisible && left is not null) _ = LookAsync();
    }

    private void Redraw() => Dispatcher.InvokeAsync(Draw);

    private void Draw()
    {
        bool saved = VoiceKey.Has, cloud = saved && prefs.CloudVoice;
        KeyHint.Text = saved ? "Paste a new key to replace the saved one" : "Paste your ElevenLabs API key";
        KeyHint.Visibility = KeyBox.Password.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        KeyState.Text = saved ? $"Key saved (ends in {VoiceKey.Ending})" : "No key saved yet.";
        KeyState.SetResourceReference(ForegroundProperty, saved ? "Ink" : "Muted");
        SaveButton.IsEnabled = KeyBox.Password.Length > 0;
        RemoveButton.IsEnabled = saved;
        UseBox.IsChecked = prefs.CloudVoice;
        UseBox.IsEnabled = VoiceBox.IsEnabled = saved;
        VoiceNote.Text = saved ? "Who reads the commentary." : "Save a key to choose a voice.";

        // What the last sentence sent to ElevenLabs ran into, or failing that the last look at the account.
        var problem = CloudVoice.Last is { } said && said != VoiceProblem.None ? said
            : CloudVoice.Last is null ? account : VoiceProblem.None;
        string count = left is { } characters ? $" · {characters:N0} characters left" : "";
        Status.Text = note != "" ? note
            : testing ? cloud ? "Asking ElevenLabs…" : "Speaking with the Windows voice…"
            : !saved ? "No key saved. The Windows voice reads the commentary."
            : !prefs.CloudVoice ? "Switched off. The Windows voice reads the commentary."
            : problem != VoiceProblem.None ? CloudVoice.Describe(problem)
            : left == 0 ? CloudVoice.Describe(VoiceProblem.Limit)
            : CloudVoice.Last is null ? $"Key saved. Press Test voice to hear it{count}"
            : $"{CloudVoice.Describe(VoiceProblem.None)}{count}";
        bool ready = cloud && note == "" && !testing && problem == VoiceProblem.None && left != 0 && CloudVoice.Last is not null;
        StatusDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, ready ? "Accent" : "Muted");
    }
}
