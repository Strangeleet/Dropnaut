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

<p align="center">
  <img src="docs/screenshots/home.png" width="860" alt="The Home page: the drop being earned with its progress, the channel being watched, a summary and the queue of campaigns">
</p>

## Features

**Earning drops**

- **Hands-free.** Picks the campaign, finds a live channel with drops, watches it for you, shows
  the progress and claims every drop the moment it is complete. Then it moves on to the next one.
- **Your priorities.** An ordered list of games, a list of games to never watch, and three ways to
  carry on when the list runs out: only my list, whatever ends first, or whatever is tightest on
  time.
- **Knows what can be earned.** Leaves out campaigns whose game account is not linked (with a
  button to link it) and still earns badges and emotes, which need no linked account.
- **The right channel, checked.** Ranks the live channels by viewers, respects campaigns limited to
  certain channels and confirms with Twitch that the campaign can be earned there before spending
  minutes on it.
- **Your channel, if you prefer.** Pick the channel yourself; it is kept for as long as it stays
  live and keeps counting.
- **Honest progress.** The minutes as Twitch reports them, the time left, when the drop should be
  ready, when the last report arrived and when the next one is due.
- **Keeps going on its own.** When a stream ends, changes game or loses its drops, when minutes
  stop counting or the network goes away, it retries with growing waits, switches channel or
  reloads its state.
- **Pause and resume** whenever you want.

**Keeping track**

- **Campaigns.** Every active and upcoming campaign with its drops, filters (in queue, linked, not
  linked, upcoming), search, and one click to prioritize, exclude, link the account or open the
  campaign on Twitch.
- **History.** Every drop awarded to your account, by day, and the campaigns you finished or that
  ended, with how each drop was left, even after Twitch stops listing them.
- **Activity.** A log in plain words, with technical details on request, a copy button and a
  shortcut to the log folder.
- **Notifications** when a drop is claimed, in the app's own style or as standard Windows
  notifications, with a button to try them.

**At home on Windows**

- **System tray.** Closing or minimizing sends it to the tray, where it keeps earning; the icon's
  tooltip shows the progress. The first time you close the window it asks what you mean, and
  remembers the answer if you want.
- **Start with Windows**, off by default, straight to the tray.
- **One instance.** Opening the app again shows the one already running.
- **Fast and light.** A native executable (NativeAOT): no .NET install needed, the window is up in
  well under a second, and memory is handed back while it is hidden.
- **Updates itself** from this repository's releases, verifying every download, automatically or
  when you say so; a version you do not want can be skipped.
