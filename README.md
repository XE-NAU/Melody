# Melody

Melody is a Windows music player with a translucent desktop widget. Search for a song, play it as audio, download it, and keep your own playlists, all without signing in to anything. It also has a clock, a timer with a ringing alarm, and live football and cricket scores for the teams you follow.

## Versions

**v4.0** is an audio-only player with its own design: search suggestions, a now-playing screen with the queue, one-click downloads, team and league scores with logos, and a single Settings page. Routines, reminders and the old "Files & sources" page were removed. Songs saved or queued in version 3 are moved into a playlist called "Saved songs". Commit each tested update with a descriptive message and push it to `main`. Use annotated tags matching the version in [Melody.csproj](./Melody/Melody.csproj), pushing each release commit and its tag together.

## Getting started

Run [Melody.exe](./dist/Melody.exe) on Windows 11 x64, or clone and launch from PowerShell:

```powershell
git clone https://github.com/XE-NAU/Melody.git
Set-Location .\Melody
.\dist\Melody.exe
```

The executable is unsigned and includes its .NET runtime. The first launch takes longer while Windows extracts the runtime.

The first time it needs to play or download a song, Melody fetches [yt-dlp](https://github.com/yt-dlp/yt-dlp), the open-source audio engine it uses, into `%LOCALAPPDATA%\Melody\tools` and keeps it up to date. Settings and playlists are stored in `%APPDATA%\Melody\settings.json`.

## Search and play

- Start typing in **Search** and pick a suggestion, or press Enter. Switch between **Songs** and **Videos** (live versions and covers, still played as audio only).
- Click a song to play it. Melody builds a mix of similar songs behind it, so music keeps going.
- The now-playing screen shows the cover, the **Up next** queue and a **Related** list. Remove songs from the queue, jump to any song, or save the queue as a playlist.
- The bar at the bottom has previous, play/pause, next, shuffle, repeat (off, all, one), a seek bar, volume and mute. Keyboard media keys work too. Space plays or pauses, Ctrl+F jumps to search, Esc leaves the now-playing screen.

## Downloads

- Every song row has a download button; the current song has one in the bottom bar.
- Songs are saved as audio files in your Music folder under `Melody`. Change the folder in **Settings**.
- **Save songs when I play them** (on by default, in Settings) keeps a copy of each song you play.
- **Downloads** lists what is saved. Saved songs play from the file, without internet.

Melody plays and saves audio from YouTube Music without an account. That is not an official YouTube feature and may stop working when the service changes. Only download music you have the right to keep.

## Playlists

Create playlists with the **+** on any song or from the sidebar. Reorder, rename and delete them on the **Playlists** page. They are kept on this PC.

## Scores

Search for a football or cricket team or competition and follow it. Melody shows live, upcoming and finished matches for what you follow, with team logos, puts the current score on the widget, and shows an alert with a sound when a followed match starts. Data comes from ESPN's public feeds.

## Clock and timer

A clock and a countdown timer with presets. When the timer ends, an alarm rings until you dismiss it.

## Widget and settings

The widget sits on the desktop behind other windows (or on top, with the pin). It shows the current song with controls, the time, the running timer and a followed match. Drag it by the Melody name; it remembers its place.

**Settings** has the download folder, the save-on-play switch, dark or light theme, and the widget options: show or hide, start with Windows, artwork style (cover, vinyl, buddy or your own looping clip) and background strength.

## Build and check

From PowerShell on Windows with the .NET 11 SDK:

```powershell
dotnet build .\Melody.Checks\Melody.Checks.csproj -c Release -warnaserror
dotnet run --project .\Melody.Checks\Melody.Checks.csproj -c Release --no-build -- --desktop
dotnet publish .\Melody\Melody.csproj -c Release -o .\dist
```

Add `--catalog` to test live search, suggestions and mixes, `--scores` to test the sports feeds, and `--audio` (with `--desktop`) to resolve and play a real stream with the volume at zero.

The single-file build uses full self-extraction because WPF's mixed-mode DirectWrite library needs to load from disk. The SDK may flag this compatibility mode with NETSDK1244.

## Included components

- [Melody](./Melody) and [Melody.Checks](./Melody.Checks) are the application source and verification project. The self-contained build includes the .NET runtime ([license](./dist/dotnet-LICENSE.txt), [third-party notices](./dist/dotnet-THIRD-PARTY-NOTICES.txt)) and Windows Desktop runtime ([license](./dist/windowsdesktop-LICENSE.txt)).
- yt-dlp is downloaded at run time from its official releases and is not part of this repository. YouTube Music and ESPN are third-party services; Melody is an independent application and is not affiliated with them.
- [SKILL.md](./SKILL.md) and [.agents](./.agents/skills) contain development instructions, not runtime dependencies. The bundled skills come from [Astra Advisor](https://github.com/DannyMac180/astra-advisor), [Codex Astra Luna Orchestrator](https://github.com/donvito/codex-astra-luna-orchestrator), and [Astra Skill Optimizer](https://github.com/adand-91/gpt-6-astra-skill). Each skill includes its own license.
