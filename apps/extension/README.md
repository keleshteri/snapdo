# SnapDo browser extension

The Chrome/Edge extension (Manifest V3) that saves the selected text on a page as a SnapDo task. It passes the selection to the SnapDo app on the same PC through native messaging, and nothing goes over the network.

| Path | What it is |
|---|---|
| `src/` | The extension itself. `SnapDo.exe` has a copy built in and unpacks it for **Load unpacked** (Settings → Browser extension). |
| `store.json` | The store listings' IDs. SnapDo accepts messages only from the copies listed here, plus the unpacked one, and the release workflow publishes to them. |
| `store/` | Listing images: a 1280×800 screenshot and a 440×280 promo tile. The icon is `src/icons/128.png`. |

## Versions

The extension has its own version (`"version"` in `src/manifest.json`), separate from the app's. **Bump it whenever a file in `src/` changes**, and only then: each new version is sent to the stores for review. `build/extension-version.ps1` checks this in CI and in the release workflow. It fails when the files changed but the version didn't.

Every SnapDo release includes `SnapDo-<app version>-browser-extension.zip`, the extension packed for the stores without its `key` (`build/pack-extension.cs`).

## Store listings: first time (by hand)

Neither store's API can create a listing, so the first version is uploaded by hand. After that, updates are automatic.

**Chrome Web Store** (your developer account; publisher ID `e68a0a97-e3de-4372-a80b-adafe85f73fd`, already in `store.json`):
1. [Developer Dashboard](https://chrome.google.com/webstore/devconsole) → **New item** → upload `SnapDo-<version>-browser-extension.zip` from the latest release.
2. Fill in **Store listing** and **Privacy** with the texts below. Use the images in `store/` and `https://github.com/keleshteri/snapdo/blob/main/PRIVACY.md` as the privacy policy.
3. Copy the item's 32-letter ID (shown on the item) into `store.json` → `chrome.extensionId`. Release SnapDo, so the app accepts the store copy.
4. **Submit for review.**

**Microsoft Edge Add-ons** (free account in [Partner Center](https://partner.microsoft.com/dashboard/microsoftedge/overview)):
1. **Create new extension** → upload the same zip, then fill in the listing the same way.
2. Copy the **Product ID** (a GUID, under *Extension identity*) into `store.json` → `edge.productId`. Once Edge shows the extension's 32-letter store ID, copy it into `edge.extensionId`. Release SnapDo.
3. **Publish**.

## Store updates: automatic

When a release has a new extension version, the *Release* workflow uploads it to every listed store and submits it for review (`build/publish-extension.cs`). It goes live when the review passes. A store is skipped while its IDs or credentials are missing, and a failure there never fails the release.

**Chrome credentials:** a Google Cloud service account.
1. In [Google Cloud Console](https://console.cloud.google.com), create a project (free) and enable the **Chrome Web Store API**.
2. **IAM & Admin → Service accounts → Create service account**. No roles are needed. Open it → **Keys → Add key → JSON** and download the key.
3. In the Chrome Web Store dashboard → **Account**, add the service account's email (only one per publisher).
4. Save the whole JSON file as the repository secret `CHROME_SERVICE_ACCOUNT_KEY`: `gh secret set CHROME_SERVICE_ACCOUNT_KEY < key.json`. Then delete the downloaded file.

**Edge credentials:** Partner Center → **Microsoft Edge → Publish API** → enable the new experience → **Create API credentials**. Save the **Client ID** as `EDGE_CLIENT_ID` and the **API key** as `EDGE_API_KEY`. API keys expire; Partner Center shows the date, so renew them before then.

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
