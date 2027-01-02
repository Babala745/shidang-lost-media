# ShiDang 安全审计（Day 1 · SECURITY_AUDIT）

- 基线：`09d56d1`；审计后工作树 `c701d69`（含当日 3 项修复）。审计时间 2027-01-02 18:45 GMT+8。
- 取证：逐行读安全闸门与密钥/更新/下载/进程调用代码；与 `审计AI_20270102-1823.md` 独立结论对表（其报 9 项，本文全部采信并逐条复核）；主 AI 实跑 selftest + 本地 302 实测 + 优酷导入实测。
- 结论先行：
  - **今日修复 3 项**：AUD-001（P1，yt-dlp 参数注入）、AUD-002（P1，302 误判 Deleted 污染证据链）、AUD-003（P2，全局锁内网络抓取 + 共享集合竞态）。
  - **未修 6 项**：AUD-004（P2 文档过期）、AUD-005/006/007/008/009（P3）。
  - **发布流程 2 项 P1（REL-001/002）** 属脚本缺陷，列入下次发版前必修；今日不动 `release.ps1`（发布动作需用户许可）。
  - 未发现 P0（无需登录的远程代码执行 / 明文泄露密钥 / SQL 注入 / 存储型 XSS 实证）。

---

## 1. 威胁模型（先说清边界）

- 应用是**本机单用户工具**：监听 `http://localhost:<port>`（仅回环），无多用户、无账号体系、无远程管理面。
- 主要攻击面：
  1. **浏览器内恶意页面**（CSRF / DNS rebinding / 任意站点向 localhost 发请求）；
  2. **恶意或被入侵的第三方内容**（失传媒体维基条目正文里的链接、用户粘贴的分享链接、视频标题/描述等）；
  3. **外部进程参数**（yt-dlp 命令行）与**外部二进制供应链**（vendor/yt-dlp.exe）；
  4. **更新链路**（清单与安装包）；
  5. **本地落盘数据**（API Key、证据链、下载文件）。
- 不在范围：本机已被同权限恶意进程控制、物理访问、浏览器自身漏洞、上游服务（archive.org 等）被黑。

---

## 2. 防护面现状盘点（实测/读码结论）

| 面 | 机制 | 证据 | 结论 |
|---|---|---|---|
| 监听面 | 仅 `http://localhost:8787`（+1..24 试探）；`HttpListener` 前缀只有 localhost | `IASearch.cs:2863-2890` | 不对外网暴露 |
| 无 CORS | `OPTIONS` 一律 204，不发 `Access-Control-Allow-Origin` | `IASearch.cs:3061-3066` | 跨站读响应不可行（预检失败） |
| 写接口 CSRF | 所有 POST 需 `X-ShiDang: 1`（自定义头 → 触发预检）+ 若带 `Origin` 必须同源端口 | `IASearch.cs:3033-3056` | 浏览器跨站表单无法带自定义头 → 写不了；跨站 fetch 会被预检拦下 |
| GET 数据接口 | 30 条白名单 + `Sec-Fetch-Site: cross-site` → 403 + Origin 端口校验 | `IASearch.cs:2999-3032` | 防跨站读取数据（DNS rebinding 场景靠 Origin 端口判定） |
| 密钥存储 | DPAPI CurrentUser（entropy `ShiDang.Local.v1`）；不可用时 AES-256-CBC + HMAC-SHA256（encrypt-then-MAC），主密钥 `keystore.bin` | `IASearch.cs:270-424` | 不落明文；回退方案强度弱于 DPAPI（主密钥同机同目录），注释已如实说明 |
| 密钥外泄 | `config.json` 存密文；`/api/config` GET 只回 `hasKey/keyBroken`；日志只记异常消息不含明文 | `IASearch.cs:3648-3719`；`KeyStore` 内 `Log.Warn(ex.Message)` | 未见明文落盘/回传/入日志路径 |
| SQL 注入 | 全部 `sqlite3_prepare_v2` + `bind_text` 参数化；`LIKE` 通配符转义 + `ESCAPE '\'` | `VideoArch.cs:574-700,916-917`；selftest `like escape percent` | 无拼接 SQL；审计 AI 复核结论一致 |
| XSS | 前端统一 `esc()` 转义后再拼 HTML；服务端 JSON 序列化输出 | `ui.html` 渲染路径（审计 AI 复核：无实证 XSS） | 无实证缺陷；索引类字段（标题/备注）入库前未做富文本白名单，但输出侧已转义 |
| 路径遍历 | 下载文件名净化（`GetInvalidFileNameChars` + 固定根目录）；维基 slug 白名单正则；`/api/item?id` 禁 `/` | `VideoArch.cs:1765-1780,127-130`；`IASearch.cs:3183-3188` | 已防护 |
| 外部进程 | yt-dlp 参数（**今日修复**）；`explorer.exe <dataDir>`（固定参数） | `VideoArch.cs:1898-1912`；`IASearch.cs:4736` | 修复后 URL 只能作为单个纯 ASCII 参数传入 |
| 更新链路 | 清单只许 https（`http://` 直接拒）；安装包必须 https + 主机白名单 + **sha256 必填并校验**；只落固定临时路径 | `IASearch.cs:4619-4730` | 缺清单签名（TLS+GitHub 信任链），可接受；主机白名单会追加用户配置的清单 host（用户自担） |
| 供应链 | 唯一第三方二进制，sha256 本地复核一致 | 见 `DEPENDENCY_AUDIT.md` §4 | 可接受 |

