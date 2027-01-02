# Provider 插件体系（PROVIDER_ARCHITECTURE）

> Day 5 交付。代码：`src/Core/ProviderRegistry.cs`（注册表 + 标准能力声明）、`src/Core/ProviderContracts.cs`（统一接口、结果信封、模拟 Provider）、`src/VideoArch.cs`（`HandleVideoProviders` 与 `?detail=1`）。
> 目标：新增平台时核心搜索系统不需要大规模改动。

## 1. 接口分层（`src/Core/ProviderContracts.cs`）

| 接口 | 用途 | 现状 |
|---|---|---|
| `IVideoSearchProvider` | 公开检索，返回 `UnifiedResult<UnifiedVideoItem>` | 契约已定义；现有检索仍由 `VideoArch.cs` 内 `SearchCctv / SearchInternetArchiveVideos` 承担，Day 6 起逐平台收编 |
| `IVideoMetadataProvider` | 元数据获取 | 契约已定义 |
| `IVideoAvailabilityProvider` | 可用性探测 | 契约已定义 |
| `IVideoAcquisitionProvider` | 媒体获取（受许可闸门约束） | 契约已定义 |
| `IArchiveProvider` / `IImageSearchProvider` / `IAudioSearchProvider` / `IWebsiteArchiveProvider` | 后续平台域预留边界 | 仅声明契约，不伪造实现 |

## 2. 统一结果信封 `UnifiedResult<T>`

覆盖分页（`Page / PageSize / Total`）、排序（`Sort`）、超时（`Timeout`）、限流（`RateLimited / RetryAfterSeconds`）、错误信息（`Ok / Error / ErrorCode`）、重试（`Retryable`）、取消（`Cancelled`）、耗时（`DurationMs`）、测试标记（`IsTestData`）。去重由 `MockVideoProvider` 的 `HashSet` 演示，真实 Provider 沿用 `VideoStore.FindByPlatform`。

## 3. 标准能力声明

`ProviderDescriptor` 扩展字段（`?detail=1` 输出，默认端点形状不变）：`Kind`、`AuthMode`、`Supports`、`Quota`、`AccessRestrictions`、`RuntimeStatus`。

`AuthModes` 六值：`OfficialApi / OAuth / UserImport / PublicWebIndex / HistoricalArchive / Unsupported`。

| Provider | AuthMode | 支持 | 限制 |
|---|---|---|---|
| `internetarchive` | OfficialApi | PublicWebIndex, HistoricalArchive, Metadata, MediaAcquisition | 许可 Unknown 禁自动下载；公开接口速率限制 |
| `cctv` | PublicWebIndex | PublicWebIndex, BrowserImport, Metadata | 仅节目库公开索引，不提供媒体下载 |
| `linkimport` | UserImport | UserImport, Metadata, AvailabilityProbe | **不是全站搜索**，仅解析用户主动给出的链接 |

明确区分：官方 API / OAuth 授权 / 用户主动导入 / 公开网页索引 / 历史档案搜索 / 暂未支持。**不得把链接导入宣传为全站搜索**（`linkimport.Capabilities.PublicSearch = false`）。

## 4. 向后兼容

- `GET /api/video/providers`（默认）输出与 Day 2 基线**逐字节一致**（实测 `BYTE_IDENTICAL`）：仅 `id / name / capabilities × 8`，顺序不变。
- `GET /api/video/providers?detail=1` 为纯追加，返回详细能力声明与 `authModes` 数组；前端和既有断言不受影响。

## 5. 模拟 Provider（测试数据）

`MockVideoProvider` 实现四个视频接口，所有输出强制 `IsTestData=true`、标题带 `[TEST-DATA]`、URL 用 `example.invalid`；许可 `Unknown` 时 `Acquire` 返回 `license_required` 拒绝；取消令牌生效。**不接任何真实路由、不写真实视频库**，仅用于 selftest（3 条断言）。

## 6. 新增一个 Provider 的步骤

1. 在 `ProviderRegistry.Items` 增加 `ProviderDescriptor`（声明 8 个能力布尔 + 6 项标准能力）。
2. 实现需要的接口（至少一个），所有返回走 `UnifiedResult<T>`，把超时/限流/取消/错误如实填字段。
3. 在 `src/Core/Storage.cs` 的 `Platforms` 表写入或同步能力声明（Day 6 接入路由时落地）。
4. 跑 `--selftest` 与 `/api/video/providers` 逐字节比对：核心搜索系统无需改动。
