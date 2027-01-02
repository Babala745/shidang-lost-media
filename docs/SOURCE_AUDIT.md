# ShiDang 源码全景审计（Day 1 · SOURCE_AUDIT）

| 项 | 值 |
|---|---|
| 仓库 | `https://github.com/Babala745/shidang-lost-media.git` |
| 审计分支 | `main`（本地唯一分支，工作区干净，仅 `docs/api.md`、`linux/` 未跟踪） |
| 审计基线 | `09d56d1328068171b24b4b5957cfcfef758113ba`（2027-01-01 20:40:09 +0800） |
| 在线 `origin/main` | `5d2d37c`（release v1.1.15，2027-01-01 15:34:07 +0800）——**落后本地 15 个提交，非审计对象** |
| 审计时间 | 2027-01-02 18:40 GMT+8 |
| 当日修复提交 | `c701d69`（AUD-001/002/003 安全修复，+ selftest 46→51）；**本文行号以修复后的工作树为准** |
| 源码版本 | `1.1.15.0`（`src/IASearch.cs:21-22`） |
| 取证方式 | 通读全部源码 + `build.ps1` 实编 + `dist\ShiDang.exe --selftest` 实跑 + 手工导入/302 探测实测；三条独立 AI 报告（测试/审计/验收发布）已交叉对表 |

> 三条独立协同报告（同日）：`测试AI_20270102-1822.md`（PASS，46/46）、`审计AI_20270102-1823.md`（9 项问题，2×P1）、`验收发布AI_20270102-1820.md`（发布流程 2 项 P1）。本文与它们不冲突，差异处已单列。

> **行号漂移提醒（Day 2 追加）**：本文行号基于 `f9b29b9`。Day 2 把 `Log` 迁到 `src/Core/Log.cs`（`IASearch.cs` 减 27 行，4869→4842）并新增 Provider 注册表断言（`VideoArch.cs` 2834 行），`VideoArch.cs` 自 `1692` 行起的锚点偏移。引用时以 `git diff f9b29b9..HEAD` 为准；本轮未逐条重算，第 3 天统一刷新。

---

## 1. 真实技术栈

