using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;

namespace SoundVault.App.Services;

/// <summary>
/// 音频指纹 v2（以声搜声）：面向"音效听起来像不像"，不是"录音是不是同一段"。
///
/// 为什么换掉 v1：v1 把整段压成 64 格"主频段序列"再逐格比对，
/// 对"上弹""开门"这类**短瞬态 + 大量静音**的素材几乎无效——静音格在所有素材里都一样。
///
/// v2 描述的是**声音本身的性格**：
///   1. 频谱轮廓：24 个对数频段的平均能量（只在"有声帧"上统计，dB，按峰值归一）
///   2. 频谱重心（Hz）——亮/暗
///   3. 频谱平坦度——噪声感 vs 音调感
///   4. 过零率
///   5. 起音时间（ms）——敲击/摩擦的区别
///   6. 瞬态密度（次/秒）——"一下" vs "连续一堆"
///   7. 总时长
///
/// 相似度 = 频谱轮廓余弦相似度为主，其余特征按高斯差惩罚，再乘时长相近度。
/// 这样"泵动霰弹枪上弹"会跟其它金属撞击/机械动作聚在一起，而不是跟风声。
/// </summary>
public static class AudioFingerprint
{
    private const string Version = "v2";
    private const int TargetRate = 16000;
    private const int FftSize = 1024;
    private const int Hop = 512;
    private const int Bands = 24;

    /// <summary>变调容忍：最多在 ±3 个频段（约 ±3 个半音）内滑动比对。</summary>
    private const int BandShiftMax = 2;
    private const double MinHz = 60;
    private const double MaxHz = 7000;

    /// <summary>算指纹串；算不出来返回空串。</summary>
    public static string Compute(float[] samples, int channels, int rate)
    {
        if (samples.Length == 0 || rate <= 0) return "";

        var mono = Downmix(samples, channels);
        var res = Resample(mono, rate, TargetRate);
        return ComputeFromMono(res, TargetRate);
    }

    public static string ComputeFromMono(float[] mono, int rate)
    {
        if (mono.Length < FftSize * 2) return "";

        // ── 分帧 ──
        int frames = (mono.Length - FftSize) / Hop + 1;
        if (frames < 2) return "";

        var bandSum = new double[frames][];
        var frameRms = new double[frames];

        for (int f = 0; f < frames; f++)
        {
            int off = f * Hop;
            var re = new Complex[FftSize];
            double sumSq = 0;

            for (int i = 0; i < FftSize; i++)
            {
                double w = 0.5 - 0.5 * Math.Cos(2 * Math.PI * i / (FftSize - 1));
                double x = mono[off + i] * w;
                re[i] = new Complex(x, 0);
                sumSq += mono[off + i] * mono[off + i];
            }

            frameRms[f] = Math.Sqrt(sumSq / FftSize);

            Fft(re);

            var bands = new double[Bands];
            for (int b = 0; b < Bands; b++)
            {
                double f0 = MinHz * Math.Pow(MaxHz / MinHz, (double)b / Bands);
                double f1 = MinHz * Math.Pow(MaxHz / MinHz, (double)(b + 1) / Bands);

                int k0 = Math.Max(1, (int)(f0 * FftSize / rate));
                int k1 = Math.Min(FftSize / 2 - 1, (int)(f1 * FftSize / rate));
                if (k1 < k0) k1 = k0;

                double sum = 0;
                for (int k = k0; k <= k1; k++) sum += re[k].Magnitude;
                bands[b] = sum / (k1 - k0 + 1);
            }

            bandSum[f] = bands;
        }

        // ── 只在"有声帧"上统计（离峰值 40 dB 以内）──
        double peakRms = frameRms.Max();
        if (peakRms <= 1e-6) return "";

        double gate = peakRms * Math.Pow(10, -40 / 20.0);
        var active = Enumerable.Range(0, frames).Where(f => frameRms[f] >= gate).ToList();
        if (active.Count == 0) return "";

        // ① 频谱轮廓（dB，按最大值归一 → 0..-60）
        var shape = new double[Bands];
        foreach (var f in active)
            for (int b = 0; b < Bands; b++) shape[b] += bandSum[f][b];

        for (int b = 0; b < Bands; b++) shape[b] /= active.Count;

        double maxBand = shape.Max();
        if (maxBand <= 1e-9) return "";

        var shapeDb = shape.Select(v => 20 * Math.Log10(Math.Max(1e-9, v / maxBand))).ToArray();

        // ② 频谱重心（Hz）
        double centroid = 0, weight = 0;
        foreach (var f in active)
        {
            for (int b = 0; b < Bands; b++)
            {
                double hz = MinHz * Math.Pow(MaxHz / MinHz, (b + 0.5) / Bands);
                centroid += hz * bandSum[f][b];
                weight += bandSum[f][b];
            }
        }
        centroid = weight > 0 ? centroid / weight : 0;

        // ③ 频谱平坦度（几何均值 / 算术均值）
        double flatness = 0;
        foreach (var f in active)
        {
            double geo = 0, arith = 0;
            for (int b = 0; b < Bands; b++)
            {
                geo += Math.Log(Math.Max(1e-12, bandSum[f][b]));
                arith += bandSum[f][b];
            }
            geo = Math.Exp(geo / Bands);
            arith /= Bands;
            flatness += arith > 0 ? geo / arith : 0;
        }
        flatness /= active.Count;

        // ④ 过零率
        long zc = 0;
        for (int i = 1; i < mono.Length; i++) if ((mono[i] >= 0) != (mono[i - 1] >= 0)) zc++;
        double zcr = (double)zc / mono.Length;

        // ⑤ 起音时间（ms）：从起点到 RMS 峰值
        int peakFrame = 0;
        for (int f = 1; f < frames; f++) if (frameRms[f] > frameRms[peakFrame]) peakFrame = f;
        double attackMs = peakFrame * Hop * 1000.0 / rate;

        // ⑥ 瞬态密度（次/秒）：RMS 上升沿计数
        var onsets = new List<int>();
        double prev = 0;
        for (int f = 1; f < frames; f++)
        {
            if (frameRms[f] > gate && frameRms[f] > prev * 2.0 && frameRms[f] > frameRms[f - 1])
            {
                if (onsets.Count == 0 || f - onsets[^1] > 3) onsets.Add(f);
            }
            prev = Math.Max(prev * 0.7, frameRms[f]);
        }

        double activeSeconds = Math.Max(0.05, active.Count * (double)Hop / rate);
        double density = onsets.Count / activeSeconds;

        double duration = mono.Length / (double)rate;

        // ── 序列化：v2;轮廓(24 个 dB 取整);重心Hz;平坦度;过零率;起音ms;密度;时长 ──
        var ci = CultureInfo.InvariantCulture;
        var sb = new System.Text.StringBuilder();
        sb.Append(Version).Append(';');
        sb.Append(string.Join(",", shapeDb.Select(v => (int)Math.Round(Math.Clamp(v, -60, 0)))));
        sb.Append(';');
        sb.Append(((int)Math.Round(centroid)).ToString(ci)).Append(';');
        sb.Append(Math.Round(flatness, 4).ToString(ci)).Append(';');
        sb.Append(Math.Round(zcr, 4).ToString(ci)).Append(';');
        sb.Append(((int)Math.Round(attackMs)).ToString(ci)).Append(';');
        sb.Append(Math.Round(density, 2).ToString(ci)).Append(';');
        sb.Append(Math.Round(duration, 3).ToString(ci));

        return sb.ToString();
    }

