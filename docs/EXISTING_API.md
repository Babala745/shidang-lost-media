# ShiDang 现有 HTTP API 清点（Day 1 · EXISTING_API）

- 基线：`09d56d1`；行号以安全修复提交 `c701d69` 为准。作者：主 AI。核对方式：逐条读 `HandleAsync` 路由 `switch` + 各处理器签名 + 前端 `ui.html` 调用点；47 条路由与 `审计AI` 报告（47）一致，与 `docs/api.md`（30）**不一致**（见 §6）。
- **总数：47 条 `/api/*` 路由**（`IASearch.cs:3084-3130`），全部有真实处理函数；另有 3 个非 `/api` 行为（`GET /`、`GET /index.html`、`GET /favicon.ico`、`OPTIONS *` → 204）。

---

## 1. 安全闸门（`AllowApi`，`IASearch.cs:2989-3056`）

| 方法 | 行为 |
|---|---|
| `OPTIONS *` | 一律 204，无 CORS 头（`3061-3066`） |
| `GET/HEAD <path>` | ① 若 `path ∈ WriteOnlyPaths` → 405 `{"error":"method_not_allowed"}`；② 若 `path ∈` 数据白名单 → 检查 `Sec-Fetch-Site: cross-site` → 403 `cross_site`；若带 `Origin` 则必须是 `localhost / 127.0.0.1 / [::1]` 且端口 = 当前端口，否则 403 `bad_origin`；③ 其余放行 |
| `POST <path>` | 一律要求 `X-ShiDang: 1`（缺失 → 403 `missing_client_header`），且 `Origin`（若带）同上校验；否则 403 |
| 其他方法（PUT/DELETE/PATCH…） | 405 `method_not_allowed` |

**三张清单的完整枚举（今日修复后未变，AUD-006 待修）**

- `WriteOnlyPaths`（**15**，`IASearch.cs:2981-2987`）：
  `/api/clear`、`/api/shutdown`、`/api/open-data`、`/api/update/install`、`/api/favorite`、`/api/click`、`/api/test-ai`、`/api/models`、`/api/watch/save`、`/api/video/import`、`/api/video/check`、`/api/video/import_many`、`/api/video/evidence/add`、`/api/video/import_notable`、`/api/video/media/download`
- GET 数据白名单（**30**，`IASearch.cs:2999-3010`）：
  `/api/ai`、`/api/search`、`/api/item`、`/api/related`、`/api/sites`、`/api/wayback`、`/api/wayback/diff`、`/api/update/check`、`/api/wayback/plan`、`/api/snapshot`、`/api/config`、`/api/watch`、`/api/cases`、`/api/library`、`/api/expand`、`/api/meta`、
  `/api/video/providers`、`/api/video/list`、`/api/video/detail`、`/api/video/search`、`/api/video/export`、`/api/video/archive`、`/api/video/notable`、`/api/video/media/status`、`/api/video/cctv/columns`、
  `/api/lostmedia/search`、`/api/lostmedia/entry`、`/api/lostmedia/tags`、`/api/lostmedia/crosscheck`、`/api/lostmedia/watch`
- 游离项（AUD-006）：`/api/download`（GET/POST 均不在两表，GET 不走 Origin 检查）、`/api/wayback/analyze`（POST-only，不在 WriteOnly，GET 也不在白名单 → 任何 GET 直穿到 handler）。

> 说明：闸门只做「路径级」方法约束，**不校验 handler 与方法的匹配**；如 `POST /api/search` 带 `X-ShiDang` 会被路由到 `HandleSearch` 并按 query string 处理。无实证危害（返回值相同），记录为一致性观察项。

---

## 2. 路由总表（47 条）

图例：**G** = 在 GET 白名单（GET 查询需过 Sec-Fetch-Site/Origin）；**W** = 在 WriteOnlyPaths（GET 恒 405，只能 POST）；**P** = POST 需 `X-ShiDang:1`；**—** = 该用法的 GET 不在白名单（AUD-006 游离项）。「用法」列为实际有意义的调用方法。

