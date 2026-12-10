// PR1 快捷浮窗（Issue #2）的纯逻辑单测：尺寸 4px 网格 / 屏幕工作区夹紧 /
// 新配置字段的默认值兼容 / 播放态流转与 Hint 复位。都不依赖窗口和声卡。
using System.Text.Json;
using SoundVault.App.Dialogs;
using SoundVault.App.Services;

namespace SoundVault.Tests;

internal static class QuickWindowTests
{
    public static void Run(Action<string, bool, string?> check)
    {
        // ── 4px 网格 ──────────────────────────────────────────
        check("903 → 904（就近对齐 4px）", QuickWindowLayout.Snap(903) == 904, "实际 " + QuickWindowLayout.Snap(903));
        check("901 → 900", QuickWindowLayout.Snap(901) == 900, "实际 " + QuickWindowLayout.Snap(901));
        check("902 → 904（.5 向上，不缩水）", QuickWindowLayout.Snap(902) == 904, "实际 " + QuickWindowLayout.Snap(902));
        check("本来就是 4 的倍数则不动", QuickWindowLayout.Snap(620) == 620, "实际 " + QuickWindowLayout.Snap(620));
        check("上限向下对齐不越界", QuickWindowLayout.SnapDown(1279) == 1276, "实际 " + QuickWindowLayout.SnapDown(1279));

        // ── 最小尺寸 / 归一 ───────────────────────────────────
        var tiny = QuickWindowLayout.FitSize(300, 200, double.PositiveInfinity, double.PositiveInfinity);
        check("小于最小尺寸抬到 640×420", tiny.Width == 640 && tiny.Height == 420, $"实际 {tiny.Width}×{tiny.Height}");

        var exact = QuickWindowLayout.FitSize(900.4, 619.6, double.PositiveInfinity, double.PositiveInfinity);
        check("900.4 / 619.6 → 900×620", exact.Width == 900 && exact.Height == 620, $"实际 {exact.Width}×{exact.Height}");

        var nan = QuickWindowLayout.FitSize(double.NaN, double.NaN, double.PositiveInfinity, double.PositiveInfinity);
        check("坏值（NaN）退回最小尺寸", nan.Width == 640 && nan.Height == 420, $"实际 {nan.Width}×{nan.Height}");

        // ── 屏幕工作区夹紧 ────────────────────────────────────
        var big = QuickWindowLayout.FitSize(4000, 3000, 1279, 719);
        check("超出工作区被压回来", big.Width == 1276 && big.Height == 716, $"实际 {big.Width}×{big.Height}");

        var pos = QuickWindowLayout.ClampPosition(-100, 2000, 900, 620, 0, 0, 1920, 1080);
        check("越界位置夹回工作区", pos.Left == 0 && pos.Top == 460, $"实际 {pos.Left},{pos.Top}");

        var multi = QuickWindowLayout.ClampPosition(-3000, -50, 900, 620, -1920, 0, 1920, 1080);
        check("副屏负坐标也认", multi.Left == -1920 && multi.Top == 0, $"实际 {multi.Left},{multi.Top}");

        var wider = QuickWindowLayout.ClampPosition(500, 500, 2000, 1400, 0, 0, 1920, 1080);
        check("窗口比工作区还大时贴左上角", wider.Left == 0 && wider.Top == 0, $"实际 {wider.Left},{wider.Top}");

        // ── Store 新字段：默认值 + 老配置兼容 ──────────────────
        var fresh = new Store();
        check("默认尺寸与浮窗常量一致",
            fresh.QuickWidth == QuickWindowLayout.DefaultWidth && fresh.QuickHeight == QuickWindowLayout.DefaultHeight,
            $"实际 {fresh.QuickWidth}×{fresh.QuickHeight}");
        check("拖出后隐藏默认关", !fresh.QuickAutoHideOnDrag, "实际 true");
        check("悬停试听默认关", !fresh.QuickHoverPreview, "实际 true");

        // 老配置（没有这四个字段）反序列化后必须仍是"关 + 默认尺寸"
        var old = JsonSerializer.Deserialize<Store>("{\"Theme\":\"light\",\"Volume\":0.5}");
        check("老配置能反序列化", old is not null, "反序列化返回 null");
        if (old is not null)
        {
            check("老配置：两个开关保持关", !old.QuickAutoHideOnDrag && !old.QuickHoverPreview,
                $"实际 {old.QuickAutoHideOnDrag}/{old.QuickHoverPreview}");
            check("老配置：尺寸回默认 900×620", old.QuickWidth == 900 && old.QuickHeight == 620,
                $"实际 {old.QuickWidth}×{old.QuickHeight}");
            check("老配置：其它字段照读", old.Theme == "light" && Math.Abs(old.Volume - 0.5) < 1e-9,
                $"实际 {old.Theme}/{old.Volume}");
        }

        // 新配置原样往返（字段名真的落进了 store.json）
        var saved = new Store { QuickWidth = 1000, QuickHeight = 700, QuickAutoHideOnDrag = true, QuickHoverPreview = true };
        var round = JsonSerializer.Deserialize<Store>(JsonSerializer.Serialize(saved));
        check("新配置往返保留",
            round is not null && round.QuickWidth == 1000 && round.QuickHeight == 700
            && round.QuickAutoHideOnDrag && round.QuickHoverPreview,
            "往返后字段丢了");

        // ── 空格语义：光标在搜索框里，空格永远只属于输入 ──────────
        check("焦点在列表 / 窗口 → 空格播停",
            QuickWindowInput.ShouldSpaceTogglePlayback(false, false), "应返回 true");
        check("焦点在开关 / 按钮 → 空格归控件",
            !QuickWindowInput.ShouldSpaceTogglePlayback(false, true), "应返回 false");
        // 空框、有字走的是同一条分支：只认焦点，不看内容
        check("焦点在搜索框（空框）→ 空格归输入",
            !QuickWindowInput.ShouldSpaceTogglePlayback(true, false), "应返回 false");
        check("焦点在搜索框（有字）→ 空格归输入",
            !QuickWindowInput.ShouldSpaceTogglePlayback(true, false), "应返回 false");
        check("搜索框 + 按钮同时成立 → 仍不抢",
            !QuickWindowInput.ShouldSpaceTogglePlayback(true, true), "应返回 false");

        // ── 播放态 ───────────────────────────────────────────
        var st = new QuickPlaybackState();
        check("初始 Idle 且无 Hint", st.State == QuickPlayState.Idle && st.Hint().Length == 0, st.Hint());

        var play = st.Toggle(@"C:\a.wav", "A 音效");
        check("空格起播", play == QuickPlayAction.Play && st.State == QuickPlayState.Playing, "动作 " + play);
        check("Hint 说正在试听", st.Hint().Contains("正在试听：A 音效"), st.Hint());

        var pause = st.Toggle(@"C:\a.wav");
        check("同一条再按 = 暂停", pause == QuickPlayAction.Pause && st.State == QuickPlayState.Paused, "动作 " + pause);
        check("暂停 Hint 换了文案", st.Hint().Contains("已暂停：A 音效"), st.Hint());

        var resume = st.Toggle(@"C:\a.wav");
        check("再按 = 继续", resume == QuickPlayAction.Resume && st.State == QuickPlayState.Playing, "动作 " + resume);

        var switchTo = st.Toggle(@"C:\b.wav", "B 音效");
        check("换成 B 直接切过去", switchTo == QuickPlayAction.Play && st.IsCurrent(@"C:\b.wav"), "动作 " + switchTo);

        var again = st.Start(@"C:\b.wav", "B 音效");
        check("回车连按同一条不重启", again == QuickPlayAction.None, "动作 " + again);

        check("别的条目播完不复位", !st.Ended(@"C:\a.wav") && st.State == QuickPlayState.Playing, "状态 " + st.State);

        check("当前条目播完才复位",
            st.Ended(@"C:\b.wav") && st.State == QuickPlayState.Idle && st.Hint().Length == 0, st.Hint());

        var replay = st.Toggle(@"C:\b.wav", "B 音效");
        check("复位后同一条再按 = 重新播", replay == QuickPlayAction.Play, "动作 " + replay);

        var stop = st.Stop();
        check("Stop 归零", stop == QuickPlayAction.Stop && st.State == QuickPlayState.Idle, "动作 " + stop);
        check("没在响时 Stop 不发多余指令", st.Stop() == QuickPlayAction.None, "状态 " + st.State);

        check("空路径不触发", st.Toggle(null) == QuickPlayAction.None && st.State == QuickPlayState.Idle, "状态 " + st.State);
        check("路径比较不区分大小写",
            st.Toggle(@"C:\a.wav", "A") == QuickPlayAction.Play && st.IsCurrent(@"c:\A.WAV"), "大小写比较失败");

        st.Start(@"C:\c.wav", "C 音效");
        check("外部停播（不报路径）也能复位", st.Ended() && st.State == QuickPlayState.Idle, "状态 " + st.State);
    }
}
