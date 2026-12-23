const extApi = typeof browser !== "undefined" ? browser : chrome;

const statusPill = document.getElementById("statusPill");
const telemetryCard = document.getElementById("telemetryCard");
const activeDownloadsEl = document.getElementById("activeDownloads");
const activeNicsEl = document.getElementById("activeNics");
const autoInterceptEl = document.getElementById("autoIntercept");
const instantStartEl = document.getElementById("instantStart");
const manualUrlEl = document.getElementById("manualUrl");
const sendUrlBtn = document.getElementById("sendUrlBtn");
const extractLinksBtn = document.getElementById("extractLinksBtn");
const openAppBtn = document.getElementById("openAppBtn");
const feedbackEl = document.getElementById("feedback");

function showFeedback(text, isError = false) {
  feedbackEl.textContent = text;
  feedbackEl.className = isError ? "feedback error" : "feedback";
}

function sendMsg(msg) {
  return new Promise((resolve) => {
    try {
      const maybePromise = extApi.runtime.sendMessage(msg, (resp) => resolve(resp));
      if (maybePromise && typeof maybePromise.then === "function") {
        maybePromise.then(resolve).catch(() => resolve(null));
      }
    } catch {
      resolve(null);
    }
  });
}

async function init() {
  try {
    const saved = await extApi.storage.local.get({ autoIntercept: true, instantStart: false });
    autoInterceptEl.checked = saved.autoIntercept !== false;
    instantStartEl.checked = !!saved.instantStart;
  } catch {}

  const ping = await sendMsg({ type: "PING" });
  if (ping?.online) {
    statusPill.textContent = "متصل به AR_DL ✓";
    statusPill.className = "pill online";
    telemetryCard.classList.remove("hidden");
    activeDownloadsEl.textContent = String(ping.activeDownloads ?? 0);
    activeNicsEl.textContent = String(ping.activeNics ?? 0);
  } else {
    statusPill.textContent = "AR_DL باز نیست";
    statusPill.className = "pill offline";
    telemetryCard.classList.add("hidden");
  }
}

autoInterceptEl.addEventListener("change", () => {
  extApi.storage.local.set({ autoIntercept: autoInterceptEl.checked });
  showFeedback(autoInterceptEl.checked ? "رهگیری خودکار فعال شد" : "رهگیری خودکار غیرفعال شد");
});

instantStartEl.addEventListener("change", () => {
  extApi.storage.local.set({ instantStart: instantStartEl.checked });
  showFeedback(instantStartEl.checked ? "حالت شروع فوری فعال شد" : "پنجره تأیید دانلود نمایش داده می‌شود");
});

sendUrlBtn.addEventListener("click", async () => {
  const url = manualUrlEl.value.trim();
  if (!url || (!url.startsWith("http://") && !url.startsWith("https://"))) {
    showFeedback("لطفاً لینک معتبر با http:// یا https:// وارد کنید.", true);
    return;
  }
  const res = await sendMsg({ type: "MANUAL_DOWNLOAD", url });
  if (res?.ok) {
    manualUrlEl.value = "";
    showFeedback("✓ لینک با موفقیت به AR_DL ارسال شد.");
  } else {
    showFeedback("AR_DL باز نیست! ابتدا برنامه را اجرا کنید.", true);
  }
});

extractLinksBtn.addEventListener("click", async () => {
  showFeedback("در حال اسکن لینک‌های صفحه...");
  const res = await sendMsg({ type: "EXTRACT_PAGE_LINKS" });
  if (res?.ok) {
    showFeedback(`✓ ${res.count} لینک به گربر AR_DL ارسال شد.`);
  } else if (res?.count === 0) {
    showFeedback("لینک فایل مستقیمی در این صفحه پیدا نشد.", true);
  } else {
    showFeedback("اتصال به AR_DL برقرار نشد.", true);
  }
});

openAppBtn.addEventListener("click", async () => {
  await sendMsg({ type: "FOCUS_APP" });
  window.close();
});

init();
