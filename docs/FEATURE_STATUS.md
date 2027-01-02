# ShiDang 功能实现状态（Day 1 · FEATURE_STATUS）

- 基线：`09d56d1`（本地 main），审计后工作树 `c701d69`；行号以 `c701d69` 为准。
- 分级：**A** 已完整实现 / **B** 部分实现 / **C** 只有 UI 无真实后端 / **D** 只有路由无业务逻辑 / **E** 只有接口或框架 / **F** 只有文档 / **G** 未实现。
- 口径：**「A（代码级）」= 代码路径完整闭环**，运行时的外网验证另见测试报告（本环境 archive.org 不可达、代理不稳，凡涉及外网都只做代码级判定并注明）。「A（实测）」= 当日有实跑证据。
- 统计（按下方 53 个功能点逐行计数）：**A 41 / B 7 / C 0 / D 0 / E 0 / F 0 / G 5**。

---

## 一、档案检索（archive.org）

| # | 功能 | 分级 | 证据（文件:行） | 说明 |
|---|---|---|---|---|
| 1 | 全文（OCR 派生）+ 元数据目录双通道混合检索（smart 竞速，12s 预算） | A（代码级） | `IASearch.cs:1136-1215,3416-3470` | `channel=smart/fts/catalogue`；FTS 即 archive.org 对扫描件 OCR 文本的检索通道，无独立 OCR 引擎（也不需要） |
| 2 | 字段筛选 / 分面（年份、类型、语言、合集、标题、作者、主题、排除、仅非受限） | A（代码级） | `IASearch.cs:3155-3170`（ReadFilter）、`:3470-3600` | freeOnly 时自动切 catalogue-only |
| 3 | 中文检索词扩展（本地 110 条词表 + 可选 MyMemory 在线翻译） | A（代码级） | `IASearch.cs:1561-1600`（MyMemory）、`:1608` 起（ZhEnLexicon） | 在线翻译可关（配置 `onlineTranslate`） |
| 4 | 简繁变体（StrConv + 120 字对照表兜底）与跨语言候选 | A（代码级） | `IASearch.cs:1114-1132`、`:3282-3324`（/api/expand） | 变体单独检索后合并去重（via=var） |
| 5 | 条目详情（元数据 + 文件列表 + 可用性 available/restricted/dark） | A（代码级） | `IASearch.cs:3179-3242` | 上游 `archive.org/metadata/{id}` |
| 6 | 同合集 / 同作者推荐 | A（代码级） | `IASearch.cs:3243-3281` | 先作者后合集，各取 9 条 |
| 7 | 主题找站（originalurl 反查 + 个人站/疑似停运/古早站加权） | A（代码级） | `IASearch.cs:2295-2420`（Ranker）、`:4126-4253` | DNS 存活探测判「疑似停运」；平台别名豁免 |
| 8 | 批量下载（仅 web.archive.org，Content-Length 校验，落 `Downloads\ShiDang`） | A（代码级） | `IASearch.cs:4036-4054` | 单 URL 顺序下载，成功后写目录 |
| 9 | 单快照/文件直下（attachment 流式转发） | A（代码级） | `IASearch.cs:4057-4125` | `/api/snapshot?url=` 仅允许 `web.archive.org/web/` |

## 二、网页回溯（Wayback Machine）

| # | 功能 | 分级 | 证据 | 说明 |
|---|---|---|---|---|
| 10 | CDX 快照时间线（游标分页、内容去重、只看变化） | A（代码级） | `IASearch.cs:1978-2290`（WaybackClient）、`:4254-4370` | `showResumeKey` 游标；续取 10/翻倍兜底 |
| 11 | 筛选（状态/类型/扩展名/按天月年/排除静态资源/匹配方式/关键词） | A（代码级） | `IASearch.cs:4254-4370` | 参数经服务端校验后拼 CDX |
| 12 | 站点文件清单（collapse=urlkey，失败本地去重降级） | A（代码级） | `IASearch.cs:4254-4370`；`docs/api.md:181` 为契约描述 | 降级时 `degraded=true + note` |
| 13 | 快照文本对比（按行 hash） | A（代码级） | `IASearch.cs:4585-4618` | `/api/wayback/diff` |
| 14 | 站点缩略图、区间首尾快照直达、CSV 导出 | B | `ui.html:671,2512-2564` | 前端直连 Wayback 缩略图/导出；**无后端接口**，属前端组合能力 |
| 15 | 立即存档（Save Page Now） | B | `ui.html:671,3143` | 前端 `window.open(web.archive.org/save/…)` 跳转外部站点；**无后端提交、无回执/状态跟踪** |
| 16 | 快照哨兵（每 15 分钟轮询、有新快照标记提醒） | A（代码级） | `IASearch.cs:4357-4470` | 后台 `AutoCheckWatchAsync`（启动即起，`4848`） |
| 17 | Wayback AI 解析（/api/wayback/plan）与 AI 分析（/api/wayback/analyze） | A（代码级，需配置 AI） | `IASearch.cs:4512-4584` | 参数白名单校验；无 Key 时报错不伪造 |

