using System;
using System.IO;
using System.Linq;
using System.Text;
using NAudio.Wave;
using SoundVault.App.Services;

namespace SoundVault.App;

/// <summary>
/// mel 预处理比对用的导出（`SV_MEL_DUMP=1`）：
/// 把"48k 单声道样本"和"未归一化 log-mel"落盘，交给 `tools/dev/mel-compare.py` 与 numpy 参考实现逐帧比对。
/// </summary>
public partial class MainWindow
{
    private void RunMelDump()
    {
        var outDir = @"D:\deepseek harness workspace\.scratch\mel-dump";
        Directory.CreateDirectory(outDir);

        try
        {
            var path = _db?.FilesAll()
                .Select(f => f.Path)
                .FirstOrDefault(p => p.Contains("AK47_BURST_2M_STE_01", StringComparison.OrdinalIgnoreCase));

            if (path is null)
            {
                File.WriteAllText(Path.Combine(outDir, "error.txt"), "找不到样本文件");
                return;
            }

            using var reader = Audio.AudioClip.OpenReader(path);
            if (reader is null) return;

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
            int sr = rate;

            using var embedder = new ClapEmbedder(
                @"D:\deepseek harness workspace\tools\models\clap\audio_model_quantized.onnx");

            var pcm48 = embedder.ResampleForTest(mono, sr);
            var raw = embedder.RawLogMelForTest(pcm48);

            // ① 样本（float32 小端）
            using (var fs = File.Create(Path.Combine(outDir, "pcm48.f32")))
            using (var bw = new BinaryWriter(fs))
                foreach (var v in pcm48) bw.Write(v);

            // ② 原始 log-mel（文本，1000 行 × 64 列）
            using (var sw = new StreamWriter(Path.Combine(outDir, "mel_cs.txt"), false, Encoding.UTF8))
            {
                for (int t = 0; t < 1000; t++)
                    sw.WriteLine(string.Join(",", Enumerable.Range(0, 64).Select(m => raw[t * 64 + m].ToString("0.000"))));
            }

            File.WriteAllText(Path.Combine(outDir, "meta.txt"),
                $"source={path}\nrate={sr}\npcmLen={pcm48.Length}\nmelLen={raw.Length}\n");
        }
        catch (Exception ex)
        {
            try { File.WriteAllText(Path.Combine(outDir, "error.txt"), ex.ToString()); } catch { }
        }
    }
}
