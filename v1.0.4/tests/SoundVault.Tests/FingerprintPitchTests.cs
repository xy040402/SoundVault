// 以声搜声的「变调容忍」：同一个声音升高几度后，频谱轮廓在频段上整体平移，
// 原来的逐段余弦会掉到阈值以下（搜不到）。这里直接构造"平移过的指纹"，验证相似度还站得住。
using SoundVault.App.Services;

namespace SoundVault.Tests;

internal static class FingerprintPitchTests
{
    /// <summary>按 v2 的格式拼一条指纹：v2;24 个频段 dB;重心;平坦度;过零率;起音;密度;时长</summary>
    private static string Fp(int[] bands, int centroid = 1200, double flat = 0.2, double zcr = 0.08,
                             int attack = 30, double density = 4, double dur = 0.5)
    {
        return "v2;" + string.Join(",", bands) + ";" + centroid + ";" + flat.ToString("0.####") + ";" +
               zcr.ToString("0.####") + ";" + attack + ";" + density.ToString("0.####") + ";" + dur.ToString("0.####");
    }

    /// <summary>把频段整体上移 shift 格（模拟升调），尾巴用最后一格补齐。</summary>
    private static int[] Shift(int[] bands, int shift)
    {
        var outv = new int[bands.Length];

        for (int i = 0; i < bands.Length; i++)
        {
            int j = i - shift;               // 升调 → 低频能量挪到更高段
            outv[i] = j >= 0 && j < bands.Length ? bands[j] : -60;
        }

        return outv;
    }

    public static void Run(Action<string, bool, string?> check)
    {
        // 一条"枪声型"轮廓：低频重、往上衰减
        var a = new int[24];
        for (int i = 0; i < 24; i++) a[i] = Math.Clamp(-2 - i * 2, -60, 0);

        var b = new int[24];
        for (int i = 0; i < 24; i++) b[i] = Math.Clamp(-6 - i * 2, -60, 0);   // 同类但不同素材

        // ① 自己和自己
        double self = AudioFingerprint.Similarity(Fp(a), 0.5, Fp(a), 0.5);
        check("同指纹相似度 ≈ 1", self > 0.95, self.ToString("0.000"));

        // ② 原样比较：同类素材应当够高
        double plain = AudioFingerprint.Similarity(Fp(a), 0.5, Fp(b), 0.5);
        check("同类（未变调）> 0.6", plain > 0.6, plain.ToString("0.000"));

        // ③ 升 2 格：变调容忍应当把它捞回来
        double shifted = AudioFingerprint.Similarity(Fp(a), 0.5, Fp(Shift(b, 2)), 0.5);
        check("同类（升 2 格）> 0.5", shifted > 0.5, shifted.ToString("0.000"));

        // ④ 完全不同的轮廓：不能因为"滑一滑"就变成像
        //    用"窄带音调"当反例（只有中间两三段有能量），比"往上翘"更能代表另一类声音
        var c = new int[24];
        for (int i = 0; i < 24; i++) c[i] = (i >= 10 && i <= 13) ? -3 : -55;
        //    除了轮廓，重心/平坦度/过零/起音/密度也都不同（现实中另一类声音是这样，不会只有轮廓变）
        double far = AudioFingerprint.Similarity(Fp(a), 0.5, Fp(c, centroid: 4200, flat: 0.7, zcr: 0.3, attack: 5, density: 40), 0.5);
        check("跨类 < 0.45", far < 0.45, far.ToString("0.000"));

        // ⑤ 平移量越大越扣分：升 3 格应低于升 1 格
        double s1 = AudioFingerprint.Similarity(Fp(a), 0.5, Fp(Shift(b, 1)), 0.5);
        double s3 = AudioFingerprint.Similarity(Fp(a), 0.5, Fp(Shift(b, 3)), 0.5);
        check("升 3 格分数 ≤ 升 1 格", s3 <= s1 + 1e-9, $"{s1:0.000} / {s3:0.000}");
    }
}
