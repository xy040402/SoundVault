using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace SoundVault.App.Services;

/// <summary>
/// CLAP 音频编码器（方案 A 的推理部分）。
///
/// 预处理按 `Xenova/clap-htsat-unfused` 的 `preprocessor_config.json` 复刻：
///   48 kHz · n_fft 1024 · hop 480 · 64 mel · fmin 50 · fmax 14000 · 1000 帧（约 10 秒）
///   → mel 功率谱 → 10·log10(clamp) → **(x-mean)/std**（按本文件自身的 mel 统计量归一化）
///
/// 模型只加载一次（153 MB，加载 ~1–2 秒），之后每条编码几十毫秒。
/// </summary>
public sealed class ClapEmbedder : IEmbedder, IDisposable
{
    private const int SampleRate = 48000;
    private const int NFft = 1024;
    private const int Hop = 480;
    private const int NMels = 64;
    private const int Frames = 1000;
    private const double FMin = 50;
    private const double FMax = 14000;

    private readonly InferenceSession _session;
    private readonly string _inputName;
    private readonly string _outputName;
    private readonly double[,] _melBank;      // [64, 513]

    /// <summary>模型标识（写进索引里，换模型时要靠它区分）。</summary>
    public const string ModelIdStatic = "clap-htsat-unfused-q8";

    public string ModelId { get; }

    /// <summary>最近一次编码的诊断（mel 统计 / 归一化前的范数），自测用。</summary>
    public string LastDiagnostics { get; private set; } = "";

    /// <summary>mel 张量布局：fm = [帧, mel]，mf = [mel, 帧]（有的导出是这个顺序）。自测用。</summary>
    public static bool MelFirst { get; set; }
    public int Dimension { get; private set; } = 512;

    public ClapEmbedder(string modelPath, bool useGpu = false)
    {
        ModelId = ModelIdStatic;

        if (useGpu)
        {
            try
            {
                var so = new SessionOptions();
                so.AppendExecutionProvider_DML(0);
                _session = new InferenceSession(modelPath, so);
                Services.Log.Info("CLAP", "已启用 DirectML（GPU）");
            }
            catch (Exception ex)
            {
                Services.Log.Warn("CLAP", "DirectML 不可用，退回 CPU：" + ex.Message);
                _session = new InferenceSession(modelPath);
            }
        }
        else
        {
            _session = new InferenceSession(modelPath);
        }

        // 这个导出同时带文本塔（input_ids / attention_mask，Int64），
        // 音频输入要按"名字带 input_features 且是 Float"挑，不能取第一个。
        _inputName = _session.InputMetadata
            .Where(kv => kv.Value.ElementType == typeof(float))
            .OrderByDescending(kv => kv.Key.Contains("feature", StringComparison.OrdinalIgnoreCase))
            .Select(kv => kv.Key)
            .FirstOrDefault()
            ?? _session.InputMetadata.First().Key;

        // 优先 audio_embeds（这个导出还带文本塔，别拿 text_embeds 去当音频向量）
        _outputName = _session.OutputMetadata.Keys
            .OrderByDescending(k => k.Equals("audio_embeds", StringComparison.OrdinalIgnoreCase) ? 2
                                  : k.Contains("audio", StringComparison.OrdinalIgnoreCase) && k.Contains("embed", StringComparison.OrdinalIgnoreCase) ? 1 : 0)
            .First();

        Services.Log.Info("CLAP", "输入=" + string.Join(",", _session.InputMetadata.Select(kv => kv.Key + ":" + kv.Value.ElementType.Name)) +
                                 " 输出=" + string.Join(",", _session.OutputMetadata.Select(kv => kv.Key + ":" + kv.Value.ElementType.Name)) +
                                 " 选中=" + _inputName + "→" + _outputName);

        _melBank = BuildMelBank();
    }

