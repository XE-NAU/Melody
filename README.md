# Melody

Windows music companion with a translucent desktop widget, playback controls, routines, a clock, countdowns, recurring reminders and live scores.

## Versions

The first published source version is **v1.0**. The earlier demos were not separate Git releases. Commit each tested update with a descriptive message and push it to `main`. For the next full versions use annotated tags `v2.0`, `v3.0`, and so on, matching the version in [Melody.csproj](./Melody/Melody.csproj). Push the release commit and its tag together.

## Getting started

The [dist folder](./dist) contains the Windows x64 build and the separate Metrolist player. Two large executables use [Git LFS](https://git-lfs.com/). Install Git LFS and use the following commands instead of GitHub's **Download ZIP**, which can contain pointer files:

```powershell
git lfs install
git clone https://github.com/XE-NAU/Melody.git
Set-Location .\Melody
git lfs pull
.\dist\Melody.exe
```

For an existing clone, run `git pull` and `git lfs pull` from the repository root.

Open `dist\Melody.exe` on Windows 11 x64. Keep the `Metrolist` folder beside the executable when moving the app. Both executables are unsigned. Melody includes its .NET runtime; the first launch can take longer while Windows extracts the runtime.

## Music and sign-in

1. On **Home**, select **Open Metrolist**, or run `dist\Metrolist\Metrolist.exe` directly. This is the separate upstream Windows music player, not a browser tab.
2. In Metrolist select **Log in** on the last setup page or use the account menu in the top bar. Complete sign-in yourself. No Google Cloud JSON is needed for this route. The [upstream project](https://github.com/MetrolistGroup/Metrolist) warns that using this third-party client may violate YouTube's terms.
3. Start music, then use Melody's widget. **Music sources** lists detected Windows media sessions. If Windows doesn't expose the player or a requested action, use Metrolist's controls directly. Track and playlist links go to Metrolist; playlists may require clicking Play there.
4. **Repeat:** in Metrolist, press **R** outside text fields to cycle repeat, or use its player controls. Melody can change repeat directly for local files and players that expose it to Windows. For local files it cycles **off → queue → one → off**. The progress bar supports seeking where available.

## Clock and countdown

Choose **Clock & timer** or click the clock on the widget. Set hours, minutes and seconds or choose a preset, then **Start timer**. Pause and resume on either window. Reset restores the initial duration; cancel clears it. The countdown uses the system clock and rings once after expiry, including after waking the PC. Keep Melody running. Music isn't required and won't be paused.

## App and widget

Use **Show widget** in the sidebar, drag its Melody header to place it, and pin it to keep it above other apps. Position, visibility, opacity and pin state are remembered. In **Widget & style**, optionally enable **Start the widget when I sign in to Windows**. This registers the current executable for your Windows account with `--widget`. If you move it, enable the option again from the new location.

Closing the app window keeps the widget running if visible. Open the app from the widget's top-right button or launch Melody again. **Quit Melody** stops both windows and reminders. The widget is an independent window, not an Explorer extension.

## Optional browser and API access

1. Under **Music sources**, expand **Browser playback and optional Google API library** to use YouTube Music in your browser instead. Keep the tab open; you can minimize the browser.
2. To load likes and playlists **inside Melody**, expand **One-time setup with Google Cloud**. In a personal [Google Cloud project](https://console.cloud.google.com/apis/library/youtube.googleapis.com), enable YouTube Data API v3. Set up Google Auth Platform branding and audience, add yourself as a test user if testing, and add `youtube.readonly` under Data Access. Create a **Desktop app** OAuth client and download its JSON. Use **Import JSON and sign in** locally. Never share the file or your password.
3. Google sign-in uses your system browser and a temporary loopback callback. A Windows-protected authorization grant is saved in `%LOCALAPPDATA%\Melody\google.dat`. Google may require reauthorization (often after seven days for external projects in testing). **Disconnect** removes the local login and attempts to revoke the project's access.
4. The YouTube API provides owned playlists and up to 1,000 likes, not the entire YouTube Music catalog, listening history, or its private recommendation feed. **Discover** looks for other music from the channels of your loaded tracks. **Shuffle picks** samples already loaded titles. Use **+ Routine** to add a link to a new routine. Playback opens on YouTube in the browser, whose account can differ from the API login.
5. Under **Music sources** you can select a player or open local media. Some browsers share one session across tabs and some videos don't support skipping. Melody doesn't extract YouTube audio. Local video files play as sound only. Choose multiple files for a queue.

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
- [Metrolist 14.2.1](https://github.com/MetrolistGroup/Metrolist/releases/tag/v14.2.1) is an independent third-party program, not compiled into Melody. Its unmodified Windows x64 binaries are provided under the [GPL v3](./dist/Metrolist/LICENSE). The corresponding source is available at no charge from [the upstream v14.2.1 source tree](https://github.com/MetrolistGroup/Metrolist/tree/v14.2.1) or [as a source archive](https://github.com/MetrolistGroup/Metrolist/archive/refs/tags/v14.2.1.zip). To restore the player without Git LFS, extract the upstream `Metrolist-Desktop-windows.zip` to `dist\Metrolist`. The verified ZIP SHA-256 is `577ebc3ff97d81373987a1178fc246d8115219301fd5242a53639ec3b14073ed`.
- [SKILL.md](./SKILL.md) and [.agents](./.agents/skills) contain development instructions, not runtime dependencies. The bundled skills come from [Astra Advisor](https://github.com/DannyMac180/astra-advisor), [Codex Astra Luna Orchestrator](https://github.com/donvito/codex-astra-luna-orchestrator), and [Astra Skill Optimizer](https://github.com/adand-91/gpt-6-astra-skill). Each skill includes its own license.

The desktop checks read Windows media sessions and wallpaper status without changing the desktop. Add `--scores` to verify both public feeds when matches are listed. To test transport commands, open [Playback.html](./Melody.Checks/Playback.html) in Edge, start its quiet test track, and add `--fixture` after `--desktop`. For clip playback checks append `--clip "C:\path\to\sample.mp4"` using a local clip longer than two seconds.
