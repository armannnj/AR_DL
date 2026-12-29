<div align="center">

<img src="AR_DL/Assets/app-logo.png" alt="AR_DL Logo" width="110" height="110" />

# ⚡ AR_DL — Modern Multi-Network Download Engine for Windows

**A next-generation, ultra-fast Windows download manager built with C# / .NET 9 & WPF.**  
Featuring an **Adaptive Multi-Connection Engine (Auto / 8–32)**, **Real-Time Multi-NIC Bonding (Ethernet + Wi-Fi + 4G/5G)**, **Self-Healing Archive & SHA-256 Integrity**, a **Built-in Chromium Browser**, and **Native Chrome/Edge & Firefox Extensions**.

<p>
  <a href="https://github.com/armannnj/AR_DL/releases/latest"><img src="https://img.shields.io/github/v/release/armannnj/AR_DL?style=for-the-badge&logo=github&color=0EA5E9" alt="Latest Release" /></a>
  <img src="https://img.shields.io/badge/.NET-9.0-512BD4?style=for-the-badge&logo=dotnet&logoColor=white" alt=".NET 9" />
  <img src="https://img.shields.io/badge/Platform-Windows%2010%2F11%20x64-0078D6?style=for-the-badge&logo=windows11&logoColor=white" alt="Windows 10/11" />
  <img src="https://img.shields.io/badge/Extensions-Chrome%20%7C%20Edge%20%7C%20Firefox-10B981?style=for-the-badge&logo=googlechrome&logoColor=white" alt="Browser Extensions" />
  <a href="LICENSE"><img src="https://img.shields.io/badge/License-MIT-6366F1?style=for-the-badge" alt="MIT License" /></a>
</p>

<p>
  <strong>🌐 Language / زبان / 语言 / اللغة / Язык:</strong><br/>
  <a href="README.md"><b>🇬🇧 English</b></a> &nbsp;•&nbsp;
  <a href="README.fa.md">🇮🇷 فارسی (Persian)</a> &nbsp;•&nbsp;
  <a href="README.zh-CN.md">🇨🇳 简体中文</a> &nbsp;•&nbsp;
  <a href="README.ar.md">🇸🇦 العربية</a> &nbsp;•&nbsp;
  <a href="README.ru.md">🇷🇺 Русский</a>
</p>

<br/>

<img src="docs/screenshots/main.png" alt="AR_DL Main Window" width="92%" />

</div>

---

## ✨ Why AR_DL?

Traditional Windows download managers haven't evolved in decades — they choke on single-network routing, silently corrupt multi-gigabyte archives on flaky connections, and leave users stuck with dated Win32 UIs. **AR_DL** reimagines high-speed downloading from the ground up:

| Capability | AR_DL Engine | Traditional Downloaders |
| :--- | :---: | :---: |
| **Adaptive Multi-Connection Scaling (Auto / 8 / 16 / 24 / 32)** | ✅ Dynamic ladder + throttle protection | ⚠️ Static fixed count |
| **Multi-NIC Internet Bonding (LAN + Wi-Fi + USB 4G/5G)** | ✅ `Socket.Bind` + Win32 `IP_UNICAST_IF` | ❌ Single default route |
| **Hot-Plug Network Mid-Download Join** | ✅ Auto-probes & steals segments live | ❌ Requires pause/restart |
| **Self-Healing ZIP CRC-32 & RAR5 Verification** | ✅ Pinpoints & re-downloads **only** damaged segments | ❌ Corrupts entire archive |
| **4 KB Overlap Seam Check + ETag/If-Range Guard** | ✅ Byte-exact retry/resume verification | ⚠️ Basic size check |
| **Pre-Flight Disk Space Guard (Download & Assembly)** | ✅ Pauses safely preserving all `.part` files | ❌ Fails & loses progress |
| **4-Tier Resilient DNS (OS → Per-NIC UDP → DoH TCP 443)** | ✅ Immune to ISP/VPN DNS failures | ❌ OS DNS only |
| **Built-in Multi-Tab Chromium Browser + Extensions** | ✅ WebView2 + Chrome/Edge MV3 & Firefox | ⚠️ External extension only |
| **Multilingual UI (8 Languages) + Auto RTL/LTR** | ✅ First-run picker + live switching (`EN/FA/AR/ZH/ES/RU/DE/FR`) | ⚠️ Restart required / broken RTL |

---

## 🚀 Core Features

