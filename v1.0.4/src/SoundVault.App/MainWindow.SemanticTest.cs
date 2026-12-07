using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using SoundVault.App.Services;

namespace SoundVault.App;

/// <summary>
/// 语义索引调度自测（`SV_SEMANTIC_TEST=1`）：
/// 小样本跑一遍完整的"排队 → 编码 → 存向量 → 进度"链路，并验证**断点续跑**，
/// 结果写 `%TEMP%\sv-semantic-test.txt`。
///
/// 参数（环境变量）：
///   SV_SEMANTIC_TEST=1
///   SV_SEMANTIC_CLIPS=n   取样条数（默认 12）
///   SV_CLAP_MODEL=path    模型路径（默认 tool 里的 quantized）
/// </summary>
public partial class MainWindow
{
    private void RunSemanticTest()
    {
        var lines = new List<string>();

        void Say(string s)
        {
            lines.Add(s);
            Log.Info("语义自测", s);
        }

        try
        {
            if (_db is null || _semantic is null)
            {
                Say("跳过：库里没准备好");
                return;
            }

            // SV_SEMANTIC_ALL=1：把库里**所有缺向量**的素材排进队列，跑到队列空为止（真实大库实测）
            bool all = Environment.GetEnvironmentVariable("SV_SEMANTIC_ALL") == "1";
            int want = int.TryParse(Environment.GetEnvironmentVariable("SV_SEMANTIC_CLIPS"), out var n) && n > 0 ? n : (all ? 100000 : 12);

            if (all)
            {
                int queued0 = _semantic.EnqueueMissing(9);
                Say($"大库实测：排队 {queued0} 条（库里共缺 {_semantic.PendingCount}）");
            }

            var sample = _db.FilesAll().Select(f => f.Path).Where(File.Exists).Take(want).ToList();
            if (sample.Count == 0) { Say("跳过：库里没有文件"); return; }

            Say($"① 排队 {sample.Count} 条（prio 0）");
            _semantic.Enqueue(sample, 0);
            Say($"   队列 {_semantic.QueueCount} 条，缺向量 {_semantic.PendingCount} 条");

            Say("② 启动调度器（强度 Normal，等它跑完这批）");
            _semantic.Speed = SemanticSpeed.Normal;
            _semantic.SetState(SemanticState.Paused, "");
            _semantic.Start();

            var sw = System.Diagnostics.Stopwatch.StartNew();

            while (sw.Elapsed < TimeSpan.FromMinutes(all ? 90 : 6))
            {
                Thread.Sleep(1500);

                if (_semantic.QueueCount == 0) break;
            }

            sw.Stop();
            Say($"   进程内存 {Environment.WorkingSet / 1024.0 / 1024.0:0} MB");
            Say($"③ 结束：已建 {_semantic.DoneCount} 条，队列 {_semantic.QueueCount}，缺向量 {_semantic.PendingCount}，状态 {_semantic.State}，耗时 {sw.ElapsedMilliseconds} ms");
            Say($"   最后消息：{_semantic.LastMessage}");

            // ④ 断点续跑：再排 2 条，看它是否接着干（不是从 0 重来）
            var more = _db.FilesAll().Select(f => f.Path).Where(File.Exists).Skip(want).Take(2).ToList();

            if (more.Count > 0)
            {
                _semantic.Enqueue(more, 0);
                var sw2 = System.Diagnostics.Stopwatch.StartNew();

                while (sw2.Elapsed < TimeSpan.FromMinutes(3) && _semantic.QueueCount > 0) Thread.Sleep(1000);

                Say($"④ 续跑：再加 {more.Count} 条 → 已建 {_semantic.DoneCount} 条，队列 {_semantic.QueueCount}，耗时 {sw2.ElapsedMilliseconds} ms");
            }

            Say(_semantic.DoneCount >= sample.Count
                ? "结果：PASS（排队→编码→存储 全链路通）"
                : "结果：未达标（有文件没编成）");
        }
        catch (Exception ex)
        {
            Say("自测异常：" + ex);
        }
        finally
        {
            try { File.WriteAllText(Path.Combine(Path.GetTempPath(), "sv-semantic-test.txt"), string.Join("\n", lines)); }
            catch { }
        }
    }
}