| 层 | 事实 | 证据 |
|---|---|---|
| 语言 / 运行时 | C# 7.3，.NET Framework 4.8（系统自带），**无 NuGet、无 packages.config、无 CASPOL/清单** | `build.ps1:1,9,14-18,123`；`-langversion:7.3` 写死 |
| 编译器 | .NET SDK 自带 Roslyn：`C:\Program Files\dotnet\sdk\<最高版本>\Roslyn\bincore\csc.dll`，`dotnet <csc.dll>` 直调；无 MSBuild / 无 sln / 无 csproj | `build.ps1:9-12,123` |
| 服务端 | 单进程控制台/WinExe（`-target:winexe`）。`System.Net.HttpListener` 监听 `http://localhost:8787`（顺序试探 8787–8811 共 25 个端口） | `IASearch.cs:2863-2890` |
| 前端 | 单文件原生 HTML/CSS/JS（4108 行，无框架、无构建、无 npm）；构建时以资源 `ShiDang.ui.html` 嵌入 EXE；运行时优先读 EXE 旁 `ui.html`（便于外挂调试），否则回退内嵌资源 | `build.ps1:123`；`IASearch.cs:4855-4872`（LoadUi） |
| 持久化 | (1) 本地 JSON：`config.json`、`profile.json`（画像/收藏/历史）、`cases.json`（线索板）、`watch.json`（哨兵）、`port.txt`；(2) **SQLite**：`<data>\video\shidang.db`，通过 P/Invoke 调用系统 `winsqlite3.dll`（`OPEN_FULLMUTEX`，参数化 SQL） | `IASearch.cs:432,548,2858,4357,4444`；`VideoArch.cs:574-601,806-838` |
| 网络 | `HttpClient`（代理取环境变量 `SHIDANG_PROXY/HTTPS_PROXY/HTTP_PROXY`，`BypassProxyOnLocal`）；视频状态探测另建 `AllowAutoRedirect=false` 的专用客户端（今日修复） | `IASearch.cs:206-266`；`VideoArch.cs:1329-1361` |
| 安装 / 卸载 | `ShiDangSetup.exe`：自包含（主程序以 `app.bin` 资源嵌入、yt-dlp 以 `ytdlp.bin` 嵌入），装到 `%LocalAppData%\Programs\ShiDang`，写 `HKCU\...\Uninstall\ShiDang`、开始菜单/桌面 `.lnk`（WScript.Shell COM），支持 `--silent --no-launch`、`--uninstall` | `src/Setup.cs:20-82,117-170,220-296` |
| 更新 | `GET /api/update/check` 读 `update\latest.json`（默认 raw.githubusercontent URL）；`POST /api/update/install` 下载 → sha256 校验 → 拉起 `ShiDangSetup.exe --silent` → 本进程退出 | `IASearch.cs:4619-4730` |
| 发布 | `release.ps1`：抬版本号（Assembly*Version）→ build → sha256 → `gh release create/upload` → CDN 回读校验 → 写 `update/latest.json` → `git commit/push` | `release.ps1:21-145` |
| 辅助 / 外部工具 | 捆绑 `vendor/yt-dlp.exe`（2026.12.12，sha256 `4ecf269c…76b6`）；可选 `ffmpeg.exe`（缺失时下降为无声视频流并在证据里注明） | `vendor/README.md`；`VideoArch.cs:743-785,1850-1880` |
| Linux 版 | 仓库内**未入库**的 `linux/`：Go 1.23 原生实现（`go.mod` 零依赖），复用同一 `ui.html`，定位为「非官方移植」 | `linux/README-LINUX.md`；`git status` |
| 许可 | MIT（`LICENSE`）；yt-dlp 为 Unlicense | `README.md:100-104`；`vendor/README.md` |

**一句话定位**：Windows 单机工具 + 本机环回 Web UI，零第三方依赖（不含 NuGet/npm/Node/Electron/数据库服务），「一个 EXE 就是一个完整应用」。

---

## 2. 真实目录结构

```text
ShiDang/                          （审计基线 09d56d1；当前工作树 = c701d69 + 本文档）
├─ src/
│  ├─ IASearch.cs      4869 行  服务端 / 检索 / Wayback / AI / 更新 / 入口（单文件）
│  ├─ VideoArch.cs     2841 行  视频考古 + 失传媒体维基 + CCTV + SQLite + selftest（单文件）
│  ├─ Setup.cs          468 行  自包含安装器 + WinForms 引导界面
│  ├─ ui.html          4108 行  单文件前端（内嵌进 EXE）
│  └─ *.bak-20261215-222333      3 个历史备份文件（已入库，属技术债，见 §7）
├─ build.ps1            145 行  画图标 → csc 编主程序 → csc 编安装器（嵌入 app.bin / ytdlp.bin）
├─ release.ps1          158 行  版本号 → build → 哈希 → gh release → CDN 校验 → latest.json → push
├─ update/latest.json           {version, url, notes, sha256}（v1.1.15，sha256 87a5a6e6…3e14）
├─ vendor/                     yt-dlp.exe + SHA2-256SUMS + README
├─ docs/                       screenshot.png（已入库）；api.md（**未跟踪**，Linux 移植契约，已过期）
├─ linux/                      Go 移植（**未跟踪**）：main/server/archive/wayback/ai/sites/store/text/update/ui.html…
├─ dist/                       构建产物（ShiDang.exe 673KB、ShiDangSetup.exe 23.8MB）——不在版本库
├─ tmp/、not/、%SystemDrive%/  构建中间/杂项残留目录（属技术债）
├─ README.md（功能说明 / 隐私声明）  NOTES.md（2026-12-13 开发记录，已过期）  LICENSE
```

