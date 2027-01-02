# ShiDang 依赖与供应链审计（Day 1 · DEPENDENCY_AUDIT）

- 基线：`09d56d1` / 工作树 `c701d69`；审计时间 2027-01-02 18:40 GMT+8。
- 结论先行：**零第三方包依赖**（无 NuGet / npm / pip / Go module 外部依赖）；唯一的第三方二进制是 `vendor/yt-dlp.exe`，**哈希本地复核一致**（`4ecf269c…76b6`，与 `vendor/SHA2-256SUMS` 及官方 2026.12.12 清单三方一致，后者见审计 AI 报告）。主要风险不在包，而在**构建工具链未固定版本**与**运行时依赖 Windows 系统组件**。

---

## 1. 运行时依赖（Windows 官方版）

| 依赖 | 来源 | 是否随包分发 | 使用点（证据） | 缺失/版本不符时行为 |
|---|---|---|---|---|
| .NET Framework 4.8 | Windows 10/11 系统自带 | 否 | 全部 C# 代码；`build.ps1:9,14-18` | 旧系统（<Win10 1903）无法运行；`README.md:49-51` 已声明 Win10/11 |
| `winsqlite3.dll`（系统 SQLite） | `C:\Windows\System32`（Windows 10+ 自带） | 否 | `VideoArch.cs:574-590` P/Invoke 12 个 `sqlite3_*` 符号，`OPEN_FULLMUTEX` | `DllNotFoundException` 被 `VideoStore` 构造捕获 → `Ready=false`，视频库相关接口返回 500「视频库不可用」，其余功能正常（`VideoArch.cs:806-824`） |
| `winsqlite3` 版本能力 | 本机 3.51.1（测试AI 实测文件存在；版本来自系统） | — | 全库用普通表 + `LIKE ? ESCAPE '\'`，不依赖 FTS5/JSON1（`VideoArch.cs:916-917`） | 设计上已规避能力差异 |
| DPAPI（`System.Security.Cryptography.ProtectedData`） | .NET Framework 自带 | 否 | `IASearch.cs:286,312`（CurrentUser，entropy=`ShiDang.Local.v1`） | 不可用时回退 AES-256-CBC+HMAC 文件加密（`IASearch.cs:290-296,353-424`），密钥 `keystore.bin` |
| `Microsoft.VisualBasic.Strings.StrConv` | `Microsoft.VisualBasic.dll`（框架自带，`build.ps1:17` 引用） | 否 | `IASearch.cs:1114-1115`（简繁转换，失败/平台不支持时走 120 字对照表兜底） | 属 .NET Framework 组件；Mono 行为需实测（见 CROSS_PLATFORM_AUDIT） |
| `System.Windows.Forms` / `System.Drawing` | 框架自带 | 否 | `Setup.cs:296`（安装器窗口）；`build.ps1:23-114`（构建期画图标） | 仅安装器使用；主程序不启动 WinForms |
| `WScript.Shell` COM | Windows 自带 | 否 | `Setup.cs:220-237` 创建 `.lnk` | 失败静默跳过（不影响安装） |
| `explorer.exe` / 默认浏览器（`ShellExecute`） | Windows | 否 | `IASearch.cs:4736`（打开数据目录）、`4821/4845`（打开页面）、`4718`（拉起安装器） | 失败被 try/catch，日志记录 |
| `search.cctv.com` / `api.cntv.cn` 等外部服务 | 互联网 | 否 | 见 §3 | 各有降级/报错，不崩 |
| yt-dlp（可选） | `vendor/yt-dlp.exe`（构建时嵌入安装器）或 `SHIDANG_YTDLP` 环境变量 | **是**（约 23.7 MB） | `VideoArch.cs:743-771,1867-1965` | 找不到 → 返回 400「未找到 yt-dlp.exe」，前端隐藏下载按钮（`YtDlp.Resolve()==null`） |
| ffmpeg（可选，用户自备） | EXE 同目录 `ffmpeg.exe` 或 `SHIDANG_FFMPEG` | 否 | `VideoArch.cs:773-790,1860-1876` | 无 ffmpeg → 退回 `-f "b/bv*[ext=mp4]/bv*"`（单文件/无声流），证据备注如实说明 |

---

## 2. 构建期依赖

