# SnapDo

Highlight text anywhere on Windows, press a hotkey, and it's on your to-do list.

> **Status: v0 (setup).** Tray app, SQLite storage and a basic task window work end to end.
> The global hotkey and text capture arrive in v1.

## Requirements

- Windows 10/11
- [.NET 10 SDK](https://dotnet.microsoft.com/download) (`winget install Microsoft.DotNet.SDK.10`)

## Run

```powershell
dotnet run --project src/SnapDo.App
```

SnapDo starts in the system tray (blue **S** icon). Double-click it or right-click → **Open SnapDo**.
Closing the window hides it; right-click → **Exit** quits.

Tasks are stored in `%AppData%\SnapDo\tasks.db`.

## Test

```powershell
dotnet test
```

## Project layout

| Path | What it is |
|---|---|
| `src/SnapDo.App` | WPF tray app (UI, tray icon, later: hotkey + capture) |
| `src/SnapDo.Core` | Task model and SQLite storage, no UI dependencies |
| `tests/SnapDo.Tests` | xUnit tests for Core |

## Roadmap

- **v0** — project setup, tray icon, SQLite store, task list window ✅
- **v1** — global hotkey, capture selected text, quick-add popup
- **v2** — record the source app, window title and browser URL, with a link back
- **v3** — optional sync to Todoist / ClickUp (local DB stays the source of truth)
