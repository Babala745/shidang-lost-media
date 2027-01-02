# ShiDang 跨平台兼容性审计（Day 1 · CROSS_PLATFORM_AUDIT）

- 基线：`09d56d1` / 工作树 `c701d69`；审计时间 2027-01-02 18:45 GMT+8。
- 范围：官方 C# 版（`src/IASearch.cs`、`src/VideoArch.cs`、`src/Setup.cs`、`build.ps1`、`release.ps1`）对 **Windows / Linux** 的兼容性；未入库的 `linux/`（Go 原生移植）做结构级清点。
- 结论先行：
  1. **官方版是 Windows-only，且是设计如此**（README 首行即写「A Windows desktop app」，系统要求 Win10/11 + .NET Framework 4.8）。
  2. 代码里**已有为 Wine/Mono 准备的分支**（数据目录回退 `~/.local/share/ShiDang`、密钥文件加密兜底、`chmod 600`、代理环境变量统一、网络错误分类），但**硬依赖 `winsqlite3.dll` 的 P/Invoke 无法在 Linux 原生 .NET / Mono 上解析** → 视频库在 Linux 上必然不可用（设计内降级：`VideoStore.Ready=false`），其余功能取决于 Mono 对 `HttpListener`/WinForms/DPAPI/StrConv 的支持。
  3. 仓库内另有一份**未入库**的 Go 原生移植 `linux/`（契约见 `docs/api.md`，基线 v1.1.14+dev），覆盖「检索 / 回溯 / 找站 / AI / 线索板 / 收藏 / 哨兵 / 下载」，**不含**视频考古、失传媒体维基、CCTV、更新安装；且 `docs/api.md` 相对当前 47 条路由已过期（AUD-004）。
  4. 建议（待用户拍板）：短期**明确声明 Windows-only**，把 `linux/` 作为社区分支决定「继续/冻结/入库」；若要做 Linux 正式版，走 **Go 移植补齐** 路线而不是 Mono（理由见 §5）。

---

## 1. 官方 C# 版的平台相关代码清点（逐项）

