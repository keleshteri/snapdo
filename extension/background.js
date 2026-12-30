// SnapDo browser extension: sends the selected text and the page it is on to SnapDo.exe
// through native messaging. Nothing leaves your PC.

const HOST = "com.snapdo.capture";

chrome.runtime.onInstalled.addListener(() => {
  chrome.contextMenus.removeAll(() => {
    chrome.contextMenus.create({ id: "save", title: "Save to SnapDo", contexts: ["selection", "page", "link"] });
    chrome.contextMenus.create({ id: "edit", title: "Save to SnapDo and edit…", contexts: ["selection", "page", "link"] });
  });
});

chrome.contextMenus.onClicked.addListener((info, tab) => {
  const fallback = info.selectionText || info.linkUrl || "";
  capture(tab, info.menuItemId === "edit" ? "edit" : "save", fallback);
});

chrome.commands.onCommand.addListener((command, tab) => {
  capture(tab, command === "edit-selection" ? "edit" : "save", "");
});

chrome.action.onClicked.addListener((tab) => capture(tab, "save", ""));

/** Which Chromium browser this is, as SnapDo's process name. */
function browserName() {
  const brands = (navigator.userAgentData?.brands || []).map((b) => b.brand);
  if (brands.includes("Microsoft Edge") || navigator.userAgent.includes("Edg/")) return "msedge";
  if (brands.includes("Brave")) return "brave";
  if (brands.includes("Opera") || navigator.userAgent.includes("OPR/")) return "opera";
  if (navigator.userAgent.includes("Vivaldi")) return "vivaldi";
  return "chrome";
}

/** The selection with its line breaks (the context menu's copy loses them). Empty on pages scripts can't run on. */
async function readSelection(tab) {
  if (!tab?.id) return "";
  try {
    const [result] = await chrome.scripting.executeScript({
      target: { tabId: tab.id, allFrames: false },
      func: () => String(window.getSelection() || ""),
    });
    return result?.result || "";
  } catch {
    return "";
  }
}

async function capture(tab, action, fallbackText) {
  const text = ((await readSelection(tab)) || fallbackText || "").trim();
  const message = {
    action,
    text,
    url: tab?.incognito ? null : tab?.url || null,
    title: tab?.incognito ? null : tab?.title || null,
    browser: browserName(),
    incognito: !!tab?.incognito,
  };
  if (!text && action === "save") {
    // Nothing selected: let SnapDo open its popup so a task can be typed.
    message.action = "edit";
  }

  try {
    const reply = await chrome.runtime.sendNativeMessage(HOST, message);
    flash(tab, reply?.ok ? "✓" : "!", reply?.message || "");
  } catch (error) {
    flash(tab, "!", "SnapDo isn't connected");
    chrome.notifications.create(NOT_CONNECTED, {
      type: "basic",
      iconUrl: "icons/128.png",
      title: "SnapDo isn't connected to this browser",
      message: "This extension works with the SnapDo app for Windows. Have it? Open Settings → Browser extension → " +
        "Connect browsers. Don't have it? Click here to get it. " + (error?.message || ""),
    });
  }
}

const NOT_CONNECTED = "snapdo-not-connected";

// Clicking the "not connected" notification opens SnapDo's download page.
chrome.notifications.onClicked.addListener((id) => {
  if (id !== NOT_CONNECTED) return;
  chrome.notifications.clear(id);
  chrome.tabs.create({ url: "https://github.com/keleshteri/snapdo/releases/latest" });
});

function flash(tab, badge, title) {
  const tabId = tab?.id;
  if (!tabId) return;
  chrome.action.setBadgeText({ tabId, text: badge });
  chrome.action.setBadgeBackgroundColor({ tabId, color: badge === "✓" ? "#16A34A" : "#DC2626" });
  if (title) chrome.action.setTitle({ tabId, title: `SnapDo: ${title}` });
  setTimeout(() => {
    chrome.action.setBadgeText({ tabId, text: "" });
    chrome.action.setTitle({ tabId, title: "Save the selection to SnapDo" });
  }, 2500);
}
