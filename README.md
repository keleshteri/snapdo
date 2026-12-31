# SnapDo

Highlight text anywhere on Windows, press a hotkey, and it's on your to-do list.

> **Status: v15.** Hotkey capture, instant save, a Chrome/Edge extension, source tracking with icons and filters, search, due dates and reminders, undo, backups and CSV export, light and dark mode, your own hotkeys, start with Windows, a notification Inbox, two-way ClickUp, an installer, signed one-click updates, winget and store-ready packaging. Your tasks stay on your PC; SnapDo goes online only to check for updates and, if you add an account, to sync ClickUp.

## Install

Download from the [latest release](https://github.com/keleshteri/snapdo/releases/latest):

- **Installer (recommended):** `SnapDo-x.y.z-win-x64-setup.exe` (`win-arm64` for Windows on ARM). It installs for your Windows account only, with no admin rights, into `%LocalAppData%\Programs\SnapDo`, and adds SnapDo to the Start menu and to **Settings → Apps**. You can add a desktop shortcut and start SnapDo at sign-in. Uninstall from **Settings → Apps**; it asks whether to delete your tasks too (the default keeps them).
- **Portable:** `SnapDo-x.y.z-win-x64.zip`. Unzip `SnapDo.exe` into any folder you can write to and run it.
- **winget** (once SnapDo is listed there): `winget install keleshteri.SnapDo`. This runs the same installer, and `winget upgrade` works too.

Both update themselves. .NET is included, and your tasks live in `%AppData%\SnapDo`, so updating, reinstalling or switching between the two keeps them.

SnapDo isn't code-signed (a certificate costs money every year), so Windows SmartScreen may show *"Windows protected your PC"* the first time: **More info**, then **Run anyway**. The warning fades as more people download a release. To check a download is genuine, see [Safe releases](#safe-releases). SnapDo collects nothing about you; see the [privacy policy](PRIVACY.md).

## How to use

1. Select some text in any app (Slack, a browser, an email…).
2. Press **Ctrl+Alt+T** (you can change it in Settings).
3. A small popup opens with the text filled in. Edit it if you like, then press **Enter** to save
   (**Shift+Enter** adds a new line, **Esc** cancels).

### Even faster

- **Ctrl+Alt+Shift+T** saves the selection immediately, with no popup. A notification confirms it (*Saved to SnapDo ✓*).
- **Nothing selected?** If you copied text in the last 30 seconds (Ctrl+C, or "Copy" in a menu), SnapDo uses that. This also works in terminals: copy the text, then press the hotkey.
- If there is nothing to use, the popup opens empty so you can type a task.

Open the task list by double-clicking the blue **S** tray icon. Tick tasks off. To change a task, click **✎** (or double-click it, or press **F2**). To remove one, click **🗑** (or select it and press **Delete**).

### Voice input (English, Persian, Arabic, German)

Say a task instead of typing it. Turn it on in **Settings → Voice** and choose the languages you speak; SnapDo downloads the speech models once (about 30 MB per language model; English and Persian share one, ~100 MB for all four).

- **Hold Ctrl+Alt+V**, say your task, and let go. SnapDo writes it down and saves it as a task, with the app you were in as its source. A bar at the bottom of the screen shows the words as you speak.
- **Or tap Ctrl+Alt+V** once to start and again to finish (handy for longer tasks). **Esc** cancels.
- With more than one language chosen, SnapDo works out which one you are speaking.
- **When you finish speaking** can be *Save it as a task* (the default) or *Open it in the quick-add popup* to check the words first. Speaking while the popup is open adds the words to it.
- Recognition runs on your PC with [tinyasr](https://github.com/dkaraush/tinyasr) (Apache-2.0): it works offline, and your voice is never saved or sent anywhere. The models leave memory after 10 minutes without use.
- English words inside a Persian sentence come out in Persian letters (one language per recording).

### Hold a mouse button to talk

In **Settings → Voice → Hold a mouse button to talk**, choose the back or forward side button (or the wheel button) and whether it does voice typing or a voice task. Hold it and speak, or click once to start and again to finish; Esc cancels. SnapDo keeps that button for itself, so it no longer goes back or forward in browsers (the wheel button: middle-click no longer works elsewhere). Off until you choose a button.

### Voice messages and audio files

Turn a Telegram or WhatsApp voice message, or an MP3, M4A, WAV, WMA, FLAC or MP4 file, into text: **Transcribe a voice message…** in the tray menu or in Settings → Voice, or drop the file on the task list. In Telegram Desktop, right-click a voice message → **Save As** (the dialog opens in Downloads\Telegram Desktop). SnapDo works out the language, shows the text to check, and you **Save as task** (with the file as its source) or **Copy** it. Up to 30 minutes per file, recognized on your PC like everything else; a one-minute message takes a few seconds.

### Making voice input better

In **Settings → Voice**:

- **Tidy Persian spelling** (on): Persian ی and ک instead of the Arabic letters, and half-spaces where Persian writing uses them: می‌خواهم, کتاب‌ها, بزرگ‌تر, خانه‌ای.
- **Word fixes**: one per line, what it types → what you want, such as `snap do → SnapDo` for names and terms it keeps getting wrong. Whole words, any case; `->` works too, and an empty right side removes the word. They apply to voice tasks and voice typing.
- **Turn music and videos down while I speak** (off): other apps drop to 20% of their volume while SnapDo listens and come back afterwards. Call apps (Teams, Zoom, Discord, Telegram, WhatsApp…) are left alone.
- The voice bar is left out of screenshots, recordings and screen sharing.

### Voice typing in any app

Type by talking in any app: Telegram, Slack, WhatsApp, a browser, Word. It's on once voice input is on.

- Click into a text box, **hold Ctrl+Shift+Space**, speak and let go: the words are typed where the cursor is. Tapping and **Esc** work as above. The bar never takes the focus away from the app you're typing in, and while you speak Esc goes to SnapDo only, so it doesn't close your chat.
- Nothing is saved in SnapDo. Speak again into the same window and the new words follow the last ones with a space.
- **Put the words in by** *Pasting* (the default: fast, works almost everywhere; SnapDo puts your clipboard back right after and asks clipboard history to skip it) or *Typing them letter by letter* (slower, for the rare app that ignores pasting). A new line is typed as Shift+Enter, so a chat app doesn't send the message early.
- **Copy a recent dictation** in the tray menu has the last five things you said, in case one went nowhere (say, no text box had the cursor). They're kept in memory only and are gone when SnapDo closes.
- SnapDo never types into password boxes. It can't type into apps running as administrator (Windows blocks it), and if you switched windows while speaking it doesn't type at all: then the words are left on the clipboard and a notification says so.

### The task list

- **Search** (Ctrl+F): type words to find tasks by their text, the app, the page title or the link. Every word must match. Esc clears it.
- **Sort**: *Newest first*, or *Due date* (soonest first, tasks without a date after them).
- **Show completed**: untick it to hide finished tasks. **Clear completed** deletes them all at once.
- **Undo**: deleting a task or clearing completed ones shows an **Undo** bar for 15 seconds (or press Ctrl+Z).

### Due dates and reminders

Open a task with **✎** to give it a due date, with an optional time (*15:00*, *3pm*, *1530*…). **Today**, **Tomorrow** and **Next week** fill it in. Tick **Remind me** to get a Windows notification at that time, or at 9:00 on the day if there's no time. Reminders appear while SnapDo is running; ones missed while it was closed show when it starts. In the list, overdue tasks are red, today's amber and later ones blue, and 🔔 marks a reminder.

### Browser extension (Chrome, Edge, Brave, Vivaldi)

Right-click selected text and choose **Save to SnapDo** (or **Save to SnapDo and edit…**), click the SnapDo toolbar button, or press **Alt+Shift+S** (**Alt+Shift+E** to edit first). It works on pages where the hotkey can't copy and keeps the exact page link. In private windows only the browser name is kept. If SnapDo isn't running, the extension starts it.

To set it up: **Settings → Browser extension → Connect browsers**. Then add the extension: from the Chrome Web Store or Edge Add-ons once it's listed there (Settings shows the buttons), or open `chrome://extensions` (or `edge://extensions`), turn on **Developer mode**, click **Load unpacked** and pick the folder Settings shows (`%AppData%\SnapDo\browser\extension`). SnapDo accepts only its own copies of the extension: the unpacked one and the store listings. The extension talks only to SnapDo on your PC, through the browser's native messaging. No website can reach it. **Disconnect** removes the connection; the keys live under `HKCU\Software\Google\Chrome\NativeMessagingHosts` and `HKCU\Software\Microsoft\Edge\NativeMessagingHosts`.

### Inbox: tasks from Slack, Teams, Outlook and other notifications

The **Inbox** tab collects the notifications Windows shows on your PC, so you can turn a message into a task with **+ Task**. It is off until you turn it on (in the Inbox tab or Settings). For each app you choose **Ignore**, **Collect in the Inbox** (the default for Slack, Teams, Outlook and ClickUp) or **Collect and make tasks**, which adds a task for every notification.

- A later notification from the same Slack thread updates its task instead of adding another. **Open** jumps to the Slack message.
- If you delete a task that came from a notification or ClickUp, SnapDo remembers that and won't add it again.
- Windows asks you to allow notification access once. If it's off, turn it on in **Windows Settings → Privacy & security → Notifications**. SnapDo only reads; it never dismisses or changes your notifications.
- Everything stays on your PC. Collected notifications are deleted after 7 days, and turning the Inbox off deletes them straight away.
- SnapDo only sees notifications Windows records: if an app's notifications are turned off in Windows, there's nothing to collect.

### ClickUp

Add a ClickUp account in **Settings → ClickUp** with your personal API token (ClickUp: avatar → **Settings → Apps → API Token**; it starts with `pk_`). You can add several accounts. Every 5 minutes SnapDo fetches the tasks assigned to you in all their workspaces:

- new open tasks are added, with their due date and a link back to ClickUp;
- a changed name or due date updates the SnapDo task;
- a task closed in ClickUp is ticked off in SnapDo, and one reopened in ClickUp is reopened in SnapDo.

It works the other way too: **ticking a task off** in SnapDo closes it in ClickUp (the list's closed status, like ClickUp's own tick), **unticking** moves it back to the list's first open status (usually *to do*), and **renaming** it or **changing its due date** does the same in ClickUp. Changes go out within a few seconds; if ClickUp can't be reached they wait and are retried, and **Settings → ClickUp** shows what's still waiting. A change you make in SnapDo wins over an older one from ClickUp. **Deleting** a task in SnapDo never deletes it in ClickUp, and *Remind me* stays SnapDo's own. To keep an account read-only, untick **Send my changes back to ClickUp** under it.

Tokens are encrypted with Windows (DPAPI) for your Windows account, so they can't be read on another PC or by another user. **Remove** deletes the token; tasks already added stay. SnapDo talks only to `api.clickup.com`.

### Settings

Open **Settings…** from the tray menu or the **Settings** button in the task list.

- **Start SnapDo when I sign in to Windows** — off until you turn it on. SnapDo then starts quietly in the tray at sign-in, ready for the hotkey. It's stored for your Windows account only, under `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`. If you move `SnapDo.exe`, the entry follows it the next time you start SnapDo.
- **Hotkeys** — click a box and press a new shortcut, such as Ctrl+Alt+N. A shortcut needs Ctrl, Alt or Win with a letter, digit, F-key or a few others; an F-key can also stand alone. If Windows or another app already uses the shortcut, SnapDo says so and keeps the old one. A shortcut that another app owns never reaches SnapDo, so if nothing appears when you press it, pick another. The voice task and voice typing hotkeys are set here too. **Reset to defaults** goes back to Ctrl+Alt+T, Ctrl+Alt+Shift+T, Ctrl+Alt+V and Ctrl+Shift+Space.
- **Appearance** — *Match Windows* (the default), *Light* or *Dark*.
- **Your tasks** — **Back up…** saves everything (tasks and settings) to a file; **Restore…** puts a backup back (SnapDo saves what you have first); **Export to CSV…** writes all tasks as a spreadsheet. SnapDo also keeps a daily copy for the last 7 days in `%AppData%\SnapDo\backups`.
- **Voice**, **Inbox** and **ClickUp** — see above.
- **Browser extension** — see above.
- **Updates** — see below.

### Where tasks come from

Each task remembers the app it was captured in, the window title and, for browsers, the page URL.
The popup shows it as a label (for example *from Slack · #design (Acme)*). Click **✕** to save the task without it.
In the task list, **Open** opens the page in your browser, or switches back to the app.

- **Icons:** each task shows the icon of the app it came from. Web apps get a coloured letter badge (a violet **C** for ClickUp, an aubergine **S** for Slack), as do apps whose icon can't be read.
- **Filter:** *Show tasks from* above the list shows only Slack tasks, only ClickUp tasks, and so on.
- **Web apps count as the app:** ClickUp, Slack, GitHub, Jira, Gmail, Teams, Outlook, Notion, Linear, Trello and a few more are recognised in any browser (by URL, or by window title in private windows). The label reads *ClickUp · Fix login bug* rather than *Microsoft Edge · Fix login bug | ClickUp*.
- Browsers: Chrome, Edge, Brave, Vivaldi, Opera and Firefox. The URL is read from the address bar with Windows UI Automation (read-only, 1 second limit).
- **Incognito / InPrivate / private windows:** only the browser name is kept, never the page title or URL.
- Exact links to a Slack message or Teams chat need those apps' APIs and are not part of v2.

### How capture works

SnapDo saves your clipboard, sends Ctrl+C to the active app, reads the copied text, then restores
your clipboard. Known limits:

- **Terminals are skipped** (Windows Terminal, cmd, PowerShell, WSL…), because Ctrl+C there can stop a running program.
- **Apps running as administrator** ignore input from a normal app, so nothing is captured from them.
- Windows **clipboard history (Win+V)** will show the captured text.

## Requirements

- Windows 10 (version 1809 or later) or Windows 11
- [.NET 10 SDK](https://dotnet.microsoft.com/download) (`winget install Microsoft.DotNet.SDK.10`)
- For the installer only: [Inno Setup](https://jrsoftware.org/isinfo.php) 6.3 or later (`winget install JRSoftware.InnoSetup`)
- For voice input: [Rust](https://rustup.rs) with the MSVC toolchain, which builds the speech library (`.\build\tinyasr.ps1`, run by `publish.ps1`). For win-arm64 also Visual Studio's *MSVC ARM64 build tools*. Without Rust, SnapDo still builds and runs; **Settings → Voice** then says the copy has no voice input (or pass `-NoVoice` to `publish.ps1`).

## Run

```powershell
dotnet run --project apps/desktop
```

SnapDo lives in the system tray. Closing the window hides it; right-click the tray icon → **Exit** quits.

Data is stored in `%AppData%\SnapDo` (`tasks.db`, `snapdo.log` for errors, `backups\` and `browser\`).
Set `SNAPDO_DATA_DIR` to use a different folder, e.g. for testing.

## Test

```powershell
dotnet test
```

## Build and release

### On your PC

```powershell
.\build\publish.ps1                    # tests, then artifacts\SnapDo-<version>-win-x64.zip
.\build\publish.ps1 -Version 0.6.1     # a specific version
.\build\publish.ps1 -Runtime win-x64,win-arm64 -SkipTests
.\build\publish.ps1 -NoVoice            # without voice input (no Rust needed)
.\build\tinyasr.ps1                     # just the speech library: artifacts\native\win-x64\tinyasr.dll
```

`tinyasr.dll` is built from a pinned commit of [tinyasr](https://github.com/dkaraush/tinyasr) and embedded in `SnapDo.exe`; the speech models are downloaded from the same commit when a user turns voice input on. The commit is in `build\tinyasr.ps1` and `libs\core\Voice\VoiceModels.cs`; change both together. To run the real speech test, point `SNAPDO_VOICE_TEST_DIR` at a folder with the unpacked models and `xx-phrase.f32` clips (see `VoiceTests.Library_RecognizesSpeech`). For an end-to-end run of the app without speaking, start it with `SNAPDO_DATA_DIR` set to a scratch folder and `SNAPDO_VOICE_TEST_AUDIO` naming one of those clips: the voice hotkeys then hear the clip instead of the microphone.

The zip holds one `SnapDo.exe` (about 60 MB) that includes .NET, so it runs on any Windows 10/11 PC without installing anything.
Unzipped exes are in `artifacts\publish\<runtime>\`. A `.sha256` file is written next to each zip.

The version number lives in `Directory.Build.props` (`VersionPrefix`). It shows in the window title and in `snapdo.log`.

### On GitHub

- **Every pull request and push to main:** CI runs the tests and keeps a ready-to-run `SnapDo.exe` for 14 days (Actions → the run → *Artifacts*).
- **A release:** bump `VersionPrefix` if needed, merge, then tag `main`:

  ```powershell
  git checkout main; git pull
  git tag v0.6.0
  git push origin v0.6.0
  ```

  The *Release* workflow runs the tests, builds x64 and ARM64 zips and installers, signs the checksums, records build provenance and publishes a GitHub Release with download notes and the changes since the last tag.
  A tag like `v0.7.0-beta.1` becomes a pre-release. *Run workflow* on the Release workflow (Actions tab) makes a test build without publishing.

Each release also has `SnapDo-<version>-browser-extension.zip`: the extension packed for the Chrome Web Store and Edge Add-ons (`build/pack-extension.cs`). How to list it, and how new versions then go to the stores automatically: [apps/extension/README.md](apps/extension/README.md).

**winget:** `.\build\winget-manifest.ps1 -Version 0.15.0` writes the manifests for a published release to `artifacts\winget\`. Check them with `winget validate --manifest <folder>`. The first version goes in by hand, as a pull request to [microsoft/winget-pkgs](https://github.com/microsoft/winget-pkgs). After that, add a repository secret `WINGET_TOKEN` (a classic GitHub token with the `public_repo` scope) and the *Release* workflow sends every new version itself, with [Komac](https://github.com/russellbanks/Komac).

The exe isn't code-signed yet, so Windows SmartScreen shows *"Windows protected your PC"* the first time: **More info**, then **Run anyway**.

**Code signing (ready when you have a certificate):** `.\build\publish.ps1 -CertificatePath C:\keys\snapdo.pfx` (password in `SNAPDO_SIGN_PASSWORD`) or `-CertificateThumbprint <thumbprint>` signs `SnapDo.exe` with `signtool` from the Windows SDK and checks the signature. On GitHub, add the repository secrets `SIGNING_CERT_BASE64` (the .pfx, base64-encoded: `[Convert]::ToBase64String([IO.File]::ReadAllBytes('snapdo.pfx'))`) and `SIGNING_CERT_PASSWORD`, and every release is signed; its notes then drop the SmartScreen warning. Without them, builds are unsigned as before.

**Updating:** from 0.7.0 on, SnapDo checks GitHub for a new release about 20 seconds after it starts and then once a day. When there is one, it shows a notification, an **Update…** banner in the task list and **Update to x.y.z…** in the tray menu. **Update now** downloads the zip for your PC, checks that its checksum is signed with SnapDo's release key (from 0.14) and matches, replaces `SnapDo.exe` and restarts. An installed copy also updates the version shown in Settings → Apps. You can also choose **Later** or **Skip this version**. Turn off the daily check, or check by hand, in Settings → Updates. Only full releases are offered, not pre-releases. Keep `SnapDo.exe` in a folder you can write to (not Program Files), or update by hand: exit SnapDo from the tray, replace `SnapDo.exe`, start it again. Tasks and settings are in `%AppData%\SnapDo` and are kept either way.

### Safe releases

- **Build provenance:** every zip and installer gets a GitHub attestation, a signed record that it was built by this repository's *Release* workflow from a specific commit. Check a download with the [GitHub CLI](https://cli.github.com): `gh attestation verify SnapDo-0.14.0-win-x64-setup.exe --repo keleshteri/snapdo`.
- **Signed checksums:** each file has a `.sha256` and a `.sha256.sig`, an ECDSA P-256 signature made with SnapDo's release key. The public half is built into SnapDo (`libs/core/Updates/UpdateSignature.cs`), and the updater refuses an update whose checksum isn't signed with it, so a release file swapped by anyone without the key is never installed. The private key exists only as the repository secret `UPDATE_SIGNING_KEY` and in the maintainer's offline backup. `build/sign-release.cs` does the signing and refuses any other key. Tagged releases fail without the secret.
- **Code signing (optional, paid):** see above. It's the only way to remove the SmartScreen warning right away; without it, the warning fades as releases build up a download reputation. If Microsoft Defender ever flags a release by mistake, report it as a false positive at the [Microsoft Security Intelligence submission page](https://www.microsoft.com/wdsi/filesubmission) (free).

If the release key is ever lost or leaked, make a new key, put its public half in `UpdateSignature.cs` and release that version. Installed copies can't verify it, so they need one manual download of that version; later updates work as before.

## Project layout

The repository holds every part of SnapDo (a monorepo): one solution (`SnapDo.slnx`), one version history and one release workflow.

| Path | What it is |
|---|---|
| `apps/desktop` | The Windows app (`SnapDo.App`, WPF): tray icon, hotkey (`Interop/`), text capture (`Capture/`), Inbox and ClickUp services (`Inbox/`), popup and list windows |
| `apps/extension` | The Chrome/Edge extension: `src/` is the extension itself (Manifest V3, built into `SnapDo.exe` and unpacked by Settings), `store.json` its store IDs, `store/` the listing images. It has its own version; see its [README](apps/extension/README.md) |
| `apps/web` | The [website](https://keleshteri.github.io/snapdo/): one static page, no build step. See its [README](apps/web/README.md) |
| `libs/core` | `SnapDo.Core`: task model, SQLite storage and migrations, due dates, search and sort, backups and CSV export, browser native messaging and store IDs, notification Inbox (`Inbox/`), ClickUp client and sync (`ClickUp/`), update checker, text cleanup, window-title and URL rules, capture safety, logging. No UI dependencies |
| `libs/stores` | `SnapDo.Stores`: release tooling, not shipped in the app: the Chrome Web Store and Edge Add-ons clients |
| `tests/SnapDo.Tests` | xUnit tests for the libraries |
| `build/publish.ps1` | Release build: tests, single-file exe, zip, installer, extension package, checksums and their signatures |
| `build/sign-release.cs` | Signs the release checksums with the release key (`dotnet run`) |
| `build/pack-extension.cs` | Packs the extension for the Chrome Web Store and Edge Add-ons |
| `build/extension-version.ps1` | Checks the extension's version was bumped if it changed since the last release |
| `build/publish-extension.cs` | Sends a new extension version to the Chrome Web Store and Edge Add-ons |
| `build/winget-manifest.ps1` | Writes the winget manifests for a published release |
| `installer/SnapDo.iss` | The Inno Setup installer (per user, no admin rights) |
| `PRIVACY.md` | Privacy policy (also used by the stores) |
| `.github/workflows` | CI (`ci.yml`), GitHub Releases from version tags (`release.yml`) and the website (`website.yml`) |

## Roadmap

- **v0** — project setup, tray icon, SQLite store, task list window ✅
- **v1** — global hotkey, capture selected text, quick-add popup ✅
- **v2** — record the source app, window title and browser URL, with a link back ✅
- **v3** — optional sync to Todoist (removed in v9)
- **v4** — instant-save hotkey (Ctrl+Alt+Shift+T) and recent-clipboard fallback ✅
- **v5** — source icons, filter by source, ClickUp-aware titles ✅
- **v6** — app icon, version number, local build script and GitHub releases ✅
- **v7** — edit and delete tasks ✅
- **v8** — built-in updater: checks GitHub Releases, one-click update and restart ✅
- **v9** — Todoist sync removed: SnapDo is local-only. An older version's saved Todoist token is deleted on first start ✅
- **v10** — start with Windows (optional) and your own hotkeys, set in Settings ✅
- **v11** — search, sort, hide/clear completed, undo; due dates and reminders; backups, restore and CSV export; light/dark mode; Chrome/Edge extension; optional code signing ✅
- **v12** — Inbox: Windows notifications (Slack, Teams, Outlook…) into tasks, with Slack threads kept together; ClickUp accounts (several) synced by API token ✅
- **v13** — two-way ClickUp: done/undone, name and due date changes made in SnapDo are sent back (per account, retried when offline); ticking tasks works with Narrator and other assistive tools ✅
- **v14** — installer (per user, Start menu, Settings → Apps, clean uninstall); signed update checksums checked by the updater; build provenance for every download ✅
- **v15** — free distribution: winget manifests (sent automatically for each release once listed), the extension packed for the Chrome Web Store and Edge Add-ons (SnapDo accepts the store copies), a privacy policy and store listing; new extension versions sent to both stores automatically; the code reorganised as a monorepo (`apps/`, `libs/`) ✅
