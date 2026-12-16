# SnapDo

Highlight text anywhere on Windows, press a hotkey, and it's on your to-do list.

> **Status: v5.** Hotkey capture, instant save, clipboard fallback, source tracking with icons and filters, and optional sync to Todoist.

## How to use

1. Select some text in any app (Slack, a browser, an email…).
2. Press **Ctrl+Alt+T**.
3. A small popup opens with the text filled in. Edit it if you like, then press **Enter** to save
   (**Shift+Enter** adds a new line, **Esc** cancels).

### Even faster

- **Ctrl+Alt+Shift+T** saves the selection immediately, with no popup. A notification confirms it (*Saved to SnapDo ✓*).
- **Nothing selected?** If you copied text in the last 30 seconds (Ctrl+C, or "Copy" in a menu), SnapDo uses that. This also works in terminals: copy the text, then press the hotkey.
- If there is nothing to use, the popup opens empty so you can type a task.

Open the task list by double-clicking the blue **S** tray icon. Tick tasks off, or select one and press **Delete**.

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

- Open tasks are copied to Todoist; the first line becomes the Todoist task, the rest of the text and where it came from go in the description.
- Captured tasks get a Todoist label for their source, such as `@slack`, `@clickup`, `@github` or `@browser`, so you can filter in Todoist too. Turn this off in Settings. Tasks typed into SnapDo get no label.
- Ticking a task done (or undone) in SnapDo finishes (or reopens) it in Todoist. Finishing or deleting it in Todoist marks it done in SnapDo.
- Tasks already done before you connect are not copied.
- Deleting a task in SnapDo only unlinks it; the Todoist copy is left alone.
- Sync runs a few seconds after each change, every 5 minutes, and on **Sync now** in the tray menu.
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

## Project layout

| Path | What it is |
|---|---|
| `src/SnapDo.App` | WPF tray app: tray icon, hotkey (`Interop/`), text capture (`Capture/`), popup and list windows |
| `src/SnapDo.Core` | Task model, SQLite storage and migrations, sync engine and Todoist client (`Sync/`), text cleanup, window-title and URL rules, capture safety, logging. No UI dependencies |
| `tests/SnapDo.Tests` | xUnit tests for Core |

## Roadmap

- **v0** — project setup, tray icon, SQLite store, task list window ✅
- **v1** — global hotkey, capture selected text, quick-add popup ✅
- **v2** — record the source app, window title and browser URL, with a link back ✅
- **v3** — optional sync to Todoist (local DB stays the source of truth) ✅
- **v4** — instant-save hotkey (Ctrl+Alt+Shift+T) and recent-clipboard fallback ✅
- **v5** — source icons, filter by source, Todoist source labels, ClickUp-aware titles ✅
- Later: ClickUp as a second sync provider (`ITaskSyncProvider`)
