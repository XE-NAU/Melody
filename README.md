# Melody

Melody is a Windows music player with guest online search, in-page playback, local playlists and a translucent desktop widget. No Google login, developer credentials or separate player are required. It also includes routines, a clock, countdowns, recurring reminders and live scores.

## Versions

**v3.0** replaces the v2 website window and OAuth library with guest search and playlists saved on this PC. Commit each tested update with a descriptive message and push it to `main`. Use annotated tags matching the version in [Melody.csproj](./Melody/Melody.csproj), pushing each release commit and its tag together.

## Getting started

Run [Melody.exe](./dist/Melody.exe) on Windows 11 x64, or clone and launch from PowerShell:

```powershell
git clone https://github.com/XE-NAU/Melody.git
Set-Location .\Melody
.\dist\Melody.exe
```

The executable is unsigned and includes its .NET runtime. First launch may take longer while Windows extracts the runtime. Online playback requires the [Microsoft Edge WebView2 Evergreen Runtime](https://developer.microsoft.com/microsoft-edge/webview2/), normally present on Windows 11. Local music and the desktop tools work without a Google account.

## Search, play and save

1. Melody opens on **Search**. Type a song, artist or album and press Enter, or choose a genre. Switch between **Songs** and **Videos**. Searches use public YouTube Music metadata without signing in. The unofficial search interface can change or be rate-limited.
2. Click a result to play in the same window. The visible [YouTube embedded player](https://developers.google.com/youtube/iframe_api_reference) streams the music. Playback depends on regional availability, guest access and the publisher allowing embeds. If a song is unavailable, try another result or the Videos filter.
3. Choose **Add to playlist**, name your first playlist and select **Create and add**. In **Playlists**, choose **Play all** or start at any song. Reorder, rename and delete playlists on this PC. Your playlists contain links and labels, not downloaded audio, and do not sync to an account.
4. Use **+** to queue a song or paste a link under **Queue & saved**. Click **Save** to keep a favorite. Selecting a search result or playlist starts a playing list from that point. Repeat cycles **off → list → one → off**. For a YouTube playlist link, the embedded player handles transitions inside that playlist.
5. The player stays on screen while browsing other Melody pages. Use **+ Playlist** or **+ Routine** to reuse the current song. Closing the player stops the stream but leaves the search results intact. Minimizing or hiding Melody pauses online playback; use the widget to return to the player.

## Offline music

Under **Files & sources**, choose local audio or video files, or paste a direct HTTPS link to an MP3, M4A or WAV that you are authorized to download. Downloads go to `Music\Melody`. The app rejects redirects, streaming pages and files above 300 MB. Use **Play downloaded music** to listen offline. Melody does not extract or download YouTube streams.

## Clock and countdown

Choose **Clock & timer** or click the clock on the widget. Set hours, minutes and seconds or choose a preset, then **Start timer**. Pause and resume on either window. Reset restores the initial duration; cancel clears it. The countdown uses the system clock and rings once after expiry, including after waking the PC. Keep Melody running. Music isn't required and won't be paused.

## App and widget

Use **Show widget** in the sidebar, drag its Melody header to place it, and pin it to keep it above other apps. Position, visibility, opacity and pin state are remembered. In **Widget & style**, optionally enable **Start the widget when I sign in to Windows**. This registers the current executable for your Windows account with `--widget`. If you move it, enable the option again from the new location.

Closing the app window keeps the widget running if visible. Open the app from the widget's top-right button or launch Melody again. **Quit Melody** stops all Melody windows, playback and reminders. The widget is an independent window, not an Explorer extension.

## Style and routines

- **Widget & style:** choose Vinyl, Buddy, or a muted looping clip. Try an H.264 MP4 if a codec isn't supported. The animation follows playback.
- **Routines:** save a name, animation and theme with an optional music link, wallpaper, and up to ten trusted local `.exe` files. Click a saved shortcut in the app or widget. The optional Do not disturb action opens Windows Notifications settings for you to toggle it; it cannot switch it automatically. Only start routines you trust. Opened apps stay running after the routine ends.
- **End routine** restores the previous style and wallpaper without stopping music. Use a fixed Windows picture shared by all monitors. Keep the original and replacement files in place. Melody checks for a pending restore at launch after an interrupted session. If you changed the wallpaper yourself, Melody leaves the new one alone.
- **Sleep timer for music** is a separate optional section below the countdown. It ends the active routine and requests pause on the original player. A closed or replaced session may no longer respond. Quitting cancels timers, restores any routine wallpaper and stops local files, but leaves external players running.

## Scores and reminders

- **Scores:** enable cricket and/or soccer, then pick teams from the current schedule. Without picks, all matches in that sport rotate. The widget advances every 12 seconds or on click. ESPN's public scoreboards update in Melody every two minutes and can be delayed or unavailable.
- **Reminders:** enter a message such as "Drink water" and an interval of 1 to 10,080 minutes. A popup appears even with the main window hidden. System sound is optional. Dismiss restarts the interval; snooze postpones once. Overdue reminders reappear at the next launch.

Settings, local paths, named playlists, saved links, teams and reminders are stored in `%APPDATA%\Melody\settings.json`. Melody uses a separate private WebView2 profile for the embed. Version 3 does not read, transfer or delete earlier Google credentials. If you previously granted API access, you can remove it through [Google account connections](https://myaccount.google.com/connections).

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

The desktop checks read Windows media sessions and wallpaper status without changing the desktop. Add `--catalog` to test live song and video results and pagination, and `--scores` to verify both public sports feeds. To test optional browser transport commands, open [Playback.html](./Melody.Checks/Playback.html) in Edge, start its quiet test track, and add `--fixture` after `--desktop`. For clip playback checks append `--clip "C:\path\to\sample.mp4"` using a local clip longer than two seconds.
