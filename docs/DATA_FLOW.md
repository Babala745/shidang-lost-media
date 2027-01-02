# 数据流（DATA_FLOW）

> Day 2 交付。用「一个请求从进来到落盘」的方式描述现有 9 条主要数据流，标出共享状态与失败分支，最后给出目标形态（引入任务队列与统一资源引用之后）。
> 所有路径均可在源码定位；箭头 `→` 表示调用/写入。

---

## 0. 存储地图（先看这个，后面流程都会回到这里）

| 载体 | 位置 | 写入方 | 读取方 |
|---|---|---|---|
| `shidang.db` · `Videos` | 数据目录 | `VideoStore.Upsert`（导入、复查、导入知名） | 列表、详情、导出、交叉核对 |
| `shidang.db` · `VideoAvailability` | 同上 | 每次探测后追加 | 详情、状态筛选 |
| `shidang.db` · `Evidence` | 同上 | 导入、探测、维基交叉核对、AI | 详情、导出、研究 |
| `shidang.db` · `Assets` | 同上 | 媒体下载完成 | 详情、导出 |
| `media/` | 数据目录 | yt-dlp（`VideoArch.cs:1867`） | 详情里的文件链接 |
| `config.json` | 数据目录 | `/api/config`（`ConfigStore`，`IASearch.cs:398`） | 每次请求读配置 |
| `profile.json` | 数据目录 | `/api/click`、`/api/favorite`、检索历史（`Profile`，:504） | `/api/library`、推荐 |
| `cases.json` | 数据目录 | `/api/cases` | `/api/cases`、AI 提示词 |
| `watch.json` | 数据目录 | `/api/watch/save` | `/api/watch`、`AutoCheckWatchAsync` |
| `keystore.bin` | 数据目录 | `KeyStore.Protect`（:258） | 取 AI Key 时 `Unprotect` |
| `logs/app-YYYYMMDD.log` | 数据目录/logs | `Log`（`src/Core/Log.cs`） | 排障、测试证据 |

**进程内共享状态**：`Server._config`、`_profile`、`_video`（`VideoStore` 懒加载）、`_wb`（`WaybackClient`）、`_ai`（`AiClient`）、`LostMediaWiki` 的 `Titles`/`Entries` 索引快照、`MediaJob` 字典（下载任务）。

---

## 1. 检索主链路（Archive）

```
浏览器 GET /api/search?q=…
  → AllowApi：GET 白名单命中 /api/search → Sec-Fetch-Site 非 cross-site
  → HandleSearch
      → 读 config（频道、页大小、代理）
      → IaClient.SearchAsync
          ├─ 通道 A：advancedsearch.php（结构化，分面/过滤）
          └─ 通道 B：scrape（标题/描述全文，中文召回兜底）
      → Ranker 重排（中文相关度、时间、频道权重）
      → SearchResponse { hits, facets, total, notice }
  → SendJson → 浏览器渲染卡片与分面
```

失败分支：单通道超时 → 记 `notice` 降级为另一通道；全失败 → 502/504 或 `{ok:false}`。**不抛异常到 HTTP 层**（`HandleAsync` 外层有 catch → 500）。

---

## 2. 条目 / 相关 / 扩展

```
GET /api/item?id=…      → IaClient 元数据 → 拼文件清单、可用快照
GET /api/related?id=…   → 同主题/同作者近似 → Ranker 排序
GET /api/expand?q=…     → Text 查询扩展（同义词/繁简/别名）
```

均只读，无落盘。

---

## 3. 视频导入（Video，核心写链路）

```
POST /api/video/import  { url }
  → AllowApi：白名单（是）→ Origin 同源 → X-ShiDang: 1
  → HandleVideoImport → ImportOneUrl
      → VideoLinks.TryParse(url)              ① 平台识别 + 规范 URL
          失败 → { ok:false, reason:"unparsable" }（web 平台兜底成功则继续）
      → VideoStore.FindByPlatform(platform, videoId)   ② 去重
          已存在 → 复用 VideoRec，仅追加本次证据
      → VideoStore.Upsert(VideoRec)           ③ 写 Videos
      → VideoMeta.Fetch(platform, videoId, canonicalUrl)  ④ 元数据
          ├─ 平台专用接口/页面解析（bilibili/优酷/央视/IA/web…）
          ├─ 失败 → 保留标题=URL，记 note，不阻断
          └─ 返回 VideoMetaResult（标题、作者、发布时间、时长、缩略图、method）
      → 可用性探测（HandleVideoImport 内联或 /api/video/check）
          ├─ GetUrlNoRedirect（不跟随 3xx，AUD-002）
          ├─ 200/正常页 → Available；404/明确失效 → Deleted
          ├─ 403/超时/网络错误/3xx → Unknown（不写 Deleted）
          └─ 写 VideoAvailability + Evidence
      → SendJson { ok, video, availability }
```

关键不变量：
- **状态只由证据推出来**，不由「抓取失败」推出；`Unknown` 是合法终态。
- 证据写入必须先于状态更新（顺序不可反）。
- 并发：同一平台+ID 的并发导入由 `VideoStore` 的锁串行化（SQLite 单连接 + C# 锁）。

---

## 4. 可用性复查（单条）

