<div align="center">

<img src="AR_DL/BrowserExtensions/Chrome/icons/icon128.png" alt="Логотип AR_DL" width="96" height="96" />

# ⚡ AR_DL — Современный многосетевой менеджер загрузок для Windows

**Сверхбыстрый менеджер загрузок нового поколения на базе C# / .NET 9 и WPF.**  
Адаптивный многопоточный движок (**Auto / 8–32**), **объединение нескольких интернет-каналов (LAN + Wi-Fi + 4G/5G)**, **самовосстановление повреждённых ZIP/RAR и проверка SHA-256**, **встроенный браузер Chromium**, а также **расширения для Chrome/Edge и Firefox**.

<p>
  <a href="https://github.com/armannnj/AR_DL/releases/latest"><img src="https://img.shields.io/github/v/release/armannnj/AR_DL?style=for-the-badge&logo=github&color=0EA5E9" alt="Последний релиз" /></a>
  <img src="https://img.shields.io/badge/.NET-9.0-512BD4?style=for-the-badge&logo=dotnet&logoColor=white" alt=".NET 9" />
  <img src="https://img.shields.io/badge/Windows-10%2F11%20x64-0078D6?style=for-the-badge&logo=windows11&logoColor=white" alt="Windows" />
  <a href="LICENSE"><img src="https://img.shields.io/badge/License-MIT-6366F1?style=for-the-badge" alt="MIT" /></a>
</p>

<p>
  <strong>🌐 Язык документации:</strong><br/>
  <a href="README.md">🇬🇧 English</a> &nbsp;•&nbsp;
  <a href="README.fa.md">🇮🇷 فارسی</a> &nbsp;•&nbsp;
  <a href="README.zh-CN.md">🇨🇳 简体中文</a> &nbsp;•&nbsp;
  <a href="README.ar.md">🇸🇦 العربية</a> &nbsp;•&nbsp;
  <a href="README.ru.md"><b>🇷🇺 Русский</b></a>
</p>

<br/>

<img src="docs/screenshots/main.png" alt="Главное окно AR_DL" width="92%" />

</div>

---

## ✨ Ключевые возможности

- **🧠 Адаптивный многопоточный движок (Auto / 8 / 16 / 24 / 32):** Автоматически проверяет `HTTP Range`, `ETag` и `Last-Modified`, масштабирует потоки по реальной скорости, поддерживает **Dynamic Work Stealing** и защищает от ограничений сервера (`429/503`).
- **🌐 Объединение нескольких сетей (Multi-NIC Bonding):** Распределяет сегменты по физическим сетевым интерфейсам с помощью `Socket.Bind` + Win32 `IP_UNICAST_IF` и поддерживает **горячее подключение новой сети прямо во время загрузки**.
- **🛡️ Самовосстановление и контроль целостности:**
  - Строгая проверка `206 Partial Content`, `Content-Range` и защита от HTML-заглушек.
  - Сверка 4 КБ перекрытия при возобновлении, потоковый **SHA-256** и проверка **CRC-32 для ZIP / блоков RAR5** с автоматической докачкой **только повреждённых сегментов**.
  - Предварительная проверка свободного места на диске до загрузки и до сборки файла.
- **🌍 Встроенный браузер Chromium и расширения для Chrome/Edge и Firefox:** Автоматический перехват загрузок с передачей Cookie/Referer/UA и пункт контекстного меню **`Download with AR_DL`**.

## 📥 Установка

Скачайте файлы на странице [**Releases**](https://github.com/armannnj/AR_DL/releases/latest):
- **`AR_DL-Setup-v1.0.0-win-x64.exe`** — графический установщик Windows (не требует установленного .NET).
- **`AR_DL-Portable-v1.0.0-win-x64.zip`** — портативная версия.
- **`AR_DL-Chrome-Edge-Extension-v1.0.0.zip`** и **`AR_DL-Firefox-Extension-v1.0.0.xpi`** — расширения для браузеров.