    /// <summary>v2 指纹的结构化形式。</summary>
    private sealed record Fp(double[] ShapeDb, double Centroid, double Flatness, double Zcr,
        double AttackMs, double Density, double Duration)
    {
        public static Fp? Parse(string sig)
        {
            if (string.IsNullOrWhiteSpace(sig) || !sig.StartsWith(Version + ";", StringComparison.Ordinal)) return null;

            var parts = sig.Split(';');
            if (parts.Length < 8) return null;

            try
            {
                var shape = parts[1].Split(',').Select(v => double.Parse(v, CultureInfo.InvariantCulture)).ToArray();
                if (shape.Length != Bands) return null;

                return new Fp(shape,
                    double.Parse(parts[2], CultureInfo.InvariantCulture),
                    double.Parse(parts[3], CultureInfo.InvariantCulture),
                    double.Parse(parts[4], CultureInfo.InvariantCulture),
                    double.Parse(parts[5], CultureInfo.InvariantCulture),
                    double.Parse(parts[6], CultureInfo.InvariantCulture),
                    double.Parse(parts[7], CultureInfo.InvariantCulture));
            }
            catch { return null; }
        }
    }

    /// <summary>两个指纹的相似度 0..1（不是 v2 的一律 0，调用方会重算）。</summary>
    public static double Similarity(string a, double durA, string b, double durB)
    {
        var fa = Fp.Parse(a);
        var fb = Fp.Parse(b);
        if (fa is null || fb is null) return 0;

        // ① 频谱轮廓：由 dB 还原线性幅度后取余弦相似度
        //    **变调容忍**：同一个声音升高/降低几个半音后，能量整体在频段上平移。
        //    所以在 ±BandShiftMax 个频段内滑一滑，取最好的那个，再按移动量扣一点分。
        //    例：把一段枪声升 2 个半音，原来余弦会掉到 0.7 以下（搜不到），现在能捞回来。
        double ShapeCos(int shift)
        {
            double dot = 0, na = 0, nb = 0;

            for (int i = 0; i < Bands; i++)
            {
                int j = i + shift;

                if (j < 0 || j >= Bands) continue;

                double x = Math.Pow(10, fa.ShapeDb[i] / 20.0);
                double y = Math.Pow(10, fb.ShapeDb[j] / 20.0);
                dot += x * y;
                na += x * x;
                nb += y * y;
            }

            return (na > 0 && nb > 0) ? dot / (Math.Sqrt(na) * Math.Sqrt(nb)) : 0;
        }

        double shape = 0;
        int bestShift = 0;

        for (int s = -BandShiftMax; s <= BandShiftMax; s++)
        {
            // 移得越多越可疑：每移一格扣 7%（滑移是为了捞回变调翻版，不是为了把无关声音拉近）
            double v = ShapeCos(s) * (1.0 - 0.07 * Math.Abs(s));

            if (v > shape)
            {
                shape = v;
                bestShift = s;
            }
        }

        // ② 其余特征：高斯差（越接近 1）
        static double Gauss(double diff, double sigma) => Math.Exp(-0.5 * (diff / sigma) * (diff / sigma));

        // 变调后重心会跟着移，判定时按移动量放宽（一格约 4%）
        double centroidScore = Gauss(fa.Centroid - fb.Centroid, 900 * (1.0 + 0.05 * Math.Abs(bestShift)));
        double flatScore = Gauss((fa.Flatness - fb.Flatness) * 4, 0.6);
        double zcrScore = Gauss((fa.Zcr - fb.Zcr) * 10, 0.5);

        // 起音用对数比，避免长尾拖累
        double attackRatio = Math.Log((fa.AttackMs + 5) / (fb.AttackMs + 5));
        double attackScore = Gauss(attackRatio, 0.7);

        double densityRatio = Math.Log((fa.Density + 0.3) / (fb.Density + 0.3));
        double densityScore = Gauss(densityRatio, 0.8);

        double durScore = 1.0;
        double da = fa.Duration > 0.02 ? fa.Duration : durA;
        double db = fb.Duration > 0.02 ? fb.Duration : durB;
        if (da > 0.02 && db > 0.02)
        {
            double ratio = Math.Max(da, db) / Math.Min(da, db);
            durScore = Math.Clamp(1.0 - (ratio - 1.0) / 2.0, 0, 1);   // 差 3 倍才归零
        }

        double score =
              0.55 * shape
            + 0.13 * centroidScore
            + 0.08 * flatScore
            + 0.05 * zcrScore
            + 0.09 * attackScore
            + 0.10 * densityScore;

        return Math.Clamp(score * (0.82 + 0.18 * durScore), 0, 1);
    }