### 2.1 元信息与档案检索（8）

| # | 用法 | 路径 | 路由行 | 处理函数（行） | 闸门 | 关键参数 / 返回 |
|---|---|---|---|---|---|---|
| 1 | GET | `/api/meta` | 3084 | `HandleMeta` `IASearch.cs:3137` | G | → `{version, aiReady, pageSize, defaultChannel, query}` |
| 2 | GET | `/api/search` | 3105 | `HandleSearch` `:3416` | G | `q, channel(smart/fts/catalogue), sort, page, pageSize(10..50), multi, expand, free, yearFrom/To, mediatype, language, collection, title, creator, subject, exclude` → `SearchResponse{total,page,items[],extraItems[],facets[],channel,variants[],notice,elapsedMs}`；失败 502/504 |
| 3 | GET | `/api/item` | 3106 | `HandleItem` `:3179` | G | `id`（≤220，不含 `/`，否则 400 `bad_id`）→ 元数据 + `files[]` + `available/restricted/dark` |
| 4 | GET | `/api/related` | 3107 | `HandleRelated` `:3243` | G | `id` → 同作者/同合集各 9 条 |
| 5 | GET | `/api/expand` | 3108 | `HandleExpand` `:3282` | G | `q` → `{q, variants[]}`（简繁/写法） |
| 6 | GET | `/api/ai` | 3116 | `HandleAi` `:3819` | G | SSE：`stage / plan / results / token / done / error`；参数同 `/api/search` |
| 7 | GET | `/api/sites` | 3120 | `HandleSites` `:4126` | G | `q, sort(recommend/count/dead/old), scope(all/personal/dead/old)` → 站点列表；空查询 400；全失败 502 |
| 8 | POST | `/api/watch/save` | 3118 | `HandleWatchSave` `:4371` | W | `{url, remove:"1"?}` → 立即检查并返回 `{sites[]}` |

### 2.2 网页回溯（Wayback）

| # | 用法 | 路径 | 路由行 | 处理函数 | 闸门 | 关键参数 / 返回 |
|---|---|---|---|---|---|---|
| 9 | GET | `/api/wayback` | 3119 | `HandleWayback` `:4254` | G | `url, from, to, status, mime, collapse, dedupe, ext, resume, reverse, match, kw, xkw, per, noassets, limit(1..1000)` → `{resumeKey, nearest, snapshots[], degraded, note, total, elapsedMs}` |
| 10 | POST | `/api/wayback/diff` | 3123 | `HandleWaybackDiff` `:4585` | G | `{aTs,aOrig,bTs,bOrig}` → 行级 diff |
| 11 | GET | `/api/wayback/plan` | 3124 | `HandleWaybackPlan` `:4512` | G | `q` → AI 解析出的 Wayback 参数（白名单校验）；需 AI 配置 |
| 12 | POST | `/api/wayback/analyze` | 3125 | `HandleWaybackAnalyze` `:4555` | **—** | `{summary}` → AI 2–4 句概括；AUD-006：不在两表 |
| 13 | GET | `/api/snapshot` | 3122 | `HandleSnapshotDownload` `:4057` | G | `url`（仅 `web.archive.org/web/…`）→ 流式 attachment 转发；非 2xx 502 |
| 14 | POST | `/api/download` | 3121 | `HandleDownload` `:4036` | **—** | `{url}` → 下载到 `Downloads\ShiDang`，Content-Length 校验；AUD-006：GET 不在白名单 |
| 15 | GET | `/api/watch` | 3117 | `HandleWatchList` `:4355` | G | → `{sites[{url,latest,hasNew}]}` |

### 2.3 AI / 配置 / 画像 / 线索板