### 1. 🧠 Adaptive Connection Engine & Dynamic Work Stealing
- Choose **Auto (Smart)**, **8**, **16**, **24**, or **32** connections per download.
- Probes `HTTP Range` (`HEAD` + minimal `bytes=0-0` fallback), `Content-Length`, `ETag`, and `Last-Modified`.
- Automatically scales concurrency (`8 → 12 → 16 → 24 → 32`) when marginal throughput increases, locks at optimal efficiency when plateaued, backs off gracefully on `HTTP 429/503` throttling, and falls back safely to 1 connection when servers lack Range support.
- **Dynamic Work Stealing:** Faster connections and faster network adapters automatically split the largest remaining segment in half so no slow tail connection bottlenecks the final 1%.

### 2. 🌐 Multi-Network Bonding (LAN + Wi-Fi + Mobile Aggregation)
- Automatically discovers physical, internet-capable Windows adapters (`Ethernet`, `Wi-Fi`, `USB 4G/5G Tethering`) while filtering out VPN TUN/TAP tunnels and Hyper-V/WSL/VMware virtual switches.
- Pins every segment's TCP socket directly to its assigned adapter using both `Socket.Bind(localIp)` and Win32 **`IP_UNICAST_IF`**, distributing HTTP Range segments across all active connections weighted by **real measured throughput**.
- **Hot-Plug Live Join:** Connect a second internet link (e.g., plug in phone USB tethering or enable Wi-Fi) **while a download is already running** — AR_DL automatically probes its internet reachability, adds workers, and joins it into the active download with zero pause!

> [!NOTE]
> **Technical Architecture Clarity:** Multi-NIC segment dispatch aggregates bandwidth natively across multiple ISPs for any `HTTP Range`-capable file with **zero proxy/relay server required**. Single-TCP-stream bonding without Range support requires an external multipath/MPTCP relay and is intentionally kept architecturally separate.

### 3. 🛡️ Zero-Corruption Self-Healing File Integrity
- **Independent Temp Segments + SQLite WAL:** Every segment downloads to its own `seg_XXXX.part` file with offsets persisted in SQLite (`journal_mode=WAL`) + `manifest.json` for instant crash/restart recovery.
- **Separate Download & Assembly Directories:** Put `Temp & Assembly` on your fast NVMe/SSD and final destination on an HDD.
- **4-Layer Corruption Defense:**
  1. **Strict `206 Partial Content` & `Content-Range` Validation:** Rejects captive-portal/WAF `text/html` error pages and unexpected `Content-Encoding` before a single byte touches disk.
  2. **4 KB Rolling Seam Verification:** On every retry/resume, re-fetches the last 4 KB of the segment and compares byte-for-byte with disk to detect misaligned CDN edge caches immediately.
  3. **Pre-Assembly Server Spot-Check:** Verifies head/tail bytes of retried segments against the server before merging.
  4. **Streaming SHA-256 + `.ZIP` CRC-32 & `.RAR` RAR5 Block Verification:** Verifies archive integrity **before deleting temp segments**. If corruption is found, AR_DL pinpoints the exact corrupted byte span, re-downloads **only the damaged segment(s)**, and re-assembles automatically!
- **Pre-Flight Disk Space Guard:** Checks available space before downloading and before assembling. If space runs low, all `.part` files are preserved and the download enters **`Waiting for Disk Space`** — free space and hit **Resume** (even if the temporary download link has already expired!).

### 4. 🌍 Built-in Chromium Browser & Chrome / Firefox Extensions
- **Built-in Multi-Tab Browser (`WebView2`):** Full Chrome/Edge-style LTR toolbar, favicons, bookmarks, single-click select-all Omnibox, DevTools (`F12`), DOM link sniffer, and zero-extension download interception (forwarding session cookies, `Referer`, and `User-Agent`).
- **Official Browser Extensions (Chrome / Edge / Brave & Firefox):**
  - Automatic browser download interception with full session **Cookies**, **Referer**, and **User-Agent** handoff via local loopback bridge (`http://127.0.0.1:47892`).
  - Right-click context menu: **`Download with AR_DL`** (on links, videos, audio, images) & **`Download All Links with AR_DL`**.
  - `ardl://` custom Windows URL protocol (HKCU, no Admin required) for launching AR_DL directly from the browser.

---

## 🏗️ System Architecture

