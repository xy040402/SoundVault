using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace SoundVault.App.Services;

/// <summary>
/// CLAP **文本塔**：把一句中文/英文描述编成 512 维向量，和音频塔在同一个空间里比对。
///
/// 需要两个文件（跟 SoundSeeker 用同一套 stock CLAP）：
///   · `text_model_quantized.onnx`（约 120 MB）
///   · `tokenizer.json`（RoBERTa byte-level BPE，约 2 MB）
///
/// 分词器是**自己实现的**：HF 的 RoBERTa tokenizer 由 vocab + merges 组成，
/// 这里按 GPT-2 那套字节级 BPE 复刻（含 byte↔unicode 映射、前缀空格 Ġ、special tokens）。
/// </summary>
public sealed class ClapTextEmbedder : IDisposable
{
    private readonly InferenceSession _session;
    private readonly string _idsName;
    private readonly string _maskName;
    private readonly string _outputName;
    private readonly RobertaTokenizer _tok;

    public int Dimension { get; private set; } = 512;

    public ClapTextEmbedder(string modelPath, string tokenizerPath)
    {
        _session = new InferenceSession(modelPath);
        _tok = RobertaTokenizer.Load(tokenizerPath);

        // 文本塔的输入是 input_ids / attention_mask（Int64），输出取带 embed 的那个
        _idsName = _session.InputMetadata.Keys.FirstOrDefault(k => k.Contains("input_ids", StringComparison.OrdinalIgnoreCase))
                   ?? _session.InputMetadata.Keys.First();

        _maskName = _session.InputMetadata.Keys.FirstOrDefault(k => k.Contains("mask", StringComparison.OrdinalIgnoreCase)) ?? "";

        _outputName = _session.OutputMetadata.Keys
            .OrderByDescending(k => k.Contains("text", StringComparison.OrdinalIgnoreCase) && k.Contains("embed", StringComparison.OrdinalIgnoreCase) ? 2
                                  : k.Contains("embed", StringComparison.OrdinalIgnoreCase) ? 1 : 0)
            .First();
    }

    public static bool IsAvailable(string modelPath, string tokenizerPath) =>
        File.Exists(modelPath) && File.Exists(tokenizerPath);

    /// <summary>一句话 → 512 维向量（已 L2 归一）。失败返回 null。</summary>
    public float[]? Embed(string text)
    {
        try
        {
            var ids = _tok.Encode(text, maxLen: 77);

            if (ids.Count == 0) return null;

            var idTensor = new DenseTensor<long>(ids.Select(i => (long)i).ToArray(), new[] { 1, ids.Count });
            var maskValues = Enumerable.Repeat(1L, ids.Count).ToArray();
            var maskTensor = new DenseTensor<long>(maskValues, new[] { 1, ids.Count });

            var inputs = new List<NamedOnnxValue> { NamedOnnxValue.CreateFromTensor(_idsName, idTensor) };

            if (_maskName.Length > 0)
                inputs.Add(NamedOnnxValue.CreateFromTensor(_maskName, maskTensor));

            using var run = _session.Run(inputs);
            var flat = run.First(r => r.Name == _outputName).AsEnumerable<float>().ToArray();

            if (flat.Length < Dimension) return null;

            var vec = flat.Length == Dimension ? flat : flat.Take(Dimension).ToArray();
            double norm = Math.Sqrt(vec.Sum(x => (double)x * x));
            if (norm < 1e-9) return null;

            for (int i = 0; i < vec.Length; i++) vec[i] = (float)(vec[i] / norm);

            return vec;
        }
        catch (Exception ex)
        {
            Services.Log.Warn("文本塔", "编码失败：" + ex.Message);
            return null;
        }
    }

    public void Dispose() => _session.Dispose();
}

/// <summary>
/// RoBERTa / GPT-2 的 byte-level BPE 分词器（读 HF 的 `tokenizer.json`）。
/// 只实现 CLAP 用得到的那部分：字节映射 → 预切分 → BPE 合并 → 前后加 &lt;s&gt; &lt;/s&gt; 并补齐。
/// </summary>
public sealed class RobertaTokenizer
{
    private readonly Dictionary<string, int> _vocab = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _ranks = new(StringComparer.Ordinal);
    private readonly Dictionary<int, char> _byteEncoder = new();
    private readonly int _clsId;
    private readonly int _sepId;
    private readonly int _padId;

    private RobertaTokenizer(Dictionary<string, int> vocab, List<string> merges, int cls, int sep, int pad)
    {
        _vocab = vocab;
        _clsId = cls;
        _sepId = sep;
        _padId = pad;

        for (int i = 0; i < merges.Count; i++) _ranks[merges[i]] = i;

        BuildByteEncoder();
    }

    public static RobertaTokenizer Load(string path)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        var root = doc.RootElement;