## 三、AI 辅助（可选，OpenAI 兼容接口）

| # | 功能 | 分级 | 证据 | 说明 |
|---|---|---|---|---|
| 18 | 检索词规划 → 重排 → 带引用摘要（SSE 流式） | A（代码级，需配置 AI） | `IASearch.cs:2421-2796`（AiClient）、`:3819-3910`（HandleAi）、`:2800`（SseWriter） | 事件流 stage/plan/results/token/done/error |
| 19 | 连通性测试 / 模型列表 | A（代码级） | `IASearch.cs:3720-3818` | 401/403/429 不重试 |
| 20 | 推理模型支持（reasoning_effort） | A（代码级） | `IASearch.cs:2421-2500` | 配置项 `AiConfig.Reasoning/Effort` |
| 21 | 密钥存储（DPAPI CurrentUser + 文件兜底 AES-256-CBC+HMAC） | A（实测：selftest 含测试用开关？见备注） | `IASearch.cs:270-424` | 兜底密钥 `keystore.bin`；本次未做真实保存/读取实测，属代码级 |

> 备注：`--selftest` 当前 51 条不含 KeyStore 往返用例（属可补强项，不列为缺陷）。AI 全链路需真实 Key，本环境无 Key，未实测。

## 四、线索板 / 收藏 / 历史 / 画像

| # | 功能 | 分级 | 证据 | 说明 |
|---|---|---|---|---|
| 22 | 线索板（案件 create/rename/delete、条目 add/remove/update 状态与备注、Markdown 导出） | A（代码级） | `IASearch.cs:3325-3600`（HandleCases）；`cases.json` 原子写 | 状态枚举 todo/lead/partial/found/unconfirmed/nonexistent/excluded |
| 23 | 收藏 / 检索历史 / 独立视图 | A（代码级） | `IASearch.cs:3618-3647`；`profile.json` | `/api/favorite`、`/api/library?what=` |
| 24 | 点击画像（排序用）与清空 | A（代码级） | `IASearch.cs:3602-3617,4740-4746` | `/api/click`、`/api/clear` |
| 25 | 研究项目（项目实体、进度、附件、ZIP 打包） | **G** | 全库无 `project` 实体；`grep -n "project\|Project"` 在 `IASearch.cs/VideoArch.cs/ui.html` 无业务命中 | 30 天计划第 28 天目标 |
| 26 | 项目 ZIP 导出 / 备份恢复 | **G** | 无 zip/archive 导出代码 | 30 天计划第 21 天目标 |

## 五、数据导入 / 导出

| # | 功能 | 分级 | 证据 | 说明 |
|---|---|---|---|---|
| 27 | 检索结果 / 站点列表 / 批量选中 导出 CSV | A（前端） | `ui.html:1465-1490,1576-1580,3505` | 浏览器端生成下载，无后端导出端点（设计如此） |
| 28 | 视频库导出 JSON / CSV（带 BOM）/ Markdown 报告 | A（代码级） | `VideoArch.cs:2615-2700` | `/api/video/export?format=` |
| 29 | 视频链接导入（单条 / 批量 50 进度 / 知名案例批量 / 维基条目链接批量） | A（代码级） | `VideoArch.cs:2422-2540,1824-1836,2481-2560` | 批量按批返回进度 |
| 30 | 通用数据导入（CSV/JSON 导入线索、研究项目） | **G** | 无导入端点 | — |

