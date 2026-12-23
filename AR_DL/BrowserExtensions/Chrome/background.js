const BRIDGE_BASE = "http://127.0.0.1:47892";
const DEFAULT_SETTINGS = {
  autoIntercept: true,
  instantStart: false
};

const MENU_DOWNLOAD_LINK = "ar_dl_download_link";
const MENU_DOWNLOAD_ALL = "ar_dl_download_all";

async function getSettings() {
  try {
    const stored = await chrome.storage.local.get(DEFAULT_SETTINGS);
    return { ...DEFAULT_SETTINGS, ...stored };
  } catch {
    return { ...DEFAULT_SETTINGS };
  }
}

function registerContextMenus() {
  chrome.contextMenus.removeAll(() => {
    chrome.contextMenus.create({
      id: MENU_DOWNLOAD_LINK,
      title: "Download with AR_DL",
      contexts: ["link", "video", "audio", "image"]
    });
    chrome.contextMenus.create({
      id: MENU_DOWNLOAD_ALL,
      title: "Download All Links with AR_DL",
      contexts: ["page", "selection"]
    });
  });
}

chrome.runtime.onInstalled.addListener(() => {
  registerContextMenus();
  updateConnectionBadge();
});

chrome.runtime.onStartup.addListener(() => {
  registerContextMenus();
  updateConnectionBadge();
});

async function getCookieHeader(url) {
  try {
    const cookies = await chrome.cookies.getAll({ url });
    if (cookies && cookies.length > 0) {
      return cookies.map((c) => `${c.name}=${c.value}`).join("; ");
    }
  } catch {
    // Ignore restricted URLs
  }
  return null;
}

async function fetchWithTimeout(url, options = {}, timeoutMs = 1600) {
  const controller = new AbortController();
  const timer = setTimeout(() => controller.abort(), timeoutMs);
  try {
    return await fetch(url, { ...options, signal: controller.signal });
  } finally {
    clearTimeout(timer);
  }
}

async function pingBridge() {
  try {
    const resp = await fetchWithTimeout(`${BRIDGE_BASE}/api/ping`, { method: "GET" }, 1000);
    if (!resp.ok) return { online: false };
    const data = await resp.json();
    return { online: !!data?.ok, ...data };
  } catch {
    return { online: false };
  }
}

async function updateConnectionBadge() {
  const status = await pingBridge();
  try {
    if (status.online) {
      await chrome.action.setBadgeText({ text: "" });
    } else {
      await chrome.action.setBadgeText({ text: "OFF" });
      await chrome.action.setBadgeBackgroundColor({ color: "#64748B" });
    }
  } catch {}
  return status;
}

async function sendToArDl(payload) {
  try {
    const resp = await fetchWithTimeout(
      `${BRIDGE_BASE}/api/download`,
      {
        method: "POST",
        headers: {
          "Content-Type": "application/json",
          "X-AR-DL-Client": "chrome-mv3"
        },
        body: JSON.stringify({
          ...payload,
          userAgent: payload.userAgent || navigator.userAgent,
          sourceBrowser: "Chrome/Edge"
        })
      },
      1800
    );
    if (!resp.ok) return false;
    const data = await resp.json();
    return !!data?.ok;
  } catch {
    return false;
  }
}

async function sendBatchToArDl(urls, pageTitle, referer) {
  try {
    const resp = await fetchWithTimeout(
      `${BRIDGE_BASE}/api/batch`,
      {
        method: "POST",
        headers: {
          "Content-Type": "application/json",
          "X-AR-DL-Client": "chrome-mv3"
        },
        body: JSON.stringify({ urls, pageTitle, referer })
      },
      2000
    );
    if (!resp.ok) return false;
    const data = await resp.json();
    return !!data?.ok;
  } catch {
    return false;
  }
}

function isInterceptableUrl(url) {
  if (!url || typeof url !== "string") return false;
  const low = url.trim().toLowerCase();
  return low.startsWith("http://") || low.startsWith("https://");
}

function extractFileNameFromPath(pathOrName) {
  if (!pathOrName) return null;
  const parts = pathOrName.replace(/\\/g, "/").split("/");
  return parts[parts.length - 1] || null;
}