- **English and Spanish**, switched on the spot; another language is one more file.
- **Dark interface** built with [Avalonia](https://avaloniaui.net/).

**Your account, kept safe**

- **Three ways to sign in:** with your browser, by importing a session file, or by reusing a
  session it finds.
- The session is **encrypted with DPAPI** for your Windows user, sent **only to Twitch** and
  **never written to a log**.
- The registry is written only for options you turn on, and cleaned when you turn them off.
- **Try it without an account.** `Dropnaut.exe --demo` shows the app working with made-up
  campaigns, and sends nothing anywhere.

## Screenshots

<table>
  <tr>
    <td width="50%" valign="top">
      <img src="docs/screenshots/campaigns.png" alt="The Campaigns page: cards with every campaign, its state and the progress of each drop">
      <br><b>Campaigns</b>: every campaign and its drops, with filters, search and one-click priority.
    </td>
    <td width="50%" valign="top">
      <img src="docs/screenshots/priority.png" alt="The Priority page: the ordered list of games, what to watch when the list runs out, and the excluded games">
      <br><b>Priority</b>: your list, what to do when it runs out, and the games to leave out.
    </td>
  </tr>
  <tr>
    <td width="50%" valign="top">
      <img src="docs/screenshots/history.png" alt="The History page: the drops claimed, grouped by day">
      <br><b>History</b>: every drop awarded to your account, by day.
    </td>
    <td width="50%" valign="top">
      <img src="docs/screenshots/finished.png" alt="The History page: finished campaigns with how each drop was left">
      <br><b>Finished campaigns</b>: how each drop was left once a campaign is over.
    </td>
  </tr>
  <tr>
    <td width="50%" valign="top">
      <img src="docs/screenshots/settings.png" alt="The Settings page: drop options, window and tray behavior and notifications">
      <br><b>Settings</b>: drops, window and tray, notifications, language, updates, account and data.
    </td>
    <td width="50%" valign="top">
      <img src="docs/screenshots/notification.png" alt="The notification the app shows when a drop is claimed">
      <br><b>Notification</b>: what you see when a drop is claimed.
    </td>
  </tr>
</table>

<sub>The pictures were taken in the demo: the campaigns, rewards and art are real ones from Twitch,
while the account, its progress and the channels are made up.</sub>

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

The first time, Windows may show a blue "Windows protected your PC" notice. The [FAQ](#faq)
explains why and what to do.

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
repository exists. When there is one, a notice appears at the bottom of the window, and a
notification if the app is in the tray. It has three answers:

- **Update and restart** downloads the version, verifies it and restarts the app.
- **Later** hides the notice until the app is started again; a button stays at the top of the window.
- **Skip this version** ends the notices about that version, on this and later starts. The version
  after it is announced as usual, and the skipped one can still be installed from
  *Settings → Updates*.

With automatic installation switched on in *Settings → Updates*, the app updates without asking and
says so the next time its window is looked at. The check itself can be switched off there too.

A copy installed with winget is updated with winget instead, because winget keeps track of the files
it installed: the app never replaces them itself and does not offer to install updates
automatically. It announces a version once winget has it, and the notice gives the command to run
after exiting the app from its tray icon, `winget upgrade Strangeleet.Dropnaut`, with a button that
copies it.

The update is checked before it is installed: it must come from this repository's releases, match
the size and SHA-256 that GitHub publishes for the file, and contain the app's executable. A release
whose package has no published SHA-256 is not installed at all; the button opens its page instead. The files
in use are set aside and the new ones take their place; if anything fails, the previous files are
put back. Nothing about you or your Twitch account is sent: the request carries only the app's name
and version.

### Command-line options

| Option                    | Effect                                                                     |
| ------------------------- | -------------------------------------------------------------------------- |
| `--minimized`             | Starts hidden in the tray. It is what the *Start with Windows* entry uses. |
| `--data-dir <folder>`     | Uses another data folder (allows separate installs).                       |
| `--import-from <folder>`  | Folder to look in for the `cookies.jar` and `settings.json` to import.     |
| `--demo`                  | Shows the app working with made-up campaigns and an invented account. No sign-in, nothing sent to Twitch, and nothing kept: it uses a temporary folder of its own, emptied at each start. |
| `--demo <file>`           | The same, with the campaigns listed in a JSON file such as [`docs/screenshots/demo.json`](docs/screenshots/demo.json), the one behind the pictures on this page. Only the pictures it points to are downloaded. |

## Twitch session

Dropnaut needs a Twitch session. There are four ways to give it one:

- **Sign in with my browser.** Opens Twitch's sign-in in a tab of your usual browser, where you
  are already signed in to your accounts, so there is nothing to type again. Twitch hands the
  session to its own site, not to the app: the sign-in ends on Twitch's home page with the
  session in the address (`https://www.twitch.tv/#access_token=…`). Copy that address (`Ctrl+L`,
  then `Ctrl+C`) and that is all: a small hint over the browser reminds you of it, and Dropnaut
  notices the copy, takes the address from the clipboard, empties the clipboard and signs in.
  While it waits it looks at what is copied for that address alone; nothing else is ever taken.

  That address is a key to your account. It stays in that tab and in your browser's history
  until you close the one and delete the other, and in Windows' clipboard history (`Win+V`) if
  you have that turned on. Signing out from *Settings* makes every such copy worthless, because
  Twitch then ends the session itself. Use the next way if you would rather leave nothing behind.
- **Use a separate browser window.** Opens a window of Edge, Chrome or another Chromium-based
  browser with a temporary profile of its own, signed out of everything, which is why Google or
  Twitch ask for your account again there. The app reads the address the sign-in ends on by
  itself, the window closes and the temporary profile is deleted: nothing stays in your browser.

  A browser lets a program read its addresses only in a profile started for that purpose, never
  in your everyday one, and that is what keeps other programs out of your sessions. It is why
  the first way needs you to copy the address and this one needs a window of its own. Twitch's
  sign-in codes (its "activate your device" page) are no way around either: Twitch gives them
  only to identities that are not shown the drop campaigns.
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
- It is never written to the logs, `crash.log` included: every text headed for one first goes
  through a filter that hides the token, and anything else shaped like one.

If you sign out from *Settings*, the session is deleted from this computer and Twitch is asked to
end it, so the token stops working wherever a copy of it may be. The one exception is a session
imported from another app's file: that one is left open at Twitch, because the other app goes on
using it. After signing out, the app also stops importing sessions automatically until you sign in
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
| Build and test        | The [.NET 11 SDK](https://dotnet.microsoft.com/download).                    |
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

   This leaves the app in `dist\` (`Dropnaut.exe`, the three native libraries of the graphics
   engine that go next to it, `LICENSE.txt` and `THIRD-PARTY-NOTICES.txt`) and the package in
   `artifacts\release\Dropnaut-<version>-win-x64.zip`. The notices are written by
   `tools\make-notices.ps1` from the packages the build used; it stops when a package has no entry
   in it, so a new dependency cannot be released without its license.
3. Scan the package and the executable inside it on VirusTotal:

   ```powershell
   .\tools\virustotal.ps1 -UpdateReadme
   ```

   It looks both files up by their SHA-256, uploads the ones VirusTotal has not seen, waits for the
   engines and says which ones, if any, flagged a file. When none did, it writes the result in the
   [FAQ](#has-it-been-scanned-for-malware), to commit once the release is out. When an engine flags
   a file, stop there: report the false positive to the engine's maker (Microsoft takes them on its
   [submission page](https://www.microsoft.com/en-us/wdsi/filesubmission)) and explain it in the FAQ.

   It needs a VirusTotal API key; the free one of a
   [VirusTotal Community account](https://www.virustotal.com/gui/join-us) is enough. Save it once
   with `.\tools\virustotal.ps1 -SetKey`: it is checked, then kept encrypted for your Windows user
   (DPAPI) in `%USERPROFILE%\.dropnaut\virustotal.key`; `VT_API_KEY`, when set, is used instead.
   The free API takes four requests a minute, so a scan takes a few minutes.
4. Create the release with that zip attached, tagged `v<version>`:

   ```powershell
   gh release create v0.4.13 artifacts\release\Dropnaut-0.4.13-win-x64.zip --title "v0.4.13" --generate-notes
   ```
5. Propose it to WinGet:

   ```powershell
   .\tools\winget.ps1 -Submit
   ```

   It writes the manifests of the published release (its address, SHA-256 and date come from
   GitHub) to `artifacts\winget\<version>`, checks them with `winget validate` and opens the pull
   request to [microsoft/winget-pkgs](https://github.com/microsoft/winget-pkgs) from your fork of
   it, which it creates or brings up to date first. Without `-Submit` it only writes and checks
   them. WinGet's own validation then installs the package on a clean machine; once a maintainer
   merges the pull request, `winget upgrade` offers the new version.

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
  make-notices.ps1            Writes the third-party notices that go in the package
  virustotal.ps1              Scans a release on VirusTotal and puts the result in the FAQ
  winget.ps1                  Writes the WinGet manifests of a release and proposes them
docs/                         Pictures used by this page
  screenshots/                The screenshots, and the demo file they were taken with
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

The screenshots are taken in the demo, so that they never show anybody's account:
`Dropnaut.exe --demo docs\screenshots\demo.json` shows real campaigns next to an invented account.

## FAQ

### Windows says "Windows protected your PC" when I open it

That blue notice is Microsoft Defender SmartScreen. It means that Windows does not know the program
yet, not that it found anything wrong with it: Dropnaut is not signed with a paid publisher
certificate, and SmartScreen shows this for any such program until enough people have run it.
Click **More info** and then **Run anyway**. It only asks the first time.

If you would rather check before running it:

- Download it only from this repository's
  [releases](https://github.com/Strangeleet/Dropnaut/releases).
- Compare the file with the SHA-256 that GitHub shows next to it on the release page:

  ```powershell
  Get-FileHash .\Dropnaut-<version>-win-x64.zip -Algorithm SHA256
  ```
- All the code is here, and [Building](#building) explains how to make the same package yourself.

### Has it been scanned for malware?

Yes. The package of version 0.4.13 and the executable inside it were scanned on VirusTotal on
2026-12-14, and no engine flagged either of them:

| File                          | Result          | Report |
|-------------------------------|-----------------|--------|
| `Dropnaut-0.4.13-win-x64.zip` | 0 of 67 engines | [VirusTotal](https://www.virustotal.com/gui/file/4d52ee37aedaabdfd45f46e6c0bb8557db1ee74bc708ee965fef86c3cd2c68c4) |
| `Dropnaut.exe`                | 0 of 69 engines | [VirusTotal](https://www.virustotal.com/gui/file/5d64a0b499b10671fc663ba8a4cc9389201b3327bbbf757bdf7deaffee26f8bd) |

A report belongs to one exact file: its address ends in that file's SHA-256, which you can compare
with what you downloaded. To check any other version yourself, drop its zip on
[virustotal.com](https://www.virustotal.com/gui/home/upload).

### My antivirus flags it

It can happen to small programs that are new and unsigned: some antivirus engines distrust them on
those grounds alone, and report a generic name ending in `!ml` or a "potentially unwanted app".
Check the download as described above and, if it matches, please
[open an issue](https://github.com/Strangeleet/Dropnaut/issues) saying which antivirus it was and
the name it gave, so that the false positive can be reported to its maker.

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

## License and disclaimer

Dropnaut is free software under the [MIT License](LICENSE). The package of each release also carries
`THIRD-PARTY-NOTICES.txt`, with the licenses of what it is built with: .NET, Avalonia, Skia,
HarfBuzz, ANGLE, the Inter typeface and others.

Dropnaut is an independent project. It is not affiliated with, endorsed by or sponsored by Twitch
Interactive, Inc.; "Twitch" is a trademark of its owner. The app watches streams on your behalf with
your own account, which Twitch's terms may not allow: whether to use it, and what that may mean for
your account, is yours to weigh. It comes with no warranty of any kind, as the license says.
