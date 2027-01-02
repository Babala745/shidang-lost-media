# ShiDang 架构总览（ARCHITECTURE）

> Day 2 交付 · 基线 `f9b29b9` + Day 2 基础调整（见 `TECHNICAL_DECISIONS.md` §代码改动报告）
> 定位：从「Internet Archive 中文检索器」演进为「互联网考古平台」的架构蓝图。
> 本文只描述**已经存在的代码**和**明确规划的目标**，两者逐条标注，不把规划写成现状。

---

## 1. 架构目标

| 能力 | 现状 | 阶段 |
|---|---|---|
| 历史网站考古（Wayback 检索 / 站点改写 / 快照对比 / 下载） | 已有（`WaybackClient`、`/api/sites`、`/api/wayback/*`、`/api/download`、`/api/snapshot`） | 保持 |
| 历史视频考古（导入 / 状态 / 证据 / 媒体 / CCTV / 失传媒体维基） | 已有（`VideoArch.cs` 全部） | 第 3–6 天升级为统一模型 |
| 历史图片考古 | 无独立模块 | 后续 |
| 历史音乐与音频考古 | 无独立模块（仅 IA 检索通道间接可达） | 后续 |
| 历史论坛与社区内容考古 | 无 | 后续 |
| 网页快照与历史资料保存 | 已有（Wayback 快照、`/api/download`、`media/` 落盘） | 第 19 天补保存系统 |
| AI 研究与跨平台关联 | 部分（`AiClient`、AI 计划、翻译；跨平台关联只有视频↔失传维基） | 第 22–27 天 |
| 本地资料管理与离线访问 | 部分（数据目录 + SQLite + JSON；无项目/打包/备份） | 第 21、28 天 |

结论：**不重建，只分层**。现有 8 项能力里有 5 项已跑通，缺的是模块边界、统一数据模型和任务队列。

---

## 2. 架构风格：模块化单体（Modular Monolith）

