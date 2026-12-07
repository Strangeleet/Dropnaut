<p align="center">
  <img src="src/Dropnaut.App/Assets/app-256.png" width="128" alt="The Dropnaut icon: a drop in a pilot's cap">
</p>

<h1 align="center">Dropnaut</h1>

<p align="center">
  <a href="https://github.com/Strangeleet/Dropnaut/releases/latest"><img src="https://img.shields.io/github/v/release/Strangeleet/Dropnaut?label=download" alt="Latest release"></a>
</p>

<p align="center">
  <a href="https://ko-fi.com/strangeleet"><img src="docs/support-en.svg" width="520" alt="Support Dropnaut on Ko-fi"></a>
</p>

<p align="center"><em><a href="README.es.md">Leer en español</a></em></p>

A Windows desktop app that earns Twitch drops for you. It picks the highest-priority campaign you
can earn, finds a live channel that offers it, watches it on your behalf, shows the progress and
claims each drop as soon as it is complete.

- Dark, native-feeling interface built with [Avalonia](https://avaloniaui.net/), in English and
  Spanish (more languages are one file each).
- Lives in the system tray, with the progress in the icon's tooltip.
- Built to keep going: reconnects with growing waits, notices stalled progress and switches channel
  or campaign only when it has to.
- Native executable (NativeAOT): no .NET install needed, starts in well under a second.
- Updates itself from this repository's releases.

## What it does

1. **Checks your Twitch session** and loads the inventory and the current and upcoming campaigns.
2. **Decides what to watch** from your priority list, your exclusions and whether the game account
   is linked.
3. **Picks the best live channel** with drops enabled (within the channels each campaign allows)
   and confirms with Twitch that the campaign can be earned there. You can also pick the channel
   yourself.
4. **Shows the progress** as Twitch reports it: it listens for live updates and, when none arrive,
   asks Twitch directly.
5. **Claims** completed drops and moves on to the next one.
6. **Recovers on its own**: when the stream ends, changes game or loses its drops, when minutes
   stop counting or the network goes away, it retries, switches channel or reloads its state.

### How often the progress updates

Twitch counts watch time in whole minutes and reports it about once a minute, so that is the real
rhythm of the numbers. Under the progress bar the app tells you when the last report arrived, where
it came from (a live update or a query) and when the next one is due. The bar moves in between as
an estimate.

### When a channel goes offline

The app notices (the stream ends, the channel changes game, drops get turned off, or minutes stop
counting) and moves to another one by itself. It does not pick at random: live channels are ranked,
and the one with the most viewers that Twitch confirms for the campaign wins. A channel you picked
by hand is kept for as long as it stays live and keeps counting.

## Install

Download `Dropnaut-<version>-win-x64.zip` from the
[latest release](https://github.com/Strangeleet/Dropnaut/releases/latest), unzip it anywhere and
run `Dropnaut.exe`. It needs 64-bit Windows 10 or 11 and nothing else.

## Using it

| Page          | What it is for                                                                                   |
| ------------- | ------------------------------------------------------------------------------------------------ |
| **Home**      | The drop being earned (image, progress, time left, channel and game), the queue and a summary. The channel can be changed here. |
| **Campaigns** | Every campaign with its drops. Filters, search and buttons to prioritize, exclude or link the account. |
| **Priority**  | The order of your list, the excluded games and what to do when nothing on the list is left. Games are added from a drop-down of the games that have campaigns. |
| **History**   | Every drop you have claimed, by day, and the campaigns you finished or that ended, with how each drop was left. |
| **Activity**  | A readable log of what is going on. It can be copied, and the log folder opened.                  |
| **Settings**  | Drop options, window and tray behavior, notifications, language, updates, account and data.       |

**Closing the window.** A close button means "hide" to some people and "exit" to others, so the
first time you close the window the app asks: keep running in the tray, or exit. Tick *Remember my
choice* and it stops asking; *Settings* has the same choice (ask every time, keep running in the
tray, exit the app), so it can always be changed. Minimizing also hides the window in the tray,
unless you turn that off. From the tray, *Exit* in the icon's menu quits.

**Opening the app** always shows its window. Only one instance runs at a time: opening it again
shows the one already running, also when it is hidden in the tray.

**Notifications** when a drop is claimed come in two styles, chosen in *Settings*: the app's own
card in the corner of the screen, or a standard Windows notification that also stays in the
notification center. *Send a test* shows what the chosen one looks like.

**Start with Windows** is off by default. The app writes to the Windows registry only as a result
of options you turn on: the `Run` key of your user for *Start with Windows*, and the app's name for
Windows-style notifications. Both are removed when you turn the option off. If the app's folder is
moved while *Start with Windows* is on, the entry is pointed at the new place the next time the app
starts. When it is Windows that starts the app, it goes straight to the tray without showing the
window; *Start hidden in the tray* turns that off.

### History

*History* answers "did I get that one?" after a campaign is gone. It has two lists:

- **Claimed drops**: every reward Twitch has awarded to your account, newest first, with the time
  it was awarded. This is Twitch's own record, so it also covers drops claimed on the website or
  before you used the app. The game and campaign are shown for the rewards the app has seen.
- **Finished campaigns**: the campaigns you completed and the ones that ended after you made
  progress in them, with each drop marked as claimed (and when), not completed (with the minutes
  you reached) or not earned. If a drop was watched in full but never claimed, the card says until
  when Twitch still lets you claim it and opens the Twitch inventory for you.

Twitch stops listing a campaign about a day after it ends and never reports the minutes of one
that is over, so the app keeps its own record: campaigns you made progress in are remembered for
45 days after they end. For a campaign that ended while the app was not running, it can still
tell whether each drop was claimed, but not how many minutes you had.

### Language

English is the base language and Spanish is included; pick one in *Settings → Language*. The change
applies at once. The activity log and the log files are always written in English.

To add a language, copy [`src/Dropnaut.App/Assets/Lang/en.json`](src/Dropnaut.App/Assets/Lang/en.json)
to `<code>.json` (for example `pt.json`), translate the texts and set `Language.Name` to the
language's own name. To try a translation without rebuilding, drop the file in
`%LOCALAPPDATA%\Dropnaut\lang\`. Anything a translation lacks falls back to English, and the tests
check that every language has the same texts and placeholders.

### Updates

Shortly after starting, and then twice a day, the app asks GitHub whether a newer release of this
repository exists. When there is one, a button appears at the top of the window and in
*Settings → Updates*; *Update and restart* downloads it, verifies it and restarts the app. Both the
check and automatic installation can be switched on or off there.

The update is checked before it is installed: it must come from this repository's releases, match
the size and SHA-256 that GitHub publishes for the file, and contain the app's executable. The files
in use are set aside and the new ones take their place; if anything fails, the previous files are
put back. Nothing about you or your Twitch account is sent: the request carries only the app's name
and version.

### Command-line options

| Option                    | Effect                                                                     |
| ------------------------- | -------------------------------------------------------------------------- |
| `--minimized`             | Starts hidden in the tray. It is what the *Start with Windows* entry uses. |
| `--data-dir <folder>`     | Uses another data folder (allows separate installs).                       |
| `--import-from <folder>`  | Folder to look in for the `cookies.jar` and `settings.json` to import.     |

## Twitch session

Dropnaut needs a Twitch session. There are three ways to give it one:

- **Sign in with the browser.** Opens a window of Edge, Chrome or another Chromium-based browser
  with a temporary profile; you sign in to Twitch and the window closes by itself. The temporary
  profile is deleted afterwards.
- **Import from a file.** On the sign-in screen or in *Settings → Twitch account*, with
  *Import session…*: a `cookies.jar` file (a JSON list of cookies with `auth-token` and `unique_id`
  for `twitch.tv`).
- **Reuse a session it finds (automatic).** With no session of its own, at start it looks for a
  `cookies.jar` in its folder and the folders above it. If Twitch accepts the token, it is used
  without asking. If a `settings.json` sits next to it, the priority list, the exclusions and the
  priority mode are imported once. It never changes start-up options on its own.

The token is a secret and is treated as one:

- It is stored **encrypted with DPAPI** (Windows user scope) in `session.bin`. Only your user, on
  this computer, can decrypt it.
- It is only sent to `gql.twitch.tv` and `id.twitch.tv`, always over HTTPS, and to Twitch's
  websocket. Images and update checks use separate connections that never carry it.
- It is never written to the logs: every text headed for a log first goes through a filter that
  hides it.

If you sign out from *Settings*, the app stops importing sessions automatically until you sign in
or import one again.

## Where data is kept

Everything is under `%LOCALAPPDATA%\Dropnaut\` (or the folder given with `--data-dir`):

| Item             | Contents                                                          |
| ---------------- | ----------------------------------------------------------------- |
| `settings.json`  | Preferences: priority, exclusions and options.                    |
| `session.bin`    | The Twitch session, encrypted with DPAPI.                         |
| `cache\`         | Downloaded box art and icons (cleaned up after 30 days) and the list of known games. |
| `history.json`   | Claimed rewards and finished campaigns, for the *History* page.   |
| `logs\`          | One log per day and, if there ever is one, `crash.log`.           |
| `lang\`          | Optional extra translations.                                      |
| `update\`        | Working folder of the updater.                                    |

Deleting that folder leaves the app as freshly installed.

## Building

| To…                   | You need                                                                    |
| --------------------- | --------------------------------------------------------------------------- |
| Build and test        | The [.NET 10 SDK](https://dotnet.microsoft.com/download).                    |
| Publish (NativeAOT)   | Also Visual Studio or Build Tools with *Desktop development with C++*.       |

```powershell
dotnet build
```

```powershell
dotnet test --project tests/Dropnaut.Tests
```

```powershell
dotnet run --project src/Dropnaut.App
```

Warnings are treated as errors, so the build has to end with 0 errors and 0 warnings.

### Publishing a release

1. Set the new version in `AppVersion` in [`Directory.Build.props`](Directory.Build.props).
2. Publish and pack:

   ```powershell
   .\publish.ps1
   ```

   This leaves the app in `dist\` (`Dropnaut.exe` and the three native libraries of the graphics
   engine that go next to it) and the package in `artifacts\release\Dropnaut-<version>-win-x64.zip`.
3. Create the release with that zip attached, tagged `v<version>`:

   ```powershell
   gh release create v0.4.1 artifacts\release\Dropnaut-0.4.1-win-x64.zip --title "v0.4.1" --generate-notes
   ```

Installed copies find it on their next check. The updater takes the latest release that is not a
draft or a pre-release, and in it the file whose name ends in `-win-x64.zip`. The releases have to
be readable without signing in, so the repository must be public for updates to work.

`publish.ps1` runs `dotnet publish src/Dropnaut.App -c Release -o dist` after adding the Visual
Studio Installer folder to `PATH`, because on some setups the linker fails with
`'vswhere.exe' is not recognized` without it.

### Why NativeAOT

Both options were measured with the same code on the same computer:

| Measure                           | NativeAOT (chosen)         | ReadyToRun + trimming (single file) |
| --------------------------------- | -------------------------- | ----------------------------------- |
| Window visible, warm start        | ~0.2 s                     | ~0.55 s                             |
| Window visible, first start       | ~2.5 s                     | ~4.4 s                              |
| Memory with the window open       | ~158 MB (118 MB private)   | ~196 MB (128 MB private)            |
| Threads                           | 37                         | 45                                  |
| Published size                    | 44 MB (exe + 3 DLLs)       | 70 MB (one exe)                     |

NativeAOT starts more than twice as fast, uses less memory and takes less space. Its one drawback is
that it publishes the exe next to three native libraries instead of a single file. Hidden in the
tray, the app drops the images it holds and hands unused memory back to Windows.

## Code layout

```
Dropnaut.slnx
Directory.Build.props         App name, version, repository and common build settings
src/
  Dropnaut.Core/              Logic with no interface
    Auth/                     Encrypted session, import and browser sign-in
    Config/                   Settings and paths
    Infra/                    Activity log, backoff, rate limiting
    Model/                    Campaigns, drops, games and channels
    Twitch/                   GQL client, websocket, playback and response parsing
    Engine/                   Rules, planner, channel picker, watchdog and the watch engine
    History/                  Record of claimed rewards and finished campaigns
    Update/                   Release lookup, download, verification and file swap
  Dropnaut.App/               Avalonia interface (MVVM with CommunityToolkit.Mvvm)
    Services/                 App host, image cache, single instance, notifications
    Localization/             Language loading and the XAML text extension
    Assets/Lang/              One JSON file of texts per language
    ViewModels/  Views/       One pair per page
    Controls/  Styles/        Own controls, palette, icons and styles
tools/
  make-icon.py                Draws the app icon in every size
  make-support-button.py      Draws the animated support button of this page
docs/                         Pictures used by this page
tests/
  Dropnaut.Tests/             Parsing, rules, selection, engine, history, updater and language tests
```

The watch engine is a single loop that takes signals (live updates, playback results, commands from
the interface) and, after each one, checks again what it should be watching. All network work
happens off the interface thread.

### Renaming the app

The name, the repository it updates from and the support link are set in one place:
`AppName`, `AppRepository` and `AppSupportUrl` in `Directory.Build.props`. The executable name, the
window title, the data folder, the single-instance name and the start-up entry all come from there.
Leaving `AppRepository` or `AppSupportUrl` empty removes the updater or the support button.

An installation keeps things under the app's name, so when changing `AppName` add the old one to
`AppFormerNames` (several are separated by `;`). The first start under the new name then moves the
data folder, reads the session saved under the old name and saves it under the new one, and, with
*Start with Windows* on, replaces the start-up entry. Nobody has to sign in again.

The icon is drawn by a script, so it can be changed and produced again in every size (needs Python
with Pillow): `python tools/make-icon.py src/Dropnaut.App/Assets`. The support button at the top of
this page is drawn from the same character: `python tools/make-support-button.py docs`.

## Troubleshooting

- **The progress does not move and another app or tab is watching Twitch with the same account.**
  Twitch credits one stream at a time per account, so the minutes get split. Leave only one.
- **"Offline".** The app retries by itself with growing waits; *Retry now* does it at once.
- **It suddenly asks you to sign in.** Twitch invalidated the token. Sign in with the browser or
  import a new session.
- **A campaign is not being earned.** Look at its card in *Campaigns*: its account may not be
  linked, it may be excluded, or it may be off your list while the mode is *Only my list*.
- **"You have the latest version" but a newer release exists.** The updater can only see releases
  that are public.

## Support

Dropnaut is free. If it saves you time, you can buy me a coffee on Ko-fi: donations are what
keeps this project going.

<p align="center">
  <a href="https://ko-fi.com/strangeleet"><img src="docs/support-en.svg" width="520" alt="Support Dropnaut on Ko-fi"></a>
</p>
