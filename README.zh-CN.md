<div align="center">

<img src="AR_DL/BrowserExtensions/Chrome/icons/icon128.png" alt="AR_DL Logo" width="96" height="96" />

# ⚡ AR_DL — 面向 Windows 的现代多网络高速下载引擎

**基于 C# / .NET 9 与 WPF 构建的新一代高速下载管理器。**  
内置 **智能自适应多线程引擎 (Auto / 8–32)**、**多网卡带宽聚合 (以太网 + Wi-Fi + 4G/5G)**、**自愈式 ZIP/RAR 校验与 SHA-256 完整性保护**、**内置 Chromium 浏览器** 以及 **Chrome/Edge 和 Firefox 官方扩展**。

<p>
  <a href="https://github.com/armannnj/AR_DL/releases/latest"><img src="https://img.shields.io/github/v/release/armannnj/AR_DL?style=for-the-badge&logo=github&color=0EA5E9" alt="最新发布" /></a>
  <img src="https://img.shields.io/badge/.NET-9.0-512BD4?style=for-the-badge&logo=dotnet&logoColor=white" alt=".NET 9" />
  <img src="https://img.shields.io/badge/Windows-10%2F11%20x64-0078D6?style=for-the-badge&logo=windows11&logoColor=white" alt="Windows" />
  <a href="LICENSE"><img src="https://img.shields.io/badge/License-MIT-6366F1?style=for-the-badge" alt="MIT" /></a>
</p>

<p>
  <strong>🌐 语言切换:</strong><br/>
  <a href="README.md">🇬🇧 English</a> &nbsp;•&nbsp;
  <a href="README.fa.md">🇮🇷 فارسی</a> &nbsp;•&nbsp;
  <a href="README.zh-CN.md"><b>🇨🇳 简体中文</b></a> &nbsp;•&nbsp;
  <a href="README.ar.md">🇸🇦 العربية</a> &nbsp;•&nbsp;
  <a href="README.ru.md">🇷🇺 Русский</a>
</p>

<br/>

<img src="docs/screenshots/main.png" alt="AR_DL 主界面" width="92%" />

</div>

---

## ✨ 核心特性

- **🧠 智能自适应连接引擎 (Auto / 8 / 16 / 24 / 32)：** 自动探测 `HTTP Range`、`ETag` 和 `Last-Modified`，动态调整并发连接数并支持 **Dynamic Work Stealing（动态任务窃取）**，遇到服务器限速 (`429/503`) 自动降速保护。
- **🌐 多网络实时带宽聚合 (Multi-NIC Bonding)：** 自动识别物理网卡（有线、Wi-Fi、USB 移动网络），屏蔽虚拟网卡与 VPN TUN 隧道，使用 `Socket.Bind` + Win32 `IP_UNICAST_IF` 将分片按真实吞吐量分配至多条宽带；支持**下载中途热插拔加入新网络**。
- **🛡️ 零损坏自愈校验机制：**
  - 严格校验 `206 Partial Content`、`Content-Range` 与防 HTML 错误页拦截。
  - 断点续传时自动执行 **4 KB 重叠接缝校验**。
  - 合并前进行 **流式 SHA-256** 与 **ZIP CRC-32 / RAR5 块校验**，若发现损坏则**仅自动重下损坏分片**！
  - **下载前与合并前磁盘空间预检：** 空间不足时安全暂停并保留所有分片，清理空间后即使链接已过期也可直接完成合并。
- **🌍 内置 Chromium 浏览器与 Chrome/Firefox 扩展：** 支持自动接管下载（完整携带 Cookie/Referer/UA）与右键菜单 **`Download with AR_DL`**。

## 📥 下载与安装

前往 [**Releases 页面**](https://github.com/armannnj/AR_DL/releases/latest) 下载：
- **`AR_DL-Setup-v1.0.0-win-x64.exe`** — Windows 图形化安装程序（无需单独安装 .NET 运行时）。
- **`AR_DL-Portable-v1.0.0-win-x64.zip`** — 绿色便携版。
- **`AR_DL-Chrome-Edge-Extension-v1.0.0.zip`** / **`AR_DL-Firefox-Extension-v1.0.0.xpi`** — 浏览器扩展包。
