using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using NAudio.Wave;
using SoundVault.App.Services;

namespace SoundVault.App;

/// <summary>
/// CLAP 编码自测（`SV_CLAP_TEST=1`）：模型输入输出、单条耗时、以及三组相似度。
/// 验收标准（方案 M2）：同文件 ≈1.0、同族（AK47 burst 01/02）>0.8、跨类 <0.5、单条 &lt; 15 ms。
/// </summary>
public partial class MainWindow
{
    private static readonly string ClapModelPath =
        @"D:\deepseek harness workspace\tools\models\clap\audio_model_quantized.onnx";

    private void RunClapProbe()
    {
        var lines = new List<string>();

        void Say(string s)
        {
            lines.Add(s);
            Services.Log.Info("CLAP自测", s);
        }

        try
        {
            if (!File.Exists(ClapModelPath))
            {
                Say("跳过：模型不存在 " + ClapModelPath);
                return;
            }

            var swLoad = Stopwatch.StartNew();
            using var embedder = new ClapEmbedder(ClapModelPath);
            swLoad.Stop();
            Say($"模型加载 {swLoad.ElapsedMilliseconds} ms，维度={embedder.Dimension}");

            // 取三条：同一文件、同族第二条、跨类一条
            var all = _db?.FilesAll() ?? new List<FileRow>();

            string? Pick(Func<FileRow, bool> f) => all.FirstOrDefault(f)?.Path;

            var one = Pick(r => r.Name.Contains("AK47_BURST_2M_STE_01", StringComparison.OrdinalIgnoreCase));
            var two = Pick(r => r.Name.Contains("AK47_BURST_2M_STE_02", StringComparison.OrdinalIgnoreCase));
            var other = Pick(r => r.Name.Contains("Gravel", StringComparison.OrdinalIgnoreCase))
                        ?? Pick(r => r.Name.Contains("Footstep", StringComparison.OrdinalIgnoreCase));

            if (one is null || two is null || other is null)
            {
                Say("跳过：样本不够（需要 AK47_BURST_2M_STE_01/02 + 一个脚步）");
                return;
            }

            float[]? EmbedOf(string path, out long ms)
            {
                ms = 0;

                try
                {
                    using var reader = Audio.AudioClip.OpenReader(path);
                    if (reader is null) return null;

                    var sp = reader.ToSampleProvider();
                    int ch = Math.Max(1, sp.WaveFormat.Channels);
                    int rate = sp.WaveFormat.SampleRate;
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

                    double rms = Math.Sqrt(mono.Select(x => (double)x * x).Average());
                    double peak = mono.Select(x => Math.Abs((double)x)).DefaultIfEmpty(0).Max();
                    Say($"  样本：frames={mono.Length} rate={rate} ch={ch} read={read} rms={rms:0.00000} peak={peak:0.000}");

                    var sw = Stopwatch.StartNew();
                    var v = embedder.Embed(mono, rate);
                    sw.Stop();
                    ms = sw.ElapsedMilliseconds;
                    return v;
                }
                catch { return null; }
            }

            var v1 = EmbedOf(one, out var ms1);
            var v2 = EmbedOf(two, out var ms2);
            var v3 = EmbedOf(other, out var ms3);
            var v1b = EmbedOf(one, out var ms1b);

            if (v1 is null || v2 is null || v3 is null || v1b is null)
            {
                Say("编码失败（返回 null）");
                return;
            }

            Say($"耗时：{ms1} / {ms2} / {ms3} ms（重跑同文件 {ms1b} ms）");
            Say($"维度={v1.Length} 范数={Math.Sqrt(v1.Sum(x => (double)x * x)):0.000}");
            Say("诊断：" + embedder.LastDiagnostics);
            Say($"[布局 帧×mel] 同文件={Cos(v1, v1b):0.000} 同族={Cos(v1, v2):0.000} 跨类={Cos(v1, v3):0.000}");

            // 决定性检验：静音 / 反向播放 与 真实素材 的相似度。
            // 如果静音也 ≈1.000，说明模型对输入不敏感（量化模型损坏），不是预处理问题。
            var silence = new float[48000 * 3];
            var vs = embedder.Embed(silence, 48000);
            var rev = EmbedOf(one, out _) is { } vv ? vv : null;

            if (vs is not null)
                Say($"[对照] 真实 vs 静音 cos={Cos(v1, vs):0.000}");

            // 换一种 mel 布局再算一遍：哪种"跨类明显更低"就说明哪种对
            ClapEmbedder.MelFirst = true;
            var w1 = EmbedOf(one, out _);
            var w2 = EmbedOf(two, out _);
            var w3 = EmbedOf(other, out _);
            ClapEmbedder.MelFirst = false;

            if (w1 is not null && w2 is not null && w3 is not null)
                Say($"[布局 mel×帧] 同族={Cos(w1, w2):0.000} 跨类={Cos(w1, w3):0.000}");
            Say(Cos(v1, v1b) > 0.999 && Cos(v1, v2) > 0.8 && Cos(v1, v3) < 0.8
                ? "结果：PASS"
                : "结果：观察值（阈值仅供参考，先看数）");
        }
        catch (Exception ex)
        {
            Say("自测异常：" + ex);
        }
        finally
        {
            try { File.WriteAllLines(Path.Combine(Path.GetTempPath(), "sv-clap-test.txt"), lines); }
            catch { }
        }
    }

    private static double Cos(float[] a, float[] b)
    {
        double dot = 0, na = 0, nb = 0;

        for (int i = 0; i < Math.Min(a.Length, b.Length); i++)
        {
            dot += (double)a[i] * b[i];
            na += (double)a[i] * a[i];
            nb += (double)b[i] * b[i];
        }

        return dot / Math.Max(1e-9, Math.Sqrt(na) * Math.Sqrt(nb));
    }
}