**三表对账（修复后未变）**：路由 47 / `WriteOnlyPaths` 15（`IASearch.cs:2981-2987`）/ GET 白名单 30（`:2999-3010`）。
**游离项（AUD-006）**：`/api/download`、`/api/wayback/analyze` 不在两表；GET 方法跳过 Origin 检查直达 handler，但二者按 POST body 解析、浏览器 GET 无 body → **不可利用**（仅一致性问题）。

---

## 3. 今日已修复（3 项，含复验证据）

### 3.1 AUD-001 · yt-dlp 参数注入（P1）

- **原缺陷**：`VideoArch.cs:1845`（基线）
  ```csharp
  Arguments = "--no-playlist " + fmtArgs + " --socket-timeout 30 -o \"" + tpl + "\" " + v.CanonicalUrl,
  ```
  `CanonicalUrl` 不净化、不加引号直拼命令行。`platform="web"` 时其值来自任意用户输入（`VideoLinks.TryParse` → `uu.ToString()`）。URL 里的空格/引号可切割参数，yt-dlp 支持在 URL 后追加选项（如 `--exec`）。触发链：导入含恶意链接的失传媒体维基条目（第三方内容）→ 用户点「下载媒体」→ 以当前用户身份执行任意 yt-dlp 选项/命令（需两步确认，故 P1）。
- **修复**（`c701d69`）：
  1. 新增 `VideoLinks.TrySanitizeMediaUrl(url, out safe)`（`VideoArch.cs:1219-1246`）：仅 `http/https`；拒绝带 `UserInfo`；统一取 `Uri.AbsoluteUri`（百分号编码的绝对形式）；结果必须全部为可打印 ASCII 且不含 `"`、`\`；长度 ≤ 2048。
  2. `RunMediaDownload` 构建参数前先净化，失败直接抛错终止任务（`VideoArch.cs:1898-1901`）；参数改为双引号包裹且使用净化后的 `dlUrl`（`:1911`）。
  3. `--selftest` 新增 5 条回归用例（`VideoArch.cs:2735-2739`）：合法 https 保留、注入串被中和（输出无空格/引号/反斜杠）、`file://`/`ftp://`/`javascript:` 拒绝、带 `user:pass@` 拒绝、垃圾串与空串拒绝。
- **复验证据**：
  - `dist\ShiDang.exe --selftest` → `PASS media url …` ×5，`SELFTEST OK (51 checks)`，exit 0（本次实跑）。
  - 代码层：`RunMediaDownload` 中 `v.CanonicalUrl` 已不再直接出现在 `Arguments` 拼接里（仅经 `dlUrl`）。
- **残余风险**：web 平台仍允许调用 yt-dlp（通用提取器会访问用户给的任意 URL）；URL 已不可能注入选项，但 yt-dlp 对目标站点的解析行为属其自身攻击面，属可接受的本机用户主动行为。后续可加「web 平台默认隐藏下载按钮」的产品级收敛（未做，避免功能回退）。

### 3.2 AUD-002 · 302 被自动跟随 → 正常视频误判 Deleted（P1）

