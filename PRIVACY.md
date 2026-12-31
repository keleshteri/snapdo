# SnapDo privacy policy

*Last updated: December 31, 2026*

SnapDo is a Windows app (and a companion browser extension) for saving text as tasks. It has no servers, no accounts of its own, no analytics and no ads. Nobody, including SnapDo's developer, receives your tasks or anything about how you use SnapDo.

## What stays on your PC

Everything you save stays in `%AppData%\SnapDo` on your PC:

- your tasks, with the app or web page each one came from (the page's address and title; in private windows only the browser's name),
- your settings, backups and a log file. The log records events such as "task saved", never the text of your tasks,
- if you turn on the notification Inbox, the Windows notifications it collects,
- if you add a ClickUp account, its API token, encrypted with Windows (DPAPI) so only your Windows account can read it.

## Voice input

Voice input is off until you turn it on. When it's on, SnapDo uses the microphone only while you hold (or have tapped) the voice hotkey; a bar at the bottom of the screen shows when it is listening. Speech is turned into text on your PC by tinyasr, an open-source speech recognizer that runs offline. The audio stays in memory only while it is being recognized: it is never written to disk and never sent anywhere. Only the resulting text is kept: saved as a task, or, with voice typing, typed into the app you're using and not saved by SnapDo. To type it, SnapDo puts the text on the clipboard for about half a second, marked so Windows clipboard history and cloud clipboard skip it, and then puts back what you had there. The last five things you said are kept in memory, for **Copy a recent dictation** in the tray menu, and are gone when SnapDo closes. Your word fixes are saved with your other settings. When you transcribe a voice message or audio file, SnapDo reads the file on your PC and never changes, copies or sends it; only the text you choose to save is kept, as a task that names the file. The speech models are kept in `%LocalAppData%\SnapDo\voice`.

You can export, back up or delete all of it at any time. Uninstalling SnapDo offers to delete it.

## The browser extension

The extension works only when you use it: the **Save to SnapDo** menu item, its toolbar button or its keyboard shortcut. It then reads the text you selected and the current tab's address and title, and hands them to the SnapDo app on the same PC through the browser's native messaging. It sends nothing over the internet, doesn't read pages in the background, and keeps no browsing history. It works only with SnapDo installed.

Its permissions, and why it needs each:

| Permission | Why |
|---|---|
| `nativeMessaging` | To pass the selection to the SnapDo app on your PC. |
| `contextMenus` | For the **Save to SnapDo** right-click menu items. |
| `activeTab`, `scripting` | To read the selected text in the tab where you used SnapDo, with its line breaks. |
| `notifications` | To tell you when SnapDo isn't installed or connected. |

## When SnapDo goes online

- **Updates.** SnapDo checks GitHub (`api.github.com`) for a newer version: once a day if automatic checks are on (you can turn them off), and when you click **Check for updates**. GitHub sees the request the way it sees any visit, including your IP address. No information about you or your tasks is sent. See [GitHub's privacy statement](https://docs.github.com/site-policy/privacy-policies/github-general-privacy-statement).
- **ClickUp, only if you add an account.** SnapDo then talks to ClickUp's API (`api.clickup.com`) with your token, to read tasks assigned to you and, if you leave **Send my changes back to ClickUp** on, to send the changes you make to them. This is between you and ClickUp. See [ClickUp's privacy policy](https://clickup.com/terms/privacy).

- **Speech models, only if you turn on voice input.** SnapDo downloads them once, for the languages you choose, from GitHub (`raw.githubusercontent.com`, the tinyasr project's files), and checks each file's SHA-256 before using it. Like the update check, GitHub sees an ordinary download request. Your voice is never sent.

That's all. SnapDo makes no other network connections.

## Contact

Questions or concerns: [open an issue](https://github.com/keleshteri/snapdo/issues).
