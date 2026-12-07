using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using SoundVault.App.Services;

namespace SoundVault.App;

/// <summary>
/// 文字找音效自测（`SV_TEXT_TEST=1`）：把一句描述编成向量，和库里的音频向量比对，
/// 看排在前面的素材是不是"同类"。结果写 `%TEMP%\sv-text-search.txt`。
///
/// 这一步同时验证两件事：
///  ① 分词器（自己实现的 RoBERTa byte-level BPE）有没有把词切对；
///  ② 文本塔和音频塔是不是**同一个向量空间**（否则搜出来的东西毫无关系）。
/// </summary>
public partial class MainWindow
{
    private void RunTextSearchTest()
    {
        var lines = new List<string>();

        void Say(string s)
        {
            lines.Add(s);
            Log.Info("文字搜自测", s);
        }

        try
        {
            var dir = Environment.GetEnvironmentVariable("SV_CLAP_DIR") is { Length: > 0 } d
                ? d
                : @"D:\deepseek harness workspace\tools\models\clap";

            var model = Path.Combine(dir, "text_model_quantized.onnx");
            var tok = Path.Combine(dir, "tokenizer.json");

            if (!ClapTextEmbedder.IsAvailable(model, tok))
            {
                Say($"跳过：缺少文本塔文件（{model} / {tok}）");
                return;
            }

            if (_db is null) { Say("跳过：没库"); return; }

            var index = new SemanticIndex(_db);
            int covered = index.VectorCount(ClapEmbedder.ModelIdStatic, 1);

            if (covered < 20) { Say($"跳过：音频向量只有 {covered} 条，先建索引"); return; }

            using var text = new ClapTextEmbedder(model, tok);

            // 先看分词结果（分词错，后面全错）
            var t = new RobertaTokenizerProbe(tok);
            Say("① 分词：" + t.Describe("gunshot"));

            var queries = new[]
            {
                "a gunshot",
                "footsteps on gravel",
                "glass breaking",
                "sword unsheathing",
                "a door creaking open"
            };

            foreach (var q in queries)
            {
                var v = text.Embed(q);

                if (v is null) { Say($"   「{q}」编码失败"); continue; }

                var hits = index.Nearest(v, ClapEmbedder.ModelIdStatic, 1, topN: 5);

                Say($"② 「{q}」 命中 {hits.Count} 条：");

                foreach (var h in hits)
                    Say($"     {h.Score:0.000}  {Path.GetFileName(h.Path)}");
            }

            Say("说明：分数在 0.2–0.6 是正常的（CLAP 文本↔音频空间本来就松）；" +
                "关键看**排第一的是不是同类声音**，而不是分数高低。");
        }
        catch (Exception ex)
        {
            Say("自测异常：" + ex.Message);
        }
        finally
        {
            try { File.WriteAllText(Path.Combine(Path.GetTempPath(), "sv-text-search.txt"), string.Join("\n", lines)); }
            catch { }
        }
    }

    /// <summary>给自测用：把一句话的分词结果拼出来看。</summary>
    private sealed class RobertaTokenizerProbe
    {
        private readonly RobertaTokenizer _t;

        public RobertaTokenizerProbe(string path) => _t = RobertaTokenizer.Load(path);

        public string Describe(string text)
        {
            var ids = _t.Encode(text, 24);
            return string.Join(" ", ids.Take(12));
        }
    }
}
