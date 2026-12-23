<div dir="rtl">

<div align="center">

<img src="AR_DL/BrowserExtensions/Chrome/icons/icon128.png" alt="لوگوی AR_DL" width="96" height="96" />

# ⚡ AR_DL — پلتفرم مدرن و فوق‌سریع دانلود چندشبکه‌ای برای ویندوز

**نسل جدید مدیریت دانلود حرفه‌ای ویندوز ساخته شده با C# / .NET 9 و WPF.**  
مجهز به **موتور چندکانکشنه هوشمند (Auto / 8 تا 32)**، **تجمیع واقعی چند اینترنت (LAN + Wi-Fi + 4G/5G)**، **ترمیم خودکار قطعات خراب ZIP/RAR و بررسی SHA-256**، **مرورگر داخلی Chromium** و **افزونه‌های رسمی Chrome/Edge و Firefox**.

<p>
  <a href="https://github.com/armannnj/AR_DL/releases/latest"><img src="https://img.shields.io/github/v/release/armannnj/AR_DL?style=for-the-badge&logo=github&color=0EA5E9" alt="آخرین نسخه" /></a>
  <img src="https://img.shields.io/badge/.NET-9.0-512BD4?style=for-the-badge&logo=dotnet&logoColor=white" alt=".NET 9" />
  <img src="https://img.shields.io/badge/Windows-10%2F11%20x64-0078D6?style=for-the-badge&logo=windows11&logoColor=white" alt="Windows" />
  <img src="https://img.shields.io/badge/Extensions-Chrome%20%7C%20Edge%20%7C%20Firefox-10B981?style=for-the-badge" alt="افزونه‌ها" />
  <a href="LICENSE"><img src="https://img.shields.io/badge/License-MIT-6366F1?style=for-the-badge" alt="مجوز MIT" /></a>
</p>

<p>
  <strong>🌐 زبان‌های مستندات:</strong><br/>
  <a href="README.md">🇬🇧 English</a> &nbsp;•&nbsp;
  <a href="README.fa.md"><b>🇮🇷 فارسی</b></a> &nbsp;•&nbsp;
  <a href="README.zh-CN.md">🇨🇳 简体中文</a> &nbsp;•&nbsp;
  <a href="README.ar.md">🇸🇦 العربية</a> &nbsp;•&nbsp;
  <a href="README.ru.md">🇷🇺 Русский</a>
</p>

<br/>

<img src="docs/screenshots/main.png" alt="پنجره اصلی AR_DL" width="92%" />

</div>

---

## ✨ امکانات کلیدی

### ۱. 🧠 موتور چندکانکشنه هوشمند (Adaptive Connection Engine)
- انتخاب **حالت هوشمند (`Auto`)** یا تعداد ثابت **۸، ۱۶، ۲۴ و ۳۲ کانکشن**.
- بررسی خودکار پشتیبانی سرور از `HTTP Range`، اندازه واقعی فایل، `ETag` و `Last-Modified`.
- افزایش پله‌ای کانکشن‌ها برای رسیدن به حداکثر سرعت، کاهش هوشمند در برابر محدودیت سرور (`429/503`) و بازگشت ایمن به تک‌کانکشنه در سرورهای بدون Range.
- **Dynamic Work Stealing:** هر کانکشن یا شبکه سریع‌تری که قطعه‌اش زودتر تمام شود، بزرگ‌ترین قطعه باقی‌مانده را نصف می‌کند تا گلوگاه انتهای دانلود حذف شود.

### ۲. 🌐 تجمیع چند اینترنت (Multi-Network Bonding)
- شناسایی خودکار تمام کارت‌های شبکه فیزیکی اینترنت‌دار (`Ethernet`، `Wi-Fi`، اینترنت USB موبایل `4G/5G`) و حذف خودکار تونل‌های VPN و سوییچ‌های مجازی Hyper-V.
- پین‌کردن واقعی هر سوکت به کارت شبکه خودش با `Socket.Bind` و **`IP_UNICAST_IF`** و توزیع وزن‌دار قطعات بر اساس سرعت واقعی هر اینترنت.
- **ورود خودکار شبکه جدید وسط دانلود (Hot-Plug):** بدون نیاز به توقف دانلود، اگر اینترنت دوم را وصل کنید، AR_DL آن را تست کرده و بلافاصله وارد مدار دانلود می‌کند!
- **رزولور DNS چهارلایه مقاوم:** DNS سیستم ← UDP مستقیم روی هر کارت ← DNS-over-HTTPS روی پورت 443 ← کش اضطراری (مقاوم در برابر خطای `No such host is known`).

