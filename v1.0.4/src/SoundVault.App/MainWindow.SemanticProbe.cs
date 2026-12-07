using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using NAudio.Wave;
using System.Linq;

namespace SoundVault.App;

/// <summary>
/// 语义索引的自测探针（`SV_EMBED_BENCH=1`）：
///  1. 真实素材上量"读 1 秒音频 + 降混单声道"的吞吐（这是编码流水线的固定成本）
///  2. 合成 100 万条 int8 向量量一次检索耗时（验证"百万级几十毫秒"的说法）
///
/// 结果写 `%TEMP%\sv-embed-bench.txt`，同时写日志，方便按机器能力重新估算。
/// </summary>
public partial class MainWindow
{
    private void RunEmbedBench()
    {
        var lines = new List<string>();

        void Say(string s)
        {
            lines.Add(s);
            Services.Log.Info("语义压测", s);
        }

        try
        {
            Say($"开始 {DateTime.Now:HH:mm:ss}");

            // ── ① 解码吞吐（真实文件） ───────────────────────
            var paths = _db?.FilesAll().Select(f => f.Path).Where(File.Exists).Take(120).ToList() ?? new List<string>();

            if (paths.Count > 0)
            {
                var sw = Stopwatch.StartNew();
                long bytes = 0;
                int ok = 0;

                foreach (var p in paths)
                {
                    try
                    {
                        // 只解码前 1 秒：流式读，绝不整文件解码（v1 的 61 ms/条就是整解出来的）
                        using var reader = Audio.AudioClip.OpenReader(p);
                        if (reader is null) continue;

                        var sp = reader.ToSampleProvider();
                        int ch = Math.Max(1, sp.WaveFormat.Channels);
                        int rate = Math.Max(8000, sp.WaveFormat.SampleRate);

                        long totalFrames = reader.Length / Math.Max(1, reader.WaveFormat.BlockAlign);
                        int frames = (int)Math.Min(rate, totalFrames);      // 1 秒
                        if (frames <= 0) continue;

                        var buf = new float[frames * ch];
                        int read = sp.Read(buf, 0, buf.Length);
                        if (read <= 0) continue;

                        var mono = new float[read / ch];

                        for (int i = 0; i < mono.Length; i++)
                        {
                            float sum = 0;

                            for (int c = 0; c < ch; c++) sum += buf[i * ch + c];

                            mono[i] = sum / ch;
                        }

                        ok++;
                        bytes += new FileInfo(p).Length;
                    }
                    catch { }
                }

                sw.Stop();

                if (ok > 0)
                {
                    double perFile = sw.Elapsed.TotalMilliseconds / ok;
                    Say($"解码：{ok} 条 / {sw.Elapsed.TotalMilliseconds:0} ms → 单条 {perFile:0.0} ms（含读盘+降混）");
                    Say($"      平均文件 {bytes / 1024.0 / 1024 / ok:0.0} MB；折算 100 万条 = {perFile * 1_000_000 / 1000 / 60:0} 分钟（单线程）");
                }
            }
            else
            {
                Say("解码：没有可用的样本文件（库为空？）");
            }

            // ── ② 百万级检索耗时（合成数据） ──────────────────
            const int N = 1_000_000;
            const int Dim = 256;            // 512 维在实际量化后可按需减半
            var rng = new Random(12345);
            var query = new byte[Dim];
            rng.NextBytes(query);

            var pool = new byte[N][];

            for (int i = 0; i < N; i++)
            {
                var v = new byte[Dim];
                // 用简单模式填充，避免 1M 次 NextBytes 本身太慢
                for (int d = 0; d < Dim; d++) v[d] = (byte)((i * 31 + d * 17) & 0xFF);
                pool[i] = v;
            }

            Say($"检索：合成 {N:N0} 条 × {Dim} 维 int8（{N * Dim / 1024.0 / 1024:0} MB）");

            // 单线程 vs 并行：验证"百万级几十毫秒"要靠并行扫（内存带宽型任务）
            void Scan(bool parallel)
            {
                int bestLocal = int.MinValue;
                int idxLocal = -1;
                var sw = Stopwatch.StartNew();

                void Row(int i)
                {
                    var v = pool[i];
                    int sum = 0;

                    for (int d = 0; d < Dim; d++) sum += (sbyte)query[d] * (sbyte)v[d];

                    if (sum > bestLocal) { bestLocal = sum; idxLocal = i; }
                }

                if (parallel) System.Threading.Tasks.Parallel.For(0, N, Row);
                else for (int i = 0; i < N; i++) Row(i);

                sw.Stop();
                Say($"      {(parallel ? "并行" : "单线程")} 全量扫描 {sw.Elapsed.TotalMilliseconds:0.0} ms" +
                    $"（命中 #{idxLocal}）· 折算 512 维 {sw.Elapsed.TotalMilliseconds * 512 / Dim:0.0} ms");
            }

            Scan(false);
            Scan(true);
            Say($"      逻辑核心数 {Environment.ProcessorCount}");
        }
        catch (Exception ex)
        {
            Say("压测失败：" + ex.Message);
        }
        finally
        {
            try
            {
                File.WriteAllLines(Path.Combine(Path.GetTempPath(), "sv-embed-bench.txt"), lines);
            }
            catch { }
        }
    }
}