| 工具 | 要求 | 证据 | 风险 |
|---|---|---|---|
| PowerShell 5.1（Windows PowerShell） | 跑 `build.ps1` / `release.ps1` | `build.ps1`（`Add-Type System.Drawing`、`Get-FileHash`、`gh`、`curl.exe`） | `release.ps1` 依赖 `gh` CLI 已登录（`release.ps1:54`）；`curl.exe` 需 Windows 10 1803+ 自带 |
| .NET SDK 的 Roslyn `csc.dll` | **版本未固定**：取 `C:\Program Files\dotnet\sdk` 下最高版本号目录 | `build.ps1:10-12` | 换机/SDK 升级可能改变编译器版本（本次实编输出 Roslyn 7.3 风格警告 CS4014/CS0649；旧报告记为 Roslyn 7.3） |
| .NET Framework 4.8 引用程序集 | `C:\Windows\Microsoft.NET\Framework64\v4.0.30319` 下 10 个系统 DLL | `build.ps1:9,14-18` | 无 NuGet 引用包 `Microsoft.NETFramework.ReferenceAssemblies`，构建绑定 Windows 目录 |
| `gh` CLI（仅发布） | 登录态 + 仓库权限 | `release.ps1:54,99-105` | 发布动作，需人工执行（本日不涉及） |
| Go 1.23（仅 `linux/`） | 标准库，无外部 module | `linux/go.mod`、`linux/build.sh` | `linux/` 未入库 |

**构建输入清单（唯一输入 = 源码 + vendor）**：`src/*.cs`、`src/ui.html`（资源 `ShiDang.ui.html`）、`vendor/yt-dlp.exe`（资源 `ytdlp.bin`）、`dist/ShiDang.exe`（嵌入 `app.bin`）。`build.ps1:23-114` 在 `tmp/app.ico` 生成图标（首次生成后复用，不重画）。

---

## 3. 外部服务依赖（出站端点全景）

| 主机 | 用途 | 鉴权 | 代码位置 | 失败时行为 |
|---|---|---|---|---|
| `archive.org` | 双通道检索、高级搜索、条目元数据、找站、Wayback available、IA 视频搜索 | 无 | `IASearch.cs:1136-1600,4126-4253`；`VideoArch.cs:1445-1475,1478-1660,2160-2205` | 超时/失败 → 502/504 或 `notice`，不崩 |
| `web.archive.org` | CDX 快照、快照下载、diff 原文、站点缩略图（前端） | 无 | `IASearch.cs:1978-2290,4036-4125` | 503/429 等有重试（CDX），失败给 `degraded/note` |
| `archive.org/wayback/available` | 视频页快照证据 | 无 | `VideoArch.cs:1445-1475,1723-1752` | 失败记 `wayback_query_failed` 证据（区分「查失败」与「无快照」） |
| `api.mymemory.translated.net` | 中文→英文在线翻译（可关） | 无 | `IASearch.cs:1561` | 失败回退本地词表 |
| `search.cctv.com` | 节目库检索（`ifsearch.php`） | 无 | `VideoArch.cs:2234-2278` | 报 `notice`，不遮蔽 IA 结果 |
| `api.cntv.cn` | 栏目大全（`lanmu/columnSearch`） | 无 | `VideoArch.cs:49-90` | 缓存 30min，失败返回空 + error |
| `api.bilibili.com` | B 站视频元数据/状态 | 无 | `VideoArch.cs:1548-1600` | 网络失败 → Unknown |
| `www.biliplus.com` | B 站失效视频缓存恢复（第三方） | 无 | `VideoArch.cs:1289-1335` | 只影响元数据回填，不改状态；note 写「查询失败」 |
| `youtube.com/oembed`、`vimeo.com/api/oembed.json` | 视频元数据/状态 | 无 | `VideoArch.cs:1480-1546` | 401/404 等分级 → Unknown/Deleted/Private |
| `lostmedia.wikidot.com` | 失传媒体维基信息页/sitemap/条目正文 | 无 | `VideoArch.cs:109-560` | 标题索引降级，抓取失败保留旧快照（今日修复后） |
| `wikit.unitreaty.org` | 维基全文搜索 API（第三方镜像服务） | 无 | `VideoArch.cs:110,410-430` | 失败降级 sitemap 标题匹配 |
| `raw.githubusercontent.com` / `github.com` / `objects.githubusercontent.com` / `gitee.com` / `archive.org`（安装包含义） | 更新清单 + 安装包下载 | 无 | `IASearch.cs:176,4619-4730` | 清单失败 → `{configured:true, ok:false, message}` |
| 用户配置的 AI 服务（OpenAI 兼容） | 检索规划/重排/摘要、Wayback 解析/分析、模型列表/测试 | `Authorization: Bearer <key>`（用户 Key，DPAPI 保护） | `IASearch.cs:2421-2796` | 失败 → SSE `error` 事件或 `{ok:false}` |

> 隐私声明一致性：`README.md:92-98` 只列了 archive.org / web.archive.org / MyMemory / AI 服务商，**未列** cctv / cntv / bilibili / biliplus / wikidot / wikit.unitreaty.org（AUD-005，P3，待修文档）。