| # | 依赖 | 类型 | 位置（`c701d69`） | Windows | Linux（原生 .NET/Mono） | 代码是否有分支/兜底 |
|---|---|---|---|---|---|---|
| 1 | `winsqlite3.dll`，12 个 `sqlite3_*` P/Invoke | **硬依赖** | `VideoArch.cs:574-590`；构造 `:806-824` | 系统自带（Win10+） | **不可用**（DLL 不存在） | 有：构造捕获异常 → `Ready=false`，视频接口 500「视频库不可用」；selftest 相应项会失败（**注意**：`selftest` 里 `check("store ready", store.Ready)` 在 Linux 上会 FAIL） |
| 2 | DPAPI `ProtectedData`（CurrentUser） | 软依赖 | `IASearch.cs:281-296,307-315` | 可用 | 抛 `PlatformNotSupportedException` | 有：捕获后回退 `FileProtect`（AES-256-CBC + HMAC，密钥 `keystore.bin`）；密文前缀 `file:v1:` 区分（`:304-308`） |
| 3 | `Microsoft.VisualBasic.Strings.StrConv` 简繁转换 | 软依赖 | `IASearch.cs:1114-1115` | 可用 | Mono 有部分实现，**行为未验证** | 有：异常时回退 120 字对照表（`Text` 类内） |
| 4 | WinForms（`Form`、`Application`） | 仅安装器 | `Setup.cs:296-468` | 可用 | 安装器不面向 Linux（Linux 无 `ShiDangSetup.exe` 语义） | 不需要 |
| 5 | `System.Drawing` | 构建期 + 安装器 | `build.ps1:23-114`；`Setup.cs` | 可用 | 构建脚本是 PowerShell（Windows PowerShell 版） | 不需要 |
| 6 | `WScript.Shell` COM（创建 `.lnk`） | 仅安装器 | `Setup.cs:220-237` | 可用 | 不适用 | 有：`Type.GetTypeFromProgID` 为 null 则跳过 |
| 7 | 注册表 `HKCU\...\Uninstall\ShiDang` | 仅安装器 | `Setup.cs:23,104,238-262` | 可用 | 不适用 | — |
| 8 | 单实例：`Mutex(true, "Local\\ShiDang.SingleInstance")` | 启动期 | `IASearch.cs:4813` | 可用 | `Local\` 命名空间在 Linux/Mono 上语义不同（Mono 会当作普通命名互斥体，可用但非按会话隔离） | 无分支（可接受） |
| 9 | 打开浏览器/数据目录：`Process.Start(file, UseShellExecute=true)`、`explorer.exe` | 软依赖 | `IASearch.cs:4718,4821,4845,4736` | 可用 | `explorer.exe` 失败（try/catch 吞掉，前端「打开数据目录」无反应）；`UseShellExecute` 在 Linux 上需 `xdg-open` | 部分：打开目录无 Linux 分支 |
| 10 | 数据目录默认值 | 软依赖 | `IASearch.cs:4790-4799` | `%LocalAppData%\ShiDang` | **有分支**：Unix → `~/.local/share/ShiDang`（`PlatformID.Unix`） | 有 ✅ |
| 11 | 密钥文件权限 `chmod 600` | 软依赖 | `IASearch.cs:340-349` | 不执行 | **有分支**：Unix 下 `Process.Start("/bin/chmod", "600 …")` | 有 ✅ |
| 12 | 代理：`SHIDANG_PROXY/HTTPS_PROXY/HTTP_PROXY` 环境变量 + `BypassProxyOnLocal` | 网络 | `IASearch.cs:197-236` | 可用 | 可用 | 有 ✅（Wine/Linux 一致） |
| 13 | `HttpListener`（`http://localhost:port/`） | 硬依赖（主程序） | `IASearch.cs:2863-2890` | 可用 | **Mono 的 HttpListener 需 `MONO_HTTP_HANDLER`/托管实现，行为与 .NET FW 有差异；.NET Framework 版二进制只能跑在 Mono/Wine 上**，未做实测 | 无分支（风险项） |
| 14 | `ServicePointManager.SecurityProtocol |= Tls12` | 网络 | `IASearch.cs:193` | 可用 | Mono 上为 no-op 或已支持 | 有 try/catch ✅ |
| 15 | 构建脚本：`C:\Windows\Microsoft.NET\Framework64\v4.0.30319`、`C:\Program Files\dotnet\sdk`、PowerShell 5 | **构建期硬绑定** | `build.ps1:9-12,14-18` | 可用 | 不可用（无法在 Linux 上按此脚本构建） | 无分支 |
| 16 | `release.ps1`：`gh`、`curl.exe`、注册表 IE 代理设置 `HKCU:\...\Internet Settings` | 发布/构建 | `release.ps1:54,85-92,114` | 可用 | 不可用 | 无分支 |

**源码内已存在的跨平台意图证据**（说明作者曾考虑 Wine/Linux）：
- `IASearch.cs:342-346`（chmod 600）、`:4792-4797`（Unix 数据目录）、`:236-262`（`DescribeNet` 注释「Wine/Mono 下能立刻看出是代理、DNS、TLS 还是超时」）、`KeyStore` 兜底注释（「Mono/Wine 或 DPAPI 不可用」）；
- `update/latest.json` 的 v1.1.15 notes 也写了「Wine/Linux 兼容：代理环境变量统一、网络错误可分类诊断、AI 密钥加密回退」。

---

## 2. 按功能看 Linux 可用性（官方 C# 版，跑在 Wine/Mono 的假设下）