- **原缺陷**：注释与实现不符。`VideoMeta.Fetch` 的 default 分支声明「302 一律记 Unknown」（实测优酷/土豆正常视频也会 302 到 y404 错误页），但 `HttpFactory.Create` 的 `HttpClientHandler` 未关自动重定向（默认 `true`），`GetUrl` 拿到的是重定向链终点状态码；终点 404 时进入 `c <= 404 || 410` → 判 `Deleted`，并写入 `VideoAvailability`/`Evidence`/导出报告，**污染证据链**。
- **修复**（`c701d69`）：
  1. `HttpFactory.Create(timeout, userAgent = null, allowAutoRedirect = true)`（`IASearch.cs:207-217`）：默认行为不变（短链展开、oEmbed/API 仍跟随）。
  2. 新增探测专用客户端 `SharedProbeHttp()`（`VideoArch.cs:1349-1361`，`AllowAutoRedirect=false`）与统一实现 `HttpGetCore`（`:1366`）。
  3. `cctv` 分支与 `default`（`page_http`）分支改用 `GetUrlNoRedirect`（`VideoArch.cs:1609`、`:1644`）；3xx 命中 `else → Unknown`，`ErrorCode` 记录原始状态码。
- **复验证据（本次实测）**：
  1. 本地 302 服务器（`/redir` → 302 `Location: /missing`，`/missing` → 404），清除代理启动 `dist\ShiDang.exe --data <临时目录>` 后：`POST /api/video/import {"url":"http://127.0.0.1:8899/redir"}` → **`status=Unknown, errorCode=302, checkMethod=page_http`**（修复前同一路径会被跟到 404 判 `Deleted`）。
  2. 真实站点回归：`POST /api/video/import` 导入 `https://v.youku.com/v_show/id_XMjQ4Mzc2NDI4.html`（清代理）→ `status=Available, lastErrorCode=""`（清代理前为 `network` 失败 → `Unknown`，与已知限制 3「代理不稳」一致）。
- **残余风险**：`cctv` 的 `http://` 旧链接若 301 到 https 会变成 `Unknown`（保守方向，不会误判删除）；Wine/Mono 下 `HttpClientHandler.AllowAutoRedirect=false` 行为归 `CROSS_PLATFORM_AUDIT.md`。

### 3.3 AUD-003 · EnsureIndex 持锁抓网络 + 共享集合锁外读（P2）

- **原缺陷**：`LostMediaWiki.EnsureIndex` 在 `lock (Gate)` 内串行发最多 10 次 `HttpGet`（单次 20–30s 超时，最坏约 230s+），期间 `Search/Tags/Entry` 全部阻塞；同时 `Titles`/`Entries` 在锁内 `Clear+AddRange`，而读取方（`Search` 降级分支、`Entry` 取中文标题）不加锁 → 并发枚举与变更可抛异常。
- **修复**（`c701d69`）：
  1. 字段改为**快照式**：`static volatile Dictionary<…> Titles` / `volatile List<…> Entries`（`VideoArch.cs:116-117`）；快照一旦发布不再修改，读方取引用即安全遍历。
  2. `EnsureIndex`（`:315-392`）：锁内只判断「是否需要抓 / 是否已有线程在抓（`_indexing` 单飞，`:323-324`）」，**全部网络抓取移到锁外**；成功后才在锁内整体替换引用（`Titles = tmpTitles; Entries = tmpEntries; IndexAt = now`）；抓取失败保留旧快照（不清空）；`finally` 复位 `_indexing`。
  3. `Search` 降级分支改用本地快照 `entries` 做 `Where/OrderBy`（`:449-460` 一带），不再多次读静态字段。
- **复验证据**：`GET /api/lostmedia/search?q=广告&page=1&pageSize=5` → `ok=true, source=fulltext, total=1379, items=5`，耗时 1.87s（冒烟通过）；并发卡死场景需压测，归测试 AI 下轮（见进度板）。
- **残余风险**：`force=true` 的调用方（若有）在已有线程抓取时也会直接返回旧快照——目前仅 `Search` 传 `false`，无影响。

---

## 4. 未修复问题台账

