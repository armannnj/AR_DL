const BRIDGE_BASE = "http://127.0.0.1:47892";
const DEFAULT_SETTINGS = {
  autoIntercept: true,
  instantStart: false
};

const MENU_DOWNLOAD_LINK = "ar_dl_download_link";
const MENU_DOWNLOAD_ALL = "ar_dl_download_all";

async function getSettings() {
  try {
    const stored = await browser.storage.local.get(DEFAULT_SETTINGS);
    return { ...DEFAULT_SETTINGS, ...stored };
  } catch {
    return { ...DEFAULT_SETTINGS };
  }
}

function registerContextMenus() {
  browser.contextMenus.removeAll().then(() => {
    browser.contextMenus.create({
      id: MENU_DOWNLOAD_LINK,
      title: "Download with AR_DL",
      contexts: ["link", "video", "audio", "image"]
    });
    browser.contextMenus.create({
      id: MENU_DOWNLOAD_ALL,
      title: "Download All Links with AR_DL",
      contexts: ["page", "selection"]
    });
  }).catch(() => {});
}

registerContextMenus();
updateConnectionBadge();

browser.runtime.onInstalled.addListener(() => {
  registerContextMenus();
  updateConnectionBadge();
});

async function getCookieHeader(url, cookieStoreId) {
  try {
    const query = cookieStoreId ? { url, storeId: cookieStoreId } : { url };
    const cookies = await browser.cookies.getAll(query);
    if (cookies && cookies.length > 0) {
      return cookies.map((c) => `${c.name}=${c.value}`).join("; ");
    }
  } catch {}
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
      await browser.browserAction.setBadgeText({ text: "" });
    } else {
      await browser.browserAction.setBadgeText({ text: "OFF" });
      await browser.browserAction.setBadgeBackgroundColor({ color: "#64748B" });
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
          "X-AR-DL-Client": "firefox-webext"
        },
        body: JSON.stringify({
          ...payload,
          userAgent: payload.userAgent || navigator.userAgent,
          sourceBrowser: "Firefox"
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
          "X-AR-DL-Client": "firefox-webext"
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

// 1. Automatic Download Interception in Firefox
browser.downloads.onCreated.addListener(async (downloadItem) => {
  try {
    const settings = await getSettings();
    if (!settings.autoIntercept) return;

    const targetUrl = downloadItem.url;
    if (!isInterceptableUrl(targetUrl)) return;

    try {
      await browser.downloads.pause(downloadItem.id);
    } catch {}

    let referer = downloadItem.referrer || null;
    let cookieStoreId = null;
    try {
      const [activeTab] = await browser.tabs.query({ active: true, currentWindow: true });
      if (activeTab) {
        cookieStoreId = activeTab.cookieStoreId || null;
        if (!referer && isInterceptableUrl(activeTab.url)) {
          referer = activeTab.url;
        }
      }
    } catch {}

    const cookies = await getCookieHeader(targetUrl, cookieStoreId);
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
        await browser.downloads.cancel(downloadItem.id);
      } catch {}
      try {
        await browser.downloads.erase({ id: downloadItem.id });
      } catch {}
      await browser.browserAction.setBadgeText({ text: "" });
    } else {
      // AR_DL is closed — resume Firefox native download smoothly!
      try {
        await browser.downloads.resume(downloadItem.id);
      } catch {}
      await updateConnectionBadge();
    }
  } catch {
    try {
      await browser.downloads.resume(downloadItem.id);
    } catch {}
  }
});

// 2. Right-Click Context Menu ("Download with AR_DL" & "Download All Links with AR_DL")
browser.contextMenus.onClicked.addListener(async (info, tab) => {
  const settings = await getSettings();

  if (info.menuItemId === MENU_DOWNLOAD_LINK) {
    const targetUrl = info.linkUrl || info.srcUrl;
    if (!isInterceptableUrl(targetUrl)) return;

    const referer = info.pageUrl || tab?.url || null;
    const cookies = await getCookieHeader(targetUrl, tab?.cookieStoreId);
    const accepted = await sendToArDl({
      url: targetUrl,
      referer,
      cookies,
      totalBytes: -1,
      instantStart: !!settings.instantStart
    });

    if (!accepted) {
      const protoUrl = `ardl://download?url=${encodeURIComponent(targetUrl)}&referer=${encodeURIComponent(referer || "")}&instant=${settings.instantStart ? "1" : "0"}`;
      try {
        await browser.tabs.create({ url: protoUrl, active: false });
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
    const code = `(() => {
      const exts = ['.zip','.rar','.7z','.iso','.tar','.gz','.exe','.msi','.apk','.pdf','.mp4','.mkv','.avi','.mov','.webm','.mp3','.flac','.wav'];
      const found = new Set();
      document.querySelectorAll('a[href]').forEach(a => {
        try {
          const u = new URL(a.href, location.href).href;
          const low = u.split('?')[0].toLowerCase();
          if (exts.some(x => low.endsWith(x)) || a.hasAttribute('download')) found.add(u);
        } catch {}
      });
      document.querySelectorAll('video[src], audio[src], source[src]').forEach(el => {
        try {
          const u = new URL(el.src, location.href).href;
          if (u.startsWith('http')) found.add(u);
        } catch {}
      });
      return Array.from(found);
    })();`;

    const results = await browser.tabs.executeScript(tab.id, { code });
    const urls = results?.[0] || [];
    if (urls.length === 0) return { ok: false, count: 0 };
    const ok = await sendBatchToArDl(urls, tab.title || "", tab.url || "");
    return { ok, count: urls.length };
  } catch {
    return { ok: false, count: 0 };
  }
}

// 3. Messages from Popup UI
browser.runtime.onMessage.addListener(async (msg) => {
  if (msg?.type === "PING") {
    return await updateConnectionBadge();
  }
  if (msg?.type === "EXTRACT_PAGE_LINKS") {
    const [tab] = await browser.tabs.query({ active: true, currentWindow: true });
    return await extractAndSendPageLinks(tab);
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
    return { ok };
  }
  if (msg?.type === "FOCUS_APP") {
    try {
      const resp = await fetchWithTimeout(`${BRIDGE_BASE}/api/focus`, { method: "POST", body: "{}" }, 900);
      if (resp.ok) return { ok: true };
    } catch {}
    try {
      await browser.tabs.create({ url: "ardl://open", active: false });
    } catch {}
    return { ok: false };
  }
  return null;
});
