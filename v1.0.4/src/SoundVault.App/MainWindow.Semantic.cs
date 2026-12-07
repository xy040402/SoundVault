using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using SoundVault.App.Services;

namespace SoundVault.App;

/// <summary>
/// 语义索引的界面（M3）：
///  · 试听条上的状态胶囊：左键 开始/暂停，右键 全部开关（关 / 仅新导入 / 全量后台 / 强度）
///  · 升级策略：**默认不建**（状态 deferred），用户点"现在后台建"才跑；
///    这样百万条的旧库不会因为升级就被拖住。
/// </summary>
public partial class MainWindow
{
    private SemanticScheduler? _semantic;
    private DispatcherTimer? _semanticTimer;

    [DllImport("user32.dll")]
    private static extern bool GetLastInputInfo(ref LASTINPUTINFO plii);

    [StructLayout(LayoutKind.Sequential)]
    private struct LASTINPUTINFO
    {
        public uint cbSize;
        public uint dwTime;
    }

    /// <summary>距上次键鼠操作多少毫秒（索引让路的依据）。</summary>
    private static long IdleMs()
    {
        try
        {
            var info = new LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf<LASTINPUTINFO>() };

            if (!GetLastInputInfo(ref info)) return 999999;

            return Environment.TickCount64 - info.dwTime;
        }
        catch
        {
            return 999999;
        }
    }

    private void InitSemantic()
    {
        try
        {
            if (_db is null) return;

            _semantic = new SemanticScheduler(_db, () => _audio is { IsPlaying: true }, IdleMs);
            _semantic.LoadState(ClapEmbedder.ModelIdStatic, 1);
            _semantic.Speed = _store.SemanticSpeed switch
            {
                "fast" => SemanticSpeed.Fast,
                "normal" => SemanticSpeed.Normal,
                _ => SemanticSpeed.Eco
            };

            _semantic.Changed += () => Dispatcher.BeginInvoke(new Action(RefreshSemanticPill));

            _semanticTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            _semanticTimer.Tick += (_, _) => RefreshSemanticPill();
            _semanticTimer.Start();

            RefreshSemanticPill();

            // 启动策略：默认 "new" —— 只处理新导入的东西，老库一条都不动
            switch (_store.SemanticMode)
            {
                case "full":
                    _semantic.EnqueueMissing(9);
                    _semantic.Start();
                    break;

                case "new":
                    _semantic.Start();          // 队列空就直接进 Deferred，不占资源
                    break;

                default:
                    _semantic.SetState(SemanticState.Deferred, "语义检索已关闭");
                    break;
            }
        }
        catch (Exception ex)
        {
            Log.Warn("语义", "初始化失败", ex);
        }
    }

    private void RefreshSemanticPill()
    {
        if (SemanticPill is null || _semantic is null) return;

        var s = _semantic;
        int done = s.DoneCount, pending = s.PendingCount;
        int total = done + pending;

        // 什么都没欠着、也没在跑 → 不显示，别占地方
        if (total == 0 && s.State == SemanticState.Done)
        {
            SemanticPill.Visibility = Visibility.Collapsed;
            return;
        }

        if (_store.SemanticMode == "off" && s.State != SemanticState.Running)
        {
            SemanticPill.Visibility = Visibility.Collapsed;
            return;
        }

        SemanticPill.Visibility = Visibility.Visible;

        int pct = total > 0 ? done * 100 / total : 0;

        SemanticText.Text = s.State switch
        {
            SemanticState.Deferred => $"语义：待建立 {pending:N0}",
            SemanticState.Paused => $"语义 {pct}% · 暂停",
            SemanticState.Running => $"语义 {pct}% · 进行中",
            _ => $"语义 {pct}% · 完成"
        };
    }

    private void SemanticPill_Click(object sender, MouseButtonEventArgs e)
    {
        if (_semantic is null) return;

        if (_semantic.State == SemanticState.Running)
        {
            _semantic.Pause();
            ShowToast("语义索引已暂停");
        }
        else
        {
            StartSemantic(prompt: false);
        }

        RefreshSemanticPill();
    }

    /// <summary>启动索引；prompt=true 时先按当前范围补齐待办。</summary>
    private void StartSemantic(bool prompt)
    {
        if (_semantic is null) return;

        if (prompt)
        {
            int added = _semantic.EnqueueMissing(9);
            Log.Info("语义", $"排队 {added} 条待建向量");
        }

        _semantic.SetState(SemanticState.Paused, "");
        _semantic.Start();
        RefreshSemanticPill();
    }

    private void SemanticPill_RightClick(object sender, MouseButtonEventArgs e)
    {
        if (_semantic is null) return;

        var menu = new ContextMenu
        {
            PlacementTarget = SemanticPill,
            Placement = System.Windows.Controls.Primitives.PlacementMode.Top
        };

        MenuItem Add(string header, bool isChecked, Action act)
        {
            var mi = new MenuItem { Header = header, IsCheckable = true, IsChecked = isChecked };
            mi.Click += (_, _) => { act(); RefreshSemanticPill(); };
            menu.Items.Add(mi);
            return mi;
        }

        menu.Items.Add(new MenuItem { Header = $"语义索引：{_semantic.DoneCount:N0} 已建 / {_semantic.PendingCount:N0} 待建", IsEnabled = false });
        menu.Items.Add(new Separator());

        Add("现在后台建（可随时暂停）", _semantic.State == SemanticState.Running, () => StartSemantic(prompt: true));
        Add("暂停", _semantic.State == SemanticState.Paused, () => _semantic.Pause());
        menu.Items.Add(new Separator());

        menu.Items.Add(new MenuItem { Header = "只在什么时候跑", IsEnabled = false });

        Add("仅新导入（推荐）", _store.SemanticMode == "new", () => _store.SemanticMode = "new");
        Add("全量后台（历史库也建）", _store.SemanticMode == "full", () => { _store.SemanticMode = "full"; _semantic.EnqueueMissing(9); });
        Add("关掉语义检索", _store.SemanticMode == "off", () => { _store.SemanticMode = "off"; _semantic.Pause("已关闭"); });

        menu.Items.Add(new Separator());
        menu.Items.Add(new MenuItem { Header = "强度", IsEnabled = false });

        Add("节能（闲着才跑）", _semantic.Speed == SemanticSpeed.Eco, () => SetSpeed(SemanticSpeed.Eco, "eco"));
        Add("正常", _semantic.Speed == SemanticSpeed.Normal, () => SetSpeed(SemanticSpeed.Normal, "normal"));
        Add("快（会占 CPU）", _semantic.Speed == SemanticSpeed.Fast, () => SetSpeed(SemanticSpeed.Fast, "fast"));

        menu.IsOpen = true;
        e.Handled = true;
    }

    private void SetSpeed(SemanticSpeed speed, string key)
    {
        if (_semantic is null) return;

        _semantic.Speed = speed;
        _store.SemanticSpeed = key;
        ShowToast(speed == SemanticSpeed.Fast ? "语义索引：快" : speed == SemanticSpeed.Normal ? "语义索引：正常" : "语义索引：节能");
    }

    private void ShutdownSemantic()
    {
        _semanticTimer?.Stop();
        _semanticTimer = null;
        _semantic?.Dispose();
        _semantic = null;
    }
}
