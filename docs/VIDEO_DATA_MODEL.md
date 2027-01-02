# 统一视频数据模型（VIDEO_DATA_MODEL）

> Day 3 交付。代码：`src/Core/VideoModel.cs`（枚举值集、校验、状态归一、许可闸门）、`src/Core/Storage.cs`（v2 迁移）、`src/VideoArch.cs`（VideoRec / VideoRelationRec / VideoStore）。
> 事实基线：HEAD = `219ae92` 之后的工作树；`--selftest` **69 checks**；未改 47 条路由、未删除旧数据、未升版本号。

## 1. 设计原则

1. **兼容优先**：现有 `Videos / VideoAvailability / Assets / Evidence` 四张表与 `VideoRec` 全部保留；v2 用 `ALTER TABLE ADD COLUMN` 仅追加可空列，旧行零影响。
2. **状态保守**：网络超时、429 限流、5xx、302 一律不得判 `Deleted`；`VideoModel.NormalizeAvailability` 对这类错误码强制回落 `Unknown`。
3. **许可闸门**：`MayAutoDownload` 仅对 `Allowed / UserProvided / ExplicitlyLicensed / PublicDomain` 放行；`Unknown / Restricted / NotAllowed` 直接拒绝媒体下载（实测返回业务错误，不调用 yt-dlp）。

## 2. 统一视频实体

| 字段 | 实现列 / 属性 | 来源 |
|---|---|---|
| 内部唯一 ID | `Videos.Id` / `VideoRec.Id` | GUID（N） |
| 来源平台 | `Platform` | `VideoLinks.TryParse` |
| 平台视频 ID | `PlatformVideoId` | 同上 |
| 标题 | `Title` | oEmbed / 页面 / 用户导入 |
| 原始 URL | `OriginalUrl`（v2 新增） | 用户输入原文 |
| 规范化 URL | `CanonicalUrl` | `VideoLinks.TryParse` |
| 作者名称 / ID | `CreatorName` / `CreatorId` | 元数据 |
| 发布时间 / 时长 | `PublishedAt` / `DurationSeconds` | 元数据 |
| 描述 | `Description` | 元数据 |
| 标签 | `Tags`（v2 新增，逗号串） | 导入参数 |
| 分类 / 语言 | `Category` / `Language` | 元数据 |
| 封面地址 | `Assets(AssetType='Thumbnail').OriginalUrl` | 派生（`VideoRec.ThumbnailUrl`） |
| 首次发现时间 | `FirstSeenAt`（v2 新增） | 首次 Upsert |
| 最后检查时间 | `VideoAvailability.CheckedAt` 最新行 | 派生（`LastCheckedAt`） |
| 创建 / 更新时间 | `CreatedAt` / `UpdatedAt` | Upsert |
| 许可状态 | `LicenseStatus`（v2 新增） | 导入/复查参数，默认 `Unknown` |
| 模型版本 | `ModelVersion`（v2 新增） | 新记录写 `2.0` |

## 3. 九态可用性

`Available` / `Private` / `Deleted` / `RegionBlocked` / `LoginRequired` / `AgeRestricted` / `CopyrightBlocked` / `TemporarilyUnavailable` / `Unknown`

`IsTransientError` 覆盖 `ERR / timeout / network / rate_limit / 302 / 408 / 429 / 5xx`。每条探测在 `VideoAvailability` 追加历史行，同时写 `status_check` 证据；`VideoStatusHistory` 视图提供规范名。

## 4. 资产模型

`AssetKinds`（8 类）：`OriginalVideo / Audio / Subtitle / Transcript / Thumbnail / WebSnapshot / Screenshot / Metadata`；`LegacyAssetKinds` 保留旧值 `Video / Thumbnail / Snapshot / PageSnapshot / Media / Audio / Subtitle` 兼容旧行。

`Assets` 表字段：`FilePath / FileSize / SHA256 / SourceType / LicenseInfo / AcquisitionMethod / AcquiredAt / PermissionStatus`；媒体文件落在 `<data>/media/`，数据库只存路径与哈希，不把二进制塞进 SQLite（见 `STORAGE_DESIGN.md`）。

## 5. 证据模型

`EvidenceTypes`：`page_url / api_probe / status_check / wayback_snapshot / web_archive / screenshot / hash / user_note / import / cctv_page / biliplus`；`Evidence` 表含 `EvidenceType / SourcePlatform / SourceUrl / CapturedAt / ObservedAt / ContentHash / Notes / Reliability`，`ContentHash` 由 `VideoStore.EvidenceHash` 自动计算。

## 6. 视频关联模型

`RelationTypes`（8 类）：`SameVideo / Reupload / Mirror / EditedVersion / ClipOf / Compilation / RelatedContent / Unknown`。
`VideoRelations` 表记录 `Confidence`（0–1，越界拒绝）、`Source`、`ConfirmedByUser`（AI 识别默认 false，用户确认后置 true）、`Notes`、`CreatedAt / UpdatedAt`。

## 7. 七态许可

`Allowed / UserProvided / ExplicitlyLicensed / PublicDomain / Restricted / Unknown / NotAllowed`。
`CanonicalizeLicense` 归一化自由文本（`cc0 / pd → PublicDomain`、`cc by → ExplicitlyLicensed`、`user → UserProvided` 等）。可通过 `POST /api/video/import` 或 `POST /api/video/check` 的 `licenseStatus` 字段设置（向后兼容）。

## 8. 迁移、回滚与备份

详见 `DATABASE_SCHEMA.md` §3。核心：`Storage.Migrate` 只在 `PRAGMA user_version < 2` 时执行，迁移前先把 `shidang.db` 复制到 `<data>/video/backups/shidang-pre-v2-*.db`，事务 `BEGIN IMMEDIATE / COMMIT`，异常即 `ROLLBACK`；**不删除任何旧表或旧行**。

## 9. 单元测试与示例数据

`--selftest` 新增 15 条断言（总 69）：9 态合法性、瞬态错误不判删除、许可闸门、归一化、关联置信度越界拒绝、v2 迁移 + `PRAGMA integrity_check`、许可/收藏/配置/关联读写、备份落盘、重复资产识别、FTS5 中文检索、Provider 详情声明与模拟 Provider（含取消、测试标记、许可拒绝）。

**示例数据（仅用于测试，非真实平台搜索结果）**：

```json
{
  "isTestData": true,
  "providerId": "mock-test",
  "platform": "mock-test",
  "platformVideoId": "TEST-VIDEO-000",
  "title": "[TEST-DATA] Mock Video 0 (测试)",
  "canonicalUrl": "https://example.invalid/test/TEST-VIDEO-000",
  "licenseStatus": "Unknown"
}
```

该示例由 `MockVideoProvider` 生成，所有输出强制带 `[TEST-DATA]` 与 `IsTestData=true`，**不进入真实视频库与搜索界面**。