    public float[]? Embed(float[] mono, int sampleRate)
    {
        try
        {
            var pcm = Resample(mono, sampleRate, SampleRate);

            // 取「最响的 10 秒」（对齐 SoundSeeker 的 crop=loudest-10s repeatpad）：
            // 长素材只取开头 10 秒容易取到静音或淡入，向量就废了。
            pcm = CropLoudest(pcm);

            // 不做"按本文件归一化"：实测这一步会把这套导出模型的输入抹成"和静音几乎一样"
            // （raw log-mel 时 真实 vs 静音 cos=0.067，归一化后变成 0.998）。模型自己会做标准化。
            var mel = ComputeMel(pcm, normalize: false).Raw;

            var dims = _session.InputMetadata[_inputName].Dimensions;
            var data = mel;

            if (MelFirst)
            {
                data = new float[mel.Length];

                for (int t2 = 0; t2 < Frames; t2++)
                    for (int m2 = 0; m2 < NMels; m2++)
                        data[m2 * Frames + t2] = mel[t2 * NMels + m2];
            }

            var shape = dims.Length == 4
                ? (MelFirst ? new[] { 1, 1, NMels, Frames } : new[] { 1, 1, Frames, NMels })
                : dims.Length == 3
                    ? (MelFirst ? new[] { 1, NMels, Frames } : new[] { 1, Frames, NMels })
                    : new[] { 1, Frames * NMels };

            var tensor = new DenseTensor<float>(data, shape);
            var inputs = new List<NamedOnnxValue> { NamedOnnxValue.CreateFromTensor(_inputName, tensor) };

            // 这个导出是"音频塔 + 文本塔"合在一张图里：喂音频时也要给文本输入占位，
            // 否则 ONNX 会在 /text_model 那条分支上报 Shape 错误。
            foreach (var kv in _session.InputMetadata)
            {
                if (kv.Key == _inputName) continue;
                if (kv.Value.ElementType != typeof(long)) continue;

                var textDims = kv.Value.Dimensions;
                int len = textDims.Length >= 2 && textDims[1] > 0 ? (int)textDims[1] : 77;
                var ids = new DenseTensor<long>(new long[1 * len], new[] { 1, len });

                if (kv.Key.Contains("mask", StringComparison.OrdinalIgnoreCase))
                    for (int i = 0; i < len; i++) ids[0, i] = 1;

                inputs.Add(NamedOnnxValue.CreateFromTensor(kv.Key, ids));
            }

            using var results = _session.Run(inputs);
            var output = results.First(r => r.Name == _outputName).AsEnumerable<float>().ToArray();

            // 有些导出给的是 [1, T, D]（每帧一个向量），做平均池化；[1, D] 直接用
            int d = Dimension;
            if (output.Length > d && output.Length % d == 0) d = output.Length / (output.Length / d);

            var vec = output.Length == Dimension ? output : MeanPool(output, Dimension);
            double rawNorm = Math.Sqrt(vec.Sum(x => (double)x * x));
            LastDiagnostics = $"mel(min={_melMin:0.00} max={_melMax:0.00} mean={_melMean:0.00} std={_melStd:0.00}) out(n={vec.Length} rawNorm={rawNorm:0.000})";
            return Normalize(vec);
        }
        catch (Exception ex)
        {
            Services.Log.Warn("CLAP", "编码失败：" + ex.GetType().Name + " " + ex.Message);
            return null;
        }
    }

    private static float[] MeanPool(float[] flat, int dim)
    {
        int frames = flat.Length / dim;
        var acc = new float[dim];

        for (int t = 0; t < frames; t++)
            for (int d = 0; d < dim; d++)
                acc[d] += flat[t * dim + d];

        for (int d = 0; d < dim; d++) acc[d] /= Math.Max(1, frames);

        return acc;
    }

    private static float[] Normalize(float[] v)
    {
        double norm = Math.Sqrt(v.Sum(x => (double)x * x));
        if (norm < 1e-9) return v;

        var outv = new float[v.Length];

        for (int i = 0; i < v.Length; i++) outv[i] = (float)(v[i] / norm);

        return outv;
    }

    // ── 预处理 ────────────────────────────────────────────

    /// <summary>
    /// 从长音频里挑「最响的 10 秒」（1 秒窗、0.5 秒步进）。
    /// 不足 10 秒原样返回（后面按循环补到 10 秒）。
    /// </summary>
    private float[] CropLoudest(float[] pcm)
    {
        int need = SampleRate * 10;
        if (pcm.Length <= need) return pcm;

        int win = SampleRate, hop = SampleRate / 2;
        int bestStart = 0;
        double bestEnergy = -1;

        for (int start = 0; start + win <= pcm.Length; start += hop)
        {
            double sum = 0;

            for (int i = start; i < start + win; i += 4)   // 抽样四分之一点，够判断响度
                sum += (double)pcm[i] * pcm[i];

            if (sum <= bestEnergy) continue;

            bestEnergy = sum;
            bestStart = start;
        }

        // 以最响的那一秒为中心，尽量取 10 秒
        int from = Math.Clamp(bestStart + win / 2 - need / 2, 0, pcm.Length - need);
        var outv = new float[need];
        Array.Copy(pcm, from, outv, 0, need);

        return outv;
    }

