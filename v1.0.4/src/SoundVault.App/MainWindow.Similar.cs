using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SoundVault.App.Audio;
using SoundVault.App.Services;

namespace SoundVault.App;

/// <summary>
/// 以声搜声（需求 4.3）：给一个素材，按"听起来像"找库里相近的。
/// 指纹缓存在 index.db 的 files.sig 里，第一次搜索时补齐，之后秒出。
/// </summary>
public partial class MainWindow
{
    /// <summary>当前相似视图的锚点文件与结果顺序（页签切走再切回来要重建）。</summary>
    private string _similarAnchor = "";
    private List<string> _similarOrder = new();

    /// <summary>算一个文件的指纹（解码 → 指纹串 + 时长）。</summary>
    private static (string Sig, double Dur)? FingerprintOf(string path)
    {
        // 指纹只取前 15 秒：相似度比的是包络，取整段既没意义又吃内存
        var decoded = Indexer.DecodeMonoForFingerprint(path, 15, out var totalSeconds);
        if (decoded is null) return null;

        var (mono, ch, rate) = decoded.Value;
        if (mono.Length < 4000) return null;

        string sig = AudioFingerprint.ComputeFromMono(mono, rate);
        if (sig.Length == 0) return null;

        // 时长要用**真实总时长**（不是截断那 15 秒），否则相似度里的时长项全错
        double dur = totalSeconds > 0 ? totalSeconds : mono.Length / (double)rate;
        return (sig, dur);
    }
 
     // ── 后台指纹索引：先把库里的指纹建好，搜索时只查缓存 ──────────
    private CancellationTokenSource? _fpCts;
    private volatile bool _fpRunning;

