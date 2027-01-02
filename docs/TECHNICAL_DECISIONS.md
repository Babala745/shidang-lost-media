# 技术决策记录（TECHNICAL_DECISIONS）

> Day 2 交付。每条决策写清：背景（Context）→ 决定（Decision）→ 代价（Consequence）→ 被否决的方案（Alternatives）。
> 附本日代码改动报告与验证证据。

---

## ADR-01 架构风格：模块化单体

- **背景**：桌面工具，单机运行，用户即本机管理员；现有 8000+ 行 C# 在 2 个文件里，功能已跑通。
- **决定**：保持**单进程、单可执行文件**，进程内按 16 个模块划边界（目录 + 命名空间不变、按类迁出），模块间只允许上层调下层。
- **代价**：模块边界靠纪律与代码评审维持，编译器不强制（无方案/程序集隔离）。
- **否决**：拆多程序集（`.dll` 分离）→ 单 exe 零依赖分发会被破坏（安装器只打包一个 exe + 资源）；拆进程 → 见 ADR-02。

## ADR-02 不采用微服务

- **背景**：提示词明确「不要为了复杂架构而过早采用微服务」。
- **决定**：**明确否决**微服务/消息队列/独立数据库服务。
- **理由**：目标用户是个人研究者，单机离线可用是卖点；微服务引入端口管理、进程守护、跨进程鉴权、打包分发四类新故障面，换来的是本机场景完全不存在的横向扩展能力。
- **代价**：单个长任务仍占用进程资源 → 用任务队列（ADR-09 规划）在进程内解决。

## ADR-03 依赖策略：零第三方包

- **背景**：`DEPENDENCY_AUDIT.md` 确认当前无 NuGet 依赖；唯一外部二进制是 `vendor/yt-dlp.exe`（已在 `SHA2-256SUMS` 登记哈希）。
- **决定**：继续**零 NuGet**；运行时只用 .NET Framework 4.8 + Windows 自带的 `winsqlite3.dll`；外部工具仅 yt-dlp，且必须校验哈希/来源。
- **代价**：HTTP、JSON、SQLite、加密全部自己接（已有 `HttpFactory`、`Json`、`SqliteDb`、`KeyStore`）；不能直接享受成熟库。
- **否决**：引 `System.Data.SQLite`、`Newtonsoft.Json`、`Serilog` → 增加分发体积、版本与许可审查成本，且现有自实现已够用。

## ADR-04 传输：本机回环 HTTP + 内嵌单页

- **背景**：现有形态即 `HttpListener` + `ui.html` 嵌入资源。
- **决定**：保持。只监听 `localhost`，靠「Origin 同源 + `X-ShiDang: 1` + 写白名单」阻止本机其他网页/进程的 CSRF 式调用。
- **代价**：无 TLS（回环流量不出网卡）；多用户/远程访问不支持（也不在范围）。

## ADR-05 数据库：SQLite via `winsqlite3.dll` P/Invoke

- **背景**：视频库 4 张表已在 `VideoArch.cs:572` 起实现，直连系统 DLL，无第三方。
- **决定**：保持；第 4 天升级表结构时，**只通过新增列/新表 + 幂等 DDL**，不做破坏性迁移。
- **代价**：Linux 无 `winsqlite3.dll` → 跨平台时需在 Platform 层替换驱动（`CROSS_PLATFORM_AUDIT.md` 已记）。

## ADR-06 存储分工：SQLite 存结构化，JSON 存小状态，二进制落盘

- **决定**：视频/证据/资产进 SQLite；`config/profile/cases/watch` 保持小 JSON 整文件覆盖；媒体与日志落盘。新数据类型默认进 SQLite，除非是「整文件、小体量、单写者」。
- **理由**：混合已经存在且有用户数据，全量迁 SQLite 收益低风险高。

## ADR-07 构建脚本按目录收集源码（本日实施）

- **背景**：`build.ps1:123` 原先显式写死两个 `.cs` 文件。要在 `src/Core/` 下新建模块文件而不改构建脚本，必须改为收集。
- **决定**：`Get-ChildItem src -Recurse -Filter *.cs`，排除 `Setup.cs`、`*.bak*`、`linux/`，按 `FullName` 排序保证可复现；构建日志打印实际编译清单。
- **代价**：任何放进 `src/` 的 `.cs` 都会被编进来 → 备份/草稿文件必须不入 `src/` 或不以 `.cs` 结尾（已排除 `*.bak*`）。
- **踩坑记录**：该脚本无 BOM 且是 UTF-8 中文注释，PowerShell 5.1 以 ANSI 读取会把中文注释边界读坏导致语法错误（本次实测报 `UnexpectedToken )`）。**新增到 PowerShell 脚本的注释一律写 ASCII**；这是脚本级约束，不是风格偏好。

## ADR-08 Provider 注册表作为唯一声明来源（本日实施）

- **背景**：`/api/video/providers` 的 3 个 provider 以匿名对象写死在 `HandleVideoProviders`（`VideoArch.cs:1692` 原实现）。新增平台要同时改端点、识别、抓取三处，且容易漏。
- **决定**：新建 `src/Core/ProviderRegistry.cs`：
  - `ProviderDescriptor { Id, Name, Kind, Capabilities }`，`Kind` 不序列化；
  - 端点仅做 `ProviderRegistry.ToJsonList()` 序列化；
  - **本次不接管**平台识别与抓取（仍在 `VideoLinks`/`VideoMeta`），避免一次改三处引入回归；第 5 天再收进 `IVideoProvider`。