## 六、本地 HTTP API

| # | 功能 | 分级 | 证据 | 说明 |
|---|---|---|---|---|
| 31 | `/api/*` 47 条路由 + 同源/令牌安全闸门 | A（实测） | `IASearch.cs:2981-3130`；测试 AI + 主 AI 实测 meta/providers/list/search 等 | 详见 `EXISTING_API.md` |
| 32 | 接口契约文档（docs/api.md） | B | `docs/api.md:1-253` | **未跟踪且过期**（AUD-004）：30 端点、旧安全清单、v1.1.14 基线 |

## 七、安装 / 升级 / 配置管理

| # | 功能 | 分级 | 证据 | 说明 |
|---|---|---|---|---|
| 33 | 自包含安装器（WinForms 引导、静默安装、卸载、快捷方式、注册表卸载项） | A（代码级） | `Setup.cs:20-82,117-170,263-295`；`build.ps1:126-138` | 需 Windows + 会话；本轮未运行安装器 |
| 34 | 应用内更新检查（清单 HTTPS、版本比较）与安装（sha256 + 主机白名单 + 静默拉起） | A（代码级） | `IASearch.cs:4619-4730` | 清单 host 自动加入白名单（用户配置即信任） |
| 35 | 发布流水线（版本号→构建→哈希→GitHub Release→CDN 校验→latest.json→push） | B | `release.ps1:25,103,136-143` | 存在 REL-001/002（顺序与单调校验），下次发版前必修 |
| 36 | 配置读写（`/api/config`，GET 不回传 Key） | A（代码级） | `IASearch.cs:3648-3719` | 返回 `hasKey/keyBroken` 而非密文 |
| 37 | 打开数据目录 / 退出 | A（实测） | `IASearch.cs:4734-4755` | `explorer.exe`；shutdown 实测端口释放 |

## 八、视频考古（专项）

| # | 功能 | 分级 | 证据 | 说明 |
|---|---|---|---|---|
| 38 | Internet Archive 视频公开搜索（mediatype=movies） | A（代码级） | `VideoArch.cs:2157-2205` | 本环境 archive.org 不可达，未实测 |
| 39 | 央视网节目库搜索（官方 ifsearch） | B（实测） | `VideoArch.cs:2230-2278`；测试AI 实测：20 条/页、total 600、page≥31 给 capped 提示 | 接口忽略 sort/pagesize；30 页硬上限如实降级 |
| 40 | 央视栏目大全（栏目名搜索 + 频道/分类/首字母筛选 + 30min 缓存） | B（代码级） | `VideoArch.cs:24-108,1990-2039` | 栏目名搜索最坏 20 次串行上游请求（AUD-009） |
| 41 | 平台识别与链接导入（YouTube/Vimeo/Bilibili/抖音/快手/西瓜/腾讯/优酷/爱奇艺/央视/IA/web；分享文本抽 URL；短链展开；优酷裸 ID） | A（实测：selftest 14 条解析用例全过） | `VideoArch.cs:1087-1257,2422-2480` | 短链展开走重定向客户端 |
| 42 | 平台元数据 + 状态判定（Unknown 优先原则；BiliPlus 只回填元数据不改判定） | A（实测：优酷导入 200→Available；本地 302 服务→Unknown） | `VideoArch.cs:1478-1660`；修复见 `SECURITY_AUDIT.md` §3 | 今日修复 AUD-002 后语义与注释一致 |
| 43 | 视频库 CRUD / 列表 / 详情 / 可用性历史 / 证据链（hash、Wayback、手动、BiliPlus 探测）/ 资产 | A（实测：selftest 存储 13 条 + 导入实测） | `VideoArch.cs:804-1058,2279-2340,1754-1836` | 4 张表；LIKE 转义 + ESCAPE |
| 44 | 媒体下载（yt-dlp，捆绑二进制、sha256、无 ffmpeg 降级并注明）+ 页面 HTML 存档 + 媒体状态轮询 | B（代码级；注入面今日已修） | `VideoArch.cs:1867-1990,1754-1791` | 单任务（无队列）、无断点续传、依赖 yt-dlp 站点支持度 |
| 45 | 内置知名考古案例（12 例，入口一键批量导入） | A（代码级） | `VideoArch.cs:2343-2420,1815-1823` | 静态数据；史实未独立核实 |
| 46 | 定时状态检查（周期自动复查全部视频） | **G** | 无定时器；只有逐条/批量手动 `/api/video/check` | 已知，待用户排期（第 26 天） |
| 47 | 跨平台视频关联识别 / 关系图谱 / 时间线 | **G** | 无实体识别、无关系表 | 第 23–25 天目标 |

