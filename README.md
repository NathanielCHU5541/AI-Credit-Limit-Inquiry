<div align="center">

<img src="assets/icon-256.png" width="96" height="96" alt="QuotaGlass Icon" />

# QuotaGlass

**极简 Windows 11 暗色磨砂玻璃 AI 额度桌面悬浮窗**

轻量原生 WPF（~150 KB 含高清图标）· 零外部运行库依赖 · 原生 DWM Acrylic 毛玻璃 & 圆角 · Per-Monitor V2 4K 锐利渲染

同时实时监控 **Google Antigravity**（Gemini / Claude 5h & 7d）与 **OpenAI Codex**（支持单账号及 Business + Personal 等多账号并存）剩余额度与重置倒计时

</div>

---

## 核心特性

- **原生 Windows 11 磨砂玻璃质感**：基于系统原生 `DWMWA_SYSTEMBACKDROP_TYPE`（Acrylic）与 `DWMWCP_ROUND` 圆角阴影，零拖动卡顿、高分屏（2K / 4K）矢量锐利清晰。
- **紧凑卡片 ↔ 迷你胶囊一键切换**：双击卡片或点击右上角 `—` 即可丝滑折叠成极细胶囊条（靠右时自动锚定右边缘不跳动）。
- **官方只读双引擎直连**：
  - **Google Antigravity**：直接调用本机官方 `agy` CLI（`agy -p /usage --output-format json`）获取精确的 `Gemini 5h / 7d`、`Claude 5h / 7d` 剩余比例与重置时间。
  - **OpenAI Codex（支持多账号自动发现）**：自动定位本机最新版本的官方 `codex.exe`（支持 Microsoft Store / MSIX 版本自动更新寻路与 VS Code 扩展兜底），通过隔离的 `CODEX_HOME` 向官方 `codex.exe app-server` 发送只读 JSON-RPC（`account/rateLimits/read`）：
    - 自动识别 `~/.codex` 与所有包含 `auth.json` 的 `~/.codex-*`（例如 `~/.codex-personal`）
    - 自动区分单窗口订阅（如 Business Pro）与双窗口订阅（如 Plus 的 `5h` / `7d`）
    - 绝不干扰已运行的 Codex / ChatGPT 客户端进程
- **实时联动与低占用**：
  - 每 **5 分钟** 后台静默自动刷新（`F5` 或点击刷新按钮可随时手动即刷）
  - 每 **15 秒** 纯本地更新重置倒计时
  - 实时监听各 Codex 账号的 `sessions/` 目录改动，每聊完一轮约 1.2 秒后自动补刷最新余量
  - 零命令行黑框、不占任务栏，带独立系统托盘图标与一键「开机自动启动」

---

## 运行环境要求

- **操作系统**：Windows 11（64 位，推荐 22H2 及以上以获得最佳 DWM Acrylic 磨砂玻璃与圆角效果）
- **数据源前提**（按需启用，只用其中一个也能正常运行）：
  - **Antigravity 额度**：安装并登录官方 [Antigravity CLI (`agy`)](https://antigravity.google/docs/getting-started)：
    ```powershell
    irm https://antigravity.google/cli/install.ps1 | iex
    ```
  - **Codex 额度**：本机已登录 OpenAI Codex 桌面客户端（或 VS Code Codex 扩展），存在 `~/.codex/auth.json`；若配置了多账号（如 `~/.codex-personal/auth.json`），会自动一并显示。
- **无需安装 Python / Node.js / .NET SDK**（源码编译也仅使用 Windows 自带的 `.NET Framework 4.x` 编译器 `csc.exe`）。

---

## 快速安装与使用

### 方式一：下载 Release 预编译包（推荐）

1. 前往本仓库 **Releases** 页面下载 `QuotaGlass-v*-windows-x64.zip` 并解压。
2. 右键在 PowerShell 中运行一键安装脚本（会将程序安装到 `%LOCALAPPDATA%\Programs\QuotaGlass` 并在桌面生成带图标的 `QuotaGlass` 快捷方式）：
   ```powershell
   powershell -ExecutionPolicy Bypass -File .\install.ps1
   ```
   > 如需同时开启开机自启，可加参数：`.\install.ps1 -Autostart`
3. 双击桌面的 **QuotaGlass** 快捷方式即可启动。

> 若 Windows SmartScreen 提示未签名程序，可对照 Release 页的 `SHA256SUMS.txt` 校验哈希后点「更多信息 → 仍要运行」，或直接用下方方式二从源码本地编译。

### 方式二：从源码一键本地编译安装

Windows 11 开箱即自带 `csc.exe`，无需额外安装任何开发工具：

```powershell
git clone https://github.com/NathanielCHU5541/quota-glass.git
cd quota-glass
powershell -ExecutionPolicy Bypass -File .\build.ps1
powershell -ExecutionPolicy Bypass -File .\install.ps1
```

---

## 交互与快捷键

| 操作 | 功能 |
| :--- | :--- |
| **按住任意空白处拖动** | 移动悬浮窗并自动记住屏幕位置（支持多显示器） |
| **双击卡片 / 点击右上角 `—` / `Esc`** | 在「紧凑卡片」与「迷你胶囊」间切换 |
| **点击刷新箭头 / `F5`** | 立即后台静默刷新全部账号额度 |
| **点击图钉图标** | 切换窗口始终置顶 |
| **右键卡片 / 右键系统托盘图标** | 展开收起、立即刷新、窗口置顶、**开机自动启动**、复位右上角、退出 |
| **`Home`** | 将窗口复位到主屏右上角 |

---

## 隐私与安全说明

- **100% 本地只读**：QuotaGlass 不读取、不复制、不修改、不上传任何 OAuth Token 或 API Key；查询完全委托给本机已安装的官方 `agy.exe` 与 `codex.exe`。
- **本地存储路径**：仅在 `%USERPROFILE%\.quota-glass\` 下保存窗口位置配置（`settings.json`）与最新额度快照（`live-cache.json`，不含任何敏感凭证）。

---

## 卸载

在项目目录或解压目录运行：

```powershell
powershell -ExecutionPolicy Bypass -File .\uninstall.ps1
```

如需同时删除 `%USERPROFILE%\.quota-glass\` 里的本地配置与缓存，可追加 `-RemoveData`。

---

## 许可证

[MIT License](LICENSE)
