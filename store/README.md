# Store listings for the SnapDo browser extension

Everything needed to list the extension in the **Chrome Web Store** and **Microsoft Edge Add-ons**. Both are free to use once you have a developer account (Chrome's has a one-time registration fee; Edge's costs nothing).

| File | Use |
|---|---|
| `SnapDo-<version>-browser-extension.zip` (on each GitHub release) | The package to upload. Built by `build/publish.ps1`; the same extension SnapDo installs, without the `key` (the stores sign it themselves). |
| `../extension/icons/128.png` | Store icon (128×128). |
| `screenshot-1280x800.png` | Screenshot (1280×800). |
| `promo-440x280.png` | Small promo tile (440×280). |
| [`../PRIVACY.md`](../PRIVACY.md) | Privacy policy. URL: `https://github.com/keleshteri/snapdo/blob/main/PRIVACY.md` |

## Steps

1. **Upload, but don't publish yet.**
   - Chrome: [Chrome Web Store Developer Dashboard](https://chrome.google.com/webstore/devconsole) → **New item** → upload the zip.
   - Edge: [Partner Center](https://partner.microsoft.com/dashboard/microsoftedge/overview) → **Create new extension** → upload the same zip.
2. **Send the new IDs to SnapDo.** Each store gives the extension its own 32-letter ID (Chrome shows it on the item's page, Edge as the "Extension ID" or in the listing URL). Put them in `src/SnapDo.Core/Browser/NativeHostRegistration.cs` (`ChromeWebStoreId`, `EdgeAddonsId`) and release SnapDo. Until then, SnapDo refuses messages from the store copies. It only accepts copies of the extension it knows.
3. **Fill in the listing** with the texts below, then **Submit for review**. Reviews usually take a few days.
4. After the first release, upload each new `SnapDo-<version>-browser-extension.zip` as an update (only needed when `extension/` changed).

## Listing texts

**Name:** SnapDo

**Summary / short description** (Chrome: up to 132 characters):
> Save selected text on any page as a task in SnapDo, the Windows to-do app. Keeps the page link. Works with the SnapDo app.

**Description:**
> SnapDo turns anything you read into a task. Select text on a web page, then right-click and choose **Save to SnapDo**, click the toolbar button, or press **Alt+Shift+S**. Use **Alt+Shift+E** (or **Save to SnapDo and edit…**) to change the text first.
>
> Each task keeps the page it came from, so one click takes you back. In private windows, only the browser's name is kept.
>
> **This extension needs the free SnapDo app for Windows:** https://github.com/keleshteri/snapdo/releases/latest. After installing it, open SnapDo → Settings → Browser extension → Connect browsers.
>
> **Private by design.** The extension only acts when you use it. It hands the selection straight to the SnapDo app on your PC, never to a server. It has no analytics or ads and needs no account. Your tasks stay on your PC.
>
> SnapDo also has a global hotkey (Ctrl+Alt+T) for any app, due dates and reminders, search, backups and light/dark mode.

**Category:** Productivity (Chrome: *Workflow & Planning*)

**Language:** English

**Website / support:** https://github.com/keleshteri/snapdo (support: https://github.com/keleshteri/snapdo/issues)

## Privacy tab (Chrome) / properties (Edge)

**Single purpose:**
> Save the text the user selects on a web page, with the page's address and title, as a task in the SnapDo app on the user's computer.

**Permission justifications:**

| Permission | Justification |
|---|---|
| `nativeMessaging` | Sends the selected text, page address and title to the SnapDo desktop app on the same computer. This is the extension's only output; nothing is sent over the network. |
| `contextMenus` | Adds the "Save to SnapDo" and "Save to SnapDo and edit…" items to the right-click menu. |
| `activeTab` | Gives access to the current tab only when the user clicks the menu item, toolbar button or shortcut, to read the selection and page address. |
| `scripting` | Runs a one-line script in that tab to read the selected text with its line breaks (the context menu's copy loses them). |
| `notifications` | Tells the user when the SnapDo app isn't installed or connected, with a link to get it. |

**Remote code:** No, I am not using remote code. All code is in the package.

**Data usage:** the extension handles *website content* (the selected text) and *web history* (the address and title of the page where the user saves a task), only when the user saves something. Tick both, then certify:
- I do not sell or transfer user data to third parties, apart from the approved use cases.
- I do not use or transfer user data for purposes unrelated to my item's single purpose.
- I do not use or transfer user data to determine creditworthiness or for lending purposes.

(The data goes only to the SnapDo app on the user's own computer. It never reaches the developer or anyone else.)

**Privacy policy URL:** https://github.com/keleshteri/snapdo/blob/main/PRIVACY.md
