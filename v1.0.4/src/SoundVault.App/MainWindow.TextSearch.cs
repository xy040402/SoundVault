using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using System.Windows;
using SoundVault.App.Services;

namespace SoundVault.App;

/// <summary>
/// `~ 文字找音效`（v1.0.4.5）：搜索框输入 `~玻璃碎` 回车 → 用 CLAP 文本塔编码 → 在同一向量空间找最像的素材。
///
/// 文本塔 120 MB，**不随安装包发**：第一次用会提示一次，点了才后台下载到
/// `%LocalAppData%\SoundVault\models\text_model_quantized.onnx`，之后离线可用。
/// </summary>
public partial class MainWindow
{
    private ClapTextEmbedder? _textEmbedder;
    private bool _textModelPrompted;

    private static string TextModelPath => Path.Combine(AppPaths.DataDir, "models", "text_model_quantized.onnx");

    private static string TokenizerPath
    {
        get
        {
            // 分词器（2 MB）随包发：先找安装目录，再找数据目录，最后找开发机的 tools
            var candidates = new[]
            {
                Path.Combine(AppContext.BaseDirectory, "models", "tokenizer.json"),
                Path.Combine(AppPaths.DataDir, "models", "tokenizer.json"),
                @"D:\deepseek harness workspace\tools\models\clap\tokenizer.json"
            };

            return candidates.FirstOrDefault(File.Exists) ?? candidates[0];
        }
    }

    /// <summary>
    /// 给「设置 → AI 与语义」页用的下载入口：把原来的实例方法包成静态，进度通过回调吐出去。
    /// </summary>
    public static async Task DownloadTextModelForSettingsAsync(Action<string> report)
    {
        const string url = "https://huggingface.co/Xenova/clap-htsat-unfused/resolve/main/onnx/text_model_quantized.onnx";
        var target = TextModelPath;

        Directory.CreateDirectory(Path.GetDirectoryName(target)!);

        using var http = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromMinutes(60) };

        long already = File.Exists(target) ? new FileInfo(target).Length : 0;

        using var req = new System.Net.Http.HttpRequestMessage(System.Net.Http.HttpMethod.Get, url);
        if (already > 0) req.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(already, null);

        using var resp = await http.SendAsync(req, System.Net.Http.HttpCompletionOption.ResponseHeadersRead);
        resp.EnsureSuccessStatusCode();

        bool appending = resp.StatusCode == System.Net.HttpStatusCode.PartialContent && already > 0;
        long total = (resp.Content.Headers.ContentLength ?? 0) + (appending ? already : 0);
        long done = appending ? already : 0;
        int lastStep = -1;

        await using var input = await resp.Content.ReadAsStreamAsync();
        await using var output = new FileStream(target, appending ? FileMode.Append : FileMode.Create,
                                                FileAccess.Write, FileShare.None);

        var buf = new byte[1 << 20];
        int read;

        while ((read = await input.ReadAsync(buf)) > 0)
        {
            await output.WriteAsync(buf.AsMemory(0, read));
            done += read;

            if (total <= 0) continue;

            int step = (int)(done * 100 / total) / 5;

            if (step != lastStep)
            {
                lastStep = step;
                report?.Invoke($"正在下载… {done * 100 / total}%");
            }
        }

