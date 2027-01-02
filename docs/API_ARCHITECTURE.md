# API 架构（API_ARCHITECTURE）

> Day 2 交付。描述现有 47 条 `/api/*` 的路由归属、鉴权闸门、请求响应约定、兼容策略，以及模块化之后的命名空间规划。
> 事实基线：HEAD = Day 2 改动后的本地 main；路由表 `src/IASearch.cs:3055-3106`；闸门 `AllowApi` `src/IASearch.cs:2962`；写路径白名单 `WriteOnlyPaths` `src/IASearch.cs:2954`（15 条）。

---

## 1. 传输与形态

| 项 | 现状 |
|---|---|
| 协议 | HTTP/1.1，`HttpListener`，仅绑定 `http://localhost:<port>/` |
| 端口 | 默认 8787（`IASearch.cs:2843`） |
| 形态 | 全部 JSON + 2 个二进制/文本例外：`/api/snapshot`（文件下载）、`/api/video/export`（CSV / Markdown） |
| 编码 | UTF-8；`SendJson` 序列化（`JavaScriptSerializer`，`MaxJsonLength = int.MaxValue`） |
| 形态约定 | 成功 `{ "ok": true, ... }`（部分读接口不带 `ok`，直接给数据）；失败 `{ "ok": false, "message": "..." }` 或 `{ "error": "code" }` |
| 流式 | 仅 `/api/ai` 走 SSE（`SseWriter`，`IASearch.cs:2773`） |

**两套错误形状并存**（闸门层用 `{error}`，业务层用 `{ok:false,message}`）——这是历史遗留。**不在 Day 2 统一**（会破坏前端与既有断言）；兼容策略见 §5。

---

## 2. 鉴权与安全闸门（每条请求都过）

```
请求 ──► OPTIONS? ──是──► 204 返回（预检放行）
          │否
          ▼
    /api/* ? ──是──► AllowApi(ctx, path)
          │              ├─ GET/HEAD：在 WriteOnlyPaths(15) 内 → 405 method_not_allowed
          │              │              否则：若命中「GET 白名单」(30)，且请求带了 Sec-Fetch-Site / Origin
          │              │                    → 校验非 cross-site、Origin 同源同端口（否则 403）
          │              │              注意：GET 不要求 X-ShiDang；未命中白名单的 GET 也不被 AllowApi 拒绝
          │              └─ 非 GET：必须 POST（否则 405）；Origin 若存在须同源同端口（否则 403 bad_origin）；
          │                         必须带请求头 X-ShiDang: 1（否则 403 missing_client_header）
          ▼
    switch(path) 47 条 → handler
          │
          └─ default → 404 not_found
```

规则（以 `src/IASearch.cs:2954-3022` 实现为准）：
- 写路径白名单 `WriteOnlyPaths`（15 条）：`/api/clear`、`/api/shutdown`、`/api/open-data`、`/api/update/install`、`/api/favorite`、`/api/click`、`/api/test-ai`、`/api/models`、`/api/watch/save`、`/api/video/import`、`/api/video/check`、`/api/video/import_many`、`/api/video/evidence/add`、`/api/video/import_notable`、`/api/video/media/download`。
- **新增任何会改本地状态或触发外部动作的路由，必须同时改三处**：路由 `switch`、`WriteOnlyPaths`（若不允许 GET）、GET 白名单（若允许 GET）。漏一处就是 405 或 403。
- 已知特例：`/api/models` 在 `WriteOnlyPaths` 内（它触发模型列表拉取），GET 调用会被 405 拒绝。

---

## 3. 路由归属（按模块，共 47 条）

### 3.1 系统与运维（System）— 6

| 路由 | 方法 | 写白名单 | 处理函数 | 说明 |
|---|---|---|---|---|
| `/api/meta` | GET | 否（在白名单） | `HandleMeta` | 版本、页码、默认频道 |
| `/api/open-data` | POST | 是 | `HandleOpenData` | 打开本地数据目录 |
| `/api/clear` | POST | 是 | `HandleClear` | 清空本地数据（破坏性，需确认） |
| `/api/shutdown` | POST | 是 | `HandleShutdown` | 退出进程 |
| `/api/update/check` | GET | 否 | `HandleUpdateCheck` | 查更新清单 |
| `/api/update/install` | POST | 是 | `HandleUpdateInstall` | 下载并校验安装包 |

### 3.2 配置与 AI（AI）— 4

| 路由 | 方法 | 写白名单 | 说明 |
|---|---|---|---|
| `/api/config` | GET/POST | 否 | 读写配置（AI Key 只写不回显） |
| `/api/test-ai` | POST | 是 | 测连通性 |
| `/api/models` | POST | 是 | 列模型 |
| `/api/ai` | GET/POST | 否 | AI 检索增强；GET 走 SSE |

### 3.3 检索与条目（Archive）— 4

| 路由 | 方法 | 说明 |
|---|---|---|
| `/api/search` | GET/POST | 统一检索（IA 双通道 + 重排） |
| `/api/item` | GET | 条目元数据 |
| `/api/related` | GET | 相关条目推荐 |
| `/api/expand` | GET | 查询词扩展 |

### 3.4 网站与快照（Website / Archive）— 7

| 路由 | 方法 | 说明 |
|---|---|---|
| `/api/sites` | GET | 找站（域名维度的存档概览） |
| `/api/wayback` | GET/POST | Wayback 可用性 / 快照查询 |
| `/api/wayback/diff` | GET | 快照差异 |
| `/api/wayback/plan` | GET | AI 快照调查计划 |
| `/api/wayback/analyze` | POST | AI 分析快照 |
| `/api/download` | POST/GET | 触发下载 |
| `/api/snapshot` | GET | 取快照文件（非 JSON） |

