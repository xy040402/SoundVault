using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using NAudio.Wave;
using SoundVault.App.Services;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace SoundVault.App;

/// <summary>
/// 形状压测（`SV_CLAP_SHAPE=1`）：CLAP 音频塔对 input_features 的排布很挑，
/// 传错形状不会报错、只是**默默忽略输入**（表现为"真实素材 vs 静音"相似度也 0.998）。
/// 这里把几种常见排布各跑一遍，用"真实 vs 静音"的余弦选对的那个。
/// </summary>
public partial class MainWindow
{
    private void RunClapShapeProbe()
    {
        var lines = new List<string>();

        void Say(string s)
        {
            lines.Add(s);
            Services.Log.Info("CLAP形状", s);
        }

        try
        {
            var model = @"D:\deepseek harness workspace\tools\models\clap\audio_model_quantized.onnx";
            if (!File.Exists(model))
            {
                Say("跳过：模型不存在");
                return;
            }

            var path = _db?.FilesAll().Select(f => f.Path)
                .FirstOrDefault(p => p.Contains("AK47_BURST_2M_STE_01", StringComparison.OrdinalIgnoreCase));

            if (path is null)
            {
                Say("跳过：找不到样本");
                return;
            }

            float[] mono;

            using (var reader = Audio.AudioClip.OpenReader(path))
            {
                if (reader is null) return;

                var sp = reader.ToSampleProvider();
                int ch = Math.Max(1, sp.WaveFormat.Channels);
                int rate = sp.WaveFormat.SampleRate;
                int frames = (int)Math.Min(rate * 10.0, reader.Length / Math.Max(1, reader.WaveFormat.BlockAlign));
                var buf = new float[frames * ch];
                int read = sp.Read(buf, 0, buf.Length);
                mono = new float[read / ch];

                for (int i = 0; i < mono.Length; i++)
                {
                    float s = 0;
                    for (int c = 0; c < ch; c++) s += buf[i * ch + c];
                    mono[i] = s / ch;
                }
            }

            using var emb = new ClapEmbedder(model);
            var melReal = emb.RawLogMelForTest(emb.ResampleForTest(mono, 192000));
            var melSil = emb.RawLogMelForTest(new float[48000 * 3]);

            using var session = new InferenceSession(model);
            string input = session.InputMetadata.Keys.First(k => session.InputMetadata[k].ElementType == typeof(float));
            string output = session.OutputMetadata.Keys
                .OrderByDescending(k => k.Equals("audio_embeds", StringComparison.OrdinalIgnoreCase) ? 2
                                      : k.Contains("audio", StringComparison.OrdinalIgnoreCase) ? 1 : 0).First();

            float[] Run(float[] mel, int[] shape)
            {
                var data = new float[mel.Length];
                Array.Copy(mel, data, mel.Length);

                var tensor = new DenseTensor<float>(data, shape);
                var inputs = new List<NamedOnnxValue>();
                inputs.Add(NamedOnnxValue.CreateFromTensor(input, tensor));

                foreach (var kv in session.InputMetadata)
                {
                    if (kv.Key == input || kv.Value.ElementType != typeof(long)) continue;

                    int len = kv.Value.Dimensions.Length >= 2 && kv.Value.Dimensions[1] > 0 ? (int)kv.Value.Dimensions[1] : 77;
                    var ids = new DenseTensor<long>(new long[len], new[] { 1, len });

                    if (kv.Key.Contains("mask", StringComparison.OrdinalIgnoreCase))
                        for (int i = 0; i < len; i++) ids[0, i] = 1;

                    inputs.Add(NamedOnnxValue.CreateFromTensor(kv.Key, ids));
                }

                using var r = session.Run(inputs);
                return r.First(x => x.Name == output).AsEnumerable<float>().ToArray();
            }

            double Cos(float[] a, float[] b)
            {
                double d = 0, na = 0, nb = 0;
                for (int i = 0; i < Math.Min(a.Length, b.Length); i++) { d += (double)a[i] * b[i]; na += (double)a[i] * a[i]; nb += (double)b[i] * b[i]; }
                return d / Math.Max(1e-9, Math.Sqrt(na) * Math.Sqrt(nb));
            }

            var shapes = new (string Name, int[] Dims)[]
            {
                ("[1,1,1000,64]", new[] { 1, 1, 1000, 64 }),
                ("[1,1000,64]",   new[] { 1, 1000, 64 }),
                ("[1000,64]",     new[] { 1000, 64 }),
            };

            // 手动做一遍"按本文件归一化"，看是不是归一化把差异抹掉了
            float[] Norm(float[] mel)
            {
                double mean = mel.Average(x => (double)x);
                double std = Math.Sqrt(mel.Select(x => (double)x * x).Average() - mean * mean);
                if (std < 1e-9) std = 1;

                var o = new float[mel.Length];
                for (int i = 0; i < mel.Length; i++) o[i] = (float)((mel[i] - mean) / (std * 2));
                return o;
            }

            try
            {
                var nReal = Run(Norm(melReal), new[] { 1, 1, 1000, 64 });
                var nSil = Run(Norm(melSil), new[] { 1, 1, 1000, 64 });
                Say($"[归一化后] 真实 vs 静音 cos={Cos(nReal, nSil):0.000}");
            }
            catch (Exception ex) { Say("归一化对照失败：" + ex.Message.Split('\n')[0]); }

            foreach (var s in shapes)
            {
                try
                {
                    var a = Run(melReal, s.Dims);
                    var b = Run(melSil, s.Dims);
                    Say($"{s.Name,-14} 真实 vs 静音 cos={Cos(a, b):0.000}  输出维度={a.Length}");
                }
                catch (Exception ex)
                {
                    Say($"{s.Name,-14} 失败：{ex.Message.Split('\n')[0]}");
                }
            }
        }
        catch (Exception ex)
        {
            Say("形状压测异常：" + ex.Message);
        }
        finally
        {
            try { File.WriteAllText(Path.Combine(Path.GetTempPath(), "sv-clap-shape.txt"), string.Join("\n", lines)); }
            catch { }
        }
    }
}