    /// <summary>是不是 v2 指纹（旧库里的 v1 需要重算）。</summary>
    public static bool IsCurrent(string sig) =>
        !string.IsNullOrWhiteSpace(sig) && sig.StartsWith(Version + ";", StringComparison.Ordinal);

    private static float[] Downmix(float[] samples, int channels)
    {
        int ch = Math.Max(1, channels);
        int frames = samples.Length / ch;
        var mono = new float[frames];

        for (int i = 0; i < frames; i++)
        {
            float sum = 0;
            for (int c = 0; c < ch; c++) sum += samples[i * ch + c];
            mono[i] = sum / ch;
        }

        return mono;
    }

    private static float[] Resample(float[] src, int from, int to)
    {
        if (from == to) return src;

        int outLen = Math.Max(1, (int)((long)src.Length * to / from));
        var dst = new float[outLen];
        double step = (double)from / to;

        for (int i = 0; i < outLen; i++)
        {
            double pos = i * step;
            int i0 = Math.Min((int)pos, src.Length - 1);
            int i1 = Math.Min(src.Length - 1, i0 + 1);
            double frac = pos - i0;
            dst[i] = (float)(src[i0] * (1 - frac) + src[i1] * frac);
        }

        return dst;
    }

    private static void Fft(Complex[] a)
    {
        int n = a.Length;

        for (int i = 1, j = 0; i < n; i++)
        {
            int bit = n >> 1;
            for (; (j & bit) != 0; bit >>= 1) j ^= bit;
            j ^= bit;
            if (i < j) (a[i], a[j]) = (a[j], a[i]);
        }

        for (int len = 2; len <= n; len <<= 1)
        {
            double ang = -2 * Math.PI / len;
            var wl = new Complex(Math.Cos(ang), Math.Sin(ang));

            for (int i = 0; i < n; i += len)
            {
                var w = Complex.One;
                for (int k = 0; k < len / 2; k++)
                {
                    var u = a[i + k];
                    var v = a[i + k + len / 2] * w;
                    a[i + k] = u + v;
                    a[i + k + len / 2] = u - v;
                    w *= wl;
                }
            }
        }
    }
}