| # | 用法 | 路径 | 路由行 | 处理函数 | 闸门 | 关键参数 / 返回 |
|---|---|---|---|---|---|---|
| 16 | GET / POST | `/api/config` | 3113 | `HandleConfig` `:3648` | G / P | GET → 脱敏配置（含 `hasKey,keyBroken`，不回传 Key）；POST → 更新配置并返回同结构 |
| 17 | POST | `/api/test-ai` | 3114 | `HandleTestAi` `:3720` | W | `{aiBase, aiKey}` → `{ok, message, model}` |
| 18 | POST | `/api/models` | 3115 | `HandleModels` `:3762` | W | `{aiBase, aiModel, aiKey, aiReasoning}` → `{ok, models[]}` |
| 19 | GET / POST | `/api/cases` | 3109 | `HandleCases` `:3325` | G / P | GET → `{cases[]}`；POST `{op: create/rename/delete/add/update/remove, …}` → 全量 `{cases[]}` |
| 20 | POST | `/api/click` | 3110 | `HandleClick` `:3602` | W | `{id,title,query,pos,channel}` → 写画像 |
| 21 | POST | `/api/favorite` | 3111 | `HandleFavorite` `:3618` | W | `{id,title}` → `{favorite:bool}`（切换） |
| 22 | GET | `/api/library` | 3112 | `HandleLibrary` `:3632` | G | `what=favorites\|history` → `{items[]}` |

### 2.4 视频考古（15）

| # | 用法 | 路径 | 路由行 | 处理函数（`VideoArch.cs`） | 闸门 | 关键参数 / 返回 |
|---|---|---|---|---|---|---|
| 23 | GET | `/api/video/providers` | 3085 | `HandleVideoProviders` `:1692` | G | 3 个 provider + capabilities（`internetarchive` / `cctv` / `linkimport`） |
| 24 | GET | `/api/video/search` | 3086 | `HandleVideoSearch` `:2157` | G | `q, platform(all/ia/cctv), page, pageSize(1..50)`；IA 失败与 CCTV 失败**互不遮蔽**（notice 单值，先到先得） |
| 25 | GET | `/api/video/list` | 3087 | `HandleVideoList` `:2279` | G | `q, platform?, status?, page, pageSize` → 分页视频列表 |
| 26 | GET | `/api/video/detail` | 3088 | `HandleVideoDetail` `:2323` | G | `id` → 视频 + 可用性历史 + 证据 + 资产 |
| 27 | POST | `/api/video/import` | 3089 | `HandleVideoImport` `:2481` | W | `{url}` → 解析→短链展开→抓元数据→入库→写 page_url/status_check/Wayback 证据 |
| 28 | POST | `/api/video/import_many` | 3090 | `HandleVideoImportMany` `:2495` | W | `{urls[]}`（分批进度）→ 逐条结果 |
| 29 | GET | `/api/video/export` | 3091 | `HandleVideoExport` `:2615` | G | `format=json\|csv\|md`、`id`? → 文件下载（CSV 带 BOM） |
| 30 | GET | `/api/video/check` | 3093 | `HandleVideoCheck` `:2566` | W | `id`?（单条）/ 无参（全部？见处理器）→ 重新探测状态并追加可用性+证据 |
| 31 | GET | `/api/video/notable` | 3092 | `HandleVideoNotable` `:1815` | G | 内置知名考古案例（12 例）静态列表 |
| 32 | POST | `/api/video/import_notable` | 3094 | `HandleVideoNotableImport` `:1824` | W | `{id}` → 逐链接导入该案例入口 |
| 33 | POST | `/api/video/evidence/add` | 3095 | `HandleVideoEvidenceAdd` `:1793` | W | `{videoId, type, sourceUrl, notes, reliability}` → 人工证据（自动算内容 hash） |
| 34 | POST | `/api/video/media/download` | 3096 | `HandleVideoMediaDownload` `:1867` | W | `{id}` → 单任务 yt-dlp 下载（已有任务时 409）；**AUD-001 已修：URL 先净化** |
| 35 | GET | `/api/video/media/status` | 3097 | `HandleVideoMediaStatus` `:1970` | G | → `{state: idle\|running\|done\|error, file, size, sha256, error}` |
| 36 | GET | `/api/video/archive` | 3104 | `HandleVideoArchive` `:1754` | G | `id` → 抓取该视频页面 HTML 作为附件下载并登记 `page_archive` 资产 |
| 37 | GET | `/api/video/cctv/columns` | 3098 | `HandleCctvColumns` `:1990` | G | `q, channel, category, letter, page` → 央视栏目大全（30min 缓存） |

