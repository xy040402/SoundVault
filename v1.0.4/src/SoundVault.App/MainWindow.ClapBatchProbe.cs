using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using NAudio.Wave;
using SoundVault.App.Services;

namespace SoundVault.App;

/// <summary>
/// 批推理压测（`SV_CLAP_BATCH=1`）：取 8 条素材，比较"逐条编码"与"批 8 编码"的总耗时。
/// 目标：把单条 300 ms 摊到 100 ms 以内（M2 验收里唯一没达标的指标）。
/// </summary>
public partial class MainWindow
{
    private void RunClapBatchProbe()
    {
        var lines = new List<string>();

        void Say(string s)
        {
            lines.Add(s);
            Services.Log.Info("CLAP批测", s);
        }

        try
        {
            var model = Environment.GetEnvironmentVariable("SV_CLAP_MODEL") is { Length: > 0 } m ? m : @"D:\deepseek harness workspace\tools\models\clap\audio_model_quantized.onnx";
            if (!File.Exists(model))
            {
                Say("跳过：模型不存在");
                return;
            }

            var paths = _db?.FilesAll().Select(f => f.Path).Where(File.Exists).Take(8).ToList() ?? new List<string>();
            if (paths.Count < 4)
            {
                Say("跳过：样本不足");
                return;
            }

            var monos = new List<float[]>();
            var rates = new List<int>();

            foreach (var p in paths)
            {
                try
                {
                    using var reader = Audio.AudioClip.OpenReader(p);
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

                    monos.Add(mono);
                    rates.Add(rate);
                }
                catch { }
            }

            if (monos.Count == 0)
            {
                Say("跳过：解码失败");
                return;
            }

            using var emb = new ClapEmbedder(model, useGpu: Environment.GetEnvironmentVariable("SV_CLAP_GPU") == "1");

            // 逐条
            var swSingle = Stopwatch.StartNew();
            foreach (var (mono, i) in monos.Select((m, i) => (m, i))) emb.Embed(mono, rates[i]);
            swSingle.Stop();

            // 批（8 条一次）
            var swBatch = Stopwatch.StartNew();
            emb.EmbedBatch(monos, rates[0]);
            swBatch.Stop();

            int n = monos.Count;

            Say($"样本 {n} 条");
            Say($"逐条：{swSingle.ElapsedMilliseconds} ms → 单条 {swSingle.ElapsedMilliseconds / (double)n:0} ms");
            Say($"批 {n}：{swBatch.ElapsedMilliseconds} ms → 单条 {swBatch.ElapsedMilliseconds / (double)n:0} ms");
            Say($"提速 {(swSingle.Elapsed.TotalMilliseconds / Math.Max(1, swBatch.Elapsed.TotalMilliseconds)):0.0}×");
        }
        catch (Exception ex)
        {
            Say("批测异常：" + ex.Message);
        }
        finally
        {
            try { File.WriteAllText(Path.Combine(Path.GetTempPath(), "sv-clap-batch.txt"), string.Join("\n", lines)); }
            catch { }
        }
    }
}
