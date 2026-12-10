using System;

namespace SoundVault.App.Dialogs;

/// <summary>
/// 快捷浮窗的尺寸规则（纯逻辑，不碰 WPF：测试项目直接链这份源码就能跑）：
/// 记忆尺寸一律落 4px 网格，不小于 640×420，并且夹进屏幕工作区（多显示器也认）。
/// </summary>
public static class QuickWindowLayout
{
    /// <summary>最小尺寸（本身就是 4 的倍数）。</summary>
    public const double MinWidth = 640;
    public const double MinHeight = 420;

    /// <summary>默认尺寸：store.json 里还没有这两个字段时用它（= 原设计尺寸）。</summary>
    public const double DefaultWidth = 900;
    public const double DefaultHeight = 620;

    private const double Grid = 4.0;

    /// <summary>对齐到 4px 网格（.5 向上取，避免"拉大一像素反而缩回去"）。</summary>
    public static double Snap(double value) =>
        Math.Round(value / Grid, MidpointRounding.AwayFromZero) * Grid;

    /// <summary>向下对齐到 4px 网格：夹紧上限用它，保证结果不会超出工作区。</summary>
    public static double SnapDown(double value) =>
        Math.Floor(value / Grid) * Grid;

    /// <summary>
    /// 单个长度夹紧：先对齐 4px，再抬到最小值，最后压到上限以内。
    /// max 传 <see cref="double.PositiveInfinity"/> = 还没上屏，只做网格与最小尺寸。
    /// </summary>
    public static double FitLength(double value, double min, double max)
    {
        double v = Snap(double.IsNaN(value) ? min : value);
        if (v < min) v = min;

        if (!double.IsInfinity(max) && !double.IsNaN(max))
        {
            double cap = SnapDown(max);
            // 工作区比最小尺寸还小（极端分辨率）：仍按最小尺寸给，宁可越界也别挤成一条
            v = cap >= min ? Math.Min(v, cap) : min;
        }
        return v;
    }

    /// <summary>宽高一起夹：4px 网格 + 最小尺寸 + 工作区上限。</summary>
    public static (double Width, double Height) FitSize(double width, double height, double workWidth, double workHeight) =>
        (FitLength(width, MinWidth, workWidth), FitLength(height, MinHeight, workHeight));

    /// <summary>把窗口左上角夹进工作区；窗口比工作区还大时贴住左上角。</summary>
    public static (double Left, double Top) ClampPosition(
        double left, double top, double width, double height,
        double workLeft, double workTop, double workWidth, double workHeight)
    {
        double maxLeft = workLeft + Math.Max(0, workWidth - width);
        double maxTop = workTop + Math.Max(0, workHeight - height);

        return (Math.Clamp(left, workLeft, maxLeft), Math.Clamp(top, workTop, maxTop));
    }
}

/// <summary>浮窗的按键语义（纯逻辑，方便单测）。</summary>
public static class QuickWindowInput
{
    /// <summary>
    /// 空格该不该当"播 / 停"用 —— 铁律：<b>光标在搜索框里，空格永远只属于输入</b>
    /// （空框也一样；中文输入法上屏候选也要用空格，不能抢）。
    ///   焦点在搜索框（TextBoxBase）→ false，无论空框还是有字；
    ///   焦点在开关 / 按钮 → false，留给控件自己；
    ///   焦点在列表 / 窗口空白 → true，由空格播 / 停。
    /// 搜索框里要播 / 停请用 Enter（Enter 在搜索框里也是切换播停）。
    /// </summary>
    public static bool ShouldSpaceTogglePlayback(bool isTextInputFocused, bool isButtonFocused) =>
        !isTextInputFocused && !isButtonFocused;
}

/// <summary>浮窗当前的播放态。</summary>
public enum QuickPlayState
{
    Idle = 0,
    Playing = 1,
    Paused = 2
}

