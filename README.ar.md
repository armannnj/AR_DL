<div dir="rtl">

<div align="center">

<img src="AR_DL/BrowserExtensions/Chrome/icons/icon128.png" alt="شعار AR_DL" width="96" height="96" />

# ⚡ AR_DL — محرك تنزيل حديث وفائق السرعة لنظام ويندوز

**مدير تنزيلات احترافي لنظام Windows مبني بتقنية C# / .NET 9 و WPF.**  
يدعم **التنزيل الذكي متعدد الاتصالات (Auto / 8–32)**، **دمج عدة شبكات إنترنت في وقت واحد (LAN + Wi-Fi + 4G/5G)**، **الإصلاح التلقائي لملفات ZIP/RAR التالفة مع التحقق عبر SHA-256**، **متصفح Chromium مدمج**، و**إضافات رسمية لمتصفحي Chrome/Edge و Firefox**.

<p>
  <a href="https://github.com/armannnj/AR_DL/releases/latest"><img src="https://img.shields.io/github/v/release/armannnj/AR_DL?style=for-the-badge&logo=github&color=0EA5E9" alt="أحدث إصدار" /></a>
  <img src="https://img.shields.io/badge/.NET-9.0-512BD4?style=for-the-badge&logo=dotnet&logoColor=white" alt=".NET 9" />
  <img src="https://img.shields.io/badge/Windows-10%2F11%20x64-0078D6?style=for-the-badge&logo=windows11&logoColor=white" alt="Windows" />
  <a href="LICENSE"><img src="https://img.shields.io/badge/License-MIT-6366F1?style=for-the-badge" alt="MIT" /></a>
</p>

<p>
  <strong>🌐 اللغة:</strong><br/>
  <a href="README.md">🇬🇧 English</a> &nbsp;•&nbsp;
  <a href="README.fa.md">🇮🇷 فارسی</a> &nbsp;•&nbsp;
  <a href="README.zh-CN.md">🇨🇳 简体中文</a> &nbsp;•&nbsp;
  <a href="README.ar.md"><b>🇸🇦 العربية</b></a> &nbsp;•&nbsp;
  <a href="README.ru.md">🇷🇺 Русский</a>
</p>

<br/>

<img src="docs/screenshots/main.png" alt="واجهة AR_DL" width="92%" />

</div>

---

## ✨ أبرز المميزات

- **🧠 محرك اتصالات تكيفي (Auto / 8 / 16 / 24 / 32):** يكتشف دعم الخادم لـ `HTTP Range` و`ETag` ويضبط عدد الاتصالات تلقائياً لتحقيق أقصى سرعة ممكنة مع توزيع ديناميكي للأجزاء.
- **🌐 دمج عدة شبكات إنترنت (Multi-NIC Bonding):** يوزع أجزاء الملف على كروت الشبكة الحقيقية المتصلة بالإنترنت عبر `Socket.Bind` و`IP_UNICAST_IF` مع إمكانية إضافة شبكة جديدة أثناء التنزيل دون إيقافه.
- **🛡️ حماية كاملة ضد تلف الملفات وإصلاح ذاتي:**
  - فحص صارم لاستجابات `206 Partial Content` و`Content-Range` ورفض صفحات HTML الخاطئة.
  - التحقق من تداخل آخر **4 KB** عند الاستئناف، بالإضافة إلى فحص **CRC-32** لملفات `.zip` وكتل **RAR5** و**SHA-256**؛ وفي حال تلف أي جزء يتم إعادة تنزيل **الجزء التالف فقط** تلقائياً.
  - فحص المساحة الفارغة على القرص قبل التنزيل وقبل التجميع لحماية الأجزاء المنزّلة.
- **🌍 متصفح Chromium مدمج + إضافات Chrome و Firefox:** التقاط تلقائي للتنزيلات مع الكوكيز وخيار النقر بالزر الأيمن **`Download with AR_DL`**.

## 📥 التحميل والتثبيت

قم بتنزيل أحدث إصدار من [**صفحة الإصدارات**](https://github.com/armannnj/AR_DL/releases/latest):
- **`AR_DL-Setup-v1.0.0-win-x64.exe`** — مثبت ويندوز الرسومي (لا يتطلب تثبيت .NET مسبقاً).
- **`AR_DL-Portable-v1.0.0-win-x64.zip`** — النسخة المحمولة.
- **`AR_DL-Chrome-Edge-Extension-v1.0.0.zip`** و **`AR_DL-Firefox-Extension-v1.0.0.xpi`** — إضافات المتصفح.

</div>
