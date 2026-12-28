# Melody

Melody is a Windows music player with a translucent desktop widget. Search for a song, play it as audio, download it, and keep your own playlists, all without signing in to anything. It also has a clock, a timer with a ringing alarm, and live football and cricket scores for the teams you follow.

## Versions

**v8.0** keeps the notch in view and out of Alt+Tab, lets you choose what it shows, and adds a detailed score board. **v7.0** adds the notch (a second widget style at the top of the screen), a clipboard history, a sound mixer and reminders. **v6.0** lets you use your own pictures for the app logo, the window background and the widget background. **v5.0** makes downloads manual, with a delete button for saved songs; keeps Melody running in the system tray when its window is closed; keeps the widget in view when you show the desktop; adds a resizable widget with a small scores-only view; and adds spoken score updates. **v4.0** was the move to audio-only playback with Melody's own design. Songs saved or queued in version 3 are moved into a playlist called "Saved songs". Commit each tested update with a descriptive message and push it to `main`. Use annotated tags matching the version in [Melody.csproj](./Melody/Melody.csproj), pushing each release commit and its tag together.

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

- Playing a song never saves it. Melody fetches a temporary copy to play and removes it once the queue has moved on; nothing temporary is left when you quit.
- To keep a song, use the download button on its row, or the one in the bottom bar for the current song.
- Songs are saved as audio files in your Music folder under `Melody`. Change the folder in **Settings**.
- **Downloads** lists what is saved. Saved songs play from the file, without internet, and stay until you delete them. The bin button on a row moves that file to the Recycle Bin; on a drive without one, Windows asks before removing it for good.

Melody plays and saves audio from YouTube Music without an account. That is not an official YouTube feature and may stop working when the service changes. Only download music you have the right to keep.

## Playlists

Create playlists with the **+** on any song or from the sidebar. Reorder, rename and delete them on the **Playlists** page. They are kept on this PC.

## Scores

Search for a football or cricket team or competition and follow it. Melody shows live, upcoming and finished matches for what you follow, with team logos, puts the current score on the widget, and shows an alert with a sound when a followed match starts. Data comes from ESPN's public feeds.

The notch's Scores tab is a full score board for one match at a time, with arrows to step through the matches you follow (it stays on the match you are reading instead of moving on by itself). It shows the competition, stage and venue; the state (the minute, or the innings and overs, or the start time and how long until then, or the result); both teams with full names; and the detail. For football that is the scorers with minutes, red cards, the half-time score, possession, shots and corners, or each side's recent form before kick-off. For cricket it is every innings, the two batters with runs and balls, the bowler's figures, the run rate, the target and required rate in a chase, the last wicket and the balls of the current over. The small card on the desktop widget carries the most useful of these on its third line.

Turn on **Spoken commentary** to hear updates for followed live matches while you work: in cricket each ball with the batter and bowler and the score after every over, in football kick-off, goals, red cards, half-time and full-time. The speaker button on the widget mutes and unmutes it. Melody words these updates itself from the match data.

## Clock and timer

A clock and a countdown timer with presets. When the timer ends, an alarm rings until you dismiss it.

## Widget, tray and settings

The widget sits on the desktop behind other windows (or on top, with the pin) and stays in view when you show the desktop with Win+D or a three-finger swipe down. It shows the current song with controls, the time, the running timer and a followed match. Drag it by the Melody name; it remembers its place. Right-click it to open Melody, change what it shows, hide it or quit.

Choose what the widget shows in **Settings**: everything, music, or scores only. The scores-only view is a small card you drag by its body; a click shows the next match. The size slider scales the widget from 60% to 150%.

Closing the Melody window does not stop the music. Melody stays in the system tray beside the clock: click the icon to open it, right-click for play/pause, next, the widget and **Quit Melody**. Quit is also at the bottom of the sidebar.

**Settings** has the download folder, dark or light theme, and the widget options: show or hide, start with Windows, card or notch, what it shows, size, artwork style (cover, vinyl, chibi, or your own GIF or looping video) and background strength.

## The notch

The widget has two styles; choose one in **Settings**, or from the widget's right-click menu.

- **Card** is the desktop widget described above.
- **Notch** is a small see-through pill at the top centre of the screen. It shows what is going on: the song while music plays (with bars that bounce to show it is playing), the countdown while a timer runs, the score while a followed match is live, and the date and time otherwise. When several are going on, the one that started last is shown, unless you choose otherwise (see below). A slider in Settings sets how see-through the pill is.

Rest the pointer on the notch (or click it) and it opens into a panel with a tab for each feature: music controls, timer (start, pause, cancel), scores, reminders, clipboard and the sound mixer. The button at the top right opens the matching page in Melody. Move the pointer away and it closes; the pin button beside it keeps the panel open until you unpin it or press Esc.

**Choosing what the pill shows.** The tab you pick in the panel (Music, Timer or Scores) is what the pill shows after it closes, so leave on Scores and the live score stays up while music plays, with small bars beside it to show the song is still going. If the kind you chose has nothing to show, the pill falls back to whatever started last. The same choice, including **Automatic**, is in Settings and in the notch's right-click menu.

The notch stays above other windows and in view when you show the desktop, and it is not listed in Alt+Tab. It steps aside while a full-screen video, game or presentation is showing. If you would rather have it behind your windows, on the desktop, turn off **Keep above other windows** in its right-click menu. The size slider in Settings scales it too.

The **Artwork** setting applies to the notch as well as the card: the song's cover, a spinning record, **Chibi** (a little character with headphones who moves to the music), or **My own**, which shows an animated GIF or looping video you choose and moves while music plays.

## Reminders

Add a short message and when it should appear: after some minutes or at a time of day, once or repeating. When it is due, Melody shows a small alert with a chime, with **Done** and **Snooze 10 min**; on the notch the message also takes over the pill for a moment. An alert nobody answers closes after two minutes, and a one-time reminder then comes back ten minutes later rather than being lost. Reminders are kept with your settings.

## Clipboard

Melody keeps a list of the text you copy in any app; click an entry to copy it again. Pin entries you want to keep. Unpinned history is forgotten when Melody quits unless you turn on **Keep history after closing Melody**. Text that password managers mark as private is not recorded, and you can switch the history off.

## Sound mixer

The master volume and mute for your speakers or headphones, and a volume slider and mute button for each app that is making sound, as in the Windows volume mixer.

## Your own logo and backgrounds

In **Settings** you can choose your own picture for three things:

- **App logo**: replaces Melody's logo in the sidebar, on the widget, in the taskbar and beside the clock.
- **Window background**: shows behind the Melody window, with a slider for how strongly it shows.
- **Widget background picture**: shows behind the widget; the widget's background strength slider sets how much the panel colour covers it.

Melody copies each picture you choose into `%APPDATA%\Melody\Pictures` (the **Open folder** button in Settings takes you there). You can also put a file there yourself, named `logo`, `window` or `widget` with a `.png`, `.jpg`, `.jpeg`, `.bmp`, `.gif`, `.ico` or `.webp` ending, and Melody uses it the next time it starts. Removing a picture in Settings deletes only Melody's copy, never your original.

The icon of `Melody.exe` itself, as shown in File Explorer and on shortcuts, is built into the program from [Melody.ico](./Melody/Melody.ico). Replace that file and publish again to change it.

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