### 3.5 用户数据与研究（Research）— 6

| 路由 | 方法 | 写白名单 | 说明 |
|---|---|---|---|
| `/api/cases` | GET/POST | 否 | 案例（`cases.json`） |
| `/api/click` | POST | 是 | 点击统计（`profile.json`） |
| `/api/favorite` | POST | 是 | 收藏 |
| `/api/library` | GET | 否 | 本地库 |
| `/api/watch` | GET | 否 | 监控列表 |
| `/api/watch/save` | POST | 是 | 保存监控项 |

### 3.6 视频考古（Video）— 15

| 路由 | 方法 | 写白名单 | 说明 |
|---|---|---|---|
| `/api/video/providers` | GET | 否 | Provider 声明（Day 2 起读 `ProviderRegistry`） |
| `/api/video/search` | GET | 否 | 视频搜索（IA + CCTV） |
| `/api/video/list` | GET | 否 | 视频库列表 |
| `/api/video/detail` | GET | 否 | 详情（含证据/资产/可用性） |
| `/api/video/import` | POST | 是 | 导入单条 URL |
| `/api/video/import_many` | POST | 是 | 批量导入 |
| `/api/video/export` | GET | 否 | 导出 CSV / Markdown |
| `/api/video/notable` | GET | 否 | 知名失效视频清单 |
| `/api/video/check` | POST | 是 | 重新探测可用性 |
| `/api/video/evidence/add` | POST | 是 | 追加证据 |
| `/api/video/import_notable` | POST | 是 | 导入知名清单条目 |
| `/api/video/media/download` | POST | 是 | yt-dlp 下载 |
| `/api/video/media/status` | GET | 否 | 下载任务状态 |
| `/api/video/cctv/columns` | GET | 否 | CCTV 栏目目录 |
| `/api/video/archive` | GET | 否 | 视频快照存档信息 |

### 3.7 失传媒体维基（Research / Providers）— 5

| 路由 | 方法 | 说明 |
|---|---|---|
| `/api/lostmedia/search` | GET | 全文检索（站内 + 本地缓存） |
| `/api/lostmedia/tags` | GET | 标签云 / 状态 / 年代筛选 |
| `/api/lostmedia/entry` | GET | 条目正文 |
| `/api/lostmedia/crosscheck` | GET | 与本地视频库交叉核对 |
| `/api/lostmedia/watch` | GET | 观察列表 |

---

## 4. [规划] 模块化后的命名空间

现有命名已经基本按模块走（`/api/video/*`、`/api/lostmedia/*`、`/api/wayback/*`），**不需要为架构而改名**。规划只做增量：

| 规划路由 | 归模块 | 说明 |
|---|---|---|
| `GET /api/providers` | Providers | 统一 Provider 清单（`/api/video/providers` 保留为兼容别名） |
| `GET /api/tasks` · `GET /api/tasks/{id}` · `POST /api/tasks/{id}/cancel` | Tasks | 第 20 天任务队列 |
| `GET/POST /api/research/projects` | Research | 第 28 天研究项目 |
| `GET/POST /api/relations` | Research | 第 23 天跨平台关联 |
| `GET /api/archive/{kind}/search` | Archive | 统一检索（kind=site/video/image/audio） |

命名规则：`/api/<模块>/<资源>[<子资源>]`，动词一律放子资源（`.../cancel`、`.../import`），不用 `?action=`。

---

## 5. 兼容策略（硬约束）

1. **已有 47 条路由的路径、方法、参数名、响应字段一律不改**；需要新语义时加字段或加新路由。
2. **`{ok:false,message}` 与 `{error}` 两种错误形状保持现状**；新路由统一用 `{ok:false, code, message}`，旧路由不动。
3. **视频状态四态语义固定**：`Available` / `Deleted` / `Unknown` / `Blocked`；网络错误、超时、403、3xx 一律 `Unknown`（AUD-002）。任何新 Provider 必须遵守。
4. **`/api/video/providers` 的 JSON 形状锁定**：`{ok, providers:[{id,name,capabilities:{8 个布尔}}]}`，顺序 `internetarchive → cctv → linkimport`。Day 2 起由 `ProviderRegistry` 生成，selftest 有断言。
5. **破坏性操作必须留在写白名单 + 前端二次确认**（`/api/clear`、`/api/shutdown`、`/api/update/install`）。
6. 文档 `docs/api.md` 已过期（只覆盖 30 条，且未入库），以 `docs/EXISTING_API.md` 为准。

---

## 6. 已知问题（不属本日修复范围）

| # | 问题 | 证据 | 处置 |
|---|---|---|---|
| API-1 | 错误形状两套 | 闸门 `{error}` vs 业务 `{ok:false,message}` | 不动，新路由用新形状，见 §5.2 |
| API-2 | `/api/models` 在写白名单却在语义上是查 | `IASearch.cs:2957` | 保留（它触发上游请求），文档已注明 |
| API-3 | 部分读接口直接返回数组/裸对象（无 `ok` 包裹） | 见 `EXISTING_API.md` 各条 | 保持兼容，不再扩散 |
| API-4 | 无速率限制 | 全局 | 本机回环，威胁模型内可接受（见 `SECURITY_AUDIT.md`） |