/// <summary>浮窗该对音频引擎做的动作（由 <see cref="QuickPlaybackState"/> 算出来）。</summary>
public enum QuickPlayAction
{
    None = 0,
    Play = 1,
    Pause = 2,
    Resume = 3,
    Stop = 4
}

/// <summary>
/// 快捷浮窗的播放态：只记"哪一条在响、是播还是暂停"，不碰音频引擎。
/// 浮窗按它给出的动作调引擎；引擎回报 PlaybackEnded 时再走 <see cref="Ended"/> 复位。
/// </summary>
public sealed class QuickPlaybackState
{
    public string? Path { get; private set; }
    public string? Name { get; private set; }
    public QuickPlayState State { get; private set; } = QuickPlayState.Idle;

    /// <summary>报进来的这条是不是当前这条（路径比较不区分大小写，和主窗口一致）。</summary>
    public bool IsCurrent(string? path) =>
        !string.IsNullOrEmpty(path)
        && !string.IsNullOrEmpty(Path)
        && string.Equals(Path, path, StringComparison.OrdinalIgnoreCase);

    /// <summary>空格：同一条 播放 → 暂停 → 继续；换了条目就直接切过去播。</summary>
    public QuickPlayAction Toggle(string? path, string? name = null)
    {
        if (string.IsNullOrEmpty(path)) return QuickPlayAction.None;

        if (!IsCurrent(path))
        {
            Path = path;
            Name = name ?? path;
            State = QuickPlayState.Playing;
            return QuickPlayAction.Play;
        }

        switch (State)
        {
            case QuickPlayState.Playing:
                State = QuickPlayState.Paused;
                return QuickPlayAction.Pause;

            case QuickPlayState.Paused:
                State = QuickPlayState.Playing;
                return QuickPlayAction.Resume;

            default:
                // 放完被复位过（Idle）：同一条再按一次 = 重新播
                State = QuickPlayState.Playing;
                return QuickPlayAction.Play;
        }
    }

    /// <summary>回车 / 双击 / 悬停：同一条正在响就什么都不做。</summary>
    public QuickPlayAction Start(string? path, string? name = null)
    {
        if (string.IsNullOrEmpty(path)) return QuickPlayAction.None;
        if (IsCurrent(path) && State == QuickPlayState.Playing) return QuickPlayAction.None;

        Path = path;
        Name = name ?? path;
        State = QuickPlayState.Playing;
        return QuickPlayAction.Play;
    }

    /// <summary>主动停播：状态归零；返回 Stop 才需要去停引擎（本来没响就返回 None）。</summary>
    public QuickPlayAction Stop()
    {
        bool wasAudible = State != QuickPlayState.Idle || Path is not null;

        Path = null;
        Name = null;
        State = QuickPlayState.Idle;

        return wasAudible ? QuickPlayAction.Stop : QuickPlayAction.None;
    }

    /// <summary>
    /// 引擎回报播完（AudioEngine.PlaybackEnded）或外部已停播。
    /// path 传 null = 不区分来源，一律复位；传了路径则只有当前这条才复位。
    /// 返回是否真的改了状态（给调用方决定要不要刷新提示）。
    /// </summary>
    public bool Ended(string? path = null)
    {
        if (State == QuickPlayState.Idle && Path is null) return false;
        if (path is not null && !IsCurrent(path)) return false;

        Path = null;
        Name = null;
        State = QuickPlayState.Idle;
        return true;
    }

    /// <summary>播放/暂停时的 Hint 文案；Idle 返回空串（由浮窗回退到"共 N 条"的默认提示）。</summary>
    public string Hint()
    {
        if (State == QuickPlayState.Idle || string.IsNullOrEmpty(Name)) return "";

        return State == QuickPlayState.Paused
            ? "已暂停：" + Name + " · 回车 / 空格 继续 · Esc 关闭"
            : "正在试听：" + Name + " · 回车 / 空格 暂停 · 拖到 DAW 可直接用";
    }
}
