using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using NAudio.Wave;
using SoundVault.App.Models;
using SoundVault.App.Services;

namespace SoundVault.App;

/// <summary>
/// 「找相似（语义）」自测（`SV_SEM_SIMILAR_TEST=1`）：
/// 建一小批向量 → 拿其中一条当查询 → 看返回的近邻是否"同类"（同目录/同名前缀）。
/// 结果写 `%TEMP%\sv-sem-similar.txt`。
/// </summary>
public partial class MainWindow
{
    private void RunSemanticSimilarTest()
    {
        var lines = new List<string>();

        void Say(string s)
        {
            lines.Add(s);
            Log.Info("语义近邻", s);
        }

        try
        {
            if (_db is null) { Say("跳过：没库"); return; }

            var model = Environment.GetEnvironmentVariable("SV_CLAP_MODEL") is { Length: > 0 } m && File.Exists(m)
                ? m
                : Path.Combine(AppContext.BaseDirectory, "models", "clap_audio_model.onnx");

            if (!File.Exists(model)) { Say("跳过：模型不在 " + model); return; }

            // 取同一目录下的 10 条 + 另一个目录的 10 条，看跨目录会不会被错误拉近
            var all = _db.FilesAll().Select(f => f.Path).Where(File.Exists).ToList();
            var byDir = all.GroupBy(p => Path.GetDirectoryName(p) ?? "").Where(g => g.Count() >= 8).Take(3).ToList();

            if (byDir.Count < 2) { Say("跳过：需要两个各自≥8条的目录"); return; }

            var index = new SemanticIndex(_db);
            using var emb = new ClapEmbedder(model);

            var saved = 0;

            foreach (var g in byDir)
            {
                foreach (var p in g.Take(8))
                {
                    if (index.VectorCount(ClapEmbedder.ModelIdStatic, 1) > 0 && _db.EmbGet(p, ClapEmbedder.ModelIdStatic, 1) is not null) continue;

                    try
                    {
                        using var reader = Audio.AudioClip.OpenReader(p, background: true);
                        if (reader is null) continue;

                        var sp = reader.ToSampleProvider();
                        int ch = Math.Max(1, sp.WaveFormat.Channels);
                        int rate = sp.WaveFormat.SampleRate;
                        int frames = (int)Math.Min(rate * 10.0, reader.Length / Math.Max(1, reader.WaveFormat.BlockAlign));
                        var buf = new float[frames * ch];
                        int read = sp.Read(buf, 0, buf.Length);
                        var mono = new float[read / ch];

                        for (int i = 0; i < mono.Length; i++)
                        {
                            float s = 0;
                            for (int c = 0; c < ch; c++) s += buf[i * ch + c];
                            mono[i] = s / ch;
                        }

                        var v = emb.Embed(mono, rate);
                        if (v is null) continue;

                        index.SaveVector(p, ClapEmbedder.ModelIdStatic, 1, v);
                        saved++;
                    }
                    catch { }
                }
            }

            Say($"① 补算 {saved} 条向量，库里共 {index.VectorCount(ClapEmbedder.ModelIdStatic, 1)} 条");

            var query = byDir[0].First();
            var qv = _db.EmbGet(query, ClapEmbedder.ModelIdStatic, 1);

            if (qv is null) { Say("跳过：查询条没有向量"); return; }

            var hits = index.Nearest(qv, ClapEmbedder.ModelIdStatic, 1, topN: 20)
                            .Where(h => !string.Equals(h.Path, query, StringComparison.OrdinalIgnoreCase))
                            .ToList();

            Say($"② 查询：{Path.GetFileName(query)}（目录 {Path.GetFileName(Path.GetDirectoryName(query))}）");
            Say($"   命中 {hits.Count} 条，前 6 条：");

            foreach (var h in hits.Take(6))
                Say($"     {h.Score:0.000}  {Path.GetFileName(h.Path)}  ← {Path.GetFileName(Path.GetDirectoryName(h.Path))}");

            int sameDir = hits.Take(6).Count(h => string.Equals(Path.GetDirectoryName(h.Path), Path.GetDirectoryName(query), StringComparison.OrdinalIgnoreCase));
            Say($"③ 前 6 条里同目录 {sameDir} 条");

            Say(sameDir >= 3 ? "结果：PASS（近邻落在同类里）" : "结果：观察（近邻跨了目录，看 0.9x 分数是否合理）");
        }
        catch (Exception ex)
        {
            Say("自测异常：" + ex.Message);
        }
        finally
        {
            try { File.WriteAllText(Path.Combine(Path.GetTempPath(), "sv-sem-similar.txt"), string.Join("\n", lines)); }
            catch { }
        }
    }
}