        report?.Invoke("下载完成");
        Services.Log.Info("文字搜", "文本模型下载完成（设置页）：" + new FileInfo(target).Length / 1024 / 1024 + " MB");
    }
    private async Task RunSemanticTextSearchAsync(string text)
    {
        if (text.Length == 0) return;

        try
        {
            if (_db is null) return;

            int covered = _semantic?.DoneCount ?? 0;

            if (covered < 10)
            {
                ShowToast($"语义索引只有 {covered} 条，先在试听条点语义胶囊建一点再来搜（也可以直接用 ~ 观察效果）");
                return;
            }

            if (_textEmbedder is null)
            {
                if (!File.Exists(TextModelPath))
                {
                    await OfferTextModelAsync();
                    return;
                }

                if (!File.Exists(TokenizerPath))
                {
                    ShowToast("缺分词器文件（models\\tokenizer.json）");
                    return;
                }

                ShowToast("正在加载文本模型…");
                var path = TextModelPath;
                var tok = TokenizerPath;

                _textEmbedder = await Task.Run(() => new ClapTextEmbedder(path, tok));
            }

            ShowToast($"按意思找「{text}」…");

            var vec = await Task.Run(() => _textEmbedder.Embed(text));

            if (vec is null)
            {
                ShowToast("这句没能编码出来（换个说法试试）");
                return;
            }

            var hits = await Task.Run(() =>
            {
                var index = new SemanticIndex(_db!);
                return index.Nearest(vec, ClapEmbedder.ModelIdStatic, 1, topN: 200);
            });

            if (hits.Count == 0)
            {
                ShowToast("没搜到相近的（索引还没建？）");
                return;
            }

            var ordered = hits.Select(h => h.Path).ToList();
            LoadSimilarView(ordered.First(), ordered, "文字搜（语义）：" + text);

            Log.Action("search", $"text-semantic q={text} found={ordered.Count} covered={covered}");
        }
        catch (Exception ex)
        {
            Log.Warn("文字搜", "失败", ex);
            ShowToast("文字搜出错了，日志里有详情");
        }
    }

    /// <summary>第一次用文字搜：说明体积，让用户决定要不要下（不偷偷下 120 MB）。</summary>
    private async Task OfferTextModelAsync()
    {
        if (_textModelPrompted)
        {
            ShowToast("文字模型还在下载，稍等片刻再按回车");
            return;
        }

        _textModelPrompted = true;

        var answer = MessageBox.Show(
            "用「~ 文字找音效」需要再下载一个文本模型（约 120 MB，一次性，之后离线可用）。\n\n" +
            "现在下载吗？（下载在后台进行，你可以继续干活）",
            "文字找音效", MessageBoxButton.YesNo, MessageBoxImage.Question);

        if (answer != MessageBoxResult.Yes)
        {
            ShowToast("好，那先不用文字搜；普通关键词搜索不受影响");
            return;
        }

        await DownloadTextModelAsync();
    }

    private async Task DownloadTextModelAsync()
    {
        const string url = "https://huggingface.co/Xenova/clap-htsat-unfused/resolve/main/onnx/text_model_quantized.onnx";
        var target = TextModelPath;

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);

            ShowToast("文本模型开始下载（约 120 MB），下载完会提示");
            Log.Info("文字搜", "开始下载文本模型 → " + target);

            using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(30) };

            // 断点续传：已经有半个文件就从它的长度接着下（半路断网不用从头再来）
            long already = File.Exists(target) ? new FileInfo(target).Length : 0;

            using var req = new HttpRequestMessage(HttpMethod.Get, url);

            if (already > 0) req.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(already, null);

            using var resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead);
            resp.EnsureSuccessStatusCode();

            bool appending = resp.StatusCode == System.Net.HttpStatusCode.PartialContent && already > 0;
            long total = (resp.Content.Headers.ContentLength ?? 0) + (appending ? already : 0);
            long done = appending ? already : 0;
            int lastPct = -1;

            await using var input = await resp.Content.ReadAsStreamAsync();
            await using var output = new FileStream(target, appending ? FileMode.Append : FileMode.Create,
                                                    FileAccess.Write, FileShare.None);

            var buffer = new byte[1 << 20];
            int read;

            while ((read = await input.ReadAsync(buffer)) > 0)
            {
                await output.WriteAsync(buffer.AsMemory(0, read));
                done += read;

                if (total <= 0) continue;

                int pct = (int)(done * 100 / total);

                // 5% 粒度提示（比原来 10% 细一半），别刷屏
                if (pct / 5 != lastPct / 5)
                {
                    lastPct = pct;
                    ShowToast(appending ? $"文本模型续传 {pct}%" : $"文本模型下载 {pct}%");
                }
            }

            ShowToast("文本模型下载完成，可以按 ~ 搜了");
            Log.Info("文字搜", "文本模型下载完成：" + new FileInfo(target).Length / 1024 / 1024 + " MB");
        }
        catch (Exception ex)
        {
            Log.Warn("文字搜", "下载失败", ex);
            ShowToast("下载失败（" + ex.Message + "），稍后再试");
            _textModelPrompted = false;

            try { if (File.Exists(target) && new FileInfo(target).Length < 10_000_000) File.Delete(target); } catch { }
        }
    }
}