**行数**：C# 8178 行（IASearch 4869 + VideoArch 2841 + Setup 468）＋ 前端 4108 行 ＋ 脚本 303 行。

---

## 3. 架构总览

```text
Program.Main ── --selftest ──────────────► Server.RunSelfTest (51 checks)  → exit 0/1
    └─ Run: 解析 --data / SHIDANG_DATA / 默认目录 ─ 单实例互斥体 ─ ConfigStore(config.json)
            ─ Server.Start(): HttpListener :8787(+1..24) ─ LoopAsync: 每请求 Task.Run(HandleAsync)
                                   │
       HandleAsync ─ OPTIONS→204；/api/* → AllowApi(安全闸门) → switch 路由(47) → Handler
                                   │
     ┌───────────────┬─────────────┼──────────────┬────────────────┬──────────────┐
  检索/条目       Wayback        AI(OpenAI兼容)  线索板/收藏/哨兵   视频考古        失传媒体维基
  IaClient        WaybackClient  AiClient(SSE)  cases/watch     VideoStore(SQLite) LostMediaWiki
  (archive.org)   (CDX/可用性)   (流式/规划/重排)  profile.json   VideoMeta/yt-dlp   + CctvCatalog
     └───────────────┴─────────────┴──────────────┴────────────────┴──────────────┘
                              全部由 HttpFactory.Create 发出的 HttpClient 出网
```

**单类/静态类为主**：`IASearch.cs` 内 20 个类型、`VideoArch.cs` 内 14 个类型，`Server` 是 `partial class` 跨两文件（前半在 `IASearch.cs:2832`，视频/维基部分在 `VideoArch.cs:1664`）。无 DI、无接口抽象、无 ORM、无单元测试框架（自测 = 自带 `--selftest` 断言函数）。

**关键模块锚点（修复后行号）**

| 模块 | 位置 |
|---|---|
| `Log` / `Json`（手写 JSON 解析 + 序列化） | `IASearch.cs:30` / `:57` |
| `HttpFactory`（TLS1.2、代理环境变量、网络错误分类 `DescribeNet`） | `IASearch.cs:185-266` |
| `KeyStore`（DPAPI + 文件兜底加密） | `IASearch.cs:270-424` |
| `ConfigStore` / `Profile`（原子写、配置/收藏/历史） | `IASearch.cs:425` / `:531` |
| `Text` / `Translate`（简繁、变体、中文词典、MyMemory） | `IASearch.cs:854` / `:1013`；词表 `ZhEnLexicon` 在 `:1608` 附近 |
| `IaClient`（双通道检索、高级搜索、条目元数据） | `IASearch.cs:1136-1600` |
| `WaybackClient`（CDX 游标分页、Diff、可用性） | `IASearch.cs:1978-2290` |
| `Ranker` / `AiClient` / `SseWriter` | `IASearch.cs:2295` / `:2421` / `:2800` |
| `Server` 主段（路由、安全、各 `/api` 处理器、更新） | `IASearch.cs:2832-4755` |
| `Program`（入口、单实例、`--data/--no-browser/--selftest`） | `IASearch.cs:4760-4873` |
| `CctvCatalog`（栏目大全：catalog 缓存 + 接口抓取） | `VideoArch.cs:24-108` |
| `LostMediaWiki`（全文/标题索引/标签云/详情/交叉比对） | `VideoArch.cs:109-560` |
| `SqliteDb`（winsqlite3 P/Invoke 封装） | `VideoArch.cs:572-700` |
| `VideoStore`（Videos / VideoAvailability / Assets / Evidence） | `VideoArch.cs:804-1058` |
| `VideoLinks`（分享文本 URL 提取、平台识别、地址净化） | `VideoArch.cs:1061-1257` |
| `VideoMeta`（平台元数据 + 状态判定，唯一出网判活入口） | `VideoArch.cs:1259-1660` |
| `Server` 视频段（providers/list/detail/import/export/check/notable/archive/media） | `VideoArch.cs:1664-2340` |
| 央视网节目库检索 `SearchCctv`（上限 30 页 = 600 条） | `VideoArch.cs:2230-2278` |
| `RunSelfTest`（46→51 条） | `VideoArch.cs:2711-2822` |