### 2.5 失传媒体维基（5）

| # | 用法 | 路径 | 路由行 | 处理函数（`VideoArch.cs`） | 闸门 | 关键参数 / 返回 |
|---|---|---|---|---|---|---|
| 38 | GET | `/api/lostmedia/search` | 3099 | `HandleLostMediaSearch` `:2040` | G | `q, page, pageSize, tags, author, dateFrom, dateTo, sort` → `{items[], total, source: fulltext\|sitemap}`；降级不缓存 |
| 39 | GET | `/api/lostmedia/tags` | 3100 | `HandleLostMediaTags` `:2057` | G | → 标签云（状态/类型/地区/年代 四组） |
| 40 | GET | `/api/lostmedia/entry` | 3101 | `HandleLostMediaEntry` `:2064` | G | `slug`（白名单正则）→ 条目正文 + 视频链接分组 |
| 41 | GET | `/api/lostmedia/crosscheck` | 3102 | `HandleLostMediaCrossCheck` `:2080` | G | `links`（或 slug）→ 与本地视频库交叉比对（纯本地） |
| 42 | GET / POST | `/api/lostmedia/watch` | 3103 | `HandleLostMediaWatch` `:2116` | G / P | GET 列出关注清单；POST 添加/删除（`del:1`；DELETE 分支不可达，AUD-007） |

### 2.6 更新 / 应用控制（5）

| # | 用法 | 路径 | 路由行 | 处理函数（`IASearch.cs`） | 闸门 | 关键参数 / 返回 |
|---|---|---|---|---|---|---|
| 43 | GET | `/api/update/check` | 3126 | `HandleUpdateCheck` `:4619` | G | → `{configured, ok, current, latest, hasUpdate, url, notes, sha256}`；清单只允许 https 或本地路径 |
| 44 | POST | `/api/update/install` | 3127 | `HandleUpdateInstall` `:4672` | W | `{url, sha256}`：https + 主机白名单（github.com/objects.githubusercontent.com/raw.githubusercontent.com/gitee.com/archive.org/download.archive.org + 清单 host）+ sha256 必填且校验 → 落临时文件 → 启动 `ShiDangSetup.exe --silent` → 本进程退出 |
| 45 | POST | `/api/open-data` | 3128 | `HandleOpenData` `:4734` | W | → `explorer.exe <dataDir>`，返回 `{ok:true}` |
| 46 | POST | `/api/clear` | 3129 | `HandleClear` `:4740` | W | `{what}` → 清画像（保留收藏） |
| 47 | POST | `/api/shutdown` | 3130 | `HandleShutdown` `:4748` | W | → `{ok:true}`，约 400ms 后 `Environment.Exit(0)` |

---

## 3. 计数核对

| 域 | 条数 | 路由行区间 |
|---|---|---|
| 元信息/检索 | 8 | 3084, 3105-3108, 3116, 3120, 3118 |
| Wayback | 7 | 3117, 3119, 3121-3125 |
| AI/配置/画像/线索 | 7 | 3109-3115 |
| 视频考古 | 15 | 3085-3098, 3104 |
| 失传媒体维基 | 5 | 3099-3103 |
| 更新/应用控制 | 5 | 3126-3130 |
| **合计** | **47** | — |

- 与 `审计AI` 报告「路由 47」一致；与 `docs/api.md` 列表（30 条）差 **17 条**。
- 安全清单：WriteOnly **15**、GET 白名单 **30**、游离 2 个路径（`/api/download`、`/api/wayback/analyze`）。

---

## 4. 前端实际调用核对（`src/ui.html`，逐路径 grep 结果）