---

## 4. 第三方二进制与许可证

| 组件 | 版本 | 大小 | 哈希校验 | 许可 | 分发方式 | 更新流程 |
|---|---|---|---|---|---|---|
| `vendor/yt-dlp.exe` | 2026.12.12（固定） | 23.7 MB | 本地 `sha256sum` = `4ecf269cf8d492df9a1e5c8b52658a2b531bb18cb7739045229707fa3d8c76b6`，与 `vendor/SHA2-256SUMS` 一致；审计 AI 已对官方 release 的 `SHA2-256SUMS` 三方核对 | Unlicense（允许再分发） | 构建时以资源 `ytdlp.bin` 嵌入 `ShiDangSetup.exe`，装到安装目录 | `vendor/README.md` 四步（下载→核对→`--version`→改 README/重建） |
| ShiDang 本体 | 1.1.15 | — | — | MIT（`LICENSE`，© 2026 Babala745） | 源码 + GitHub Release 安装包 | — |
| Go 标准库（`linux/`） | go 1.23 | — | — | BSD-3-Clause（Go） | 仅源码，未入库 | — |
| .NET Framework / Roslyn | 系统/本机 SDK | — | — | Microsoft 许可 | 不随包分发 | — |

**SBOM 摘要（运行时实际装入用户机器的外部代码）**：① ShiDang.exe（自有，MIT，内嵌 ui.html）；② ShiDangSetup.exe（自有，内嵌 app.bin + ytdlp.bin）；③ yt-dlp.exe（Unlicense）。除此之外**无任何第三方代码**。Go 版另算，未分发。

---

## 5. 供应链控制评估

**已有的好做法**

1. 单一第三方二进制、版本与 sha256 写死在 `vendor/README.md` 与 `SHA2-256SUMS`，并有更新步骤；缺失时构建**只警告不失败**、下载按钮自动隐藏（`build.ps1:130-136`；`YtDlp.Resolve`）。
2. 更新链路：清单只许 https（`IASearch.cs:4622-4630`）、安装包必须带 sha256 且服务端计算比对（`:4680-4710`）、下载主机白名单（含清单 host）、只允许 HTTPS（`:4686-4697`）。
3. 无包管理器 = 无传递依赖、无 lockfile 漂移、无 npm 投毒面。
4. 构建只用系统 csc，无 MSBuild targets/插件执行面。

**缺口与建议**

| 风险 | 现状 | 建议（Day 2+ 处理，本日不改） |
|---|---|---|
| 编译器版本不固定 | `build.ps1:10` 取最高 SDK 目录 | 在 `build.ps1` 打印并记录 `dotnet --version` 与 csc 版本到构建输出；README「从源码构建」注明已验证 SDK 版本 |
| `gh release` 流程顺序缺陷（REL-001） | tag 先于 commit/push 创建 | 下次发版前修 `release.ps1`（先 push 再 release，或 release 用 `--target` 指定提交） |
| 无可复现构建 | 无构建哈希/时间戳记录 | Day 7/30 验收时记录产物 sha256 与源码 SHA 的对应表（`update/latest.json` 已有 installer sha256，可补源码 SHA 字段） |
| yt-dlp 更新滞后即功能退化 | 2026.12.12 固定版；无自动更新 | 保持手动更新流程；在 README 注明「yt-dlp 失效时单独替换安装目录 yt-dlp.exe」 |
| 第三方服务无 SLA | 6 个第三方/官方非 SLA 端点（§3 中 cctv/cntv/biliplus/wikit 等） | Day 11 统一搜索需做单源故障隔离（已有 notice 机制雏形）；Day 14 补 `VIDEO_SEARCH_LIMITATIONS.md` |
| `docs/api.md` 与源码脱节 | 见 EXISTING_API §6 | 文档要么升级入库要么标注过期（待用户拍板） |

---

## 6. 依赖结论

1. **依赖面极薄**：运行时 3 类系统组件（.NET FW 4.8、winsqlite3、DPAPI）+ 1 个可选第三方二进制（yt-dlp）+ 1 个可选用户自备工具（ffmpeg）。
2. **第三方二进制可信**：哈希本地复核一致、许可合规（Unlicense）、版本固定、来源固定。
3. **真正需要治理的是「构建可复现性」而不是「包安全」**：编译器版本未固定、无构建记录；发布脚本存在顺序缺陷（REL-001/002）。
4. **平台绑定即依赖风险**：`winsqlite3.dll` + DPAPI + StrConv + Registry/COM 让 C# 版事实上只能在 Windows 跑（详见 `CROSS_PLATFORM_AUDIT.md`）。
