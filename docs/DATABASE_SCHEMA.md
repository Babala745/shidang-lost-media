# 数据库结构（DATABASE_SCHEMA）

> Day 4 交付。实现：`src/VideoArch.cs`（`SqliteDb` / `VideoStore`）、`src/Core/Storage.cs`（迁移、事务、备份、恢复、完整性、FTS5、去重）。
> 引擎：系统 `winsqlite3.dll`（P/Invoke，零 NuGet）；库文件 `<data>/video/shidang.db`；`PRAGMA user_version = 2`。

## 1. 13 个域与表映射

| # | 域 | 表 / 视图 | 状态 |
|---|---|---|---|
| 1 | 视频资料 | `Videos`（v2 追加 5 列） | 已有 + 扩展 |
| 2 | 视频平台 | `Platforms` | v2 新建 |
| 3 | 视频作者 | `Creators` | v2 新建 |
| 4 | 视频资产 | `Assets` | 已有 |
| 5 | 视频状态历史 | `VideoAvailability` + 视图 `VideoStatusHistory` | 已有 + 视图 |
| 6 | 视频关联关系 | `VideoRelations` | v2 新建 |
| 7 | 考古证据 | `Evidence` | 已有 |
| 8 | 研究项目 | `VideoProjects` + `ProjectVideos` | v2 新建 |
| 9 | 收藏夹 | `Favorites` | v2 新建 |
| 10 | 标签 | `Tags` + `VideoTags` | v2 新建 |
| 11 | 搜索历史 | `SearchHistory` | v2 新建 |
| 12 | 后台任务 | `BackgroundTasks` | v2 新建 |
| 13 | 用户配置 | `UserConfig` | v2 新建 |

辅助：`VideosFts`（FTS5 虚拟表，可选）、`ix_videos_pid`、`ix_rel_video` 索引。

## 2. v2 关键列定义

```sql
ALTER TABLE Videos ADD COLUMN OriginalUrl TEXT;
ALTER TABLE Videos ADD COLUMN Tags TEXT;
ALTER TABLE Videos ADD COLUMN FirstSeenAt TEXT;
ALTER TABLE Videos ADD COLUMN LicenseStatus TEXT;
ALTER TABLE Videos ADD COLUMN ModelVersion TEXT;
-- 原 14 列与所有旧行完全保留
```

其他新表均以 `CREATE TABLE IF NOT EXISTS` 建立，见 `src/Core/Storage.cs:90-135`。

## 3. 迁移、事务、回滚、备份

- **触发**：`VideoStore` 构造时先 `InitSchema()` 再 `Storage.Migrate(_db, dbPath)`；仅当 `PRAGMA user_version < 2` 执行。
- **备份**：改动前复制 `shidang.db` 到 `<data>/video/backups/shidang-pre-v2-<YYYYMMDD-HHmmss>.db`。
- **事务**：`BEGIN IMMEDIATE` → 所有 `ALTER/CREATE` → `PRAGMA user_version = 2` → `COMMIT`；异常 `ROLLBACK`，保留备份与旧库。
- **日常备份**：每日首次打开复制 `shidang-<YYYYMMDD>.db`，最多保留 8 份（只清理本程序创建的 `shidang-*.db`）。
- **恢复**：`Storage.RestoreBackup(dbPath, backupPath)` 先对备份做 `PRAGMA integrity_check`，通过后再把当前库备份为 `pre-restore-*` 并覆盖恢复；**绝不删除用户目录或其他文件**。
- **完整性**：`PRAGMA integrity_check`（selftest 断言 `ok`）；重复资产按 `Assets.SHA256` 分组检测。

## 4. FTS5 与中文检索

`TryInitFts` 依次尝试 `tokenize='trigram'`（适合中文子串）与 `unicode61`；若系统 `winsqlite3.dll` 不含 FTS5 则 `FtsReady=false`，`List` 继续使用原有 `LIKE ... ESCAPE '\'` 路径（保持 `%` / `_` 按字面匹配）。`FtsSync` 在每次 Upsert 后同步标题/描述/作者/标签；`FtsSearch` 对 <3 字查询直接回落 LIKE。

## 5. 验收证据（69 checks）

- `schema v2 migrated`：`SchemaVersion()==2 && Integrity()=="ok"`
- `fts chinese search`（FTS5 可用时）：中文短语命中
- `backup created`：备份文件存在
- `duplicate asset detected`：两条相同 SHA-256 资产识别出 1 组
- `relation roundtrip` / `license roundtrip` / `favorite roundtrip` / `config roundtrip`

实战冒烟：导入优酷链接 → `licenseStatus=Unknown, modelVersion=2.0, tags=测试,广告`；`media/download` 因 Unknown 被拒；`check` 带 `licenseStatus=UserProvided` 后许可变为 UserProvided 并通过许可闸门。
