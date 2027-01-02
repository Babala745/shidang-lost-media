# 本地存储设计（STORAGE_DESIGN）

> Day 4 交付。与 `DATABASE_SCHEMA.md` 配套；实现在 `src/Core/Storage.cs` 与 `src/VideoArch.cs`。

## 1. 目录布局

```
<data>/
├─ video/
│  ├─ shidang.db                       # SQLite 主库（只存元数据、路径、哈希，不存媒体二进制）
│  └─ backups/
│     ├─ shidang-pre-v2-20270102-....db # 迁移前备份
│     └─ shidang-20270102.db            # 每日自动备份（最多 8 份）
├─ media/                              # yt-dlp 下载的原始视频/音频文件
├─ logs/                               # app-YYYYMMDD.log
└─ ...（原有 IA / Wayback / 配置 / keystore 等文件不动）
```

## 2. 文件存储策略

- 媒体文件按 `<data>/media/<videoId>.<ext>` 落盘，`Assets` 表记录 `FilePath`（对外 JSON 只暴露文件名，防泄露本机目录）、`FileSize`、`SHA256`、`SourceType`、`LicenseInfo`、`AcquisitionMethod`、`AcquiredAt`、`PermissionStatus`。
- `Storage.Sha256File(path)` 提供文件级哈希；`DuplicateAssets()` 按 SHA-256 找出重复资产，便于后续去重而不删原文件。
- 媒体下载前置两道闸门：① `VideoLinks.TrySanitizeMediaUrl` 防参数注入；② `VideoModel.MayAutoDownload` 许可闸门。

## 3. 事务与并发

- `SqliteDb` 单连接 + `lock (_gate)` 串行化；`VideoStore` 另有 `_gate` 保护 Upsert 与状态写入。`OPEN_FULLMUTEX` 打开。
- 批量/迁移统一用 `BEGIN IMMEDIATE ... COMMIT / ROLLBACK`；媒体下载用单任务串行 `MediaJob` + 状态轮询 `/api/video/media/status`。

## 4. 异常退出与数据安全

- 备份先于迁移与恢复；恢复前先校验备份完整性、再把当前库另存为 `pre-restore-*`。
- 不覆盖用户已有文件、不清空旧库、不删除 `docs/api.md` / `linux/` / `.bak-*`；每日备份的轮转只删除本程序生成的 `shidang-*.db`。
- 零第三方依赖；不引入对象存储或外部数据库服务。

## 5. 兼容性边界

- 47 条路由与 JSON 字段保持向后兼容：`VideoJson` 仅追加 `originalUrl / tags / firstSeenAt / licenseStatus / modelVersion`，不删改原字段。
- 旧库首次打开自动升级到 v2；升不动时事务回滚并保留迁移前备份，日志写 `Log.Warn`，`VideoStore.Ready=false`，不影响主程序其余功能。