---

## 4. 数据持久化

**数据目录**（优先级 `--data` > `SHIDANG_DATA` > 默认）：Windows 默认 `%LocalAppData%\ShiDang`，裸 Mono 下 `~/.local/share/ShiDang`（`IASearch.cs:4792-4799`）。

| 文件 | 内容 | 代码 |
|---|---|---|
| `config.json` | AI 配置（BaseUrl/Model/Key 密文/温度/推理强度）、默认检索通道、pageSize、在线翻译开关、更新清单 URL、端口等 | `IASearch.cs:425-530` |
| `keystore.bin` | DPAPI 不可用时的 32 字节主密钥（AES-256-CBC + HMAC-SHA256，encrypt-then-MAC） | `IASearch.cs:320-424` |
| `profile.json` | 画像（点击/检索偏好）、收藏、检索历史；`/api/clear` 只清画像 | `IASearch.cs:531-850` |
| `cases.json` | 线索板（案件 → 条目 → 状态/备注）；损坏时备份 `.bad-时间戳` | `IASearch.cs:2858,3325-3600` |
| `watch.json` | 快照哨兵站点与最新快照；后台每 15 分钟轮询 | `IASearch.cs:4357-4470` |
| `port.txt` | 实际监听端口（二次启动直接开页面） | `IASearch.cs:4836` |
| `logs/*.log` | 追加式日志（启动、网络失败、密钥解密失败等；不含密钥明文） | `IASearch.cs:30-56` |
| `video/shidang.db` | 视频库 SQLite（4 张表，见下） | `VideoArch.cs:813-838` |
| `lostmedia-cache/` | 失传媒体维基 HTTP 缓存（条件 GET，ETag/Last-Modified） | `VideoArch.cs:155-170` |
| `media/<videoId>.*` | yt-dlp 下载的媒体文件（用户主动触发） | `VideoArch.cs:1878,1840` |
| `Downloads\ShiDang\` | Wayback 批量下载目录（非数据目录） | `IASearch.cs:4044-4045` |

**SQLite 表**（`VideoArch.cs:822-838`，全部 `CREATE TABLE IF NOT EXISTS`，无迁移版本号）：

- `Videos(Id PK, Platform, PlatformVideoId, CanonicalUrl, Title, Description, CreatorName, CreatorId, PublishedAt, DurationSeconds, Language, Category, CreatedAt, UpdatedAt)` + 唯一索引 `(Platform, PlatformVideoId)`；
- `VideoAvailability(Id, VideoId, Status, CheckedAt, CheckMethod, Region, EvidenceId, ErrorCode)`；
- `Assets(Id, VideoId, AssetType, FilePath, OriginalUrl, MimeType, FileSize, SHA256, SourceType, LicenseInfo, AcquisitionMethod, AcquiredAt, PermissionStatus)`；
- `Evidence(Id, VideoId, EvidenceType, SourceUrl, SourcePlatform, CapturedAt, ObservedAt, ContentHash, Notes, Reliability)`。

**评价**：证据链/资产表**已按未来模型预留字段**（LicenseInfo、PermissionStatus、ContentHash、Reliability），但 `Videos` 没有版本表、没有来源/关系表、没有 FTS（系统 winsqlite3 无 FTS5，全用 `LIKE` + 转义）——与 30 天计划第 3/4 天的目标模型（Video/VideoVersion/Availability/Asset/Evidence/Source/Relationship/Creator）相比**缺 5 类实体**。

---

## 5. 路由与安全模型（对账结果）

| 清单 | 数量 | 位置 | 结论 |
|---|---|---|---|
| 路由 `switch` | **47** | `IASearch.cs:3084-3130` | 与 `审计AI` 一致 |
| `WriteOnlyPaths` | **15** | `IASearch.cs:2981-2987` | 审计AI 首轮写 14，**已更正为 15** |
| GET 数据白名单 | **30** | `IASearch.cs:2999-3010` | 覆盖全部数据类 GET |
| POST 双检查（Origin + `X-ShiDang: 1`） | 全部 POST | `IASearch.cs:3033-3056` | 无遗漏；OPTIONS 直接 204（`3061-3066`） |

三表缺口（AUD-006，未修，P3）：`/api/download`、`/api/wayback/analyze` 不在 GET 白名单与 `WriteOnlyPaths`；POST-only 的 `wayback/diff`、`wayback/analyze`、`download`、`lostmedia/watch` 不在 `WriteOnlyPaths`。详见 `SECURITY_AUDIT.md`。

---

## 6. 视频考古模块真实完成度（对 01 号任务书八问的直接回答）

> 结论分级口径（下同）：**A** 已完整实现 / **B** 部分实现 / **C** 只有 UI / **D** 只有路由 / **E** 只有框架 / **F** 只有文档 / **G** 未实现。
> 「A（代码级）」= 代码路径闭环，运行时验收归测试 AI；本日已实跑 selftest 51/51。

| 问题 | 结论 | 证据 |
|---|---|---|
| 真正支持 Internet Archive 视频搜索？ | **是**（A 代码级）。`mediatype=movies` 走 `_ia.SearchAsync`，返回 `provider:"ia"`、`inLibrary/libraryId`；同一接口的 CCTV 分支已由测试 AI 实测返回 20 条 / total 600；**IA 分支本环境 archive.org 不可达，仅代码层与 selftest 覆盖，未做外网实测** | `VideoArch.cs:2157-2205` |
| 真正支持 YouTube 搜索？ | **否**（搜索 G，仅链接导入 A）。Provider 列表只有 `internetarchive` / `cctv` / `linkimport` 三个；无 YouTube Data API、无 Key 配置项 | `VideoArch.cs:1692-1728`（providers 声明 `publicSearch:true` 仅 IA、cctv） |
| 真正支持 Vimeo 搜索？ | **否**（搜索 G，仅 oEmbed 导入 + 状态 A 代码级） | `VideoArch.cs:1512-1546`（oembed.json，404→Deleted / 403→Private / 401→LoginRequired） |
| Bilibili / 抖音 / 快手等是否只有链接导入？ | **是**（B 链接导入 + 元数据）：B 站走官方 `x/web-interface/view`，含 BV→av 算法、-404→Deleted、62002→Private、失效后 BiliPlus 第三方缓存回填元数据（不改判定）；抖音/快手/西瓜/腾讯/优酷/爱奇艺只有 URL 正则 + 页面 HTTP 状态（`page_http`，无元数据） | `VideoArch.cs:1087-1150,1548-1630` |
| 视频详情是否真实获取？ | **有多大取多大**（B）：详情=入库记录 + 可用性历史 + 证据 + 资产（SQLite 读），不是实时回源；字段随平台而异（抖音等标题为空） | `VideoArch.cs:2323-2340` |
| 视频状态是否真实检测？ | **是**（A 代码级，今日修复后语义可信）：每个平台独立信号，无法区分的一律 `Unknown`；**302 不再被跟随成 404**（AUD-002 今日修复，实跑 302→Unknown） | `VideoArch.cs:1478-1660,1349-1361`；复跑证据见 `SECURITY_AUDIT.md` §3 |
| 是否具备视频资料保存能力？ | **部分**（B）：yt-dlp 下载（可执行）、sha256、Assets/Evidence 落库、页面 HTML 另存（`/api/video/archive`）、Wayback 快照证据；**无断点续传、无字幕/文字稿、无缩略图本地缓存**（缩略图仅记 URL） | `VideoArch.cs:1867-1968,1754-1791` |
| 是否具备跨平台关联能力？ | **否**（G）：只有「失传媒体维基条目链接 ↔ 本地视频库」的交叉比对（`/api/lostmedia/crosscheck`），没有跨平台同一视频实体识别/关联/关系图谱 | `VideoArch.cs:2080-2115`（含 `LostMediaWiki.CrossCheck`） |

**补充实现**：内置「知名考古案例」12 例静态数据 + selftest 完整性检查（`VideoArch.cs:2343-2420`）；央视网节目库检索（官方 `search.cctv.com/ifsearch.php`，30 页硬上限如实降级）；央视栏目大全（`api.cntv.cn/lanmu/columnSearch`，30 分钟缓存）；失传媒体维基模块（全文 API + sitemap 降级 + 标签云 + 关注清单 + 交叉比对，整体 **A 代码级**）。

---

## 7. 已确认问题台账（与三条协同报告合并）

| 编号 | 严重度 | 问题 | 状态 |
|---|---|---|---|
| AUD-001 | P1 | yt-dlp 参数注入（`CanonicalUrl` 未净化直拼命令行） | **今日已修**（`TrySanitizeMediaUrl` + 参数加引号） |
| AUD-002 | P1 | 302 判定与实现不符（自动跟随重定向致 302→终点 404→误判 Deleted） | **今日已修**（探测专用 `AllowAutoRedirect=false` 客户端） |
| AUD-003 | P2 | `LostMediaWiki.EnsureIndex` 持全局锁做最多 10 次网络请求；共享集合锁外读 | **今日已修**（锁外抓取 + 快照整体替换 + 单飞） |
| AUD-004 | P2 | `docs/api.md` 严重过期（列 30 端点、旧清单、基线 v1.1.14） | 待修（文档） |
| AUD-005 | P3 | README 隐私声明未覆盖新增出站（cntv/cctv/wikidot/wikit/biliplus） | 待修（文档） |
| AUD-006 | P3 | 三表一致性缺口（download / wayback/analyze 等） | 待修 |
| AUD-007 | P3 | `HandleLostMediaWatch` 的 DELETE 分支不可达（死代码） | 待修 |
| AUD-008 | P3 | `MediaJob` 字段锁外写/持锁读风格不一致 | 待修 |
| AUD-009 | P3 | CCTV 栏目名搜索最坏 20 次串行上游请求（无整体预算） | 待修 |
| REL-001 | P1（流程） | `release.ps1`：`gh release create`（:103）在 `git commit/push`（:136-143）**之前** → tag 打在旧 HEAD | 下次发版前必修 |
| REL-002 | P1（流程） | `release.ps1:25` 缺省沿用当前版本号，未校验「目标版本 > 已发布」 | 下次发版前必修 |
| REL-003 | P2（流程） | `release.ps1:136` `git add -A` 会把未跟踪的 `docs/api.md`、`linux/` 卷进 release 提交 | 下次发版前必修 |
| REL-004 | P2（流程） | `release.ps1` `-NoBuild` 复用现有 `dist\ShiDangSetup.exe` 但不校验其版本与清单一致 | 下次发版前必修 |
| — | 事实 | v1.1.14 / v1.1.15 tag 均指向错位提交 | 等用户拍板（进度板 §6） |

**技术债（非缺陷，按危害排序）**

1. **单文件巨石**：`IASearch.cs` 4869 行 / `VideoArch.cs` 2822 行 / `ui.html` 4108 行，无模块边界、无接口、无 DI——第 2–6 天的架构升级必须先在文件内分层（partial 拆文件、引入 Provider 接口、抽出 Data 层），否则每次改动都是全局回归。
2. **`.bak-*` 文件已入库**（`src/` 下 3 个，约 53 万字节）且 `%SystemDrive%`、`not/`、`tmp/` 等目录残留在仓库根——污染源码审计与检索。
3. **`docs/api.md` 未跟踪且过期**：既不在版本库，也不与 47 条路由对齐，Linux 移植照它做会漏 17 个端点与两份安全清单。
4. **三方依赖运营风险**：`wikit.unitreaty.org`（非官方检索 API）、`www.biliplus.com`（第三方缓存）、`search.cctv.com`/`api.cntv.cn`（无 SLA 的公开接口）、`api.mymemory.translated.net`——任一失效只能降级，均有降级路径但无监控告警。
5. **全局静态状态**：`LostMediaWiki` 的静态索引/缓存、`Server` 的静态 `_mediaJob`、`HttpFactory` 静态客户端——单实例下可行，但限制可测试性。
6. **无日志轮转**（`logs/*.log` 追加式）、无请求 ID、无指标；排障依赖日志文本。
7. **`--selftest` 覆盖偏「解析/存储」，不覆盖 HTTP 处理器与 HTML 渲染**（51 条里 0 条走网络）。

---

## 8. 与 30 天目标的差距（Day 1 视角）

| 30 天计划要求 | 现状 | 差距 |
|---|---|---|
| 第 2–6 天：分层架构 + Provider 插件 + 统一视频模型 + DB 升级 + API 完善 | 单文件静态类；Provider 是 3 条硬编码对象（`VideoArch.cs:1692-1728`）；表 4 张 | 需要 04–08 号提示词逐日落地，不建议本日动结构 |
| 第 8–11 天：IA 视频搜索升级 / YouTube / Vimeo / 统一搜索 | 仅 IA + CCTV 有真实搜索；YouTube/Vimeo 只有 oEmbed | YouTube Data API Key 配置、配额、降级全缺 |
| 第 15–19 天：元数据档案 / 缩略图 / 字幕 / 证据 / 媒体保存 | 证据链与资产表已成形；缩略图仅 URL；无字幕 | 按日推进即可 |
| 第 20 天：后台任务队列 | 无队列；仅单个 `MediaJob`（`VideoArch.cs:1867-1880`） | 需引入任务表 + 轮询 |
| 第 29 天：跨平台与安全审计 | Windows-only；Linux 是未入库 Go 移植 | 见 `CROSS_PLATFORM_AUDIT.md` |

**下一阶段建议（给用户拍板）**：

1. **先清场再做架构**（Day 2 前置）：删入库的 `.bak-*` 与 `%SystemDrive%`/`tmp`/`not` 残留（需用户确认；本次审计未动）；决定 `docs/api.md` 与 `linux/` 是否入库。
2. Day 2–6 按提示词逐日交付，其中 Day 2 架构升级先做「文件内分层 + Provider 接口抽出 + 数据访问层抽出」，**保持 47 条路由与 JSON 字段不变**（向后兼容），否则前端与三个协同 AI 的核对全部失效。
3. 视频搜索补齐顺序建议：YouTube（要 Key、可先做 Key 配置项 + 无 Key 降级）→ Vimeo → 统一并发聚合（第 11 天提示词已有）。
4. 发布前必须先修 REL-001/002（脚本顺序与版本单调校验），否则下一次发版仍会 tag/资产错位。
5. 行号漂移提示：本文全部锚点以 `c701d69` 为准；修复前的基线对应关系在 `SECURITY_AUDIT.md` §3 逐条列出。

---

## 9. 审计边界（没做什么）

- 未访问 GitHub 在线代码做逐行比对（在线 `5d2d37c` 落后 15 个提交，不是审计对象）；只以 `git remote -v` 确认远端地址。
- `linux/` 未入库目录只做结构级清点（文件、go.mod、README），未逐行审计。
- 第三方内容（NotableCase 的史实主张、失传媒体维基条目内容）未做事实核查。
- 运行时「外网全链路」验收（YouTube oEmbed / BiliPlus / CCTV 栏目）归测试 AI 在清代理后执行；本文只标注代码层结论与本次实测的 3 条（selftest、优酷导入、302 探测）。