- **一个进程**：`ShiDang.exe`（.NET Framework 4.8，Roslyn 编译，零 NuGet），内嵌 `ui.html` 作为资源。
- **一个监听**：`HttpListener` 监听 `http://localhost:8787/`（`IASearch.cs:2843`，端口可配置），本机回环，不对外网暴露。
- **一套存储**：`%LocalAppData%\ShiDang\`（或 `--data` 指定）下 `config.json / profile.json / cases.json / watch.json / keystore.bin / shidang.db / media/ / logs/`。
- **不引入**：微服务、消息队列、Node/Electron、NuGet 依赖、前端构建链。

理由见 `TECHNICAL_DECISIONS.md` ADR-01 / ADR-02 / ADR-03。一句话：**单机桌面工具，进程内模块化已经把耦合问题解决掉九成，拆进程只增加故障面。**

---

## 3. 模块地图（16 个模块对照表）

状态取值：**已存在** = 代码已有明确边界；**混杂** = 功能在但寄生在巨石文件/Server 类里；**新建** = 尚无代码，仅规划。

| 模块 | 状态 | 当前代码锚点 | 目标承载 |
|---|---|---|---|
| **Core** 核心与统一数据结构 | 混杂 | `Json`(:30)、`Text`(:827)、`HttpFactory`(:158)、`Log`(→`src/Core/Log.cs`)、`ProviderRegistry`(→`src/Core/ProviderRegistry.cs`)、`Ranker`(:2268)、`ConfigStore`(:398)、`Profile`(:504) | `src/Core/`：边界每类一文件 |
| **Archive** 互联网档案与历史网页 | 混杂 | `IaClient`(:1109)、`WaybackClient`(:1951)、`Snapshot`/`SnapshotPage`/`DiffResult`(:1910-1942) | `src/Archive/` |
| **Video** 视频考古 | 混杂 | `VideoArch.cs`：`VideoRec`(:705)、`VideoStore`(:804)、`VideoLinks`(:1061)、`VideoMeta`(:1259)、`YtDlp`(:743)、`CctvCatalog`(:24)、`LostMediaWiki`(:109) | `src/Video/`（第 3–6 天落地） |
| **Image** 图片考古 | 新建 | 无 | `src/Media/Image`（后续） |
| **Audio** 音乐音频考古 | 新建 | 无独立实现（仅 IA 检索间接） | `src/Media/Audio`（后续） |
| **Website** 网站历史研究 | 混杂 | `/api/sites`、`/api/wayback`、`/api/download`、`/api/snapshot`（`Server` partial，`IASearch.cs`） | `src/Website/` |
| **Forum** 论坛社区研究 | 新建 | 无 | 后续 |
| **Providers** 外部平台适配 | 混杂 | `VideoMeta` 的 6 个平台分支、`CctvCatalog`、`LostMediaWiki`、`ProviderRegistry`（Day 2 声明层） | `src/Providers/`：每平台一个类，实现统一接口 |
| **Authentication** 账号授权 | 新建（无登录） | `KeyStore`(DPAPI + AES 回退，:243)、`AiConfig`(:105) 存 API Key | 本地单用户，**不做账号体系**；OAuth 只在需要平台私有数据时按 Provider 引入 |
| **Storage** 本地资料存储 | 已存在（分散） | 数据目录解析（`Program`，:4733 起）、`media/`、`logs/`、各 JSON 文件 | `src/Storage/`：路径解析集中一处 |
| **Database** 数据库 | 已存在 | `SqliteDb`(:572，P/Invoke `winsqlite3.dll`)、`VideoStore`(:804) 四张表 | `src/Database/`：SQLite 驱动抽象 + 迁移脚本 |
| **Tasks** 后台任务 | 混杂 | `AutoCheckWatchAsync` 轮询、`MediaJob`(:1840) 内存字典、`_indexing` 单飞 | `src/Tasks/`：持久队列（第 20 天） |
| **AI** AI 搜索与分析 | 混杂 | `AiClient`(:2394)、`AiPlan`(:2349)、`WaybackAiPlan`(:2359)、`AiUrl`(:2374)、`SseWriter`(:2773)、`Translate`(:986) | `src/AI/` |
| **Research** 研究项目/笔记/证据 | 混杂 | `cases.json`、视频 `Evidence` 表、`AiUrl` 校验 | `src/Research/`（第 27–28 天） |
| **UI** 用户界面 | 已存在 | `src/ui.html`（4108 行，单文件，内嵌资源 `ShiDang.ui.html`） | 保持单文件；按「功能面板」分区，不引构建链 |
| **Platform** 平台适配 | 混杂 | `Setup.cs`（安装器）、启动器/浏览器打开（`Process.Start`，:4794/:4818）、`KeyStore` 的 DPAPI 回退、`YtDlp.Resolve` | `src/Platform/`：Win32 依赖收口 |

**统计**（按上表逐行计，共 16 项）：**已存在 3**（Storage、Database、UI）／**混杂 9**（Core、Archive、Video、Website、Providers、Tasks、AI、Research、Platform）／**新建 4**（Image、Audio、Forum、Authentication）。

---

## 4. 分层与依赖方向（硬规则）

```
┌─────────────────────────────────────────────────────────────────┐
│  UI（src/ui.html，浏览器内，经 HTTP 与本机后端通信）              │
└───────────────────────────────┬─────────────────────────────────┘
                                │ /api/*
┌───────────────────────────────▼─────────────────────────────────┐
│  API 层  Server（partial，路由表 + 鉴权闸门 + JSON 封装）          │
│    IASearch.cs:2805 / VideoArch.cs:1664   —— 只做「收、验、转、发」│
└───────────────────────────────┬─────────────────────────────────┘
┌───────────────────────────────▼─────────────────────────────────┐
│  领域服务层  Archive / Video / Website / AI / Research            │
│    IaClient, WaybackClient, VideoStore, VideoMeta, AiClient …     │
└───────────────┬───────────────────────────────┬─────────────────┘
┌───────────────▼──────────────┐  ┌─────────────▼─────────────────┐
│  Providers / Platform        │  │  Storage / Database           │
│  HttpFactory, YtDlp, Cctv…   │  │  SqliteDb, 数据目录, JSON      │
└───────────────┬──────────────┘  └─────────────┬─────────────────┘
┌───────────────▼───────────────────────────────▼─────────────────┐
│  Core   Json · Text · Log · Ranker · ProviderRegistry            │
└─────────────────────────────────────────────────────────────────┘
```

**依赖规则（上层可调下层，禁止反向）**

1. `Core` 不引用任何其他模块（只允许 BCL）。`Log` / `Json` 是全层共用的横切工具。
2. `Storage/Database` 不引用业务模块（不知道「视频」是什么，只知道表与路径）。
3. `Providers` 只负责「把外部协议翻译成本地结构」，不写库、不拼 HTML。
4. `API` 层只做编排：鉴权 → 参数校验 → 调领域服务 → 序列化。**除读写小型配置外，不直接写 SQL、不直接抓网页。**
5. `UI` 只认 `/api/*` 与既有 JSON 字段，不假设后端内部结构。
6. 现状偏差（需第 3–6 天消化）：
   - `Server` 类横跨 `IASearch.cs:2805` 与 `VideoArch.cs:1664`，47 条路由 + 全部 handler 都挂在这个部分类上 → 目标：handler 按模块迁出为 `XxxHandlers`，`Server` 只保留路由表与闸门。
   - `VideoStore` 直接用 `SqliteDb` 拼 SQL（:804） → 目标：迁移语句外提，表结构集中定义。

---

## 5. 进程与并发模型

- 入口 `Program`（`IASearch.cs:4733`）：解析 `--data` / `--no-browser` / `--selftest` / 端口 → 初始化日志与存储 → 起 `Server` → 非 no-browser 时打开浏览器。
- 请求处理：`HttpListener` 每请求一个 Task；读接口大多同步阻塞（`SendAsync(...).GetAwaiter().GetResult()`），写接口与外部调用多为 `async`。
- 共享状态：`Server._config`、`_profile`、`VideoStore`（SQLite 连接 + 锁）、`LostMediaWiki` 索引快照（`volatile` 引用整体替换，Day 1 AUD-003 修复）、`MediaJob` 字典。
- **并发红线**：任何跨请求共享的可变集合，只能「锁内拷贝 / 整体引用替换」，不允许在锁外遍历正在被替换的集合。
- 目标：第 20 天引入持久任务队列后，长任务（批量状态检查、媒体下载、批量导入）一律走队列，HTTP 只返回任务号；当前是「同步等结果」模式，超时由客户端与服务端超时共同决定。

---

## 6. 数据与存储边界

| 类型 | 载体 | 现有内容 | 模块归属 |
|---|---|---|---|
| 视频库 | `shidang.db`（SQLite） | `Videos` / `VideoAvailability` / `Assets` / `Evidence` | Video + Database |
| 配置 | `config.json` | AI 配置、检索偏好 | Core/Storage |
| 画像 | `profile.json` | 检索历史、收藏、点击统计 | Research/Storage |
| 案例与观察 | `cases.json` | 用户标记的历史案例 | Research |
| 监控列表 | `watch.json` | 定时检查对象 | Tasks |
| 密钥 | `keystore.bin` | DPAPI 密文（失败回退 AES-256-CBC+HMAC） | Core/Security |
| 媒体文件 | `media/`（按视频 ID 命名） | yt-dlp 产物 | Storage |
| 日志 | `logs/app-YYYYMMDD.log` | 统一 `Log` | Core |

规则：**能进 SQLite 的结构化数据都进 SQLite**；JSON 文件只保留「小而全局、可整文件覆盖」的状态；二进制资产一律落盘并在库中留路径与哈希。

---

## 7. 验收五问（对应提示词「六、验收」）

### Q1 新增一个视频平台需要改哪些模块？

现状（改动 5 处，全在一文件里，无接口约束）：
1. `VideoLinks.TryParse`（`VideoArch.cs:1061` 起）加 URL 规则；
2. `VideoMeta.Fetch` 加元数据分支与 `Method` 标记；
3. `VideoMeta` 可用性探测分支（`GetUrlNoRedirect` / 各平台 API）；
4. `VideoStore` 的 platform 白名单（若有校验）；
5. selftest 加「parse 用例」与 `ProviderRegistry` 声明。

目标（Provider 插件化后改 4 处，其中 1 处是声明）：
1. `src/Providers/Video/<Platform>Provider.cs`：实现 `IVideoProvider`（`Match(url)` / `FetchMeta` / `ProbeAvailability` / `Capabilities`）；
2. `ProviderRegistry` 注册一条描述符（Day 2 已建，当前仅声明能力）；
3. 如需媒体下载，补 `YtDlp` 的适配规则；
4. selftest 用例 + `docs/EXISTING_API.md` 的平台清单。
**无需改**：UI（`/api/video/providers` 自动带出）、路由表、数据库（`platform` 是字符串列）。

### Q2 新增一种档案资料类型需要改哪些模块？

1. **Core**：在资源类型枚举/常量中登记（目标统一 `ResourceKind`：site / video / image / audio / forum / snapshot）；
2. **Database**：新表或 `Resources` 统一表 + `Evidence` 外键；迁移脚本；
3. **Providers**：该类型的抓取与解析；
4. **领域服务**：该类型的业务规则（状态判定、可用性语义）；
5. **API**：`/api/<module>/…` 新路由 + 写路由登记进 `WriteOnlyPaths`（`IASearch.cs:2954`）；
6. **UI**：新增面板与调用；
7. selftest + 文档。
**不需要**：动其他资料类型的代码（当前做不到「不动」，因为模型分散在各模块；目标靠第 3 天的统一模型收敛）。

### Q3 AI 如何调用不同的 Provider？

- **现状**：`AiClient`（`IASearch.cs:2394`）只负责模型往返（OpenAI 兼容，流式走 `SseWriter`）。AI 输出的动作被限定为**结构化计划**（`AiPlan` / `WaybackAiPlan`），由 `AiUrl`（:2374）做 URL 白名单校验后才真正请求网络；AI 不直接持网、不直接写库。
- **目标**：`AiClient` 只产出「意图对象」；新增 `ITool`/`ProviderRouter`，由服务层把意图映射到具体 Provider 的 `Search/Meta` 能力，并统一做配额、超时、证据落库。**AI 永远只面对统一接口，不面对 N 个平台的私有细节。**

### Q4 不同类型的资料如何关联？

- **现状**：只有「视频 ↔ 证据」一对多（`Evidence` 表带视频 ID + 来源类型），以及失传媒体维基的 `CrossCheck` 把外部链接对到本地视频库。
- **目标**：引入统一引用 `ResourceRef { kind, id }` 与关系表 `Relations(srcKind, srcId, dstKind, dstId, relation, confidence, note)`，支撑「一页网页 → 一段视频 → 一个音频样本」的链路；时间线由关系表上的 `observedAt` 排序生成。
- **不做**：现在不做图数据库；SQLite 自关联表足够（节点量级万级）。

### Q5 Windows 和 Linux 如何共享核心代码？

- 核心模块（Core / Archive / Video / AI / Providers / Research）**不出现** `Microsoft.Win32`、注册表、`Application.StartupPath`、`cmd.exe`、`explorer.exe`。
- 平台差异收在 Platform 层：数据目录定位、浏览器打开、进程启动、密钥保护（`KeyStore` 已有 DPAPI → AES 回退，`IASearch.cs:243-330`）、SQLite 驱动（Windows `winsqlite3.dll`，Linux 需 `libsqlite3.so` 的 P/Invoke 适配或改托管驱动）。
- 已知 Windows-only 且属 Platform 的清单：`Setup.cs` 安装器、`Process.Start` 打开浏览器、`YtDlp.Resolve` 的 `.exe` 命名、`SqliteDb` 的 `winsqlite3.dll`。
- 结论：**源码级共享可达，运行级目前只 Windows 可发版**；Linux 交付形态仍是 `linux/` 的 Go 实验版，与本架构不同源，是否继续维护待用户拍板（进度板 §6）。

---

## 8. 架构图（运行时）

```
  浏览器（本机）
      │  http://localhost:8787
      ▼
 ┌────────────────────────  ShiDang.exe（单进程） ───────────────────────┐
 │ HttpListener（127.0.0.1）                                             │
 │   ├─ 静态  GET /            → 内嵌 ui.html                            │
 │   ├─ 鉴权闸门  AllowApi()    Origin 白名单 + X-ShiDang + WriteOnlyPaths│
 │   └─ 路由表    switch(path)  47 条 /api/* → handler                    │
 │                                                                        │
 │  Server（partial：IASearch.cs:2805 + VideoArch.cs:1664）                │
 │      ├─ 检索  IaClient ──► archive.org (advancedsearch / scrape / meta) │
 │      ├─ 存档  WaybackClient ──► web.archive.org (CDX / available / 快照)│
 │      ├─ 视频  VideoStore(SQLite) · VideoMeta ──► 各平台页面/API         │
 │      │         CctvCatalog ──► CCTV 检索接口   LostMediaWiki ──► 维基   │
 │      │         YtDlp ──► yt-dlp.exe ──► 平台媒体流                     │
 │      ├─ AI    AiClient ──► OpenAI 兼容端点（SSE 流式）                   │
 │      └─ 更新   update/check · update/install ──► GitHub Releases + 清单  │
 │                                                                        │
 │  存储  shidang.db · *.json · keystore.bin · media/ · logs/             │
 └────────────────────────────────────────────────────────────────────────┘
                               ▲
        本机文件（dist/、vendor/yt-dlp.exe、update/latest.json）
```

---

## 9. 已知架构债务（按偿还顺序）

| # | 债务 | 证据 | 处理 |
|---|---|---|---|
| 1 | `Server` 部分类承载全部 47 路由与 handler | `IASearch.cs:2805`、`VideoArch.cs:1664` | 第 6 天按模块拆 handler 类 |
| 2 | 两个巨石文件无目录 | `IASearch.cs` 4869 行、`VideoArch.cs` 2850 行 | 第 3–6 天随模型/存储/Provider 迁移逐步拆 |
| 3 | 视频模型与平台字段耦合（`platform` 为自由字符串） | `VideoRec`（:705） | 第 3 天统一模型 |
| 4 | 后台任务无持久队列 | `MediaJob` 内存字典、`AutoCheckWatchAsync` 轮询 | 第 20 天 |
| 5 | 平台识别无双端注册约束（改 URL 规则需改多处） | `VideoLinks.TryParse` 分支 | 第 5 天 Provider 接口 |
| 6 | 前端单文件 4108 行 | `src/ui.html` | 保持单文件，但按面板切函数区，禁止再加入跨面板全局状态 |
| 7 | 测试只覆盖纯函数（selftest 54 条，无 HTTP 集成测试） | `RunSelfTest`（:2692） | 第 7 / 14 / 30 天验收补 |

---

## 10. 变更记录

| 日期 | 版本 | 变化 |
|---|---|---|
| Day 1 | `f9b29b9` | 六份审计文档；三处安全修复（`c701d69`） |
| Day 2 | 本文 | 模块地图、分层规则、五问答案；代码落地：`src/Core/Log.cs`、`src/Core/ProviderRegistry.cs`、`build.ps1` 目录收集，selftest 51→54 |