    /// <summary>重采样到 48 kHz（自测用）。</summary>
    public float[] ResampleForTest(float[] mono, int sampleRate) => Resample(mono, sampleRate, SampleRate);

    private float[] Resample(float[] src, int from, int to)
    {
        if (from == to) return src;

        double ratio = (double)to / from;
        int n = (int)(src.Length * ratio);
        var dst = new float[n];

        for (int i = 0; i < n; i++)
        {
            double pos = i / ratio;
            int i0 = (int)pos;
            double frac = pos - i0;
            int i1 = Math.Min(i0 + 1, src.Length - 1);

            dst[i] = (float)(src[i0] * (1 - frac) + src[i1] * frac);
        }

        return dst;
    }

    /// <summary>取前 10 秒（不足则循环补），算 log-mel 并按本文件统计量归一化，输出 1000×64。</summary>
    private double _melMin, _melMax, _melMean, _melStd;

    /// <summary>
    /// 批量编码：N 条音频拼成一个 [N,1,1000,64] 张量一次前向。
    /// 单条 300 ms 里很大一块是固定开销，批 8 通常能把分摊成本压到 1/3–1/5。
    /// </summary>
    public List<float[]?> EmbedBatch(IReadOnlyList<float[]> monos, int sampleRate)
    {
        var result = new List<float[]?>(monos.Count);
        if (monos.Count == 0) return result;

        try
        {
            int n = monos.Count;
            var flat = new float[n * Frames * NMels];

            for (int b = 0; b < n; b++)
            {
                var mel = ComputeMel(Resample(monos[b], sampleRate, SampleRate), normalize: false).Raw;
                Array.Copy(mel, 0, flat, b * Frames * NMels, Math.Min(mel.Length, Frames * NMels));
            }

            var tensor = new DenseTensor<float>(flat, new[] { n, 1, Frames, NMels });
            var inputs = new List<NamedOnnxValue> { NamedOnnxValue.CreateFromTensor(_inputName, tensor) };

            using var run = _session.Run(inputs);
            var outv = run.First(r => r.Name == _outputName).AsEnumerable<float>().ToArray();
            int dim = outv.Length / Math.Max(1, n);

            for (int b = 0; b < n; b++)
            {
                var vec = new float[dim];
                Array.Copy(outv, b * dim, vec, 0, dim);
                result.Add(Normalize(vec));
            }

            return result;
        }
        catch (Exception ex)
        {
            Services.Log.Warn("CLAP", "批编码失败：" + ex.Message);
            return result;
        }
    }

    /// <summary>未归一化的 log-mel（dB），布局 [帧, mel]；自测用（和 numpy 参考实现比对）。</summary>
    public float[] RawLogMelForTest(float[] pcm48k) => ComputeMel(pcm48k, normalize: false).Raw;

    private float[] LogMel(float[] pcm) => ComputeMel(pcm, normalize: true).Flat;