### ۳. 🛡️ تضمین سلامت فایل، ترمیم خودکار آرشیو و محافظ فضای دیسک
- **مسیر مجزا برای دانلود نهایی و پوشه موقت سرهم‌بندی** (مثلاً Temp روی SSD و فایل نهایی روی HDD).
- **ذخیره‌سازی در SQLite WAL** و فایل‌های مستقل `seg_XXXX.part` برای ادامه دانلود بی‌نقص پس از بستن یا کرش ویندوز.
- **محافظ ۴ لایه ضدخرابی فایل در شبکه‌های ناپایدار:**
  1. اعتبارسنجی دقیق `206 Partial Content` و `Content-Range` و رد کردن صفحات خطای `text/html` اپراتور/فایروال.
  2. **تأیید ۴ کیلوبایت همپوشانی (4KB Seam Check)** در هر اتصال مجدد.
  3. **راستی‌آزمایی قطعات پرخطا با سرور** پیش از سرهم‌بندی.
  4. **تست واقعی `CRC-32` فایل‌های `.zip` و بلوک‌های `.rar` (RAR5) + محاسبه `SHA-256`** پیش از حذف قطعات موقت؛ اگر بخشی خراب شده باشد، **فقط همان قطعه خراب** خودکار دوباره دانلود و ترمیم می‌شود!
- **کنترل فضای دیسک قبل از دانلود و سرهم‌بندی:** در صورت کمبود جا، قطعات دانلودشده کاملاً حفظ می‌شوند و پس از خالی کردن فضا با کلیک روی «ادامه» (حتی اگر لینک دانلود منقضی شده باشد) فایل سرهم می‌شود.

### ۴. 🌍 مرورگر داخلی Chromium + افزونه‌های Chrome/Edge و Firefox
- **مرورگر حرفه‌ای داخلی (WebView2):** چندتب واقعی، نشانک‌ها، نوار آدرس هوشمند چپ‌به‌راست، استخراج لینک‌های صفحه و رهگیری مستقیم دانلودها بدون نیاز به افزونه.
- **افزونه رسمی Chrome / Edge و Firefox:** رهگیری خودکار دانلودها به‌همراه کوکی‌ها و `Referer` + گزینه کلیک‌راست **`Download with AR_DL`** روی هر لینک و ویدیو.

---

## 📥 دانلود و نصب

1. از بخش [**آخرین انتشار (Latest Release)**](https://github.com/armannnj/AR_DL/releases/latest) یکی از فایل‌های زیر را دانلود کنید:
   - **`AR_DL-Setup-v1.0.0-win-x64.exe`** ← **فایل نصبی گرافیکی ویندوز** (پیشنهادی — نیازی به نصب .NET یا دسترسی ادمین ندارد، میانبر دسکتاپ/استارت و افزونه‌ها را آماده می‌کند).
   - **`AR_DL-Portable-v1.0.0-win-x64.zip`** ← نسخه پرتابل بدون نیاز به نصب.
   - **`AR_DL-Chrome-Edge-Extension-v1.0.0.zip`** و **`AR_DL-Firefox-Extension-v1.0.0.xpi`** ← افزونه‌های مرورگر.

### نصب افزونه‌های مرورگر
- **Chrome / Edge / Brave:** وارد `chrome://extensions` شوید ← **Developer mode** را روشن کنید ← **Load unpacked** را بزنید و پوشه افزونه کروم را انتخاب کنید.
- **Firefox:** وارد `about:debugging#/runtime/this-firefox` شوید ← **Load Temporary Add-on** را بزنید و فایل `manifest.json` پوشه فایرفاکس را انتخاب کنید.

---

## 📄 مجوز

این پروژه تحت مجوز **MIT** منتشر شده است.

</div>