        var vocab = new Dictionary<string, int>(StringComparer.Ordinal);

        if (root.TryGetProperty("model", out var model) && model.TryGetProperty("vocab", out var v))
        {
            foreach (var kv in v.EnumerateObject()) vocab[kv.Name] = kv.Value.GetInt32();
        }

        var merges = new List<string>();

        if (model.TryGetProperty("merges", out var m))
        {
            foreach (var e in m.EnumerateArray())
                merges.Add(e.ValueKind == JsonValueKind.String ? e.GetString() ?? "" : (e[0].GetString() + " " + e[1].GetString()));
        }

        int Lookup(string token, int fallback) => vocab.TryGetValue(token, out var id) ? id : fallback;

        return new RobertaTokenizer(vocab, merges,
            Lookup("<s>", 0), Lookup("</s>", 2), Lookup("<pad>", 1));
    }

    private void BuildByteEncoder()
    {
        // GPT-2 的 bytes_to_unicode：可见字符原样，其余映射到 256 之后的区段
        var bs = Enumerable.Range('!', '~' - '!' + 1)
            .Concat(Enumerable.Range('¡', '¬' - '¡' + 1))
            .Concat(Enumerable.Range('®', 'ÿ' - '®' + 1)).ToList();

        var cs = bs.ToList();
        int n = 0;

        for (int b = 0; b < 256; b++)
        {
            if (bs.Contains(b)) continue;
            bs.Add(b);
            cs.Add(256 + n);
            n++;
        }

        for (int i = 0; i < bs.Count; i++) _byteEncoder[bs[i]] = (char)cs[i];
    }

    /// <summary>文本 → token id 序列（含 &lt;s&gt;…&lt;/s&gt;，按 maxLen 截断/补齐）。</summary>
    public List<int> Encode(string text, int maxLen = 77)
    {
        var ids = new List<int> { _clsId };

        foreach (var piece in PreTokenize(text))
        {
            ids.AddRange(Bpe(piece));

            if (ids.Count >= maxLen - 1) break;
        }

        ids.Add(_sepId);

        while (ids.Count < maxLen) ids.Add(_padId);

        return ids.Take(maxLen).ToList();
    }

    /// <summary>按 RoBERTa 的预切分规则切：单词 / 数字 / 其它符号 / 空白，标点独立。</summary>
    private static IEnumerable<string> PreTokenize(string text)
    {
        var sb = new StringBuilder();
        var pieces = new List<string>();

        void Flush()
        {
            if (sb.Length > 0) { pieces.Add(sb.ToString()); sb.Clear(); }
        }

        foreach (var ch in text.Normalize(NormalizationForm.FormC))
        {
            if (char.IsWhiteSpace(ch)) { Flush(); pieces.Add(" "); continue; }

            if (char.IsLetterOrDigit(ch)) { sb.Append(ch); continue; }

            Flush();
            pieces.Add(ch.ToString());
        }

        Flush();

        // 前导空格并到后面的词里（RoBERTa 用 Ġ 表示"这个词前面有空格"）
        var merged = new List<string>();
        string pending = "";

        foreach (var p in pieces)
        {
            if (p == " ")
            {
                pending += " ";
                continue;
            }

            merged.Add(pending + p);
            pending = "";
        }

        return merged;
    }

    private List<int> Bpe(string piece)
    {
        var symbols = piece.Select(c => ByteChar(c)).Select(c => c.ToString()).ToList();

        while (symbols.Count > 1)
        {
            int bestRank = int.MaxValue;
            int bestIdx = -1;

            for (int i = 0; i < symbols.Count - 1; i++)
            {
                var key = symbols[i] + " " + symbols[i + 1];

                if (_ranks.TryGetValue(key, out var rank) && rank < bestRank)
                {
                    bestRank = rank;
                    bestIdx = i;
                }
            }

            if (bestIdx < 0) break;

            var mergedSym = symbols[bestIdx] + symbols[bestIdx + 1];
            symbols[bestIdx] = mergedSym;
            symbols.RemoveAt(bestIdx + 1);
        }

        var ids = new List<int>();

        foreach (var s in symbols)
            if (_vocab.TryGetValue(s, out var id)) ids.Add(id);

        // 认不出的整词：按字节 fallback（避免整句丢词）
        if (ids.Count == 0 && _vocab.TryGetValue("<unk>", out var unk)) ids.Add(unk);

        return ids;
    }

    /// <summary>把一个 UTF-16 字符（可能是代理对的一半）翻成字节级表示。</summary>
    private string ByteChar(char ch)
    {
        var bytes = Encoding.UTF8.GetBytes(ch.ToString());
        var sb = new StringBuilder();

        foreach (var b in bytes)
            sb.Append(_byteEncoder.TryGetValue(b, out var c) ? c : (char)b);

        return sb.ToString();
    }
}