    private (float[] Flat, float[] Raw) ComputeMel(float[] pcm, bool normalize)
    {
        int need = SampleRate * 10;
        var window = new float[need];

        for (int i = 0; i < need; i++) window[i] = pcm.Length == 0 ? 0 : pcm[i % pcm.Length];

        var flat = new float[Frames * NMels];
        var spec = new double[NFft / 2 + 1];
        var fftBuf = new NAudio.Dsp.Complex[NFft];
        var hann = new double[NFft];

        for (int i = 0; i < NFft; i++) hann[i] = 0.5 - 0.5 * Math.Cos(2 * Math.PI * i / NFft);

        // 先算全部帧的 log-mel，再整体归一化
        var melFrames = new double[Frames, NMels];
        double sum = 0, sum2 = 0;
        int counted = 0;

        for (int t = 0; t < Frames; t++)
        {
            int off = t * Hop;

            for (int i = 0; i < NFft; i++)
            {
                int idx = off + i;
                double s = idx < window.Length ? window[idx] : 0;
                fftBuf[i].X = (float)(s * hann[i]);
                fftBuf[i].Y = 0;
            }

            // 用 NAudio 的 FFT（自己写的 radix-2 出过数值问题：mel 大面积压到 -100 底噪，
            // 导致不同素材的向量几乎一样，cos 跨类都 0.999）
            NAudio.Dsp.FastFourierTransform.FFT(true, 10, fftBuf);

            // NAudio 的 FFT 内部除以了 N，功率要乘回 N² 才能对齐 librosa 的量级
            // （不补这一下，mel 会大面积贴到 1e-10 底噪，不同素材的向量被底噪主导 → 跨类 cos 都 0.99）
            double fftScale = (double)NFft * NFft;

            for (int b = 0; b < spec.Length; b++)
                spec[b] = (fftBuf[b].X * fftBuf[b].X + fftBuf[b].Y * fftBuf[b].Y) * fftScale;

            for (int m = 0; m < NMels; m++)
            {
                double v = 0;

                for (int b = 0; b < spec.Length; b++) v += _melBank[m, b] * spec[b];

                double db = 10 * Math.Log10(Math.Max(v, 1e-10));
                melFrames[t, m] = db;
                sum += db;
                sum2 += db * db;
                counted++;
            }
        }

        double mean = counted > 0 ? sum / counted : 0;
        double std = counted > 0 ? Math.Sqrt(Math.Max(1e-9, sum2 / counted - mean * mean)) : 1;

        _melMean = mean; _melStd = std; _melMin = double.MaxValue; _melMax = double.MinValue;

        var raw = new float[Frames * NMels];

        for (int t = 0; t < Frames; t++)
            for (int m = 0; m < NMels; m++)
            {
                _melMin = Math.Min(_melMin, melFrames[t, m]);
                _melMax = Math.Max(_melMax, melFrames[t, m]);
                raw[t * NMels + m] = (float)melFrames[t, m];

                flat[t * NMels + m] = normalize
                    ? (float)((melFrames[t, m] - mean) / (std * 2))
                    : raw[t * NMels + m];
            }

        return (flat, raw);
    }

    private static void Fft(double[] re, double[] im)
    {
        int n = re.Length;

        for (int i = 1, j = 0; i < n; i++)
        {
            int bit = n >> 1;

            for (; (j & bit) != 0; bit >>= 1) j ^= bit;

            j ^= bit;

            if (i < j)
            {
                (re[i], re[j]) = (re[j], re[i]);
                (im[i], im[j]) = (im[j], im[i]);
            }
        }

        for (int len = 2; len <= n; len <<= 1)
        {
            double ang = -2 * Math.PI / len;
            double wr = Math.Cos(ang), wi = Math.Sin(ang);

            for (int i = 0; i < n; i += len)
            {
                double cr = 1, ci = 0;

                for (int k = 0; k < len / 2; k++)
                {
                    int a = i + k, b = i + k + len / 2;
                    double tr = re[b] * cr - im[b] * ci;
                    double ti = re[b] * ci + im[b] * cr;

                    re[b] = re[a] - tr; im[b] = im[a] - ti;
                    re[a] += tr;         im[a] += ti;

                    double ncr = cr * wr - ci * wi;
                    ci = cr * wi + ci * wr;
                    cr = ncr;
                }
            }
        }
    }

    /// <summary>Slaney 归一化的三角 mel 滤波器组（librosa 默认那套）。</summary>
    private static double[,] BuildMelBank()
    {
        static double HzToMel(double f) => f < 1000 ? 3 * f / 200 : 15 + 27 * Math.Log(f / 1000.0) / Math.Log(6.4);
        static double MelToHz(double m) => m < 15 ? 200 * m / 3 : 1000 * Math.Exp(Math.Log(6.4) * (m - 15) / 27);

        int bins = NFft / 2 + 1;
        var bank = new double[NMels, bins];

        double melMin = HzToMel(FMin), melMax = HzToMel(FMax);
        var hz = new double[NMels + 2];

        for (int i = 0; i < hz.Length; i++)
            hz[i] = MelToHz(melMin + (melMax - melMin) * i / (NMels + 1));

        var freqs = new double[bins];

        for (int b = 0; b < bins; b++) freqs[b] = (double)b * SampleRate / NFft;

        for (int m = 0; m < NMels; m++)
        {
            double left = hz[m], center = hz[m + 1], right = hz[m + 2];

            for (int b = 0; b < bins; b++)
            {
                double f = freqs[b];
                double w = 0;

                if (f >= left && f <= center) w = (f - left) / Math.Max(1e-9, center - left);
                else if (f > center && f <= right) w = (right - f) / Math.Max(1e-9, right - center);

                bank[m, b] = w;
            }

            // Slaney 归一化：每个滤波器除以带宽
            double enorm = 2.0 / Math.Max(1e-9, hz[m + 2] - hz[m]);

            for (int b = 0; b < bins; b++) bank[m, b] *= enorm;
        }

        return bank;
    }

    public void Dispose() => _session.Dispose();
}