- **代价**：注册表暂时只承担「声明 + 端点」；`Platform` 识别里的平台列表与注册表 `Id` 仍需人工保持一致（selftest 只能校验注册表内部一致性）。→ 第 5 天的 Provider 接口就是为消除这条重复。
- **验证**：`GET /api/video/providers` 改前后输出（按键排序后）**逐字节一致**；selftest 新增 3 条断言（查找、JSON 形状、能力值保真）。

## ADR-09 任务队列（规划，第 20 天）

- **决定**：进程内 worker + `shidang.db.Tasks` 持久化；`dedupeKey` 防并发重复；HTTP 入队即返 `taskId`。
- **否决**：引消息队列/Windows 服务 → 违反 ADR-02/03。

## ADR-10 可用性判定语义：不跟随重定向、失败即 Unknown（Day 1 实施）

- **决定**：探测专用 `HttpClient` 设 `AllowAutoRedirect=false`（`IASearch.cs:188`、`VideoArch.cs:1350`）；3xx / 403 / 超时 / 网络错误 → `Unknown`，只有明确 404/失效页才 `Deleted`。
- **理由**：证据链里「判了已删除」是不可逆的强结论，误判会污染研究结论（AUD-002）。
- **代价**：对依赖跳转才给终态的站点，判定更保守（显示未知而非已删）。

## ADR-11 前端：单文件、零构建、无 CDN

- **决定**：`src/ui.html` 保持单文件、原生 JS、内联样式与 SVG 图标，不引框架与 CDN。
- **理由**：离线可用、避免供应链、与单 exe 分发匹配。
- **代价**：4108 行单文件，靠函数分区与命名约定维持（不强制拆分）。

## ADR-12 渐进式模块化的节奏

- **决定**：**每个开发日只搬一个可独立验证的边界**，且必须以「构建通过 + selftest 不减少 + 端点输出不变」为门槛。本日搬了两处最小边界（`Log`、Provider 注册表）。
- **否决**：一次性大规模重排文件 → 单日 diff 上千行，无法区分「搬家」与「改逻辑」，审计与测试都无法把关。

---

## 本日代码改动报告（Day 2）

### 改动清单

| # | 文件 | 类型 | 说明 |
|---|---|---|---|
| 1 | `build.ps1` | 修改 | 源码由 2 个文件改为目录收集（排除 `Setup.cs`/`*.bak*`/`linux/`，稳定排序），打印实际编译清单 |
| 2 | `src/Core/Log.cs` | 新增 | `Log` 类从 `IASearch.cs` 原样迁出（按天切文件、追加写、失败静默） |
| 3 | `src/IASearch.cs` | 修改 | 删除原 `Log` 类定义（行为不变） |
| 4 | `src/Core/ProviderRegistry.cs` | 新增 | `ProviderDescriptor` / `ProviderCapabilities` / `ProviderRegistry`（3 个 provider，顺序与能力值与旧实现一致） |
| 5 | `src/VideoArch.cs` | 修改 | `HandleVideoProviders` 改为读注册表；`RunSelfTest` 新增 3 条断言 |

**未改动**：`ui.html`、`Setup.cs`、`release.ps1`、`vendor/`、`linux/`、版本号（仍 `1.1.15.0`）、47 条路由、`WriteOnlyPaths`、GET 白名单。

### 验证证据

| 项 | 命令 | 结果 |
|---|---|---|
| 构建 | `powershell -File build.ps1` | 成功；日志 `sources (4): Log.cs, ProviderRegistry.cs, IASearch.cs, VideoArch.cs`；`dist/ShiDang.exe 671.5 KB`、`dist/ShiDangSetup.exe 23854 KB` |
| 警告预算 | 构建输出 | 仅 2 条既有警告：`CS4014`（`IASearch.cs:4694`）、`CS0649`（`IASearch.cs:2821` `_aiTokensToday`），无新增 |
| 自测 | `dist/ShiDang.exe --selftest --data <tmp>` | `SELFTEST OK (54 checks)`，exit 0（原 51 + 新增 3） |
| 端点一致性 | 启动实例后 `GET /api/video/providers`，与改前基线按键排序比较 | **完全一致**（`diff` 无输出） |
| 元信息 | `GET /api/meta` | `{"version":"1.1.15","aiReady":false,"pageSize":20,"defaultChannel":"smart","query":""}` |
| 进程退出 | `POST /api/shutdown` | `{"ok":true}`，端口释放、进程正常退出 |

### 回滚方式

```
git revert <Day2 commit>   # 或 git checkout f9b29b9 -- build.ps1 src/
```
回滚后构建脚本恢复为显式两文件，`src/Core/*.cs` 不被编译（不报错，只是不生效）。

### 风险与遗留

1. `src/Core/*.cs` 加入后，**任何新增的 `src/**/*.cs` 都会被编译**；起草中的半成品不得以 `.cs` 后缀放在 `src/`。
2. 注册表与 `VideoLinks` 平台列表的重复尚未消除（第 5 天）。
3. `Log` 迁出不改行为，但文件位置变了——`SOURCE_AUDIT.md` 中 `Log` 的行号引用已过时（指向 `IASearch.cs:30`），第 3 天文档同步时一并修。
4. Day 1 审计文档里的行号以 `f9b29b9` 为准；本日 `IASearch.cs` 减少 27 行（4869→4842）、`VideoArch.cs` 2834 行，**引用行号需按 `git diff f9b29b9..HEAD` 校正**。已在 `docs/SOURCE_AUDIT.md` 顶部注明漂移，待第 3 天随模型改动统一刷新。
