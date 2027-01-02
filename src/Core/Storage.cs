// Day 4: SQLite schema migration, transaction, backup/restore, integrity, FTS5 and file storage helpers.
// C# 7.3 / zero dependencies. Migration is additive and never drops old rows or files.
using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace ShiDang
{
    internal static class Storage
    {
        public const int SchemaVersion = 2;
        public const string BackupSubdir = "backups";
        public const string MediaSubdir = "media";
        const int MaxBackups = 8;

        public static string Sha256File(string path)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return "";
            using (var sha = SHA256.Create())
            using (var fs = File.OpenRead(path))
                return BitConverter.ToString(sha.ComputeHash(fs)).Replace("-", "").ToLowerInvariant();
        }

        public static string BackupDb(string dbPath, string tag)
        {
            if (string.IsNullOrEmpty(dbPath) || !File.Exists(dbPath)) return "";
            try
            {
                var dir = Path.Combine(Path.GetDirectoryName(dbPath), BackupSubdir);
                Directory.CreateDirectory(dir);
                var safe = (tag ?? "manual").Replace(' ', '-').Replace(':', '-').Replace('/', '-').Replace('\\', '-');
                var target = Path.Combine(dir, "shidang-" + safe + ".db");
                File.Copy(dbPath, target, true);
                return target;
            }
            catch (Exception ex) { Log.Warn("数据库备份失败：" + ex.Message); return ""; }
        }

        public static void DailyBackup(string dbPath)
        {
            if (string.IsNullOrEmpty(dbPath) || !File.Exists(dbPath)) return;
            var dir = Path.Combine(Path.GetDirectoryName(dbPath), BackupSubdir);
            var today = Path.Combine(dir, "shidang-" + DateTime.Now.ToString("yyyyMMdd") + ".db");
            if (File.Exists(today)) return;
            BackupDb(dbPath, DateTime.Now.ToString("yyyyMMdd"));
            PruneBackups(dir);
        }

        static void PruneBackups(string dir)
        {
            try
            {
                if (!Directory.Exists(dir)) return;
                var files = new List<string>(Directory.GetFiles(dir, "shidang-*.db"));
                if (files.Count <= MaxBackups) return;
                files.Sort(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < files.Count - MaxBackups; i++)
                {
                    try { File.Delete(files[i]); } catch { }
                }
            }
            catch { }
        }

        public static string IntegrityCheck(SqliteDb db)
        {
            if (db == null) return "db_null";
            var rows = db.Query("PRAGMA integrity_check");
            return rows.Count > 0 && rows[0].Length > 0 ? rows[0][0] : "no_result";
        }

        public static int SchemaUserVersion(SqliteDb db)
        {
            var rows = db.Query("PRAGMA user_version");
            int v;
            return rows.Count > 0 && int.TryParse(rows[0][0], out v) ? v : 0;
        }

        static bool ColumnExists(SqliteDb db, string table, string col)
        {
            var rows = db.Query("PRAGMA table_info(" + table + ")");
            for (int i = 0; i < rows.Count; i++)
                if (rows[i].Length > 1 && rows[i][1].Equals(col, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        public static bool FtsReady;

        // Runs once on startup; additive migration + backup + FTS5 attempt.
        public static void Migrate(SqliteDb db, string dbPath)
        {
            if (db == null) return;
            int ver = SchemaUserVersion(db);
            if (ver < SchemaVersion)
            {
                BackupDb(dbPath, "pre-v" + SchemaVersion + "-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"));
                db.Exec("BEGIN IMMEDIATE");
                try
                {
                    // v2 columns on Videos (all nullable -> zero impact on existing rows)
                    var cols = new[]
                    {
                        "OriginalUrl TEXT", "Tags TEXT", "FirstSeenAt TEXT",
                        "LicenseStatus TEXT", "ModelVersion TEXT"
                    };
                    foreach (var c in cols)
                    {
                        var name = c.Split(' ')[0];
                        if (!ColumnExists(db, "Videos", name))
                            db.Exec("ALTER TABLE Videos ADD COLUMN " + c);
                    }
                    // 13-domain schema: 4 existing + 9 new tables/views
                    db.Exec(@"CREATE TABLE IF NOT EXISTS VideoRelations(
                        Id TEXT PRIMARY KEY, VideoId TEXT NOT NULL, RelatedVideoId TEXT NOT NULL,
                        RelationType TEXT NOT NULL, Confidence REAL, Source TEXT, ConfirmedByUser INTEGER,
                        Notes TEXT, CreatedAt TEXT, UpdatedAt TEXT)");
                    db.Exec("CREATE INDEX IF NOT EXISTS ix_rel_video ON VideoRelations(VideoId)");
                    db.Exec(@"CREATE TABLE IF NOT EXISTS VideoProjects(
                        Id TEXT PRIMARY KEY, Name TEXT NOT NULL, Description TEXT, CreatedAt TEXT, UpdatedAt TEXT)");
                    db.Exec(@"CREATE TABLE IF NOT EXISTS ProjectVideos(
                        ProjectId TEXT NOT NULL, VideoId TEXT NOT NULL, Notes TEXT, AddedAt TEXT,
                        PRIMARY KEY(ProjectId, VideoId))");
                    db.Exec("CREATE TABLE IF NOT EXISTS Favorites(VideoId TEXT PRIMARY KEY, CreatedAt TEXT)");
                    db.Exec("CREATE TABLE IF NOT EXISTS Tags(Id TEXT PRIMARY KEY, Name TEXT NOT NULL UNIQUE, Category TEXT)");
                    db.Exec(@"CREATE TABLE IF NOT EXISTS VideoTags(
                        VideoId TEXT NOT NULL, TagId TEXT NOT NULL, Confidence REAL, AddedBy TEXT,
                        PRIMARY KEY(VideoId, TagId))");
                    db.Exec(@"CREATE TABLE IF NOT EXISTS SearchHistory(
                        Id TEXT PRIMARY KEY, Query TEXT, Channel TEXT, ResultCount INTEGER, CreatedAt TEXT)");
                    db.Exec(@"CREATE TABLE IF NOT EXISTS BackgroundTasks(
                        Id TEXT PRIMARY KEY, Kind TEXT, State TEXT, Payload TEXT, Error TEXT,
                        CreatedAt TEXT, UpdatedAt TEXT)");
                    db.Exec("CREATE TABLE IF NOT EXISTS UserConfig(Key TEXT PRIMARY KEY, Value TEXT, UpdatedAt TEXT)");
                    db.Exec(@"CREATE TABLE IF NOT EXISTS Platforms(
                        Id TEXT PRIMARY KEY, Name TEXT, CapabilitiesJson TEXT, AuthMode TEXT,
                        Status TEXT, UpdatedAt TEXT)");
                    db.Exec(@"CREATE TABLE IF NOT EXISTS Creators(
                        Id TEXT PRIMARY KEY, Platform TEXT, Name TEXT, PlatformCreatorId TEXT, UpdatedAt TEXT)");
                    // Status history is the existing VideoAvailability table; expose the canonical view name.
                    db.Exec(@"CREATE VIEW IF NOT EXISTS VideoStatusHistory AS
                        SELECT Id, VideoId, Status, CheckMethod, ErrorCode, CheckedAt AS ObservedAt, EvidenceId
                        FROM VideoAvailability");
                    db.Exec("PRAGMA user_version = " + SchemaVersion);
                    db.Exec("COMMIT");
                }
                catch
                {
                    try { db.Exec("ROLLBACK"); } catch { }
                    throw;
                }
            }
            TryInitFts(db);
            DailyBackup(dbPath);
        }

        static void TryInitFts(SqliteDb db)
        {
            FtsReady = false;
            var tokenizers = new[] { "trigram", "unicode61" };
            for (int i = 0; i < tokenizers.Length; i++)
            {
                try
                {
                    db.Exec("CREATE VIRTUAL TABLE IF NOT EXISTS VideosFts USING fts5(" +
                        "VideoId UNINDEXED, Title, Description, CreatorName, Tags, tokenize='" + tokenizers[i] + "')");
                    FtsReady = true;
                    return;
                }
                catch { }
            }
        }

        public static void FtsSync(SqliteDb db, string id, string title, string description, string creator, string tags)
        {
            if (!FtsReady) return;
            try
            {
                db.Exec("DELETE FROM VideosFts WHERE VideoId=?", id ?? "");
                db.Exec("INSERT INTO VideosFts(VideoId,Title,Description,CreatorName,Tags) VALUES(?,?,?,?,?)",
                    id ?? "", title ?? "", description ?? "", creator ?? "", tags ?? "");
            }
            catch (Exception ex) { Log.Warn("FTS 同步失败：" + ex.Message); FtsReady = false; }
        }

        public static List<string> FtsSearch(SqliteDb db, string q)
        {
            var result = new List<string>();
            if (!FtsReady || string.IsNullOrEmpty(q) || q.Trim().Length < 3) return result;
            try
            {
                var phrase = "\"" + q.Trim().Replace("\"", "\"\"") + "\"";
                var rows = db.Query("SELECT VideoId FROM VideosFts WHERE VideosFts MATCH ? LIMIT 500", phrase);
                for (int i = 0; i < rows.Count; i++)
                    if (rows[i].Length > 0 && rows[i][0].Length > 0) result.Add(rows[i][0]);
            }
            catch { }
            return result;
        }

        public static List<string[]> DuplicateAssets(SqliteDb db)
        {
            try { return db.Query("SELECT SHA256, COUNT(*) FROM Assets WHERE SHA256<>'' GROUP BY SHA256 HAVING COUNT(*)>1"); }
            catch { return new List<string[]>(); }
        }

        public static bool RestoreBackup(string dbPath, string backupPath)
        {
            if (string.IsNullOrEmpty(dbPath) || string.IsNullOrEmpty(backupPath) || !File.Exists(backupPath)) return false;
            try
            {
                using (var check = new SqliteDb(backupPath))
                    if (IntegrityCheck(check) != "ok") return false;
                BackupDb(dbPath, "pre-restore-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"));
                File.Copy(backupPath, dbPath, true);
                return true;
            }
            catch (Exception ex) { Log.Warn("数据库恢复失败：" + ex.Message); return false; }
        }
    }
}