## 九、失传媒体维基（中文维基联动）

| # | 功能 | 分级 | 证据 | 说明 |
|---|---|---|---|---|
| 48 | 全文检索（wikit.unitreaty.org API + sitemap 标题索引降级 + 10min 缓存） | A（实测） | `VideoArch.cs:393-470`；主 AI 实测 `q=广告` → source=fulltext，total=1379，5 条/页 | 降级结果不进缓存（防粘滞） |
| 49 | 标签云导航（24h 缓存 + 四组白名单） | A（代码级） | `VideoArch.cs:220-252,2057-2063` | — |
| 50 | 条目详情 / 正文链接按平台分组 / slug 白名单防路径遍历 | A（代码级） | `VideoArch.cs:500-560,2064-2079` | selftest 含 slug 拒绝用例 |
| 51 | 本地交叉比对（维基链接 ↔ 本地视频库） | A（实测：selftest） | `VideoArch.cs:479-520,2080-2115` | 纯本地零外网 |
| 52 | 关注清单（watchlist 本地 JSON，`del:1` 删除） | A（代码级） | `VideoArch.cs:2116-2160` | DELETE 分支不可达（AUD-007，死代码） |
| 53 | 最新动态（sort=created_desc） | A（代码级） | `VideoArch.cs:393-470`；`ui.html:3019-3033` | — |

## 十、平台与数据源矩阵（「能不能搜」一眼看）

| 平台 | 公开搜索 | 链接导入 | 元数据 | 状态检查 | 媒体下载 | 备注 |
|---|---|---|---|---|---|---|
| Internet Archive | 是 | 是 | 是 | 是（metadata + is_dark） | 是（yt-dlp） | 搜索本环境未实测 |
| 央视网 CCTV | 是（≤600 条） | 是 | 部分（og:title/og:image） | 是（页面 200/404/410） | 否 | 官方接口无 SLA |
| YouTube | **否** | 是 | oEmbed 基础 | 是（200/401/404） | 是 | 无 Data API Key 配置 |
| Vimeo | **否** | 是 | oEmbed 基础 | 是（200/404/403/401） | 是 | — |
| Bilibili | **否** | 是 | 官方 view API + BiliPlus 回填 | 是（-404/62002） | 是 | BiliPlus 为第三方 |
| 抖音/快手/西瓜/腾讯/优酷/爱奇艺 | **否** | 是 | 基本无（标题常空） | 是（页面状态，302→Unknown） | 是（视 yt-dlp） | 仅 URL 正则解析 |
| 失传媒体维基 | 是（全文/标题） | 是（条目正文视频链接批量导入） | — | — | — | 第三方 API |

## 十一、结论

- **真实可用主干**：档案检索 + 网页回溯 + 线索板/收藏/历史 + 本地 API + 安装/更新（功能完整，代码级闭环）。
- **半成品/受限**：视频考古（搜索只 IA+CCTV；只有链接导入的平台占多数；下载单任务）、失传媒体维基（依赖第三方 API）、发布流水线（REL-001/002）。
- **虚假实现 / 空接口**：**无**。全库 47 条路由均有真实处理函数；README 宣称的「立即存档」为前端跳转外部站点（判 B，不算空壳）；「保存检索」仅 `localStorage`（属前端特性，非后端接口）；「AI 相关」无 Key 时明确报错而非伪造结果。没有任何一行属于「只有 UI 没有后端」（C）或「只有路由没有业务」（D）。
- **尚未实现（G）**：定时状态检查、跨平台关联/关系图谱/时间线、研究项目与 ZIP 打包、通用数据导入、项目备份恢复——均已在 30 天计划后续日程中，不属缺陷。