    /// <summary>补齐所有库的指纹（v2 格式；旧 v1 会自动重算），分批低干扰，可反复调用。</summary>
    private void StartFingerprintBackfill()
    {
        if (_fpRunning || _db is null) return;

        _fpRunning = true;
        _fpCts?.Dispose();
        _fpCts = new CancellationTokenSource();
        var ct = _fpCts.Token;

        _ = Task.Run(async () =>
        {
            int done = 0;

            try
            {
                var roots = _store.Libraries.Distinct(StringComparer.OrdinalIgnoreCase).ToList();

                while (!ct.IsCancellationRequested)
                {
                    var pending = new List<string>();
                    foreach (var r in roots)
                    {
                        try { pending.AddRange(_db.FingerprintsMissing(r, 40)); } catch { }
                        if (pending.Count >= 40) break;
                    }

                    if (pending.Count == 0) break;

                    var batch = new Dictionary<string, (string Sig, double Dur)>(StringComparer.OrdinalIgnoreCase);

                    await Task.Run(() =>
                    {
                        Parallel.ForEach(pending, new ParallelOptions
                        {
                            MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2),
                            CancellationToken = ct
                        }, path =>
                        {
                            var fp = FingerprintOf(path);
                            lock (batch) batch[path] = fp ?? ("", 0);   // 解不开也落库，别每轮重试
                        });
                    }, ct);

                    _db.SetFingerprints(batch);
                    done += batch.Count;

                    await Task.Delay(100, ct);
                }

                if (done > 0) Services.Log.Info("指纹", $"后台补齐完成：本轮 {done} 条（v2）");
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { Services.Log.Warn("指纹", "后台补齐出错", ex); }
            finally { _fpRunning = false; }
        });
    }
    /// <summary>
    /// 自测（SV_SIM_TEST=1）：合成四种"音效"，验证 v2 指纹能把同类聚在一起。
    /// 上弹（3 次金属撞击）/ 上弹变体（低频多一点）/ 风声（长噪声）/ 闷响（低频敲击）
    /// </summary>
    internal void RunSimilarityProbe()
    {
        if (Environment.GetEnvironmentVariable("SV_SIM_TEST") != "1") return;

        const int rate = 48000;

        // 金属撞击：短促噪声 + 共振衰减
        float[] Clicks(double freq, double decayMs, double gapSeconds, int count, double noise = 0.6)
        {
            int total = (int)(rate * (gapSeconds * (count - 1) + 0.4));
            var x = new float[total];
            var r = new Random(3);

            for (int c = 0; c < count; c++)
            {
                int start = (int)(rate * gapSeconds * c);
                int len = (int)(rate * decayMs / 1000 * 4);

                for (int i = 0; i < len && start + i < total; i++)
                {
                    double t = i / (double)rate;
                    double env = Math.Exp(-t / (decayMs / 1000.0));
                    double tone = Math.Sin(2 * Math.PI * freq * t) * 0.7
                                + Math.Sin(2 * Math.PI * freq * 2.7 * t) * 0.3;
                    x[start + i] += (float)(env * (tone + (r.NextDouble() * 2 - 1) * noise));
                }
            }

            return x;
        }

        // 风声：低频调制的长噪声
        float[] Wind(double seconds)
        {
            int total = (int)(rate * seconds);
            var x = new float[total];
            var r = new Random(9);
            double lp = 0;

            for (int i = 0; i < total; i++)
            {
                lp = lp * 0.995 + (r.NextDouble() * 2 - 1) * 0.005;
                x[i] = (float)(lp * 6 * (0.6 + 0.4 * Math.Sin(2 * Math.PI * 0.3 * i / rate)));
            }

            return x;
        }

        // 闷响：低频一击
        float[] Thud(double freq, double decayMs)
        {
            int total = (int)(rate * decayMs / 1000 * 4);
            var x = new float[total];
            for (int i = 0; i < total; i++)
            {
                double t = i / (double)rate;
                x[i] = (float)(Math.Exp(-t / (decayMs / 1000.0)) * Math.Sin(2 * Math.PI * freq * t));
            }
            return x;
        }

        var reload = Clicks(2600, 45, 0.28, 3);
        var reloadEq = Clicks(2300, 55, 0.30, 3, noise: 0.35);   // 同类，音色稍暗、噪声更少
        var wind = Wind(1.6);
        var thud = Thud(120, 90);

        string fReload = AudioFingerprint.ComputeFromMono(reload, rate);
        string fReloadEq = AudioFingerprint.ComputeFromMono(reloadEq, rate);
        string fWind = AudioFingerprint.ComputeFromMono(wind, rate);
        string fThud = AudioFingerprint.ComputeFromMono(thud, rate);

        double dReload = reload.Length / (double)rate;
        double dReloadEq = reloadEq.Length / (double)rate;
        double dWind = wind.Length / (double)rate;
        double dThud = thud.Length / (double)rate;

        double sEq = AudioFingerprint.Similarity(fReload, dReload, fReloadEq, dReloadEq);
        double sWind = AudioFingerprint.Similarity(fReload, dReload, fWind, dWind);
        double sThud = AudioFingerprint.Similarity(fReload, dReload, fThud, dThud);

        var report = new System.Text.StringBuilder();
        report.AppendLine("指纹格式：" + (fReload.Length > 0 ? fReload[..Math.Min(60, fReload.Length)] + "…" : "空 ✗"));
        report.AppendLine($"上弹 vs 上弹变体（同类）：{sEq * 100:0}% {(sEq > 0.75 ? "✓" : "✗")}");
        report.AppendLine($"上弹 vs 风声：        {sWind * 100:0}% {(sWind < sEq - 0.15 ? "✓ 明显更低" : "✗ 太高")}");
        report.AppendLine($"上弹 vs 闷响：        {sThud * 100:0}% {(sThud < sEq - 0.10 ? "✓ 更低" : "✗ 太高")}");
        report.AppendLine($"区分度：同类 - max(异类) = {(sEq - Math.Max(sWind, sThud)) * 100:0} 个百分点");

        Services.Log.Info("相似度自测", report.ToString());
        try { System.IO.File.WriteAllText(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "sv-sim.txt"), report.ToString()); } catch { }
    }
    /// <summary>右键 →「找相似音效…」。</summary>
    private async void FindSimilar_Click(object sender, System.Windows.RoutedEventArgs e)
    {
        var item = _detailItem ?? (_selected.Count == 1 ? _selected.First() : null);
        if (item is null) return;

        string query = item.FilePath;

        var self = FingerprintOf(query);
        if (self is null)
        {
            ShowToast("这个文件解不开，算不了指纹");
            return;
        }

        _db?.SetFingerprints(new Dictionary<string, (string, double)>(StringComparer.OrdinalIgnoreCase)
        {
            [query] = self.Value
        });

        // 指纹由后台索引提前建好（BackfillFingerprintsAsync），这里只查缓存 —— 立即出结果

        // ── 比对 ──
        var all = _db?.AllFingerprints() ?? new List<(string Path, string Sig, double Dur)>();
        var results = new List<(string Path, double Score)>();

        foreach (var row in all)
        {
            if (string.Equals(row.Path, query, StringComparison.OrdinalIgnoreCase)) continue;

            double score = AudioFingerprint.Similarity(self.Value.Sig, self.Value.Dur, row.Sig, row.Dur);
            if (score >= 0.55) results.Add((row.Path, score));
        }

        var top = results.OrderByDescending(x => x.Score).Take(30).ToList();

        // 指纹还在后台补：结果照样立刻出，只是提示"库还没建全"
        if (all.Count < 50) ShowToast($"指纹还在后台建（已 {all.Count} 条），结果会越来越全");

        Log.Action("search", $"audio-similar query={System.IO.Path.GetFileName(query)} found={top.Count} corpus={all.Count}");

        if (top.Count == 0)
        {
            ShowToast(all.Count <= 1 ? "指纹还没建好，先再点一次" : "没找到足够像的素材");
            return;
        }

        // 浏览器式页签：标题「相似：某某」，内容就是这些相近素材（按相似度排序）
        string name = System.IO.Path.GetFileNameWithoutExtension(query);
        string joined = string.Join("|", top.Take(300).Select(x => x.Path));

        OpenViewInNewTab(new Services.ViewTab
        {
            Title = $"相似：{name}",
            Kind = "similar",
            SimilarTo = query,
            SimilarPaths = joined
        });
    }
}