# SnapDo

Highlight text anywhere on Windows, press a hotkey, and it's on your to-do list.

> **Status: v9.** Hotkey capture, instant save, clipboard fallback, source tracking with icons and filters, editing and deleting tasks, optional two-way sync with Todoist, and one-click updates.

## How to use

1. Select some text in any app (Slack, a browser, an email…).
2. Press **Ctrl+Alt+T**.
3. A small popup opens with the text filled in. Edit it if you like, then press **Enter** to save
   (**Shift+Enter** adds a new line, **Esc** cancels).

### Even faster

- **Ctrl+Alt+Shift+T** saves the selection immediately, with no popup. A notification confirms it (*Saved to SnapDo ✓*).
- **Nothing selected?** If you copied text in the last 30 seconds (Ctrl+C, or "Copy" in a menu), SnapDo uses that. This also works in terminals: copy the text, then press the hotkey.
- If there is nothing to use, the popup opens empty so you can type a task.

Open the task list by double-clicking the blue **S** tray icon. Tick tasks off. To change a task, click **✎** (or double-click it, or press **F2**). To remove one, click **🗑** (or select it and press **Delete**).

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

### Sync to Todoist (optional)

1. Right-click the tray icon → **Settings…** (or the **Settings** button in the task list).
2. Paste your API token from Todoist → Settings → Integrations → Developer, then click **Connect**.
3. Pick the project for new tasks (default: Inbox).

How it behaves:

- Open tasks are copied to Todoist; the first line becomes the Todoist task, the rest of the text and where it came from go in the description. A word like `@john` stays text; it does not turn into a Todoist label.
- Captured tasks get a Todoist label for their source, such as `@slack`, `@clickup`, `@github` or `@browser`, so you can filter in Todoist too. Turn this off in Settings. Tasks typed into SnapDo get no label.
- Changes go both ways:
  - Finishing or reopening a task in either app does the same in the other.
  - Editing a task's title or description in either app updates the other.
  - Deleting a task in SnapDo deletes it in Todoist (SnapDo asks first). Deleting it in Todoist removes it from SnapDo.
  - Tasks you add in Todoist, in the project SnapDo uses, appear in SnapDo. Only tasks added after you connect are brought in. Turn this off in Settings.
- If the same task changes in both places between syncs, the SnapDo change wins. A task deleted in Todoist that you changed in SnapDo meanwhile is put back.
- Tasks already done before you connect are not copied.
- Changing the project in Settings offers to move your open tasks there too.
- Changes made while offline or disconnected are sent at the next sync. A task is never created twice in Todoist, even if a reply gets lost on a bad connection.
- Sync runs a few seconds after each change, every 5 minutes, and on **Sync now** in the tray menu. If Todoist says to slow down, SnapDo waits as long as Todoist asks (**Sync now** still works).
- The token is stored encrypted with Windows DPAPI for your account only (`%AppData%\SnapDo\todoist.token`) and is only sent to Todoist.
- Connecting a different Todoist account resets the links so tasks are not mixed between accounts.

### How capture works

SnapDo saves your clipboard, sends Ctrl+C to the active app, reads the copied text, then restores
your clipboard. Known limits:

- **Terminals are skipped** (Windows Terminal, cmd, PowerShell, WSL…), because Ctrl+C there can stop a running program.
- **Apps running as administrator** ignore input from a normal app, so nothing is captured from them.
- Windows **clipboard history (Win+V)** will show the captured text.

## Requirements

- Windows 10/11
- [.NET 10 SDK](https://dotnet.microsoft.com/download) (`winget install Microsoft.DotNet.SDK.10`)

## Run

```powershell
dotnet run --project src/SnapDo.App
```

SnapDo lives in the system tray. Closing the window hides it; right-click the tray icon → **Exit** quits.

Data is stored in `%AppData%\SnapDo` (`tasks.db`, plus `snapdo.log` for errors).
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
```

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

  The *Release* workflow runs the tests, builds x64 and ARM64 zips, and publishes a GitHub Release with download notes and the changes since the last tag.
  A tag like `v0.7.0-beta.1` becomes a pre-release. *Run workflow* on the Release workflow (Actions tab) makes a test build without publishing.

The exe isn't code-signed yet, so Windows SmartScreen shows *"Windows protected your PC"* the first time: **More info**, then **Run anyway**.

**Updating:** from 0.7.0 on, SnapDo checks GitHub for a new release about 20 seconds after it starts and then once a day. When there is one, it shows a notification, an **Update…** banner in the task list and **Update to x.y.z…** in the tray menu. **Update now** downloads the zip for your PC, checks it against the published SHA-256, replaces `SnapDo.exe` and restarts. You can also choose **Later** or **Skip this version**. Turn off the daily check, or check by hand, in Settings → Updates. Only full releases are offered, not pre-releases. Keep `SnapDo.exe` in a folder you can write to (not Program Files), or update by hand: exit SnapDo from the tray, replace `SnapDo.exe`, start it again. Tasks, settings and the Todoist token are in `%AppData%\SnapDo` and are kept either way.

## Project layout

| Path | What it is |
|---|---|
| `src/SnapDo.App` | WPF tray app: tray icon, hotkey (`Interop/`), text capture (`Capture/`), popup and list windows |
| `src/SnapDo.Core` | Task model, SQLite storage and migrations, sync engine and Todoist client (`Sync/`), text cleanup, window-title and URL rules, capture safety, logging. No UI dependencies |
| `tests/SnapDo.Tests` | xUnit tests for Core |
| `build/publish.ps1` | Release build: tests, single-file exe, zip and checksum |
| `.github/workflows` | CI (`ci.yml`) and GitHub Releases from version tags (`release.yml`) |

## Roadmap

- **v0** — project setup, tray icon, SQLite store, task list window ✅
- **v1** — global hotkey, capture selected text, quick-add popup ✅
- **v2** — record the source app, window title and browser URL, with a link back ✅
- **v3** — optional sync to Todoist (local DB stays the source of truth) ✅
- **v4** — instant-save hotkey (Ctrl+Alt+Shift+T) and recent-clipboard fallback ✅
- **v5** — source icons, filter by source, Todoist source labels, ClickUp-aware titles ✅
- **v6** — app icon, version number, local build script and GitHub releases ✅
- **v7** — edit and delete tasks, synced to Todoist ✅
- **v8** — built-in updater: checks GitHub Releases, one-click update and restart ✅
- **v9** — two-way Todoist sync: changes made in Todoist come back, new Todoist tasks are imported, no duplicates on retry ✅
- Later: ClickUp as a second sync provider (`ITaskSyncProvider`)