| 功能块 | Linux（Mono/Wine）预期 | 依据 |
|---|---|---|
| 启动 / 首页 / 静态 UI | ✅ 基本可用（Wine 下最接近 Windows 行为） | 无 Win32 API 直接调用；`HttpListener` 在 Wine 上可用 |
| 档案检索 / 条目 / 扩展 / 找站 / 下载 / 快照 | ✅ 可用（仅网络） | 纯 HttpClient |
| Wayback / AI（SSE）/ 线索板 / 收藏 / 哨兵 | ✅ 可用（需配置） | 纯 HTTP + 本地 JSON 原子写 |
| 配置 / 密钥 | ✅ 可用（DPAPI 失效自动回退文件加密） | `KeyStore` 分支 |
| **视频考古（SQLite）** | ❌ **不可用**（`winsqlite3.dll` 缺失 → `VideoStore.Ready=false`，所有 `/api/video/*` 返回「视频库不可用」） | `VideoArch.cs:574,806-824` |
| 媒体下载（yt-dlp） | ⚠️ 依赖 `yt-dlp.exe`（Windows 二进制）；Linux 下需 `SHIDANG_YTDLP` 指向 Linux 版 yt-dlp 才可用 | `YtDlp.Resolve` 只认 `.exe` 路径名，但 `SHIDANG_YTDLP` 可指向任意可执行文件（`:745-757`） |
| 失传媒体维基 / CCTV | ⚠️ 纯 HTTP，理论可用；但 `LostMediaWiki.Init` 写缓存目录在数据目录内 → 可用 | `VideoArch.cs:147-152` |
| 打开数据目录 | ⚠️ `explorer.exe` 失败静默 | `:4736` |
| 安装器 / 自动更新安装 | ❌ 不适用（`Setup.exe` 为 Windows PE；`update/install` 会 `Process.Start` 该 exe） | `IASearch.cs:4718` |
| `--selftest` | ⚠️ **会失败**：`check("store ready", store.Ready)` 在无 `winsqlite3.dll` 时必红（51 条中约 12 条依赖 store） | `VideoArch.cs:2755-2790` |

> 结论：**Mono/Wine 只能得到「没有视频考古的阉割版」**，且 Wine 非官方支持路径。官方 README 的「Windows 10/11」定位是诚实的。

---

## 3. `linux/` 目录（未跟踪的 Go 原生移植）清点

| 项 | 事实 |
|---|---|
| 语言 / 依赖 | Go 1.23，`go.mod` 仅 `module shidang`，**零外部依赖**（`linux/go.mod`） |
| 构建 | `linux/build.sh`：`cp ../src/ui.html ui.html` → `GOOS=linux GOARCH=amd64 go build -trimpath -ldflags "-s -w"`；另有 `shidang.service`、`shidang.desktop`、`install.sh`、`shidang.svg`、`README-LINUX.md` |
| 前台 | 复用同一个 `src/ui.html`（`linux/ui.html` 为 173,796 字节的旧副本，与当前 `src/ui.html` 244,072 字节 **不一致**，构建脚本会用 `../src/ui.html` 覆盖） |
| 已实现模块（文件） | `main.go`(6.7K)、`server.go`(14.7K)、`archive.go`(28.3K)、`wayback.go`(22K)、`ai.go`(23.9K)、`sites.go`(14.3K)、`store.go`(13.3K)、`text.go`(4.4K)、`zhdata.go`(11K)、`update.go`(4.5K)、`main_test.go`(3K) |
| **未实现** | 视频考古（无 `video*.go`）、失传媒体维基、CCTV、`/api/video/*`、`/api/lostmedia/*`、`/api/video/cctv/columns` 等 20 条新路由（对照 `docs/api.md` 的 30 条契约） |
| 契约文档 | `docs/api.md`（未入库、自述基线 v1.1.14+dev、明确写「Windows 原版 100% 兼容」但只有 30 条） |
| 与当前 Windows 版差距 | 缺 17 条路由（47−30）；`api.md` 的 `WriteOnlyPaths`(9) 与 GET 白名单(16) 均过期（实际 15 / 30） |
| 状态 | `git status` → `?? linux/`：**从未提交**；进度板「已知限制 5」记为「先不管」 |
| 实测 | 目录内已有 2027-01-01 00:28 构建的 `linux/shidang` 二进制（6.8MB）；本轮未在 Linux 环境运行验证（本机为 Windows，无 WSL 调用证据） |

---

## 4. 构建 / 发布脚本的跨平台性

| 脚本 | 平台假设 | 说明 |
|---|---|---|
| `build.ps1` | 仅 Windows PowerShell 5.1 | 硬编码 `C:\Windows\Microsoft.NET\Framework64\v4.0.30319`、`C:\Program Files\dotnet\sdk`、`System.Drawing`、`-win32icon`；Linux 上不可运行 |
| `release.ps1` | 仅 Windows + GitHub CLI + `curl.exe` | 读 `HKCU:\Software\Microsoft\Windows\CurrentVersion\Internet Settings` 取系统代理（`release.ps1:85-92`）——Linux 上无此键，需手设环境变量；且含 REL-001/002 流程缺陷 |
| `linux/build.sh` | Linux + Go 1.23 | 独立构建链，与 `build.ps1` 无共享产物 |

