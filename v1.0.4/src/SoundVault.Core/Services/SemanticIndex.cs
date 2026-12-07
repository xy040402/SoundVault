using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Data.Sqlite;

namespace SoundVault.App.Services;

/// <summary>
/// 语义向量索引的**存储层与队列**（M1）。
///
/// 设计目标（owner 按"几百万音效"量级要求）：
///  - 向量 int8 量化：512 维 = 512 字节/条，100 万条 ≈ 512 MB；
///  - 只编码"新增/变更"的文件，永不整库重刷；
///  - 队列带优先级（新导入 / 收藏先做），可断点续跑；
///  - 查询走暴力 + int8 点积（SIMD 友好），百万级几十毫秒；要更快再加 IVF（表结构已预留）。
///
/// 模型本身不在这里：推理通过 <see cref="IEmbedder"/> 注入，方便换模型/换设备（CPU / DirectML）。
/// </summary>
public interface IEmbedder
{
    string ModelId { get; }
    int Dimension { get; }
    float[]? Embed(float[] mono, int sampleRate);
}

public sealed record SemanticHit(string Path, double Score);

public sealed class SemanticIndex
{
    private readonly IndexDb _db;

    public SemanticIndex(IndexDb db) => _db = db;

    // ── 队列 ──────────────────────────────────────────────

    public int Enqueue(IEnumerable<string> paths, int prio = 5) => _db.EmbEnqueue(paths, prio);

    public int PendingCount() => _db.EmbPending();

    public int VectorCount(string model, int ver) => _db.EmbCount(model, ver);

    public List<string> TakeBatch(int limit) => _db.EmbTake(limit);

    public void SaveVector(string path, string model, int ver, float[] vector)
    {
        var (bytes, scale) = Quantize(vector);
        _db.EmbSave(path, model, ver, vector.Length, bytes, scale);
    }

    /// <summary>编码失败：先出队，避免同一条一直卡在队头拖慢整体。</summary>
    public void MarkFailed(string path) => _db.EmbDrop(path);

    public void DropVectorsOfLibrary(string libPrefix) => _db.EmbDropPrefix(libPrefix);

    // ── 检索 ──────────────────────────────────────────────

    /// <summary>按查询向量找最相似的 topN（int8 点积）。restrictTo 非空表示只在给定路径里找。</summary>
    public List<SemanticHit> Nearest(float[] query, string model, int ver, int topN = 100,
                                     IEnumerable<string>? restrictTo = null)
    {
        if (query.Length == 0) return new();

        var (qb, qs) = Quantize(query);

        HashSet<string>? allow = restrictTo is null
            ? null
            : new HashSet<string>(restrictTo, StringComparer.OrdinalIgnoreCase);

        var rows = _db.EmbAll(model, ver);
        var best = new System.Collections.Concurrent.ConcurrentDictionary<string, double>(StringComparer.OrdinalIgnoreCase);

        // 全量扫是内存带宽型任务：按块并行就能线性提速（本机实测 8 线程 ≈ 6.5 倍）
        System.Threading.Tasks.Parallel.For(0, rows.Count, i =>
        {
            var (rowPath, vec, scale) = rows[i];

            // 区域向量的 key 是 "<路径>#r<序号>"：比对时用原路径，并且取"最像的那一段"
            var path = BasePathOf(rowPath);

            if (allow is not null && !allow.Contains(path)) return;

            double score = Dot(qb, vec) * scale * qs;

            best.AddOrUpdate(path, score, (_, prev) => score > prev ? score : prev);
        });

        return best.Select(kv => new SemanticHit(kv.Key, kv.Value))
                   .OrderByDescending(h => h.Score)
                   .Take(topN)
                   .ToList();
    }

    /// <summary>把区域向量的 key 还原成素材路径（"D:\a.wav#r2" → "D:\a.wav"）。</summary>
    public static string BasePathOf(string rowPath)
    {
        int i = rowPath.LastIndexOf("#r", StringComparison.OrdinalIgnoreCase);
        return i > 0 ? rowPath[..i] : rowPath;
    }

    /// <summary>存一条素材的多段区域向量（key 用 `路径#r序号`）。</summary>
    public void SaveRegions(string path, string model, int ver, IReadOnlyList<float[]> regions)
    {
        for (int i = 0; i < regions.Count; i++)
            SaveVector(path + "#r" + i, model, ver, regions[i]);
    }

    /// <summary>删掉一条素材的所有区域向量（重编码前清干净）。</summary>
    public void DropRegions(string path, int max = 8)
    {
        for (int i = 0; i < max; i++) _db.EmbDrop(path + "#r" + i);
    }

    // ── 量化 ──────────────────────────────────────────────

    private static (byte[] Bytes, double Scale) Quantize(float[] v)
    {
        float max = 0;
        foreach (var f in v) { var a = Math.Abs(f); if (a > max) max = a; }

        if (max <= 1e-9f) return (new byte[v.Length], 0);

        var bytes = new byte[v.Length];
        float k = 127f / max;

        for (int i = 0; i < v.Length; i++)
            bytes[i] = (byte)(sbyte)Math.Clamp((int)Math.Round(v[i] * k), -127, 127);

        return (bytes, max / 127.0);
    }

    private static double Dot(byte[] a, byte[] b)
    {
        int n = Math.Min(a.Length, b.Length);
        int sum = 0;

        for (int i = 0; i < n; i++)
            sum += (sbyte)a[i] * (sbyte)b[i];

        return sum;
    }
}