- **被前端调用：44 / 47**。其余 3 条前端未引用：
  - `/api/expand`：前端不发这个请求，改用 `GET /api/search?...&expand=1`，由服务端内部做变体扩展（`ui.html:1523,3245`）；接口本身可用（selftest 未覆盖，属独立查询接口）。
  - `/api/video/providers`：能力声明接口，前端未消费（测试AI 已实测返回 3 个 provider）。
  - `/api/lostmedia/crosscheck`：本地交叉比对，已实现（`VideoArch.cs:2080`），前端尚未接入口——**属「有接口没接 UI」，记入观察项，不计缺陷**。
- 前端调用但**不属于 `/api`**：`ui.html:3143` 的 `window.open("https://web.archive.org/save/"+u)`（立即存档，纯前端跳转）；静态下载走 `<a href="/api/snapshot?…">`。
- 前端 `api()` 封装对所有非 GET 请求自动附带 `X-ShiDang: 1`。

---

## 5. 上游依赖端点（接口实现依据）

| 用途 | 上游 URL / 主机 | 代码位置 |
|---|---|---|
| 全文/元数据双通道搜索 | `archive.org/services/search/beta/page_production/`、`archive.org/advancedsearch.php` | `IASearch.cs:1136-1600` |
| 条目元数据 | `archive.org/metadata/{id}` | `IASearch.cs:3187` |
| Wayback 可用性 | `archive.org/wayback/available` | `VideoArch.cs:1445-1475` |
| CDX | `web.archive.org/cdx/search/cdx` | `IASearch.cs:1978-2290` |
| 在线翻译 | `api.mymemory.translated.net/get` | `IASearch.cs:1561` |
| AI（用户配置） | `{base}/chat/completions`、`{base}/models` | `IASearch.cs:2421-2796` |
| 更新清单 / 安装包 | `raw.githubusercontent.com`、`github.com`（对象存储 CDN 亦在安装白名单） | `IASearch.cs:176,4619-4730` |
| 央视网节目搜索 | `search.cctv.com/ifsearch.php` | `VideoArch.cs:2234-2278` |
| 央视栏目大全 | `api.cntv.cn/lanmu/columnSearch` | `VideoArch.cs:24-108` |
| 失传媒体维基 | `lostmedia.wikidot.com`（页面/sitemap）、`wikit.unitreaty.org/wikidot/search` | `VideoArch.cs:109-560` |
| B 站元数据 / 缓存恢复 | `api.bilibili.com/x/web-interface/view`、`www.biliplus.com/api/view` | `VideoArch.cs:1548-1600` |
| YouTube / Vimeo 元数据 | `youtube.com/oembed`、`vimeo.com/api/oembed.json` | `VideoArch.cs:1480-1546` |

---

## 6. 与 `docs/api.md` 的偏差（AUD-004 证据）

`docs/api.md` 自述「来源基线 v1.1.14 + dev（dc822c3）」，**未跟踪、已过期**：

| 项 | docs/api.md | 源码（`c701d69`） |
|---|---|---|
| 端点总数 | 30 条（`api.md:35-63`） | **47** 条 |
| 缺的端点 | 无 `/api/video/archive`、`/api/video/notable`、`/api/video/evidence/add`、`/api/video/import_notable`、`/api/video/media/download`、`/api/video/media/status`、`/api/video/cctv/columns`、`/api/lostmedia/*`（5） | `IASearch.cs:3089-3104` |
| WriteOnlyPaths | 列 9 条（`api.md:25`） | **15** 条（`2981-2987`） |
| GET 白名单 | 列 16 条（`api.md:23`） | **30** 条（`2999-3010`） |
| 版本 | 1.1.14 | 1.1.15 |
| 命中旧行为的差异 | 写「`/api/update/install`：Linux 版仅校验…」等 Linux 语义 | Windows 版会真正拉起安装器并退出（`4718-4726`） |

**处置建议（Day 2 前）**：要么把 `api.md` 升到 v1.1.15 全量 47 条并入库，要么在文首加醒目「已过期，仅覆盖 v1.1.14 核心 30 条，最新见源码 `HandleAsync` 与 `docs/EXISTING_API.md`」。本日不擅自改（属文档决策，见进度板 §6）。