**Windows 专属 API / 路径汇总（任务书第 10 项）**：`winsqlite3.dll` P/Invoke、DPAPI、WinForms、`System.Drawing`、`WScript.Shell` COM、注册表（HKCU Uninstall / IE 代理设置）、`explorer.exe`、`Mutex "Local\"`、`%LocalAppData%` / `SpecialFolder.LocalApplicationData` / `Programs` / `DesktopDirectory`、`.lnk` 快捷方式、`curl.exe`、`-win32icon`、固定 `C:\Windows\...` 引用路径、`UseShellExecute` 打开 URL/EXE。

---

## 5. 评估与建议（供用户拍板）

**现状判定**

- 官方 C# 版：**Windows-only，符合其 README 声明**；跨平台需求若由 Mono/Wine 承担，只得到「无视频库」的残缺体验，且 `--selftest` 会红。
- `linux/` Go 版：一份真实存在、能构建、但**落后 17 条路由/3 个模块且未入库**的社区移植；它复刻的是 v1.1.14 契约。

**三条路线（成本/收益）**

| 路线 | 做法 | 收益 | 代价/风险 |
|---|---|---|---|
| A. **明确 Windows-only + 冻结 `linux/`**（推荐短期） | README/发布页明确 Windows-only；把 `linux/` 归档到分支或单独仓库，`docs/api.md` 标「历史契约，已过期」；30 天计划里不安排 Linux | 零投入；不分散第 2–30 天主线的注意力 | 放弃 Linux 用户；`linux/` 继续腐烂 |
| B. **Linux 正式版 = Go 移植补齐** | 以 `docs/api.md` 为起点升级到 47 条路由 + 视频/维基/CCTV 三个模块的 Go 实现；双端共享 `ui.html` | 真原生、零 Mono 依赖、可作为「跨平台」卖点（第 29 天验收有内容可测） | 需补齐 17 条路由 + SQLite（Go 需 cgo 或纯 Go 驱动 → 违反「零第三方依赖」需重新定义）；估计与 Windows 主线并行 2–4 天工作量，且要与 30 天主线的 API 演进持续同步（双维护） |
| C. **改造成跨平台 .NET** | 重定目标到 .NET 8 + 跨平台 SQLite 绑定 + Avalonia/无 WinForms 安装器 | 单代码库双平台 | **违反「零第三方依赖」硬约束**；WinForms 安装器、DPAPI、StrConv 都要重写；等于重做分发层，30 天内不现实 |

**若用户选 B（继续 Go 移植）的最小起步清单**（建议排到 30 天之后或第 29 天验收前）：

1. 先把 `linux/` 入库（或建独立分支）并让 `linux/ui.html` 由构建脚本同步，避免两份前端漂移；
2. 用当前 Windows 版 `EXISTING_API.md`（47 条）替换 `docs/api.md` 的过期清单，安全清单同步为 15 / 30；
3. 视频考古三块（`/api/video/*` 16 条、`/api/lostmedia/*` 5 条、`/api/video/cctv/columns`）补齐 Go 实现；SQLite 走 `database/sql` + 纯 Go 驱动是否允许，需用户对「零第三方依赖」做一次口径裁决；
4. CI/验收：在 Linux 上跑 `go test ./...` + 冒烟脚本，与 Windows `--selftest` 形成对等基线。

---

## 6. 本次未做 / 无法做

- 未在真实 Linux / WSL / Wine 上运行官方版或 Go 版（本机为 Windows，未安装 WSL 证据）。
- 未逐行审计 `linux/*.go`（约 13.6 万字节）；仅清点文件、依赖与路由覆盖。
- Mono 对 `HttpListener` / `StrConv` / `HttpClientHandler.AllowAutoRedirect` 的实际行为未实测，表中标注为「未验证/预期」。
- 未改动任何跨平台代码（Day 1 只审计 + 3 项安全修复）。