| 编号 | 严重度 | 问题 | 位置 | 处置 |
|---|---|---|---|---|
| AUD-004 | P2 | `docs/api.md` 过期（30 条/旧清单/1.1.14） | `docs/api.md:23-25,35-63` | 待用户定：升级入库 or 标注过期（本文档 `EXISTING_API.md` 已给现状全量） |
| AUD-005 | P3 | README 隐私声明漏 5 个新出站主机 | `README.md:92-98` | 待办（一行补充） |
| AUD-006 | P3 | `/api/download`、`/api/wayback/analyze`、`lostmedia/watch` 等未纳入两表；三表不齐 | `IASearch.cs:2981-3010,3121,3125` | 第 6 天 API 完善时统一补齐并加 selftest 对账 |
| AUD-007 | P3 | `HandleLostMediaWatch` 的 `DELETE` 分支不可达 | `VideoArch.cs:2116-2160`；`IASearch.cs:3033` | 清理死代码或注释说明（低优先） |
| AUD-008 | P3 | `MediaJob` 字段锁外写、持锁读（风格不一致） | `VideoArch.cs:1923-1940` 一带 vs `:1970-1990` | 统一持 `_mediaGate` 写（低优先） |
| AUD-009 | P3 | 央视栏目名搜索最坏 20 次串行请求（无整体预算） | `VideoArch.cs:1990-2039` | 加整体截止时间（第 8 天/11 天统一搜索时处理） |
| REL-001 | P1（流程） | `release.ps1` 先 `gh release create`（:103）后 `git push`（:136-143）→ tag 打在旧 HEAD | `release.ps1` | **下次发版前必修**（需用户许可才能动发布脚本/远端 tag） |
| REL-002 | P1（流程） | `release.ps1:25` 缺省沿用当前版本号，未校验「目标版本 > 已发布」 | `release.ps1:25` | 同上，加单调校验 |
| REL-003 | P2（流程） | `release.ps1:136` `git add -A` 会把未跟踪的 `docs/api.md`、`linux/` 一并卷进 release 提交 | `release.ps1:136` | 下次发版前必修：改为显式 `git add update/latest.json src/` |
| REL-004 | P2（流程） | `-NoBuild` 时直接复用 `dist\ShiDangSetup.exe`，不校验产物版本/哈希是否与本次清单一致 | `release.ps1:39,46` | 下次发版前必修：`-NoBuild` 时校验 exe 内版本号 == `$Version` |

---

## 5. 本次实测安全相关证据汇总

| 测试 | 命令 / 请求 | 结果 |
|---|---|---|
| 自测全量 | `dist\ShiDang.exe --selftest --data <临时目录>` | `SELFTEST OK (51 checks)`，exit 0（原 46 + 新增 5） |
| 编译警告预算 | `build.ps1` 实编 | 仅 `CS4014`（IASearch.cs:4721）与 `CS0649`（IASearch.cs:2848），**无第三条**（与审计 AI 原报告一致，行号因修复后移） |
| 302 语义 | 本地 302 服务 → 导入 | `Unknown / errorCode=302 / checkMethod=page_http` |
| 正常视频 | 优酷链接导入（清代理） | `Available / 200 / page_http` |
| 注入净化 | selftest 5 条 | 全 PASS |
| 维基检索 | `/api/lostmedia/search?q=广告` | `ok=true, fulltext, total=1379` |
| 退出 | `POST /api/shutdown` | `{"ok":true}`，随后端口释放（`curl` 000） |

---

## 6. 建议（按优先级，供后续日程吸收）

1. **发版前必修 REL-001/002**（脚本顺序 + 版本单调），并补一条「发布后校验」：`git ls-remote --tags` 的 tag SHA == `git log -1` 的 release commit SHA，且 `update/latest.json` 的 sha256 == 远端资产实测值。今日不动发布脚本（属发布动作）。
2. **三表自动化对账**（第 6 天）：给 `--selftest` 加「路由集合 == 白名单并集」一致性断言，杜绝 AUD-006 类漂移。
3. **README 出站清单**（AUD-005）与 `docs/api.md` 处置（AUD-004）在第 2 天文档整理时一并做。
4. **web 平台媒体下载的产品级收敛**：可考虑默认对 `platform=="web"` 的条目隐藏「下载媒体」（需用户确认是否牺牲通用提取器能力）。
5. **安全巡检常态化**：每次改动后必跑 `--selftest`；任何涉及 `Process.Start`/命令拼接/新出站主机的提交，必须带对应 selftest 用例。
