using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using NAudio.Wave;
using SoundVault.App.Services;

namespace SoundVault.App;

/// <summary>
/// 「用选区找相似（语义）」：只拿波形上选中的那一段去找，而不是整条素材。
///
/// 场景：一条 30 秒的环境音里，只有第 12–14 秒是某种特定的门响；
/// 想找"和这段一样的声音"，整条编码会被其它内容稀释，选区编码才对得上。
/// （SoundSeeker 也有这条：波形选区 → `render_selection_wav_bytes` → 找相似。）
/// </summary>
public partial class MainWindow
{
    private async void SemanticSimilarToSelection_Click(object sender, RoutedEventArgs e)
    {
        var item = _detailItem ?? (_selected.Count == 1 ? _selected.First() : null);

        if (item is null)
        {
            ShowToast("先选中一个素材");
            return;
        }

        double inMs = DetailWave?.InMs ?? 0;
        double outMs = DetailWave?.OutMs ?? 0;
        double lenMs = outMs - inMs;

        if (lenMs < Audio.SliceRenderer.MinSliceMs)
        {
            ShowToast($"先在这条的波形上拖一段选区（至少 {Audio.SliceRenderer.MinSliceMs:0} 毫秒）");
            return;
        }

        string? tmp = null;

        try
        {
            ShowToast($"正在按选区找（{lenMs / 1000.0:0.0} 秒）…");

            // ① 把选区切成临时 wav（渲染器已经处理过各种格式与重采样）
            tmp = await Task.Run(() => Audio.SliceRenderer.Render(item.FilePath, inMs, outMs, null,
                                                                 "语义选区_" + Guid.NewGuid().ToString("N")[..6]));

            if (tmp is null || !File.Exists(tmp))
            {
                ShowToast("这段选区切不出来（太短或解不开）");
                return;
            }

            // ② 编码 + 检索
            var path = tmp;
            var result = await Task.Run(() =>
            {
                var mono = DecodeToMono(path, out int rate);
                if (mono is null) return (null, (List<SemanticHit>?)null);

                var cfg = Environment.GetEnvironmentVariable("SV_CLAP_MODEL") is { Length: > 0 } m && File.Exists(m)
                    ? m
                    : Path.Combine(AppContext.BaseDirectory, "models", "clap_audio_model.onnx");

                if (!File.Exists(cfg)) cfg = Path.Combine(AppPaths.DataDir, "models", "clap_audio_model.onnx");
                if (!File.Exists(cfg)) return (null, null);

                using var emb = new ClapEmbedder(cfg);
                var v = emb.Embed(mono, rate);
                if (v is null) return (null, null);

                var index = new SemanticIndex(_db!);
                var hits = index.Nearest(v, ClapEmbedder.ModelIdStatic, 1, topN: 200);
                return (v, (List<SemanticHit>?)hits);
            });

            if (result.Item2 is null || result.Item2.Count == 0)
            {
                ShowToast("没找到相近的（语义索引还没建够？）");
                return;
            }

            var ordered = result.Item2.Select(h => h.Path).ToList();
            LoadSimilarView(ordered.First(), ordered,
                $"选区相似（{inMs / 1000.0:0.0}–{outMs / 1000.0:0.0}s）：{item.DisplayName}");

            Log.Action("search", $"semantic-similar-selection file={Path.GetFileName(item.FilePath)} " +
                                 $"range={inMs:0}-{outMs:0}ms found={ordered.Count}");
        }
        catch (Exception ex)
        {
            Log.Warn("语义", "选区找相似失败", ex);
            ShowToast("选区找相似出错了，日志里有详情");
        }
        finally
        {
            // 临时切片用完就删（SliceRenderer 默认放数据目录 cache\slices）
            try { if (tmp is not null && File.Exists(tmp)) File.Delete(tmp); } catch { }
        }
    }

    private static float[]? DecodeToMono(string path, out int rate)
    {
        rate = 48000;

        try
        {
            using var reader = Audio.AudioClip.OpenReader(path, background: true);
            if (reader is null) return null;

            var sp = reader.ToSampleProvider();
            int ch = Math.Max(1, sp.WaveFormat.Channels);
            rate = sp.WaveFormat.SampleRate;
            int frames = (int)Math.Min(rate * 10.0, reader.Length / Math.Max(1, reader.WaveFormat.BlockAlign));

            if (frames <= 0) return null;

            var buf = new float[frames * ch];
            int read = sp.Read(buf, 0, buf.Length);
            var mono = new float[read / ch];

            for (int i = 0; i < mono.Length; i++)
            {
                float s = 0;
                for (int c = 0; c < ch; c++) s += buf[i * ch + c];
                mono[i] = s / ch;
            }

            return mono;
        }
        catch
        {
            return null;
        }
    }
}