// 1. Automatic Download Interception
chrome.downloads.onCreated.addListener(async (downloadItem) => {
  try {
    const settings = await getSettings();
    if (!settings.autoIntercept) return;

    const targetUrl = downloadItem.finalUrl || downloadItem.url;
    if (!isInterceptableUrl(targetUrl)) return;

    // Immediately pause browser download while handing off to AR_DL
    try {
      await chrome.downloads.pause(downloadItem.id);
    } catch {}

    let referer = downloadItem.referrer || null;
    if (!referer) {
      try {
        const [activeTab] = await chrome.tabs.query({ active: true, lastFocusedWindow: true });
        if (activeTab?.url && isInterceptableUrl(activeTab.url)) {
          referer = activeTab.url;
        }
      } catch {}
    }

    const cookies = await getCookieHeader(targetUrl);
    const accepted = await sendToArDl({
      url: targetUrl,
      fileName: extractFileNameFromPath(downloadItem.filename),
      referer,
      cookies,
      totalBytes: typeof downloadItem.fileSize === "number" ? downloadItem.fileSize : -1,
      instantStart: !!settings.instantStart
    });

    if (accepted) {
      try {
        await chrome.downloads.cancel(downloadItem.id);
      } catch {}
      try {
        await chrome.downloads.erase({ id: downloadItem.id });
      } catch {}
      await chrome.action.setBadgeText({ text: "" });
    } else {
      // AR_DL is not running — seamlessly let Chrome finish the download!
      try {
        await chrome.downloads.resume(downloadItem.id);
      } catch {}
      await updateConnectionBadge();
    }
  } catch {
    try {
      await chrome.downloads.resume(downloadItem.id);
    } catch {}
  }
});

// 2. Right-Click Context Menu ("Download with AR_DL" & "Download All Links with AR_DL")
chrome.contextMenus.onClicked.addListener(async (info, tab) => {
  const settings = await getSettings();

  if (info.menuItemId === MENU_DOWNLOAD_LINK) {
    const targetUrl = info.linkUrl || info.srcUrl;
    if (!isInterceptableUrl(targetUrl)) return;

    const referer = info.pageUrl || tab?.url || null;
    const cookies = await getCookieHeader(targetUrl);
    const accepted = await sendToArDl({
      url: targetUrl,
      referer,
      cookies,
      totalBytes: -1,
      instantStart: !!settings.instantStart
    });

    if (!accepted && tab?.id) {
      // Launch AR_DL via registered ardl:// protocol if closed
      const protoUrl = `ardl://download?url=${encodeURIComponent(targetUrl)}&referer=${encodeURIComponent(referer || "")}&instant=${settings.instantStart ? "1" : "0"}`;
      try {
        await chrome.tabs.create({ url: protoUrl, active: false });
      } catch {}
    }
    return;
  }

  if (info.menuItemId === MENU_DOWNLOAD_ALL && tab?.id) {
    await extractAndSendPageLinks(tab);
  }
});

async function extractAndSendPageLinks(tab) {
  if (!tab?.id || !isInterceptableUrl(tab.url)) return { ok: false, count: 0 };
  try {
    const results = await chrome.scripting.executeScript({
      target: { tabId: tab.id },
      func: () => {
        const exts = [".zip", ".rar", ".7z", ".iso", ".tar", ".gz", ".exe", ".msi", ".apk", ".pdf", ".mp4", ".mkv", ".avi", ".mov", ".webm", ".mp3", ".flac", ".wav"];
        const found = new Set();
        document.querySelectorAll("a[href]").forEach((a) => {
          try {
            const u = new URL(a.href, location.href).href;
            const low = u.split("?")[0].toLowerCase();
            if (exts.some((x) => low.endsWith(x)) || a.hasAttribute("download")) found.add(u);
          } catch {}
        });
        document.querySelectorAll("video[src], audio[src], source[src]").forEach((el) => {
          try {
            const u = new URL(el.src, location.href).href;
            if (u.startsWith("http")) found.add(u);
          } catch {}
        });
        return Array.from(found);
      }
    });

    const urls = results?.[0]?.result || [];
    if (urls.length === 0) return { ok: false, count: 0 };
    const ok = await sendBatchToArDl(urls, tab.title || "", tab.url || "");
    return { ok, count: urls.length };
  } catch {
    return { ok: false, count: 0 };
  }
}

// 3. Messages from Popup UI
chrome.runtime.onMessage.addListener((msg, _sender, sendResponse) => {
  (async () => {
    if (msg?.type === "PING") {
      sendResponse(await updateConnectionBadge());
      return;
    }
    if (msg?.type === "EXTRACT_PAGE_LINKS") {
      const [tab] = await chrome.tabs.query({ active: true, lastFocusedWindow: true });
      sendResponse(await extractAndSendPageLinks(tab));
      return;
    }
    if (msg?.type === "MANUAL_DOWNLOAD") {
      const settings = await getSettings();
      const cookies = await getCookieHeader(msg.url);
      const ok = await sendToArDl({
        url: msg.url,
        cookies,
        totalBytes: -1,
        instantStart: !!settings.instantStart
      });
      sendResponse({ ok });
      return;
    }
    if (msg?.type === "FOCUS_APP") {
      try {
        const resp = await fetchWithTimeout(`${BRIDGE_BASE}/api/focus`, { method: "POST", body: "{}" }, 900);
        if (resp.ok) {
          sendResponse({ ok: true });
          return;
        }
      } catch {}
      // Launch via ardl://open if closed
      try {
        await chrome.tabs.create({ url: "ardl://open", active: false });
      } catch {}
      sendResponse({ ok: false });
    }
  })();
  return true;
});
