using System.Data;
using System.IO;
using Microsoft.Data.Sqlite;

namespace SoundVault.App.Services;

/// <summary>音频扩展名白名单（扫描与拖拽共用一份）。</summary>
public static class AudioFormats
{
    public static readonly HashSet<string> Exts = new(StringComparer.OrdinalIgnoreCase)
    {
        ".wav", ".aif", ".aiff", ".mp3", ".flac", ".m4a", ".ogg", ".opus", ".wma"
    };

    public static bool IsAudio(string path) => Exts.Contains(Path.GetExtension(path));
}

/// <summary>索引里的一行文件记录（不依赖 UI）。</summary>
public sealed class FileRow
{
    public string Path { get; init; } = "";
    public string Dir { get; init; } = "";
    public string Name { get; init; } = "";
    public long Size { get; set; }
    public long Mtime { get; set; }
    public int SampleRate { get; set; }
    public int Channels { get; set; }
    public int Bits { get; set; }
    public double DurationMs { get; set; }
    public byte[]? Peaks { get; set; }
    public bool Ok { get; set; } = true;
    public bool Missing { get; set; }        // 索引里有、磁盘上没了（硬盘没插 / 文件被挪走）

    /// <summary>索引库缓存下来的 UCS 一级（B 批性能：避免每行重算）。</summary>
    public string UcsCat { get; set; } = "";

    /// <summary>索引库缓存下来的 UCS 二级。</summary>
    public string UcsSub { get; set; } = "";
}

/// <summary>
/// SQLite 索引库：只存"能从文件本身读出来的事实"（元信息 + 波形峰值），
/// 用户数据（评分/收藏/库列表）仍在 store.json，两者通过绝对路径关联。
/// 位置：%LocalAppData%\SoundVault\index.db
/// </summary>
/// <summary>索引库被另一个音匣实例占用（不能自愈，也不能重建）。</summary>
public sealed class IndexDbLockedException : Exception
{
    public IndexDbLockedException(string path)
        : base("索引库正被另一个音匣实例使用：" + path) { }
}

public sealed class IndexDb : IDisposable
{
    private const int SchemaVersion = 3;
    private readonly SqliteConnection _cn;
    private readonly object _gate = new();

    public string FilePath { get; }

    private IndexDb(SqliteConnection cn, string path)
    {
        _cn = cn;
        FilePath = path;
    }

    public static string DefaultPath
    {
        get
        {
            var dir = AppPaths.DataDir;   // 便携模式：exe 旁边的 data\
            Directory.CreateDirectory(dir);
            return Path.Combine(dir, "index.db");
        }
    }

    public static IndexDb Open(string? path = null)
    {
        path ??= DefaultPath;

        // ① 正常打开
        try { return OpenCore(path); }
        catch (Exception ex) { Log.Warn("索引库", "首次打开失败，准备自愈", ex); }

        // ② 先判断"是不是被另一个音匣占着"：这种情况绝不能删 WAL / 改名，那是别人的库
        if (IsFileLocked(path))
        {
            Log.Warn("索引库", "索引库被另一个进程占用，放弃自愈（避免破坏对方正在用的库）");
            throw new IndexDbLockedException(path);
        }

        // ③ 自愈第一招：上次进程被强杀会留下 WAL/SHM，清掉再试
        try
        {
            SqliteConnection.ClearAllPools();
            TryDelete(path + "-wal");
            TryDelete(path + "-shm");
            return OpenCore(path);
        }
        catch (Exception ex) { Log.Warn("索引库", "清 WAL 后仍打不开，准备重建", ex); }

        // ③ 自愈第二招：把坏库改名留档，重建空库（索引可重建；评分/标签在 store.json 与库表里）
        try
        {
            SqliteConnection.ClearAllPools();
            string bak = path + ".broken-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
            if (File.Exists(path)) File.Move(path, bak, overwrite: false);
            TryDelete(path + "-wal");
            TryDelete(path + "-shm");
            Log.Warn("索引库", "索引库损坏，旧库已留档为 " + Path.GetFileName(bak) + "，将重建索引");
            return OpenCore(path);
        }
        catch (Exception ex) { Log.Error("索引库", "重建也失败：" + ex.Message); throw; }
    }

