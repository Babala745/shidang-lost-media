# 模块设计（MODULE_DESIGN）

> Day 2 交付。与 `ARCHITECTURE.md` 配套：那边讲「怎么分层」，这边讲「每个模块的职责边界、可依赖谁、接口长什么样、现在在哪、下一步搬到哪」。
> 现状列的行号基于当前 HEAD（`build.ps1` 目录收集改造后）。标 **[规划]** 的接口是第 3–6 天要落地的契约，本日不新增这些类型。

---

## 0. 目标目录结构

```
src/
├─ Core/            Core 横切：Log.cs ✅ · ProviderRegistry.cs ✅ · Json · Text · HttpFactory · Ranker
├─ Server/          路由表 + 鉴权闸门 + JSON 收发（现为 Server partial 类）
├─ Archive/         IaClient · WaybackClient · Snapshot / Diff
├─ Video/           VideoRec · VideoStore · VideoLinks · VideoMeta · 平台适配
├─ Providers/       [规划] 各平台独立 provider（Video 几个平台先迁）
├─ Website/         /api/sites /api/wayback /api/download /api/snapshot
├─ AI/              AiClient · AiPlan · AiUrl · SseWriter · Translate
├─ Research/        cases / profile / evidence 汇总
├─ Storage/         数据目录解析 · media 路径 · 原子写文件
├─ Database/        SqliteDb（P/Invoke） · 迁移
├─ Tasks/           [规划] 持久任务队列
├─ Platform/        安装器 · 浏览器打开 · 进程 · 密钥保护
└─ ui.html          单文件前端（内嵌资源，不进构建链）
```

图例：✅ = Day 2 已存在；其余为「内容已在、目录未建」。

---

## 1. 模块契约（每个模块必须回答五件事）

| 模块 | 职责（做什么） | 不做什么（越界即 bug） | 可依赖 | 对外暴露 | 当前文件 |
|---|---|---|---|---|---|
| **Core** | 序列化、文本处理、日志、HTTP 客户端工厂、排序打分、Provider 声明 | 不认识「视频」「网页」等业务概念 | BCL | `Json`、`Text`、`Log`、`HttpFactory`、`Ranker`、`ProviderRegistry` | `IASearch.cs:30-500`、`src/Core/*` |
| **Archive** | IA 检索、条目元数据、Wayback CDX/可用性/快照 | 不写 UI、不做视频库读写 | Core、HttpFactory | `IaClient`、`WaybackClient` | `IASearch.cs:1109-2300` |
| **Video** | 视频链接解析、元数据抓取、可用性判定、证据与资产记录 | 不直接渲染页面、不感知 HTTP 上下文 | Core、Database、Archive | `VideoLinks`、`VideoMeta`、`VideoStore` | `VideoArch.cs:572-1850` |
| **Providers** | 把某个外部平台的「URL 规则 / 抓取 / 能力」封装为一个类 | 不写库、不拼响应 | Core、HttpFactory | `ProviderRegistry`（声明层，已建）→ [规划] `IVideoProvider` | `VideoArch.cs:24-1240`、`src/Core/ProviderRegistry.cs` |
| **AI** | 模型调用、提示词、流式输出、URL 白名单校验 | 不直接访问未授权 URL、不写库 | Core、HttpFactory | `AiClient`、`AiUrl`、`SseWriter` | `IASearch.cs:986、2268-2800` |
| **Website** | 站点级检索与快照下载编排 | 不重写 Wayback 协议细节（用 Archive） | Archive、Core | `/api/sites` 等 handler | `IASearch.cs` Server 区 |
| **Research** | 案例、画像、证据聚合、跨平台关联 | 不抓网络 | Core、Database | `Profile`、`cases`、Evidence | `IASearch.cs:504`、`VideoArch.cs` Evidence |
| **Storage** | 数据目录定位、文件原子写、媒体路径 | 不做业务判断 | Core | 数据目录对象 | `Program`（:4733）内联 |
| **Database** | SQLite 连接与语句执行、表结构 | 不认识业务字段语义 | BCL（P/Invoke `winsqlite3.dll`） | `SqliteDb`、`VideoStore` 的四张表 | `VideoArch.cs:572-1060` |
| **Tasks** | 长任务排队、状态、取消、重试 | 不实现业务逻辑，只调模块 | Core、其他领域模块 | [规划] `ITaskQueue` | `MediaJob`（:1840）、轮询 |
| **Platform** | 安装、卸载、启动浏览器、密钥保护 | 不含业务规则 | BCL | `Setup`、`KeyStore` 回退 | `Setup.cs`、`IASearch.cs:243` |
| **Server** | 路由、鉴权、参数解析、JSON 响应 | 不写复杂业务（现状违规最多，属债务 #1） | 所有模块 | `Server`（partial） | `IASearch.cs:2805`、`VideoArch.cs:1664` |
| **UI** | 展示与交互，零构建 | 不持业务真相（状态以 `/api/*` 为准） | 仅 HTTP | `src/ui.html` | `src/ui.html` |

---

## 2. [规划] 接口契约（第 3–6 天落地）

### 2.1 Provider（第 5 天）

