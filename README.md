# Melody

Melody is a Windows music player with an integrated YouTube Music window, a native queue and saved tracks, local playback, and a translucent desktop widget. It also includes routines, a clock, countdowns, recurring reminders and live scores.

## Versions

**v2.0** runs online playback in Melody itself. No separate music app, Git LFS download or installer is needed for this version. **v1.0** is the original source release. Commit each tested update with a descriptive message and push it to `main`. For the next full versions use annotated tags `v3.0`, `v4.0`, and so on, matching the version in [Melody.csproj](./Melody/Melody.csproj). Push the release commit and its tag together.

## Getting started

Run [Melody.exe](./dist/Melody.exe) on Windows 11 x64, or clone and launch from PowerShell:

```powershell
git clone https://github.com/XE-NAU/Melody.git
Set-Location .\Melody
.\dist\Melody.exe
```

The executable is unsigned and includes its .NET runtime. First launch may take longer while Windows extracts the runtime. Online playback requires the [Microsoft Edge WebView2 Evergreen Runtime](https://developer.microsoft.com/microsoft-edge/webview2/), normally present on Windows 11. Local music and the desktop tools work without a Google account.

## Music and sign-in

1. On **Home**, search for music, paste a YouTube link, or select **YouTube Music**. The official website loads in a separate window inside Melody, not in your default browser. Keep the player window open during playback.
2. **Sign in with Google** opens YouTube Music's library. Choose **Sign in** on the site. This route does not ask for a developer JSON file. Google controls whether it accepts an embedded browser, which songs are available and when you must sign in again. If Google blocks this window, the optional native library below is a separate way to access supported account data. It does not sign the web player in.
3. The player uses a dedicated WebView2 profile at `%LOCALAPPDATA%\Melody\WebPlayer`. Use the website's own account menu to sign out. Melody does not import cookies or passwords from other browsers.
4. Choose **+ Queue** on a track or playlist, or paste a link under **Queue & saved**. Use **Save** to keep a favorite. Melody stores links and labels, not copies of the streams. Search and play from **Your library** if you enable native sync.
5. Click **Show player** to return to the current song. The app and widget control the active source. Previous and next move through Melody's queue first. Individual queued tracks can advance automatically. For playlist links, YouTube handles the songs inside a playlist; select the next queue entry manually when finished. Site controls and automatic transitions depend on the web player. For local files, repeat cycles **off → queue → one → off**.

## Offline music

Under **Files & sources**, choose local audio or video files, or paste a direct HTTPS link to an MP3, M4A or WAV that you are authorized to download. Downloads go to `Music\Melody`. The app rejects redirects, streaming pages and files above 300 MB. Use **Play downloaded music** to listen offline. Melody does not extract or download YouTube streams.

## Clock and countdown

Choose **Clock & timer** or click the clock on the widget. Set hours, minutes and seconds or choose a preset, then **Start timer**. Pause and resume on either window. Reset restores the initial duration; cancel clears it. The countdown uses the system clock and rings once after expiry, including after waking the PC. Keep Melody running. Music isn't required and won't be paused.

## App and widget

Use **Show widget** in the sidebar, drag its Melody header to place it, and pin it to keep it above other apps. Position, visibility, opacity and pin state are remembered. In **Widget & style**, optionally enable **Start the widget when I sign in to Windows**. This registers the current executable for your Windows account with `--widget`. If you move it, enable the option again from the new location.

Closing the app window keeps the widget running if visible. Open the app from the widget's top-right button or launch Melody again. **Quit Melody** stops all Melody windows, playback and reminders. The widget is an independent window, not an Explorer extension.

## Optional native library sync

1. To display likes, search results and owned playlists as native Melody rows, choose **Your library → Connect Google for native sync**. This separate API feature requires a registered client. In a personal [Google Cloud project](https://console.cloud.google.com/apis/library/youtube.googleapis.com), enable YouTube Data API v3. Set up Google Auth Platform branding and audience, add yourself as a test user if testing, and add `youtube.readonly` under Data Access.
2. Create a **Desktop app** OAuth client. Choose its JSON under **Set up a Google desktop client** or place it privately at `%LOCALAPPDATA%\Melody\client.json`. Never share it or commit it to the repository.
3. OAuth uses the system browser and a temporary loopback callback. A Windows-protected authorization grant is saved in `%LOCALAPPDATA%\Melody\google.dat`. Google may require reauthorization (often after seven days for external projects in testing). **Disconnect** removes the local login and attempts to revoke the project's access.
4. The API exposes owned playlists, up to 1,000 YouTube likes and music-category search, not all YouTube Music data, listening history or personalized mixes. **Discover** finds music from the channels of your loaded tracks. **Shuffle picks** samples already loaded titles. Use **+ Routine** to add a link to a new routine. Play opens the integrated player.
5. **Files & sources** also supports controlling an existing external browser media session through Windows. This is optional. Switching to another source closes the integrated player.

## Style and routines

- **Widget & style:** choose Vinyl, Buddy, or a muted looping clip. Try an H.264 MP4 if a codec isn't supported. The animation follows playback.
- **Routines:** save a name, animation and theme with an optional music link, wallpaper, and up to ten trusted local `.exe` files. Click a saved shortcut in the app or widget. The optional Do not disturb action opens Windows Notifications settings for you to toggle it; it cannot switch it automatically. Only start routines you trust. Opened apps stay running after the routine ends.
- **End routine** restores the previous style and wallpaper without stopping the browser. Use a fixed Windows picture shared by all monitors. Keep the original and replacement files in place. Melody checks for a pending restore at launch after an interrupted session. If you changed the wallpaper yourself, Melody leaves the new one alone.
- **Sleep timer for music** is a separate optional section below the countdown. It ends the active routine and requests pause on the original player. A closed or replaced session may no longer respond. Quitting cancels timers, restores any routine wallpaper and stops local files, but leaves external players running.

## Scores and reminders

- **Scores:** enable cricket and/or soccer, then pick teams from the current schedule. Without picks, all matches in that sport rotate. The widget advances every 12 seconds or on click. ESPN's public scoreboards update in Melody every two minutes and can be delayed or unavailable.
- **Reminders:** enter a message such as "Drink water" and an interval of 1 to 10,080 minutes. A popup appears even with the main window hidden. System sound is optional. Dismiss restarts the interval; snooze postpones once. Overdue reminders reappear at the next launch.

Settings, local paths, saved playlist links, teams and reminders are stored in `%APPDATA%\Melody\settings.json`. On first launch, Melody reads the earlier Melo settings if available, then saves to the new location. An existing protected Google login continues to use its original local folder.

## Build and check

From PowerShell on Windows with the .NET 11 SDK:

```powershell
dotnet build .\Melody.Checks\Melody.Checks.csproj -c Release -warnaserror
dotnet run --project .\Melody.Checks\Melody.Checks.csproj -c Release --no-build -- --desktop
dotnet publish .\Melody\Melody.csproj -c Release -o .\dist
```

The single-file build uses full self-extraction because WPF's mixed-mode DirectWrite library needs to load from disk. The SDK may flag this compatibility mode with NETSDK1244.

## Included components

- [Melody](./Melody) and [Melody.Checks](./Melody.Checks) are the application source and verification project. The self-contained build includes the .NET runtime ([license](./dist/dotnet-LICENSE.txt), [third-party notices](./dist/dotnet-THIRD-PARTY-NOTICES.txt)) and Windows Desktop runtime ([license](./dist/windowsdesktop-LICENSE.txt)).
- The online player uses Microsoft WebView2 ([SDK license](./dist/WebView2-LICENSE.txt), [notices](./dist/WebView2-NOTICE.txt)). YouTube Music is a third-party service; Melody is an independent application.
- [SKILL.md](./SKILL.md) and [.agents](./.agents/skills) contain development instructions, not runtime dependencies. The bundled skills come from [Astra Advisor](https://github.com/DannyMac180/astra-advisor), [Codex Astra Luna Orchestrator](https://github.com/donvito/codex-astra-luna-orchestrator), and [Astra Skill Optimizer](https://github.com/adand-91/gpt-6-astra-skill). Each skill includes its own license.

The desktop checks read Windows media sessions and wallpaper status without changing the desktop. Add `--scores` to verify both public feeds when matches are listed. To test transport commands, open [Playback.html](./Melody.Checks/Playback.html) in Edge, start its quiet test track, and add `--fixture` after `--desktop`. For clip playback checks append `--clip "C:\path\to\sample.mp4"` using a local clip longer than two seconds.