    /// <summary>库文件是否正被别的进程独占（多半是另一个音匣实例）。</summary>
    public static bool IsFileLocked(string path)
    {
        if (!File.Exists(path)) return false;

        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            return false;
        }
        catch (IOException) { return true; }
        catch { return false; }
    }
    private static IndexDb OpenCore(string path)
    {
        var cs = new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared,
            Pooling = true
        }.ToString();

        var cn = new SqliteConnection(cs);
        cn.Open();
        var db = new IndexDb(cn, path);
        db.Init();
        return db;
    }

    private static void TryDelete(string file)
    {
        try { if (File.Exists(file)) File.Delete(file); } catch { }
    }

    private void Init()
    {
        Exec("PRAGMA journal_mode=WAL;");
        Exec("PRAGMA synchronous=NORMAL;");
        Exec("PRAGMA temp_store=MEMORY;");
        Exec("""
            CREATE TABLE IF NOT EXISTS meta(key TEXT PRIMARY KEY, value TEXT);
            CREATE TABLE IF NOT EXISTS files(
                id     INTEGER PRIMARY KEY,
                lib    TEXT NOT NULL,
                dir    TEXT NOT NULL,
                name   TEXT NOT NULL,
                path   TEXT NOT NULL UNIQUE,
                ext    TEXT NOT NULL,
                size   INTEGER NOT NULL,
                mtime  INTEGER NOT NULL,
                sr     INTEGER NOT NULL DEFAULT 0,
                ch     INTEGER NOT NULL DEFAULT 0,
                bits   INTEGER NOT NULL DEFAULT 0,
                dur    REAL    NOT NULL DEFAULT 0,
                peaks  BLOB,
                ok     INTEGER NOT NULL DEFAULT 1,
                missing INTEGER NOT NULL DEFAULT 0
            );
            CREATE INDEX IF NOT EXISTS ix_files_lib     ON files(lib);
            CREATE INDEX IF NOT EXISTS ix_files_lib_dir ON files(lib, dir);
            CREATE INDEX IF NOT EXISTS ix_files_name    ON files(name);

            -- v0.6 组织层：标签与保存的查询（智能文件夹）
            CREATE TABLE IF NOT EXISTS tags(
                id    INTEGER PRIMARY KEY,
                name  TEXT NOT NULL UNIQUE COLLATE NOCASE
            );
            CREATE TABLE IF NOT EXISTS asset_tags(
                path    TEXT NOT NULL,
                tag_id  INTEGER NOT NULL,
                PRIMARY KEY(path, tag_id)
            );
            CREATE INDEX IF NOT EXISTS ix_asset_tags_tag  ON asset_tags(tag_id);
            CREATE INDEX IF NOT EXISTS ix_asset_tags_path ON asset_tags(path);

            -- 1.0.4.5 语义向量（int8 量化）：100 万条 ≈ 512 MB
            CREATE TABLE IF NOT EXISTS emb(
                path  TEXT PRIMARY KEY,
                model TEXT NOT NULL,
                ver   INTEGER NOT NULL,
                dim   INTEGER NOT NULL,
                vec   BLOB NOT NULL,
                scale REAL NOT NULL
            );
            CREATE INDEX IF NOT EXISTS ix_emb_model ON emb(model, ver);

            -- 编码队列：prio 越小越先做（0 = 刚导入 / 收藏）
            CREATE TABLE IF NOT EXISTS emb_queue(
                path  TEXT PRIMARY KEY,
                prio  INTEGER NOT NULL DEFAULT 5,
                added INTEGER NOT NULL DEFAULT 0
            );
            CREATE INDEX IF NOT EXISTS ix_emb_queue_prio ON emb_queue(prio, added);

            -- 杂项：模型版本、IVF 配置、失败计数
            CREATE TABLE IF NOT EXISTS emb_meta(
                k TEXT PRIMARY KEY,
                v TEXT
            );

            CREATE TABLE IF NOT EXISTS saved_queries(
                id     INTEGER PRIMARY KEY,
                name   TEXT NOT NULL UNIQUE COLLATE NOCASE,
                query  TEXT NOT NULL,
                ord    INTEGER NOT NULL DEFAULT 0
            );

            -- v1.0.4.3：用户手填的元数据（UCS 覆盖 + 描述）。只写索引库，不碰音频文件
            CREATE TABLE IF NOT EXISTS file_meta(
                path     TEXT PRIMARY KEY,
                ucs_cat  TEXT NOT NULL DEFAULT '',
                ucs_sub  TEXT NOT NULL DEFAULT '',
                descr    TEXT NOT NULL DEFAULT ''
            );
            """);

        // 老库补列（v3：missing）
        try
        {
            bool hasMissing = false;
            lock (_gate)
            {
                using var cmd = _cn.CreateCommand();
                cmd.CommandText = "PRAGMA table_info(files);";
                using var r = cmd.ExecuteReader();
                while (r.Read()) if (string.Equals(r.GetString(1), "missing", StringComparison.OrdinalIgnoreCase)) hasMissing = true;
            }
            if (!hasMissing) Exec("ALTER TABLE files ADD COLUMN missing INTEGER NOT NULL DEFAULT 0;");
        }
        catch { /* 补列失败不拦启动，读的时候按 0 处理 */ }

        // v1.0.4.3：标签的颜色 / 分组 / 排序（SuperTag 面板用）
        try
        {
            bool hasColor = false, hasGrp = false, hasOrd = false;
            lock (_gate)
            {
                using var cmd = _cn.CreateCommand();
                cmd.CommandText = "PRAGMA table_info(tags);";
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    string col = r.GetString(1);
                    if (string.Equals(col, "color", StringComparison.OrdinalIgnoreCase)) hasColor = true;
                    if (string.Equals(col, "grp", StringComparison.OrdinalIgnoreCase)) hasGrp = true;
                    if (string.Equals(col, "ord", StringComparison.OrdinalIgnoreCase)) hasOrd = true;
                }
            }
            if (!hasColor) Exec("ALTER TABLE tags ADD COLUMN color TEXT NOT NULL DEFAULT '';");
            if (!hasGrp) Exec("ALTER TABLE tags ADD COLUMN grp TEXT NOT NULL DEFAULT '';");
            if (!hasOrd) Exec("ALTER TABLE tags ADD COLUMN ord INTEGER NOT NULL DEFAULT 0;");
        }
        catch { /* 补列失败不拦启动 */ }
        var v = ScalarLong("SELECT CAST(value AS INTEGER) FROM meta WHERE key='schema';");
        if (v != SchemaVersion)
            Exec($"INSERT INTO meta(key,value) VALUES('schema','{SchemaVersion}') ON CONFLICT(key) DO UPDATE SET value=excluded.value;");
    }


    // ── 语义向量（1.0.4.5）─────────────────────────────────

    public int EmbEnqueue(IEnumerable<string> paths, int prio)
    {
        var list = paths.Where(p => !string.IsNullOrEmpty(p))
                        .Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        if (list.Count == 0) return 0;

        int added = 0;
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

        lock (_gate)
        {
            using var tx = _cn.BeginTransaction();
            using var cmd = _cn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText =
                "INSERT INTO emb_queue(path, prio, added) VALUES($p, $prio, $at) " +
                "ON CONFLICT(path) DO UPDATE SET prio = MIN(prio, $prio);";

            var pp = cmd.CreateParameter(); pp.ParameterName = "$p"; cmd.Parameters.Add(pp);
            var pq = cmd.CreateParameter(); pq.ParameterName = "$prio"; cmd.Parameters.Add(pq);
            var pa = cmd.CreateParameter(); pa.ParameterName = "$at"; cmd.Parameters.Add(pa);

            foreach (var path in list)
            {
                pp.Value = path;
                pq.Value = prio;
                pa.Value = now;
                cmd.ExecuteNonQuery();
                added++;
            }

            tx.Commit();
        }

        return added;
    }

    public int EmbPending() => (int)ScalarLong("SELECT COUNT(*) FROM emb_queue;");

    public int EmbCount(string model, int ver) =>
        (int)ScalarLong("SELECT COUNT(*) FROM emb WHERE model=$m AND ver=$v;", ("$m", model), ("$v", ver));

    public List<string> EmbTake(int limit)
    {
        var list = new List<string>();

        lock (_gate)
        {
            using var cmd = _cn.CreateCommand();
            cmd.CommandText = "SELECT path FROM emb_queue ORDER BY prio ASC, added ASC LIMIT $n;";
            cmd.Parameters.AddWithValue("$n", Math.Max(1, limit));

            using var r = cmd.ExecuteReader();

            while (r.Read()) list.Add(r.GetString(0));
        }

        return list;
    }

    public void EmbSave(string path, string model, int ver, int dim, byte[] vec, double scale)
    {
        lock (_gate)
        {
            using var tx = _cn.BeginTransaction();
            using var cmd = _cn.CreateCommand();
            cmd.Transaction = tx;

            cmd.CommandText =
                "INSERT INTO emb(path, model, ver, dim, vec, scale) VALUES($p,$m,$v,$d,$b,$s) " +
                "ON CONFLICT(path) DO UPDATE SET model=$m, ver=$v, dim=$d, vec=$b, scale=$s;";

            cmd.Parameters.AddWithValue("$p", path);
            cmd.Parameters.AddWithValue("$m", model);
            cmd.Parameters.AddWithValue("$v", ver);
            cmd.Parameters.AddWithValue("$d", dim);
            cmd.Parameters.AddWithValue("$b", vec);
            cmd.Parameters.AddWithValue("$s", scale);
            cmd.ExecuteNonQuery();

            cmd.Parameters.Clear();
            cmd.CommandText = "DELETE FROM emb_queue WHERE path=$p;";
            cmd.Parameters.AddWithValue("$p", path);
            cmd.ExecuteNonQuery();

            tx.Commit();
        }
    }

    /// <summary>取一个文件已存的向量（int8 反量化回 float）。没有就返回 null。</summary>
    public float[]? EmbGet(string path, string model, int ver)
    {
        lock (_gate)
        {
            using var cmd = _cn.CreateCommand();
            cmd.CommandText = "SELECT dim, vec, scale FROM emb WHERE path=$p AND model=$m AND ver=$v;";
            cmd.Parameters.AddWithValue("$p", path);
            cmd.Parameters.AddWithValue("$m", model);
            cmd.Parameters.AddWithValue("$v", ver);

            using var r = cmd.ExecuteReader();
            if (!r.Read()) return null;

            int dim = r.GetInt32(0);
            var bytes = (byte[])r.GetValue(1);
            double scale = r.GetDouble(2);
            var v = new float[Math.Min(dim, bytes.Length)];

            for (int i = 0; i < v.Length; i++) v[i] = (float)((sbyte)bytes[i] * scale);

            return v;
        }
    }

    /// <summary>emb_meta 的键值（状态机用：semantic_state / 进度等）。</summary>
    public string? EmbMetaGet(string key)
    {
        lock (_gate)
        {
            using var cmd = _cn.CreateCommand();
            cmd.CommandText = "SELECT v FROM emb_meta WHERE k=$k;";
            cmd.Parameters.AddWithValue("$k", key);
            return cmd.ExecuteScalar() as string;
        }
    }

    public void EmbMetaSet(string key, string value)
    {
        lock (_gate)
        {
            using var cmd = _cn.CreateCommand();
            cmd.CommandText = "INSERT INTO emb_meta(k,v) VALUES($k,$v) ON CONFLICT(k) DO UPDATE SET v=$v;";
            cmd.Parameters.AddWithValue("$k", key);
            cmd.Parameters.AddWithValue("$v", value);
            cmd.ExecuteNonQuery();
        }
    }

    /// <summary>缺向量的文件数（只数不排队，界面显示"待建立 N"用）。</summary>
    public int EmbMissingCount() => (int)ScalarLong("SELECT COUNT(*) FROM files f LEFT JOIN emb e ON e.path = f.path WHERE e.path IS NULL;");

    /// <summary>库里有、但还没有向量的文件（全量后台索引时排进队列）。</summary>
    public List<string> EmbMissingAll()
    {
        var list = new List<string>();

        lock (_gate)
        {
            using var cmd = _cn.CreateCommand();
            cmd.CommandText = "SELECT f.path FROM files f LEFT JOIN emb e ON e.path = f.path WHERE e.path IS NULL LIMIT 2000000;";

            using var r = cmd.ExecuteReader();

            while (r.Read()) list.Add(r.GetString(0));
        }

        return list;
    }

    public void EmbDrop(string path)
    {
        lock (_gate)
        {
            using var cmd = _cn.CreateCommand();
            cmd.CommandText = "DELETE FROM emb_queue WHERE path=$p;";
            cmd.Parameters.AddWithValue("$p", path);
            cmd.ExecuteNonQuery();
        }
    }

    public void EmbDropPrefix(string prefix)
    {
        lock (_gate)
        {
            using var cmd = _cn.CreateCommand();
            cmd.CommandText = "DELETE FROM emb WHERE path LIKE $p; DELETE FROM emb_queue WHERE path LIKE $p;";
            cmd.Parameters.AddWithValue("$p", prefix + "%");
            cmd.ExecuteNonQuery();
        }
    }

    /// <summary>取全部向量（检索时整表扫；百万级约 512 MB，按需再上 IVF 分页）。</summary>
    public List<(string Path, byte[] Vec, double Scale)> EmbAll(string model, int ver)
    {
        var list = new List<(string, byte[], double)>();

        lock (_gate)
        {
            using var cmd = _cn.CreateCommand();
            cmd.CommandText = "SELECT path, vec, scale FROM emb WHERE model=$m AND ver=$v;";
            cmd.Parameters.AddWithValue("$m", model);
            cmd.Parameters.AddWithValue("$v", ver);

            using var r = cmd.ExecuteReader();

            while (r.Read())
                list.Add((r.GetString(0), (byte[])r.GetValue(1), r.GetDouble(2)));
        }

        return list;
    }

    // ── 底层辅助 ────────────────────────────────────────────
    private void Exec(string sql)
    {
        lock (_gate)
        {
            using var cmd = _cn.CreateCommand();
            cmd.CommandText = sql;
            cmd.ExecuteNonQuery();
        }
    }

    private long ScalarLong(string sql, params (string, object?)[] args)
    {
        lock (_gate)
        {
            using var cmd = _cn.CreateCommand();
            cmd.CommandText = sql;
            foreach (var (k, v) in args) cmd.Parameters.AddWithValue(k, v ?? DBNull.Value);
            var r = cmd.ExecuteScalar();
            return r is null or DBNull ? 0 : Convert.ToInt64(r);
        }
    }

    // ── 查询 ────────────────────────────────────────────────
    /// <summary>库里每个子文件夹的文件数（侧栏与文件夹卡片用）。</summary>
    public List<(string Dir, int Count)> FolderCounts(string lib)
    {
        var list = new List<(string, int)>();
        lock (_gate)
        {
            using var cmd = _cn.CreateCommand();
            cmd.CommandText = "SELECT dir, COUNT(*) FROM files WHERE lib=$lib GROUP BY dir ORDER BY dir;";
            cmd.Parameters.AddWithValue("$lib", lib);
            using var r = cmd.ExecuteReader();
            while (r.Read()) list.Add((r.GetString(0), r.GetInt32(1)));
        }
        return list;
    }

    public int CountUnder(string lib) =>
        (int)ScalarLong("SELECT COUNT(*) FROM files WHERE lib=$lib;", ("$lib", lib));

    public int CountInDir(string dir) =>
        (int)ScalarLong("SELECT COUNT(*) FROM files WHERE dir=$dir;", ("$dir", dir));

    /// <summary>某一层文件夹里的音频文件。</summary>
    public List<FileRow> FilesInDir(string dir) =>
        Query("SELECT path,dir,name,size,mtime,sr,ch,bits,dur,peaks,ok,missing,ucs_cat,ucs_sub FROM files WHERE dir=$p ORDER BY path;",
              ("$p", dir));

    /// <summary>
    /// 按路径批量取（v1.0.4：群组里手动收集的路径，可以跨库，不能再依赖"当前库"）。
    /// 一次 IN 最多 400 个，避免 SQLite 参数上限。
    /// </summary>
    public List<FileRow> FilesByPaths(IEnumerable<string> paths)
    {
        var list = paths.Where(p => !string.IsNullOrWhiteSpace(p))
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .ToList();
        var rows = new List<FileRow>();

        for (int i = 0; i < list.Count; i += 400)
        {
            var chunk = list.GetRange(i, Math.Min(400, list.Count - i));
            var marks = string.Join(",", chunk.Select((_, k) => "$p" + k));
            var args = chunk.Select((p, k) => ("$p" + k, (object?)p)).ToArray();
            rows.AddRange(Query(
                $"SELECT path,dir,name,size,mtime,sr,ch,bits,dur,peaks,ok,missing,ucs_cat,ucs_sub FROM files WHERE path IN ({marks}) ORDER BY path;",
                args));
        }

        return rows;
    }

    /// <summary>整个库（递归）的音频文件。</summary>
    public List<FileRow> FilesUnder(string lib) =>
        Query("SELECT path,dir,name,size,mtime,sr,ch,bits,dur,peaks,ok,missing,ucs_cat,ucs_sub FROM files WHERE lib=$p ORDER BY path;",
              ("$p", lib));

    /// <summary>全部库的音效（快捷入口「全部音效」用）。</summary>
    public List<FileRow> FilesAll() =>
        Query("SELECT path,dir,name,size,mtime,sr,ch,bits,dur,peaks,ok,missing,ucs_cat,ucs_sub FROM files ORDER BY path;");

    /// <summary>全部库最近导入。</summary>
    public List<FileRow> FilesRecentAll(int limit) =>
        Query("SELECT path,dir,name,size,mtime,sr,ch,bits,dur,peaks,ok,missing,ucs_cat,ucs_sub FROM files " +
              "ORDER BY mtime DESC, path LIMIT $n;", ("$n", limit));

    /// <summary>最近导入：按文件修改时间倒序（拖动导入后 mtime 通常就是下载/复制的时间）。</summary>
    public List<FileRow> FilesRecent(string lib, int limit) =>
        Query("SELECT path,dir,name,size,mtime,sr,ch,bits,dur,peaks,ok,missing,ucs_cat,ucs_sub FROM files WHERE lib=$p " +
              "ORDER BY mtime DESC, path LIMIT $n;",
              ("$p", lib), ("$n", limit));

    /// <summary>深度模式：某文件夹及其所有子文件夹。</summary>
    public List<FileRow> FilesUnderDir(string dir)
    {
        var prefix = dir.EndsWith('\\') ? dir : dir + "\\";
        return Query("SELECT path,dir,name,size,mtime,sr,ch,bits,dur,peaks,ok,missing,ucs_cat,ucs_sub FROM files " +
                     "WHERE dir=$p OR dir LIKE $like ESCAPE '~' ORDER BY path;",
                     ("$p", dir), ("$like", EscapeLike(prefix) + "%"));
    }

    private static string EscapeLike(string s) => s.Replace("~", "~~").Replace("%", "~%").Replace("_", "~_");

    private List<FileRow> Query(string sql, params (string, object?)[] args)
    {
        var list = new List<FileRow>();
        lock (_gate)
        {
            using var cmd = _cn.CreateCommand();
            cmd.CommandText = sql;
            foreach (var (k, v) in args) cmd.Parameters.AddWithValue(k, v ?? DBNull.Value);
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                list.Add(new FileRow
                {
                    Path = r.GetString(0),
                    Dir = r.GetString(1),
                    Name = r.GetString(2),
                    Size = r.GetInt64(3),
                    Mtime = r.GetInt64(4),
                    SampleRate = r.GetInt32(5),
                    Channels = r.GetInt32(6),
                    Bits = r.GetInt32(7),
                    DurationMs = r.GetDouble(8),
                    Peaks = r.IsDBNull(9) ? null : (byte[])r[9],
                    Ok = r.GetInt32(10) != 0,
                      Missing = r.FieldCount > 11 && r.GetInt32(11) != 0,
                    UcsCat = r.FieldCount > 12 && !r.IsDBNull(12) ? r.GetString(12) : "",
                    UcsSub = r.FieldCount > 13 && !r.IsDBNull(13) ? r.GetString(13) : ""
                });
            }
        }
        return list;
    }

    /// <summary>增量扫描用：库里已有文件的 (路径 → 大小/修改时间)，用于跳过没变的文件。</summary>
    public Dictionary<string, (long Size, long Mtime)> Stamps(string lib)
    {
        var map = new Dictionary<string, (long, long)>(StringComparer.OrdinalIgnoreCase);
        lock (_gate)
        {
            using var cmd = _cn.CreateCommand();
            cmd.CommandText = "SELECT path,size,mtime FROM files WHERE lib=$lib;";
            cmd.Parameters.AddWithValue("$lib", lib);
            using var r = cmd.ExecuteReader();
            while (r.Read()) map[r.GetString(0)] = (r.GetInt64(1), r.GetInt64(2));
        }
        return map;
    }

    /// <summary>P2：还有多少文件缺波形（ok 且没丢的文件）。</summary>
    /// <summary>这个库里已经补好波形的文件数（用于"库里已完成 76%"这类进度文案）。</summary>
    public int PeaksDoneCount(string lib)
    {
        lock (_gate)
        {
            using var cmd = _cn.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*) FROM files WHERE lib=$lib AND peaks IS NOT NULL AND ok=1 AND missing=0;";
            cmd.Parameters.AddWithValue("$lib", lib);
            return Convert.ToInt32(cmd.ExecuteScalar() ?? 0);
        }
    }
    public int PeaksMissingCount(string lib)
    {
        lock (_gate)
        {
            using var cmd = _cn.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*) FROM files WHERE lib=$lib AND peaks IS NULL AND ok=1 AND missing=0;";
            cmd.Parameters.AddWithValue("$lib", lib);
            return Convert.ToInt32(cmd.ExecuteScalar() ?? 0);
        }
    }

    /// <summary>P2：取一批缺波形的路径，交给后台补齐。</summary>
    public List<string> PeaksMissing(string lib, int limit)
    {
        var list = new List<string>(limit);
        lock (_gate)
        {
            using var cmd = _cn.CreateCommand();
            cmd.CommandText = "SELECT path FROM files WHERE lib=$lib AND peaks IS NULL AND ok=1 AND missing=0 LIMIT $n;";
            cmd.Parameters.AddWithValue("$lib", lib);
            cmd.Parameters.AddWithValue("$n", limit);
            using var r = cmd.ExecuteReader();
            while (r.Read()) list.Add(r.GetString(0));
        }
        return list;
    }

    /// <summary>P2：一批波形写回（一个事务）。</summary>
    /// <summary>按路径批量取峰值（补完波形后只刷新看得见的那几张卡，不用整库重建）。</summary>
    public Dictionary<string, byte[]> PeaksFor(IEnumerable<string> paths)
    {
        var result = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        var list = paths.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (list.Count == 0) return result;

        lock (_gate)
        {
            for (int start = 0; start < list.Count; start += 800)
            {
                var chunk = list.GetRange(start, Math.Min(800, list.Count - start));
                var sql = "SELECT path, peaks FROM files WHERE peaks IS NOT NULL AND path IN (" +
                          string.Join(",", chunk.Select((_, i) => "$p" + i)) + ")";
                using var cmd = _cn.CreateCommand();
                cmd.CommandText = sql;
                for (int i = 0; i < chunk.Count; i++) cmd.Parameters.AddWithValue("$p" + i, chunk[i]);
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    if (r.IsDBNull(1)) continue;
                    result[r.GetString(0)] = (byte[])r.GetValue(1);
                }
            }
        }
        return result;
    }
    public void SetPeaks(IReadOnlyDictionary<string, byte[]?> peaks)
    {
        if (peaks.Count == 0) return;
        lock (_gate)
        {
            using var tx = _cn.BeginTransaction();
            using var cmd = _cn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "UPDATE files SET peaks=$p WHERE path=$path;";
            var pp = cmd.Parameters.Add("$p", SqliteType.Blob);
            var pt = cmd.Parameters.Add("$path", SqliteType.Text);
            foreach (var kv in peaks)
            {
                pp.Value = (object?)kv.Value ?? DBNull.Value;
                pt.Value = kv.Key;
                cmd.ExecuteNonQuery();
            }
            tx.Commit();
        }
    }

    // ── UCS 分类缓存（B 批性能优化）────────────────────────
    /// <summary>files 表补 ucs_cat / ucs_sub 两列（只补一次）。</summary>
    private void EnsureUcsColumns()
    {
        try
        {
            using var cmd = _cn.CreateCommand();
            cmd.CommandText = "PRAGMA table_info(files);";

            var has = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using (var r = cmd.ExecuteReader()) while (r.Read()) has.Add(r.GetString(1));

            if (!has.Contains("ucs_cat"))
            {
                using var a = _cn.CreateCommand();
                a.CommandText = "ALTER TABLE files ADD COLUMN ucs_cat TEXT;";
                a.ExecuteNonQuery();
            }

            if (!has.Contains("ucs_sub"))
            {
                using var b = _cn.CreateCommand();
                b.CommandText = "ALTER TABLE files ADD COLUMN ucs_sub TEXT;";
                b.ExecuteNonQuery();
            }

            using var idx = _cn.CreateCommand();
            idx.CommandText = "CREATE INDEX IF NOT EXISTS ix_files_ucs ON files(ucs_cat, ucs_sub);";
            idx.ExecuteNonQuery();
        }
        catch (Exception ex) { Services.Log.Warn("索引", "补 UCS 列失败", ex); }
    }

    /// <summary>批量写 UCS 分类（path → (cat, sub)）。</summary>
    public void SetUcsBatch(IReadOnlyDictionary<string, (string Cat, string Sub)> items)
    {
        if (items.Count == 0) return;

        lock (_gate)
        {
            EnsureUcsColumns();

            using var tx = _cn.BeginTransaction();
            using var cmd = _cn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "UPDATE files SET ucs_cat=$c, ucs_sub=$s WHERE path=$p;";

            var pc = cmd.Parameters.Add("$c", SqliteType.Text);
            var ps = cmd.Parameters.Add("$s", SqliteType.Text);
            var pp = cmd.Parameters.Add("$p", SqliteType.Text);

            foreach (var kv in items)
            {
                pc.Value = kv.Value.Cat ?? "";
                ps.Value = kv.Value.Sub ?? "";
                pp.Value = kv.Key;
                cmd.ExecuteNonQuery();
            }

            tx.Commit();
        }
    }

    /// <summary>UCS 一级/二级条数（一条 SQL，替代"全表读 + 逐行分类"）。</summary>
    public List<(string Cat, string Sub, int Count)> UcsCounts()
    {
        var list = new List<(string, string, int)>();

        lock (_gate)
        {
            EnsureUcsColumns();

            using var cmd = _cn.CreateCommand();
            cmd.CommandText = "SELECT COALESCE(ucs_cat,''), COALESCE(ucs_sub,''), COUNT(*) " +
                              "FROM files GROUP BY 1, 2;";

            using var r = cmd.ExecuteReader();
            while (r.Read()) list.Add((r.GetString(0), r.GetString(1), r.GetInt32(2)));
        }

        return list;
    }

    /// <summary>按 UCS 一级/二级取行（和树上的计数同源，避免"数了 13 条却筛出 0 条"）。</summary>
    public List<FileRow> FilesByUcs(string cat, string? sub)
    {
        const string cols = "path,dir,name,size,mtime,sr,ch,bits,dur,peaks,ok,missing,ucs_cat,ucs_sub";

        var list = sub is null
            ? Query("SELECT " + cols + " FROM files WHERE COALESCE(ucs_cat,'')=$c ORDER BY path;", ("$c", cat))
            : Query("SELECT " + cols + " FROM files WHERE COALESCE(ucs_cat,'')=$c AND COALESCE(ucs_sub,'')=$s ORDER BY path;",
                    ("$c", cat), ("$s", sub));

        Log.Info("UCS", $"FilesByUcs cat=[{cat}] sub=[{sub ?? "(null)"}] → {list.Count} 行");

        return list;
    }
    /// <summary>还没写 UCS 的行数（诊断用）。</summary>
    public int UcsNullCount()
    {
        lock (_gate)
        {
            EnsureUcsColumns();
            using var cmd = _cn.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*) FROM files WHERE ucs_cat IS NULL;";
            return Convert.ToInt32(cmd.ExecuteScalar() ?? 0);
        }
    }
    /// <summary>还没算过 UCS 的行（用于后台补齐）。</summary>
    public List<(string Path, string Name)> UcsMissing(int limit)
    {
        var list = new List<(string, string)>();

        lock (_gate)
        {
            EnsureUcsColumns();

            using var cmd = _cn.CreateCommand();
            cmd.CommandText = "SELECT path, name FROM files WHERE ucs_cat IS NULL LIMIT $n;";
            cmd.Parameters.AddWithValue("$n", limit);

            using var r = cmd.ExecuteReader();
            while (r.Read()) list.Add((r.GetString(0), r.GetString(1)));
        }

        return list;
    }
    // ── 音频指纹（以声搜声）────────────────────────────────
    /// <summary>把一批指纹写进 files 表（sig/dur 两列，缺列时自动加）。</summary>
    public void SetFingerprints(IReadOnlyDictionary<string, (string Sig, double Dur)> items)
    {
        if (items.Count == 0) return;

        lock (_gate)
        {
            EnsureFingerprintColumns();

            using var tx = _cn.BeginTransaction();
            using var cmd = _cn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "UPDATE files SET sig=$s, sigdur=$d WHERE path=$path;";

            var ps = cmd.Parameters.Add("$s", SqliteType.Text);
            var pd = cmd.Parameters.Add("$d", SqliteType.Real);
            var pp = cmd.Parameters.Add("$path", SqliteType.Text);

            foreach (var kv in items)
            {
                ps.Value = kv.Value.Sig;
                pd.Value = kv.Value.Dur;
                pp.Value = kv.Key;
                cmd.ExecuteNonQuery();
            }

            tx.Commit();
        }
    }

    /// <summary>取出所有已算好指纹的行（path / sig / dur）。</summary>
    public List<(string Path, string Sig, double Dur)> AllFingerprints()
    {
        var list = new List<(string, string, double)>();

        lock (_gate)
        {
            EnsureFingerprintColumns();

            using var cmd = _cn.CreateCommand();
            cmd.CommandText = "SELECT path, sig, sigdur FROM files WHERE sig LIKE 'v2;%';";
            using var r = cmd.ExecuteReader();
            while (r.Read()) list.Add((r.GetString(0), r.GetString(1), r.IsDBNull(2) ? 0 : r.GetDouble(2)));
        }

        return list;
    }

    /// <summary>还没有指纹的文件路径（可选按库过滤）。</summary>
    public List<string> FingerprintsMissing(string root, int limit)
    {
        var list = new List<string>();
        string prefix = root.TrimEnd('\\', '/') + System.IO.Path.DirectorySeparatorChar + "%";

        lock (_gate)
        {
            EnsureFingerprintColumns();

            using var cmd = _cn.CreateCommand();
            cmd.CommandText = "SELECT path FROM files WHERE (sig IS NULL OR sig = '' OR sig NOT LIKE 'v2;%') AND path LIKE $root LIMIT $n;";
            cmd.Parameters.AddWithValue("$root", prefix);
            cmd.Parameters.AddWithValue("$n", limit);

            using var r = cmd.ExecuteReader();
            while (r.Read()) list.Add(r.GetString(0));
        }

        return list;
    }

    private void EnsureFingerprintColumns()
    {
        try
        {
            using var cmd = _cn.CreateCommand();
            cmd.CommandText = "PRAGMA table_info(files);";
            var has = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using (var r = cmd.ExecuteReader()) while (r.Read()) has.Add(r.GetString(1));

            if (!has.Contains("sig"))
            {
                using var a = _cn.CreateCommand();
                a.CommandText = "ALTER TABLE files ADD COLUMN sig TEXT;";
                a.ExecuteNonQuery();
            }

            if (!has.Contains("sigdur"))
            {
                using var b = _cn.CreateCommand();
                b.CommandText = "ALTER TABLE files ADD COLUMN sigdur REAL;";
                b.ExecuteNonQuery();
            }
        }
        catch (Exception ex) { Services.Log.Warn("索引", "补指纹列失败", ex); }
    }
    // ── 写入 ────────────────────────────────────────────────
    /// <summary>
    /// 一个事务里：写入新/变更行、标记本次见到的路径、删掉不再存在的文件。
    /// 全部路径都在 <paramref name="seen"/> 里（包括没变而跳过的）。
    /// </summary>
    public void ApplyScan(string lib, IReadOnlyList<FileRow> changed, IReadOnlyCollection<string> seen)
    {
        lock (_gate)
        {
            using var tx = _cn.BeginTransaction();

            using (var cmd = _cn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = """
                    INSERT INTO files(lib,dir,name,path,ext,size,mtime,sr,ch,bits,dur,peaks,ok)
                    VALUES($lib,$dir,$name,$path,$ext,$size,$mtime,$sr,$ch,$bits,$dur,$peaks,$ok)
                    ON CONFLICT(path) DO UPDATE SET
                        lib=excluded.lib, dir=excluded.dir, name=excluded.name, ext=excluded.ext,
                        size=excluded.size, mtime=excluded.mtime, sr=excluded.sr, ch=excluded.ch,
                        bits=excluded.bits, dur=excluded.dur, peaks=excluded.peaks, ok=excluded.ok;
                    """;
                var pLib = cmd.Parameters.Add("$lib", SqliteType.Text);
                var pDir = cmd.Parameters.Add("$dir", SqliteType.Text);
                var pName = cmd.Parameters.Add("$name", SqliteType.Text);
                var pPath = cmd.Parameters.Add("$path", SqliteType.Text);
                var pExt = cmd.Parameters.Add("$ext", SqliteType.Text);
                var pSize = cmd.Parameters.Add("$size", SqliteType.Integer);
                var pMtime = cmd.Parameters.Add("$mtime", SqliteType.Integer);
                var pSr = cmd.Parameters.Add("$sr", SqliteType.Integer);
                var pCh = cmd.Parameters.Add("$ch", SqliteType.Integer);
                var pBits = cmd.Parameters.Add("$bits", SqliteType.Integer);
                var pDur = cmd.Parameters.Add("$dur", SqliteType.Real);
                var pPeaks = cmd.Parameters.Add("$peaks", SqliteType.Blob);
                var pOk = cmd.Parameters.Add("$ok", SqliteType.Integer);

                foreach (var f in changed)
                {
                    pLib.Value = lib;
                    pDir.Value = f.Dir;
                    pName.Value = f.Name;
                    pPath.Value = f.Path;
                    pExt.Value = Path.GetExtension(f.Path).ToLowerInvariant();
                    pSize.Value = f.Size;
                    pMtime.Value = f.Mtime;
                    pSr.Value = f.SampleRate;
                    pCh.Value = f.Channels;
                    pBits.Value = f.Bits;
                    pDur.Value = f.DurationMs;
                    pPeaks.Value = (object?)f.Peaks ?? DBNull.Value;
                    pOk.Value = f.Ok ? 1 : 0;
                    cmd.ExecuteNonQuery();
                }
            }

            // 先清空临时表，再批量灌入本次见到的路径，最后删掉不在其中的行
            ExecNoLock(tx, "CREATE TEMP TABLE IF NOT EXISTS seen(path TEXT PRIMARY KEY);");
            ExecNoLock(tx, "DELETE FROM seen;");

            using (var cmd = _cn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = "INSERT OR IGNORE INTO seen(path) VALUES($p);";
                var p = cmd.Parameters.Add("$p", SqliteType.Text);
                foreach (var path in seen)
                {
                    p.Value = path;
                    cmd.ExecuteNonQuery();
                }
            }

            using (var cmd = _cn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = @"UPDATE files SET missing=1 WHERE lib=$lib AND path NOT IN (SELECT path FROM seen);
                                    UPDATE files SET missing=0 WHERE lib=$lib AND path IN (SELECT path FROM seen);";
                cmd.Parameters.AddWithValue("$lib", lib);
                cmd.ExecuteNonQuery();
            }

            tx.Commit();
        }
    }

    private void ExecNoLock(SqliteTransaction tx, string sql)
    {
        using var cmd = _cn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    /// <summary>
    /// 把"lib 记成了某个子文件夹"的行归回它所属的库根（自包含：互相比较表里的 lib）。
    /// 不修的话，那些文件会从"全部音效/搜索"里消失——因为查询都按 lib 过滤。
    /// </summary>
    public int RepairNestedLibraries()
    {
        var libs = new List<string>();
        lock (_gate)
        {
            using var cmd = _cn.CreateCommand();
            cmd.CommandText = "SELECT DISTINCT lib FROM files;";
            using var r = cmd.ExecuteReader();
            while (r.Read()) libs.Add(r.GetString(0));
        }

        int fixedRows = 0;
        foreach (var child in libs)
        {
            var owner = libs
                .Where(c => !string.Equals(c, child, StringComparison.OrdinalIgnoreCase))
                .Where(c => child.StartsWith(c.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(c => c.Length)
                .FirstOrDefault();
            if (owner is null) continue;

            lock (_gate)
            {
                using var cmd = _cn.CreateCommand();
                cmd.CommandText = "UPDATE files SET lib=$owner WHERE lib=$child;";
                cmd.Parameters.AddWithValue("$owner", owner);
                cmd.Parameters.AddWithValue("$child", child);
                fixedRows += cmd.ExecuteNonQuery();
            }
        }
        return fixedRows;
    }

    public long DiagSchema() => ScalarLong("SELECT CAST(value AS INTEGER) FROM meta WHERE key='schema';");

    /// <summary>文件改名后同步索引里的路径（评分/标签是按路径挂的，必须跟着走）。</summary>
    public void RenamePath(string oldPath, string newPath)
    {
        lock (_gate)
        {
            using var tx = _cn.BeginTransaction();

            using (var c1 = _cn.CreateCommand())
            {
                c1.Transaction = tx;
                c1.CommandText = "UPDATE files SET path=$new WHERE path=$old;";
                c1.Parameters.AddWithValue("$new", newPath);
                c1.Parameters.AddWithValue("$old", oldPath);
                c1.ExecuteNonQuery();
            }

            using (var c2 = _cn.CreateCommand())
            {
                c2.Transaction = tx;
                c2.CommandText = "UPDATE OR REPLACE asset_tags SET path=$new WHERE path=$old;";
                c2.Parameters.AddWithValue("$new", newPath);
                c2.Parameters.AddWithValue("$old", oldPath);
                c2.ExecuteNonQuery();
            }

            tx.Commit();
        }
    }
    public bool DiagHasMissingColumn()
    {
        lock (_gate)
        {
            using var cmd = _cn.CreateCommand();
            cmd.CommandText = "PRAGMA table_info(files);";
            using var r = cmd.ExecuteReader();
            while (r.Read()) if (string.Equals(r.GetString(1), "missing", StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    public long DiagMissingCount() => ScalarLong("SELECT COUNT(*) FROM files WHERE missing=1;");

    public long DiagTotalRows() => ScalarLong("SELECT COUNT(*) FROM files;");

    public List<string> DiagLibs()
    {
        var list = new List<string>();
        lock (_gate)
        {
            using var cmd = _cn.CreateCommand();
            cmd.CommandText = "SELECT lib || ' | ' || COUNT(*) FROM files GROUP BY lib;";
            using var r = cmd.ExecuteReader();
            while (r.Read()) list.Add(r.GetString(0));
        }
        return list;
    }
    /// <summary>删库时把这个目录下的标签关联一起删掉，并清理没人用的标签名。</summary>
    public int DropTagsUnder(string dir)
    {
        try
        {
            string prefix = dir.TrimEnd('\\') + "\\";
            string esc = prefix.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");

            lock (_gate)
            {
                int n;
                using (var cmd = _cn.CreateCommand())
                {
                    cmd.CommandText = "DELETE FROM asset_tags WHERE path LIKE $p ESCAPE '\';";
                    cmd.Parameters.AddWithValue("$p", esc + "%");
                    n = cmd.ExecuteNonQuery();
                }
                using (var cmd2 = _cn.CreateCommand())
                {
                    cmd2.CommandText = "DELETE FROM tags WHERE id NOT IN (SELECT DISTINCT tag_id FROM asset_tags);";
                    cmd2.ExecuteNonQuery();
                }
                return n;
            }
        }
        catch { return 0; }
    }

    /// <summary>从库里移除整个素材包（重连 / 移除库时用）。</summary>
    /// <summary>索引里出现过的所有 lib 路径（用于启动时清理"已经删掉的库"残留）。</summary>
    /// <summary>只要一列字符串的简化查询（避免 FileRow 解析）。</summary>
    private List<string> Raw(string sql)
    {
        var list = new List<string>();
        lock (_gate)
        {
            using var cmd = _cn.CreateCommand();
            cmd.CommandText = sql;
            using var r = cmd.ExecuteReader();
            while (r.Read()) list.Add(r.IsDBNull(0) ? "" : r.GetString(0));
        }
        return list;
    }

    public List<string> LibrariesInIndex()
    {
        var list = new List<string>();

        try
        {
            var rows = Raw("SELECT DISTINCT lib FROM files;");
            foreach (var r in rows) list.Add(r);
        }
        catch { }

        return list;
    }

    /// <summary>把不在 keep 里的库整段清掉（含 file_meta）。返回删了多少文件行。</summary>
    public int PruneOrphanLibraries(IEnumerable<string> keep)
    {
        var keepSet = new HashSet<string>(keep, StringComparer.OrdinalIgnoreCase);
        int removed = 0;

        foreach (var lib in LibrariesInIndex())
        {
            if (keepSet.Contains(lib)) continue;

            try
            {
                Exec("DELETE FROM files WHERE lib='" + lib.Replace("'", "''") + "';");
                Exec("DELETE FROM file_meta WHERE path LIKE '" + lib.Replace("'", "''") + "%';");
                removed++;
                Log.Info("索引", "清理已删除库的残留索引：" + lib);
            }
            catch (Exception ex) { Log.Warn("索引", "清理失败 " + lib, ex); }
        }

        return removed;
    }

    public void DropLibrary(string lib) =>
        Exec("DELETE FROM files WHERE lib=$lib;".Replace("$lib", "'" + lib.Replace("'", "''") + "'"));

    // ── 标签 ────────────────────────────────────────────────
    /// <summary>所有标签 + 各自用了几次（侧栏/右键菜单用）。</summary>
    public List<(string Tag, int Count)> TagCounts()
    {
        var list = new List<(string, int)>();
        lock (_gate)
        {
            using var cmd = _cn.CreateCommand();
            cmd.CommandText = @"SELECT t.name, COUNT(a.path) FROM tags t
                                LEFT JOIN asset_tags a ON a.tag_id = t.id
                                GROUP BY t.id ORDER BY t.name;";
            using var r = cmd.ExecuteReader();
            while (r.Read()) list.Add((r.GetString(0), r.GetInt32(1)));
        }
        return list;
    }

    /// <summary>一批文件各自的标签（一次查完，别逐个查）。</summary>
    public Dictionary<string, List<string>> TagsByPath(IEnumerable<string> paths)
    {
        var map = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        var wanted = new HashSet<string>(paths, StringComparer.OrdinalIgnoreCase);
        if (wanted.Count == 0) return map;

        lock (_gate)
        {
            using var cmd = _cn.CreateCommand();
            cmd.CommandText = @"SELECT a.path, t.name FROM asset_tags a
                                JOIN tags t ON t.id = a.tag_id
                                ORDER BY t.name;";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                var p = r.GetString(0);
                if (!wanted.Contains(p)) continue;
                if (!map.TryGetValue(p, out var list)) map[p] = list = new List<string>();
                list.Add(r.GetString(1));
            }
        }
        return map;
    }

    /// <summary>给一个文件加标签（标签不存在就建）。</summary>
    public void AddTag(string path, string tag)
    {
        tag = tag.Trim();
        if (tag.Length == 0) return;

        lock (_gate)
        {
            using var tx = _cn.BeginTransaction();

            long id;
            using (var cmd = _cn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = "INSERT INTO tags(name) VALUES($n) ON CONFLICT(name) DO NOTHING;";
                cmd.Parameters.AddWithValue("$n", tag);
                cmd.ExecuteNonQuery();
            }
            using (var cmd = _cn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = "SELECT id FROM tags WHERE name=$n;";
                cmd.Parameters.AddWithValue("$n", tag);
                id = Convert.ToInt64(cmd.ExecuteScalar() ?? 0L);
            }
            if (id != 0)
            {
                using var cmd = _cn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = "INSERT OR IGNORE INTO asset_tags(path, tag_id) VALUES($p, $t);";
                cmd.Parameters.AddWithValue("$p", path);
                cmd.Parameters.AddWithValue("$t", id);
                cmd.ExecuteNonQuery();
            }
            tx.Commit();
        }
    }

    /// <summary>把一个文件的标签整体换成给定的一组（右键菜单里勾选/取消用）。</summary>
    public void SetTags(string path, IEnumerable<string> tags)
    {
        var wanted = tags.Select(x => x.Trim()).Where(x => x.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        lock (_gate)
        {
            using var tx = _cn.BeginTransaction();

            using (var cmd = _cn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = "DELETE FROM asset_tags WHERE path=$p;";
                cmd.Parameters.AddWithValue("$p", path);
                cmd.ExecuteNonQuery();
            }

            foreach (var tag in wanted)
            {
                using (var cmd = _cn.CreateCommand())
                {
                    cmd.Transaction = tx;
                    cmd.CommandText = "INSERT INTO tags(name) VALUES($n) ON CONFLICT(name) DO NOTHING;";
                    cmd.Parameters.AddWithValue("$n", tag);
                    cmd.ExecuteNonQuery();
                }
                using (var cmd = _cn.CreateCommand())
                {
                    cmd.Transaction = tx;
                    cmd.CommandText = @"INSERT OR IGNORE INTO asset_tags(path, tag_id)
                                        SELECT $p, id FROM tags WHERE name=$n;";
                    cmd.Parameters.AddWithValue("$p", path);
                    cmd.Parameters.AddWithValue("$n", tag);
                    cmd.ExecuteNonQuery();
                }
            }

            tx.Commit();
        }
    }

    /// <summary>给标签改名；目标名字已存在时就是"合并"。</summary>
    public void RenameTag(string from, string to)
    {
        from = from.Trim();
        to = to.Trim();
        if (from.Length == 0 || to.Length == 0 || from.Equals(to, StringComparison.OrdinalIgnoreCase)) return;

        lock (_gate)
        {
            using var tx = _cn.BeginTransaction();

            long fromId = 0, toId = 0;
            using (var cmd = _cn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = "SELECT id FROM tags WHERE name=$n;";
                cmd.Parameters.AddWithValue("$n", from);
                fromId = Convert.ToInt64(cmd.ExecuteScalar() ?? 0L);
            }
            if (fromId == 0) { tx.Rollback(); return; }

            using (var cmd = _cn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = "INSERT INTO tags(name) VALUES($n) ON CONFLICT(name) DO NOTHING;";
                cmd.Parameters.AddWithValue("$n", to);
                cmd.ExecuteNonQuery();
            }
            using (var cmd = _cn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = "SELECT id FROM tags WHERE name=$n;";
                cmd.Parameters.AddWithValue("$n", to);
                toId = Convert.ToInt64(cmd.ExecuteScalar() ?? 0L);
            }

            // 撞了的（同一个文件已经有两个标签）忽略；再把旧标签摘掉
            using (var cmd = _cn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = "UPDATE OR IGNORE asset_tags SET tag_id=$to WHERE tag_id=$from;";
                cmd.Parameters.AddWithValue("$to", toId);
                cmd.Parameters.AddWithValue("$from", fromId);
                cmd.ExecuteNonQuery();
            }
            using (var cmd = _cn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = "DELETE FROM asset_tags WHERE tag_id=$from;";
                cmd.Parameters.AddWithValue("$from", fromId);
                cmd.ExecuteNonQuery();
            }
            using (var cmd = _cn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = "DELETE FROM tags WHERE id=$from;";
                cmd.Parameters.AddWithValue("$from", fromId);
                cmd.ExecuteNonQuery();
            }

            tx.Commit();
        }
    }

    /// <summary>删掉一个标签，并把它的关联清掉（音效本身不动）。</summary>
    public void DeleteTag(string name)
    {
        lock (_gate)
        {
            using var tx = _cn.BeginTransaction();
            using (var cmd = _cn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = "DELETE FROM asset_tags WHERE tag_id = (SELECT id FROM tags WHERE name=$n);";
                cmd.Parameters.AddWithValue("$n", name);
                cmd.ExecuteNonQuery();
            }
            using (var cmd = _cn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = "DELETE FROM tags WHERE name=$n;";
                cmd.Parameters.AddWithValue("$n", name);
                cmd.ExecuteNonQuery();
            }
            tx.Commit();
        }
    }
    /// <summary>某个标签下的所有文件路径（过滤语法 #tag 用）。</summary>
    // ── 标签的颜色 / 分组（v1.0.4.3）────────────────────────
    /// <summary>所有标签 + 颜色 + 分组 + 序号。</summary>
    public List<(string Name, string Color, string Group, int Ord)> TagMetaAll()
    {
        var list = new List<(string, string, string, int)>();

        lock (_gate)
        {
            using var cmd = _cn.CreateCommand();
            cmd.CommandText = "SELECT name, color, grp, ord FROM tags ORDER BY ord, name;";
            using var r = cmd.ExecuteReader();
            while (r.Read())
                list.Add((r.GetString(0),
                          r.IsDBNull(1) ? "" : r.GetString(1),
                          r.IsDBNull(2) ? "" : r.GetString(2),
                          r.IsDBNull(3) ? 0 : r.GetInt32(3)));
        }

        return list;
    }

    /// <summary>改一个标签的颜色 / 分组 / 排序（只传要改的）。</summary>
    public void SetTagMeta(string name, string? color = null, string? group = null, int? ord = null)
    {
        if (string.IsNullOrWhiteSpace(name)) return;

        lock (_gate)
        {
            using var cmd = _cn.CreateCommand();
            cmd.CommandText = "UPDATE tags SET color=COALESCE($c, color), grp=COALESCE($g, grp), ord=COALESCE($o, ord) WHERE name=$n;";
            cmd.Parameters.AddWithValue("$n", name);
            cmd.Parameters.AddWithValue("$c", (object?)color ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$g", (object?)group ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$o", (object?)ord ?? DBNull.Value);
            cmd.ExecuteNonQuery();
        }
    }
    public HashSet<string> PathsWithTag(string tag)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        lock (_gate)
        {
            using var cmd = _cn.CreateCommand();
            cmd.CommandText = "SELECT a.path FROM asset_tags a JOIN tags t ON t.id=a.tag_id WHERE t.name=$n;";
            cmd.Parameters.AddWithValue("$n", tag);
            using var r = cmd.ExecuteReader();
            while (r.Read()) set.Add(r.GetString(0));
        }
        return set;
    }

    // ── 保存的查询（智能文件夹）────────────────────────────
    public List<(int Id, string Name, string Query)> SavedQueries()
    {
        var list = new List<(int, string, string)>();
        lock (_gate)
        {
            using var cmd = _cn.CreateCommand();
            cmd.CommandText = "SELECT id, name, query FROM saved_queries ORDER BY ord, name;";
            using var r = cmd.ExecuteReader();
            while (r.Read()) list.Add((r.GetInt32(0), r.GetString(1), r.GetString(2)));
        }
        return list;
    }

    public void SaveQuery(string name, string query)
    {
        name = name.Trim();
        query = query.Trim();
        if (name.Length == 0 || query.Length == 0) return;

        Exec("INSERT INTO saved_queries(name, query) VALUES('" +
             name.Replace("'", "''") + "', '" + query.Replace("'", "''") + "') " +
             "ON CONFLICT(name) DO UPDATE SET query=excluded.query;");
    }

    public void DeleteQuery(string name) =>
        Exec("DELETE FROM saved_queries WHERE name='" + name.Replace("'", "''") + "';");

    // ── 用户手填元数据（v1.0.4.3）─────────────────────────────
    /// <summary>整张表读出来（启动/刷新时一次，路径 → (CatID, SubCategory, 描述)）。</summary>
    public Dictionary<string, (string Cat, string Sub, string Desc)> MetaAll()
    {
        var map = new Dictionary<string, (string, string, string)>(StringComparer.OrdinalIgnoreCase);

        lock (_gate)
        {
            using var cmd = _cn.CreateCommand();
            cmd.CommandText = "SELECT path, ucs_cat, ucs_sub, descr FROM file_meta;";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                string path = r.GetString(0);
                map[path] = (r.IsDBNull(1) ? "" : r.GetString(1),
                             r.IsDBNull(2) ? "" : r.GetString(2),
                             r.IsDBNull(3) ? "" : r.GetString(3));
            }
        }

        return map;
    }

    public (string Cat, string Sub, string Desc) GetMeta(string path)
    {
        lock (_gate)
        {
            using var cmd = _cn.CreateCommand();
            cmd.CommandText = "SELECT ucs_cat, ucs_sub, descr FROM file_meta WHERE path=$p;";
            cmd.Parameters.AddWithValue("$p", path);
            using var r = cmd.ExecuteReader();
            if (r.Read())
                return (r.IsDBNull(0) ? "" : r.GetString(0),
                        r.IsDBNull(1) ? "" : r.GetString(1),
                        r.IsDBNull(2) ? "" : r.GetString(2));
        }
        return ("", "", "");
    }

    /// <summary>写一条记录的三个字段（空串 = 清除）。只动索引库。</summary>
    public void SetMeta(string path, string cat, string sub, string desc)
    {
        if (string.IsNullOrWhiteSpace(path)) return;

        cat = (cat ?? "").Trim().ToUpperInvariant();
        sub = (sub ?? "").Trim().ToUpperInvariant();

        if (cat.Length == 0 && sub.Length == 0 && string.IsNullOrEmpty(desc))
        {
            lock (_gate)
            {
                using var del = _cn.CreateCommand();
                del.CommandText = "DELETE FROM file_meta WHERE path=$p;";
                del.Parameters.AddWithValue("$p", path);
                del.ExecuteNonQuery();
            }
            return;
        }

        lock (_gate)
        {
            using var cmd = _cn.CreateCommand();
            cmd.CommandText =
                "INSERT INTO file_meta(path, ucs_cat, ucs_sub, descr) VALUES($p,$c,$s,$d) " +
                "ON CONFLICT(path) DO UPDATE SET ucs_cat=excluded.ucs_cat, ucs_sub=excluded.ucs_sub, descr=excluded.descr;";
            cmd.Parameters.AddWithValue("$p", path);
            cmd.Parameters.AddWithValue("$c", cat);
            cmd.Parameters.AddWithValue("$s", sub);
            cmd.Parameters.AddWithValue("$d", desc ?? "");
            cmd.ExecuteNonQuery();
        }
    }

    public void Dispose()
    {
        lock (_gate) { try { _cn.Close(); } catch { } _cn.Dispose(); }
    }
}