```csharp
// src/Providers/IVideoProvider.cs —— 一个平台 = 一个类，注册进 ProviderRegistry
internal interface IVideoProvider
{
    string Id { get; }                      // 与 VideoLinks.platform / ProviderRegistry.Id 同一取值
    bool Match(string rawUrl, out string videoId, out string canonicalUrl);
    VideoMetaResult FetchMeta(string videoId, string canonicalUrl);   // 现 VideoMeta.Fetch 的分支体
    AvailabilityResult Probe(string videoId, string canonicalUrl);    // 现 VideoMeta 可用性分支体
    ProviderCapabilities Capabilities { get; }
}
```

约束：
- `Probe` 必须区分四态：`Available` / `Deleted` / `Unknown` / `Blocked`；**3xx 与 403、超时、网络错误一律 `Unknown`**（Day 1 AUD-002 确定的语义，任何新 Provider 都要守）。
- 交给外部进程（yt-dlp）的地址必须先过 `VideoLinks.TrySanitizeMediaUrl`（Day 1 AUD-001）。
- 注册表顺序即端点顺序；新增 Provider 不得改变既有顺序。

### 2.2 任务队列（第 20 天）

```csharp
internal interface ITaskQueue
{
    string Enqueue(string kind, Dictionary<string, object> payload, string dedupeKey = null);
    Dictionary<string, object> Status(string taskId);   // queued / running / done / failed + progress
    bool Cancel(string taskId);
}
```

约束：任务状态落 `shidang.db` 的 `Tasks` 表，进程重启可恢复；同一 `dedupeKey` 不得并发两份；HTTP 只返任务号，不阻塞等完成。

### 2.3 统一资源引用（第 3 天）

```csharp
internal struct ResourceRef { public string Kind; public string Id; }   // site / video / image / audio / forum / snapshot
```

约束：跨模块传递对象时用 `ResourceRef`，禁止再传裸字符串 + 隐含约定。

---

## 3. 各模块现状与迁移清单

| 模块 | 现状文件与行数 | 本日已做 | 下一步（哪一天） |
|---|---|---|---|
| Core | `IASearch.cs` 内 `Json`(30) `Text`(827) `HttpFactory`(158) `Ranker`(2268)；`src/Core/Log.cs`、`src/Core/ProviderRegistry.cs` | `Log` 迁出；Provider 声明提为注册表 | D3 模型类型；D5 Provider 接口；后续 `Json`/`Text`/`HttpFactory` 各自成文件 |
| Server | 两个 partial（`IASearch.cs:2805` + `VideoArch.cs:1664`） | 无 | D6 按模块拆 handler 类；`WriteOnlyPaths` 保持集中 |
| Archive | `IaClient`(1109) `WaybackClient`(1951) | 无 | D8 升级 IA 视频检索；D10 多平台搜索 |
| Video | `VideoArch.cs` 前半（572–1660） | 无 | D3 统一模型；D4 表结构；D6 API 完善 |
| Providers | 平台分支散在 `VideoLinks`/`VideoMeta`；`CctvCatalog`(24)；`LostMediaWiki`(109) | 建注册表 | D5 收成 `IVideoProvider` |
| AI | `AiClient`(2394) `AiUrl`(2374) `SseWriter`(2773) | 无 | D22 关键词扩展；D27 研究助手 |
| Research | `Profile`(504)、`cases.json`、`Evidence` 表 | 无 | D23–D26 关联/图谱/时间线 |
| Storage | `Program` 内数据目录逻辑；`media/`(1840 起) | 无 | D4 抽 `Storage` 路径服务 |
| Database | `SqliteDb`(572)、`VideoStore`(804) | 无 | D4 升级存储；D20 加任务表 |
| Tasks | `MediaJob` 字典、轮询 | 无 | D20 持久队列 |
| Platform | `Setup.cs`、浏览器打开、`KeyStore` 回退 | 无 | D29 跨平台审计后决定 |

---

## 4. 模块之间的三条禁令

1. **禁止跨层直连**：`UI` 不直连数据库/文件（只能走 `/api/*`）；`Providers` 不写库；`Core` 不认识业务类型。
2. **禁止共享可变全局**：模块级 `static` 集合只能「锁内拷贝或整体引用替换」（AUD-003 的教训，`LostMediaWiki` 索引）。
3. **禁止静默吞错**：任何跨模块调用失败必须返回结构化结果（`ok=false` + `code`/`message`）或写 `Log.Warn/Error`，不得 `catch {}` 后假装成功。已知例外：`Log.Write` 自身、`KeyStore` 回退路径（有日志）。

---

## 5. 本日实际改动（与 ARCHITECTURE §10 对应）

| 改动 | 文件 | 作用 | 验证 |
|---|---|---|---|
| 构建按目录收集源码 | `build.ps1` | 模块拆分无需再改构建脚本；排除 `Setup.cs`、`*.bak*`、`linux/` | 构建输出 `sources (4): Log.cs, ProviderRegistry.cs, IASearch.cs, VideoArch.cs` |
| `Log` 迁出 | `src/Core/Log.cs`（新）、`src/IASearch.cs`（删旧定义） | 第一个 Core 模块文件；行为不变 | 构建通过、selftest 54/54 |
| Provider 注册表 | `src/Core/ProviderRegistry.cs`（新）、`src/VideoArch.cs:1692` | 端点从写死匿名对象改为读注册表；JSON 形状不变 | `GET /api/video/providers` 排序后与改前基线逐字节一致 |
| 回归断言 +3 | `src/VideoArch.cs` `RunSelfTest` | 注册表查找、JSON 形状（3 项 ×8 能力）、能力值保真 | `SELFTEST OK (54 checks)` |