```mermaid
flowchart TD
    UI["WPF Modern Dark UI\n(MainWindow / Telemetry Dock / Built-in WebView2 Browser)"]
    EXT["Browser Extensions\n(Chrome MV3 & Firefox WebExt)"]
    BRIDGE["Localhost HTTP Bridge\n127.0.0.1:47892 + ardl:// Protocol"]
    MGR["DownloadManagerService\n(Queues / Scheduler / Lifecycle)"]
    DB[("SQLite WAL Database\nDownloads / Segments / Queues / Settings")]
    CTRL["DownloadTaskController"]
    ADAPT["Adaptive Connection Engine\n(Auto 1..32 + Throttle Guard)"]
    SEG["SegmentManager\n(Independent .part Files + Work Stealing)"]
    NET["NetworkManager & MultiNetworkClientPool\n(Socket.Bind + IP_UNICAST_IF + 4-Tier DNS/DoH)"]
    INT["Integrity & Self-Healing Layer\n(DiskSpaceGuard + 4KB Seam + ZIP CRC-32 / RAR5 + SHA-256)"]

    EXT <--> BRIDGE
    BRIDGE --> UI
    UI <--> MGR
    MGR <--> DB
    MGR --> CTRL
    CTRL --> ADAPT
    CTRL --> SEG
    CTRL --> NET
    CTRL --> INT
    NET -->|"Ethernet / Wi-Fi / 4G-5G"| SERVER(("Remote HTTP/HTTPS Servers"))
```

---

## 📸 Screenshots

<details open>
<summary><b>Click to toggle screenshots gallery</b></summary>

| First-Run Language Picker (8 Languages) | Persian RTL Layout |
| :---: | :---: |
| <img src="docs/screenshots/language_picker.png" alt="First-Run Language Picker" width="100%" /> | <img src="docs/screenshots/main_rtl.png" alt="Persian RTL Main Window" width="100%" /> |

| Add Download Dialog (Multi-NIC & Separate Temp Path) | Built-in Multi-Tab Chromium Browser |
| :---: | :---: |
| <img src="docs/screenshots/add_download.png" alt="Add Download Dialog" width="100%" /> | <img src="docs/screenshots/browser.png" alt="Built-in Browser" width="100%" /> |

| Advanced Settings (Language, Paths, Adaptive Engine, Multi-NIC & Extensions) |
| :---: |
| <img src="docs/screenshots/settings.png" alt="Settings Window" width="75%" /> |

</details>

---

## 📥 Installation

### Option 1: Windows Installer (Recommended)
1. Download **`AR_DL-Setup-v1.1.0-win-x64.exe`** from the [**Latest Release**](https://github.com/armannnj/AR_DL/releases/latest).
2. Run the setup wizard — no Administrator rights or separate .NET runtime required!
3. Creates Desktop & Start Menu shortcuts, registers `ardl://` protocol, and bundles both Chrome and Firefox extensions.

### Option 2: Portable Edition
1. Download **`AR_DL-Portable-v1.1.0-win-x64.zip`** from [**Releases**](https://github.com/armannnj/AR_DL/releases/latest).
2. Extract anywhere and run `AR_DL.exe`.

---

## 🧩 Installing the Browser Extensions

> [!TIP]
> You can also open either extension folder directly inside AR_DL via **Settings → Browser Extensions**.

### Google Chrome / Microsoft Edge / Brave / Opera
1. Download & unzip **`AR_DL-Chrome-Edge-Extension-v1.1.0.zip`** (or use `BrowserExtensions\Chrome` inside your AR_DL install folder).
2. Navigate to `chrome://extensions` (or `edge://extensions`).
3. Enable **Developer mode** (top-right).
4. Click **Load unpacked** and select the extracted folder.

### Mozilla Firefox
1. Download **`AR_DL-Firefox-Extension-v1.1.0.zip`** (or use `BrowserExtensions\Firefox` inside your AR_DL install folder).
2. Navigate to `about:debugging#/runtime/this-firefox`.
3. Click **Load Temporary Add-on...** and select `manifest.json`.
4. *(For Firefox Developer Edition / Nightly / Waterfox / Zen with `xpinstall.signatures.required = false`, you can directly drag-and-drop **`AR_DL-Firefox-Extension-v1.1.0.xpi`** into the browser for permanent installation!)*

---

## 🛠️ Build from Source

### Prerequisites
- **Windows 10 / 11 (x64)**
- [**.NET 9 SDK**](https://dotnet.microsoft.com/download/dotnet/9.0) (Visual Studio 2022 17.12+ or `dotnet` CLI)
- Microsoft Edge WebView2 Runtime *(pre-installed on Windows 11 and modern Windows 10)*

```powershell
git clone https://github.com/armannnj/AR_DL.git
cd AR_DL
dotnet build AR_DL.sln -c Release
dotnet run --project AR_DL\AR_DL.csproj -c Release
```

---

## 📄 License

Distributed under the **MIT License**. See [LICENSE](LICENSE) for full details.

<div align="center">
  <br/>
  <sub>Built with precision in C# & .NET 9 by <a href="https://github.com/armannnj">Arman (armannnj)</a></sub>
</div>
