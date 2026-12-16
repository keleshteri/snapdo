# SnapDo

Highlight text anywhere on Windows, press a hotkey, and it's on your to-do list.

> **Status: v2.** Global hotkey, selected-text capture, quick-add popup, and each task remembers where it came from.

## How to use

1. Select some text in any app (Slack, a browser, an email…).
2. Press **Ctrl+Alt+T**.
3. A small popup opens with the text filled in. Edit it if you like, then press **Enter** to save
   (**Shift+Enter** adds a new line, **Esc** cancels).

Nothing selected? The popup opens empty so you can type a task.
Open the task list by double-clicking the blue **S** tray icon. Tick tasks off, or select one and press **Delete**.

### Where tasks come from

Each task remembers the app it was captured in, the window title and, for browsers, the page URL.
The popup shows it as a label (for example *from Slack · #design (Acme)*). Click **✕** to save the task without it.
In the task list, **Open** opens the page in your browser, or switches back to the app.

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
| `src/SnapDo.Core` | Task model, SQLite storage and migrations, text cleanup, window-title and URL rules, capture safety, logging. No UI dependencies |
| `tests/SnapDo.Tests` | xUnit tests for Core |

## Roadmap

- **v0** — project setup, tray icon, SQLite store, task list window ✅
- **v1** — global hotkey, capture selected text, quick-add popup ✅
- **v2** — record the source app, window title and browser URL, with a link back ✅
- **v3** — optional sync to Todoist / ClickUp (local DB stays the source of truth)