```
POST /api/video/check  { id: "<单条视频ID>" }
  → store.Load(id) 读 VideoRec（无此 id → 404）
  → VideoMeta.Fetch → GetUrlNoRedirect 探测（AllowAutoRedirect=false，3xx 记 Unknown）
  → 追加 Evidence（evidenceType="status_check"）+ 必要时 biliplus / Wayback 证据
  → 追加 VideoAvailability（status / checkMethod / errorCode / evidenceId）
  → 返回 { ok, video, availability }
```

现状：**单条、`await Task.Run` 执行**，没有 `ids` 批量参数，也没有 `status_change` 证据类型（状态变化通过相邻两条 `VideoAvailability` 对比得出）。批量复查靠前端逐条调用；目标异步任务队列见 §10。

---

## 5. 媒体下载（YtDlp）

```
POST /api/video/media/download { id }
  → TrySanitizeMediaUrl(canonicalUrl)  （AUD-001：必须通过，否则直接拒绝）
  → MediaJob 字典登记（videoId → 状态/进度/错误）
  → 起 yt-dlp 子进程：--no-playlist -f <fmt> --socket-timeout 30 -o media/<id>.%(ext)s <url>
  → 结束：扫描 media/<id>.* → 写 Assets（路径、大小、哈希）→ 更新 VideoRec.assetCount
GET /api/video/media/status?id=… → 读 MediaJob 字典（不落库）
```

限制（已知）：任务状态在内存，**进程重启即丢**；写 `Assets` 前不校验文件是否完整（仅存在性）。

---

## 6. 失传媒体维基检索

```
GET /api/lostmedia/search?q=…
  → LostMediaWiki.Search
      ├─ 索引：EnsureIndex（后台单飞；网络抓取在锁外；完成后整体替换 volatile 快照）
      │    来源：站内资讯页中文标题 + sitemap.xml 全站 slug
      ├─ 全文：站内搜索接口（按状态/年代过滤）
      ├─ 缓存：CacheKey(url) → 本地缓存（带 ETag / Last-Modified 条件请求）
      └─ 合并去重 → 分页
GET /api/lostmedia/crosscheck → 取条目外链 → 按平台分组 → VideoStore 查本地库 → inLibrary
```

不变量：**索引失败保留旧快照**，不允许「抓不到就清空」（Day 1 AUD-003 修复的正是锁与快照发布）。

---

## 7. Wayback 与快照

```
GET/POST /api/wayback?url=…
  → WaybackClient（CDX 查询 / available 接口）
  → 快照列表（时间戳、状态码、大小、digest）

GET /api/wayback/diff?a=…&b=… → 两快照文本差异（DiffResult）
GET /api/wayback/plan          → AI 给调查计划（AiPlan）
POST /api/wayback/analyze      → AI 分析快照内容（WaybackAiPlan）
GET /api/sites?domain=…        → 域名维度存档概览
POST /api/download             → 下载目标资源
GET /api/snapshot?ts=…&url=…   → 回传原始快照字节（非 JSON）
```

边界：**Wayback 数据只读**，本工具不向 archive.org 提交存档；「立即存档」是前端跳转外部站点（见 `FEATURE_STATUS.md`）。

---

## 8. AI 链路

```
POST /api/ai {messages, mode}
  → 读 AiConfig（KeyStore.Unprotect 取 Key，不落明文）
  → AiClient：OpenAI 兼容 chat/completions
       ├─ 非流式：返回 { content, plan? }
       └─ 流式（GET /api/ai）：SseWriter 逐块写回
  → 若产出计划（AiPlan / WaybackAiPlan）：
      AiUrl 校验（协议、主机白名单、无 userinfo）
      → 只有通过校验的 URL 才进入后续抓取
```

不变量：**AI 不直接持网**；模型输出是「意图」，由服务层校验后执行。无 Key 时明确报错，不返回伪造结果。

---

## 9. 更新链路

```
GET  /api/update/check    → 取 update/latest.json（远端 raw）→ 比版本 → 返回是否有新版 + 清单
POST /api/update/install  → 下载安装包 → 校验 sha256（对清单）→ 启动安装器 → 退出
```

已知流程缺陷（REL-001/002/003/004）属发版脚本，不在本链路内，见 `SECURITY_AUDIT.md` §4。

---

## 10. 目标数据流（第 3–6 天及以后）

```
浏览器 ──POST /api/tasks/<kind>──► Tasks 队列（shidang.db.Tasks 持久化）
                                        │
                       ┌────────────────┴─────────────────┐
                       │  worker（进程内单/多线程）          │
                       │  读任务 → 调领域服务 → 写 Resource   │
                       │  更新任务进度 → 写 Evidence          │
                       └────────────────┬─────────────────┘
浏览器 ──GET /api/tasks/{id}──► 进度（queued/running/done/failed + progress）
```

变化点：
1. **批量状态检查、批量导入、媒体下载** 改为入队，HTTP 立即返回 `taskId`；进度可查询、可取消、重启可恢复。
2. **统一资源模型** `ResourceRef{kind,id}` + `Relations` 表，把「视频↔维基条目」「网页↔视频」的外链关系统一落表（现状只有视频 Evidence 一处）。
3. **Provider 统一接口** 后，元数据抓取与探测从「`VideoMeta` 内分支」变为「注册表分派 + Provider 实现」，数据流形状不变（下钻一层调用）。
4. **AI** 由「直接返回计划」升级为「计划 → 经校验后入队执行 → 结果回流为证据」。

迁移原则：目标流**替换实现，不改响应契约**（`/api/video/import` 在过渡期仍同步返回结果，仅额外带 `taskId`）。
