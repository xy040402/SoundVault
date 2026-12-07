using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using NAudio.Wave;
using SoundVault.App.Services;

namespace SoundVault.App;

/// <summary>
/// CLAP 吞吐基准（`SV_CLAP_BENCH=1`）——给"百万级索引到底要多久"提供真实数字。
///
/// 测的东西：
///   · 单条 / 批 8 / 批 16 / 批 32 的**延迟**
///   · 多会话并行的**吞吐**（条/秒）——索引跑的是吞吐，不是延迟
///   · 同一套矩阵在不同模型上重复（quantized / fp32 / fp16）×（CPU / DirectML）
///
/// 环境变量：
///   SV_CLAP_BENCH=1        开跑
///   SV_CLAP_MODEL=path     指定模型（默认 quantized）
///   SV_CLAP_GPU=1          走 DirectML
///   SV_CLAP_PARALLEL=n     并行会话数（默认 = 4）
///   SV_CLAP_CLIPS=n        取样条数（默认 16）
/// </summary>
public partial class MainWindow
{
    private void RunClapBench()
    {
        var lines = new List<string>();
        var gate = new object();

        void Say(string s)
        {
            lock (gate) lines.Add(s);
            Services.Log.Info("CLAP基准", s);
        }

        try
        {
            var model = Environment.GetEnvironmentVariable("SV_CLAP_MODEL") is { Length: > 0 } m
                ? m
                : @"D:\deepseek harness workspace\tools\models\clap\audio_model_quantized.onnx";

            bool gpu = Environment.GetEnvironmentVariable("SV_CLAP_GPU") == "1";
            int parallel = int.TryParse(Environment.GetEnvironmentVariable("SV_CLAP_PARALLEL"), out var pp) && pp > 0 ? pp : 4;
            int want = int.TryParse(Environment.GetEnvironmentVariable("SV_CLAP_CLIPS"), out var cc) && cc > 0 ? cc : 16;

            if (!File.Exists(model))
            {
                Say("跳过：模型不存在 " + model);
                return;
            }

            // 取样本（解码一次，后面复用）
            var paths = _db?.FilesAll().Select(f => f.Path).Where(File.Exists).Take(want).ToList() ?? new List<string>();
            var monos = new List<float[]>();
            int rate = 48000;

            foreach (var p in paths)
            {
                try
                {
                    using var reader = Audio.AudioClip.OpenReader(p);
                    if (reader is null) continue;

                    var sp = reader.ToSampleProvider();
                    int ch = Math.Max(1, sp.WaveFormat.Channels);
                    rate = sp.WaveFormat.SampleRate;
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

                    monos.Add(mono);
                }
                catch { }
            }

            if (monos.Count < 4)
            {
                Say("跳过：可用样本不足");
                return;
            }

            Say($"模型 {Path.GetFileName(model)}  {(gpu ? "DirectML" : "CPU")}  样本 {monos.Count} 条  并行 {parallel}");

            using var emb = new ClapEmbedder(model, useGpu: gpu);

            // ① 单条
            var sw = Stopwatch.StartNew();
            foreach (var mono in monos) emb.Embed(mono, rate);
            sw.Stop();
            Say($"单条：{sw.ElapsedMilliseconds / (double)monos.Count:0} ms/条");

            // ② 批 8 / 16 / 32
            foreach (var batch in new[] { 8, 16, 32 })
            {
                if (monos.Count < batch) continue;

                var chunks = Chunk(monos, batch);
                var swb = Stopwatch.StartNew();

                foreach (var c in chunks) emb.EmbedBatch(c, rate);

                swb.Stop();
                Say($"批 {batch}：{swb.ElapsedMilliseconds / (double)monos.Count:0} ms/条");
            }

            // ③ 并行吞吐（每个会话各自跑一遍批 8）
            var chunk8 = Chunk(monos, Math.Min(8, monos.Count));
            var swp = Stopwatch.StartNew();

            Parallel.For(0, parallel, new ParallelOptions { MaxDegreeOfParallelism = parallel }, _ =>
            {
                using var e2 = new ClapEmbedder(model, useGpu: gpu);

                foreach (var c in chunk8) e2.EmbedBatch(c, rate);
            });

            swp.Stop();

            // 每个并行会话都完整跑了一遍所有 chunk，所以总条数要乘 parallel
            int perWorker = chunk8.Count * Math.Min(8, monos.Count);
            double clips = perWorker * (double)parallel;
            double perSec = clips / Math.Max(0.001, swp.ElapsedMilliseconds / 1000.0);
            double minutes10k = perSec > 0 ? 10000 / perSec / 60.0 : 0;

            Say($"并行 {parallel} × 批 8：共 {clips:0} 条 / 墙钟 {swp.ElapsedMilliseconds} ms → {perSec:0.00} 条/秒"
                + $"（1 万条约 {minutes10k:0.0} 分钟，100 万条约 {minutes10k * 100 / 60:0.0} 小时）");
        }
        catch (Exception ex)
        {
            Say("基准异常：" + ex.Message);
        }
        finally
        {
            try { File.WriteAllText(Path.Combine(Path.GetTempPath(), "sv-clap-bench.txt"), string.Join("\n", lines)); }
            catch { }
        }
    }

    private static List<List<float[]>> Chunk(List<float[]> src, int size)
    {
        var outl = new List<List<float[]>>();

        for (int i = 0; i < src.Count; i += size) outl.Add(src.GetRange(i, Math.Min(size, src.Count - i)));

        return outl;
    }
}
