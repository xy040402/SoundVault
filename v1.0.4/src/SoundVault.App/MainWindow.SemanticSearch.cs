using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using NAudio.Wave;
using SoundVault.App.Services;

namespace SoundVault.App;

/// <summary>
/// 「找相似（语义）」：用 CLAP 向量按音色找，而不是按文件指纹找。
///
/// 与「找相似音效…」（指纹）的分工：
///  · 指纹 = 找**同一个**声音的翻版（换采样率、换格式、剪过开头），近乎精确比对；
///  · 语义 = 找**同一类**声音（都是枪声、都是脚步、都是玻璃碎），才是人真正想要的那种"像"。
///
/// 没建向量的素材：现场编一条（几百毫秒），并且顺手存进库，下次不用再算。
/// </summary>
public partial class MainWindow
{
    /// <summary>右键 →「找相似（语义）…」。</summary>
    private async void SemanticSimilar_Click(object sender, RoutedEventArgs e)
    {
        var item = _detailItem ?? (_selected.Count == 1 ? _selected.First() : null);

        if (item is null)
        {
            ShowToast("先选中一个素材");
            return;
        }

        string query = item.FilePath;
        var sw = System.Diagnostics.Stopwatch.StartNew();

        try
        {
            ShowToast("正在按音色找…");

            var vec = await EnsureVectorAsync(query);

            if (vec is null)
            {
                ShowToast("这条素材编不出向量（解不开或太短）");
                return;
            }

            int covered = _semantic?.DoneCount ?? 0;

            if (covered == 0)
            {
                ShowToast("语义索引还没建，先在试听条右边点「语义」胶囊开始建");
                return;
            }

            var hits = await Task.Run(() =>
            {
                var index = new SemanticIndex(_db!);
                return index.Nearest(vec, ClapEmbedder.ModelIdStatic, 1, topN: 300)
                            .Where(h => !string.Equals(h.Path, query, StringComparison.OrdinalIgnoreCase))
                            .ToList();
            });

            if (hits.Count == 0)
            {
                ShowToast($"已建 {covered:N0} 条里没找到相近的（索引还在慢慢补）");
                return;
            }

            var ordered = hits.Select(h => h.Path).ToList();
            string title = "相似（语义）：" + item.DisplayName;

            // 复用现有相似视图：它已经处理好 _viewKind / 页签 / 排序
            LoadSimilarView(query, ordered, title);

            sw.Stop();
            Log.Action("search", $"semantic-similar query={Path.GetFileName(query)} found={ordered.Count} covered={covered} ms={sw.ElapsedMilliseconds}");

            if (covered < 500)
                ShowToast($"找到 {ordered.Count} 条（已建索引 {covered:N0} 条，结果会越来越全）");
        }
        catch (Exception ex)
        {
            Log.Warn("语义", "找相似失败", ex);
            ShowToast("找相似出错了，日志里有详情");
        }
    }

    /// <summary>
    /// 普通搜索的**语义补充**：字面命中很少时，用文本塔把查询编码，取一批近邻当「可能相关」。
    ///
    /// 只在文本模型**已经加载过**时才做（用户用过 `~` 搜才会加载）——
    /// 否则一次搜索就要在后台偷偷读 120 MB 模型，那是不可接受的。
    /// 想更早生效：先按 `~` 搜一次，模型就常驻了。
    /// </summary>
    internal void AppendSemanticExtras(string query, HashSet<string> have, List<SoundVault.App.Models.AssetItem> extras,
                                       int max = 40)
    {
        try
        {
            if (_textEmbedder is null || _db is null || query.Length < 2) return;

            int covered = _semantic?.DoneCount ?? 0;
            if (covered < 20) return;

            var vec = _textEmbedder.Embed(query);
            if (vec is null) return;

            var index = new SemanticIndex(_db);
            int added = 0;

            foreach (var hit in index.Nearest(vec, ClapEmbedder.ModelIdStatic, 1, topN: max * 4))
            {
                if (have.Contains(hit.Path)) continue;

                var item = _all.FirstOrDefault(a => string.Equals(a.FilePath, hit.Path, StringComparison.OrdinalIgnoreCase));
                if (item is null) continue;

                extras.Add(item);
                have.Add(hit.Path);

                if (++added >= max) break;
            }

            if (added > 0) Log.Info("语义", $"搜索「{query}」语义补充 {added} 条（索引 {covered}）");
        }
        catch (Exception ex)
        {
            Log.Warn("语义", "搜索语义补充失败", ex);
        }
    }
    /// <summary>取（或现场算）某个文件的向量。</summary>
    private async Task<float[]?> EnsureVectorAsync(string path)
    {
        if (_db is null) return null;

        var existing = _db.EmbGet(path, ClapEmbedder.ModelIdStatic, 1);

        if (existing is not null) return existing;

        var cfg = Environment.GetEnvironmentVariable("SV_CLAP_MODEL") is { Length: > 0 } m && File.Exists(m)
            ? m
            : Path.Combine(AppContext.BaseDirectory, "models", "clap_audio_model.onnx");

        if (!File.Exists(cfg))
            cfg = Path.Combine(AppPaths.DataDir, "models", "clap_audio_model.onnx");

        if (!File.Exists(cfg)) return null;

        var mono = await Task.Run(() =>
        {
            try
            {
                using var reader = Audio.AudioClip.OpenReader(path, background: true);
                if (reader is null) return (float[]?)null;

                var sp = reader.ToSampleProvider();
                int ch = Math.Max(1, sp.WaveFormat.Channels);
                int rate = sp.WaveFormat.SampleRate;
                int frames = (int)Math.Min(rate * 10.0, reader.Length / Math.Max(1, reader.WaveFormat.BlockAlign));
                var buf = new float[frames * ch];
                int read = sp.Read(buf, 0, buf.Length);
                var m = new float[read / ch];

                for (int i = 0; i < m.Length; i++)
                {
                    float s = 0;
                    for (int c = 0; c < ch; c++) s += buf[i * ch + c];
                    m[i] = s / ch;
                }

                return (float[]?)m;
            }
            catch { return null; }
        });

        if (mono is null) return null;

        return await Task.Run(() =>
        {
            using var emb = new ClapEmbedder(cfg);
            var v = emb.Embed(mono, 48000);

            if (v is not null)
            {
                var index = new SemanticIndex(_db!);
                index.SaveVector(path, ClapEmbedder.ModelIdStatic, 1, v);
            }

            return v;
        });
    }
}
