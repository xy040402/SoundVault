using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using SoundVault.App.Dialogs;
using SoundVault.App.Models;
using SoundVault.App.Services;

namespace SoundVault.App;

/// <summary>
/// 外壳：托盘常驻、开机自启、全局热键浮窗（全库搜索）、界面语言。
/// </summary>
public partial class MainWindow
{
    private Tray? _tray;
    private QuickWindow? _quick;
    private bool _quitting;

    /// <summary>全库（所有库）缓存：快捷浮窗用它搜索，不跟随当前视图。</summary>
    private List<AssetItem>? _globalAssets;

    protected override void OnContentRendered(EventArgs e)
    {
        base.OnContentRendered(e);
        InitShell();
    }

    /// <summary>
    /// 后台/无人值守模式（`SV_BACKGROUND=1`）：起窗但不抢焦点、不弹到前台。
    /// 给自动化自测用 —— 我在你电脑上跑验证时不应该把窗口顶到你面前。
    /// </summary>
    private static bool BackgroundMode => Environment.GetEnvironmentVariable("SV_BACKGROUND") == "1";
    private void InitShell()
    {
        try
        {
            if (BackgroundMode)
            {
                ShowActivated = false;
                ShowInTaskbar = false;
                WindowState = WindowState.Minimized;
                Log.Info("外壳", "后台模式：不激活、不进任务栏");
            }

            Lang.Set("zh-Hans");   // 只做简体中文
            Autostart.Set(_store.AutostartEnabled);
            ApplyShellSettings();
            InitSemantic();
            RegisterHotKey();

            Closing += (_, e) =>
            {
                // 托盘常驻：× 只是收进托盘，别真关
                if (!_quitting && _store.TrayEnabled)
                {
                    e.Cancel = true;
                    HideToTray();
                    return;
                }

                // 真退出：隐藏着的 QuickWindow 没有 Owner，ShutdownMode.OnLastWindowClose
                // 下它会拦住进程退出（僵尸进程还占着全局热键），所以先停播再显式关掉
                CloseQuickWindow();
            };

            if (Environment.GetEnvironmentVariable("SV_SUPPORT_SHOT") is string shotPath && shotPath != "")
            {
                // 离屏渲染赞赏窗，供自动截图核对（不弹窗）
                var d = new SoundVault.App.Dialogs.SupportDialog("wechat");
                d.Measure(new Size(420, 470));
                d.Arrange(new Rect(0, 0, 420, 470));
                d.UpdateLayout();
                var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap(420, 470, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
                bmp.Render(d);
                var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
                enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
                using (var fs = System.IO.File.Create(shotPath)) enc.Save(fs);
                Log.Info("support", "离屏渲染 → " + shotPath);
            }

            if (Environment.GetEnvironmentVariable("SV_SUPPORT_TEST") is string st && st != "")
                Dispatcher.BeginInvoke(new Action(() =>
                    new SoundVault.App.Dialogs.SupportDialog(st == "2" ? "alipay" : "wechat").Show()), System.Windows.Threading.DispatcherPriority.Background);

            // 自测（SV_EMBED_BENCH=1）：量解码吞吐 + 百万级检索耗时（语义索引 M1 的地基数据）
            // SV_PILL_TEST=1：等价于用户点一下语义胶囊（排查"点了就闪退"）
            if (Environment.GetEnvironmentVariable("SV_PILL_TEST") == "1")
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    Services.Log.Info("自测", "模拟点击语义胶囊");
                    try { StartSemantic(prompt: false); }
                    catch (Exception ex) { Services.Log.Error("自测", "胶囊点击抛异常", ex); }
                }), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            if (Environment.GetEnvironmentVariable("SV_TOUR_DUMP") == "1")
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    StartOnboarding();
                    var sb = new System.Text.StringBuilder();
                    for (int i = 0; i < _onboardSteps.Length; i++) sb.AppendLine((i + 1) + ". " + _onboardSteps[i].Title);
                    System.IO.File.WriteAllText(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "sv-tour-steps.txt"), sb.ToString());
                    EndOnboarding();
                }), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            // SV_TOUR_JUMP=<n>：直接跳到第 n 步（1 起），截图核对某一步框住的是不是对的地方
            if (int.TryParse(Environment.GetEnvironmentVariable("SV_TOUR_JUMP"), out var jumpTo) && jumpTo > 0)
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    StartOnboarding();
                    _onboardIndex = Math.Min(jumpTo - 1, _onboardSteps.Length - 1);
                    ShowOnboardStep();
                    Log.Info("自测", $"引导跳到第 {jumpTo} 步：{_onboardSteps[_onboardIndex].Title}");
                }), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            // SV_TOUR_TEST=1：自动走一遍新手引导（每 200 ms 下一步），验证不再闪退
            if (Environment.GetEnvironmentVariable("SV_TOUR_TEST") == "1")
                Dispatcher.BeginInvoke(new Action(async () =>
                {
                    try
                    {
                        StartOnboarding();

                        for (int i = 0; i < 14; i++)
                        {
                            await System.Threading.Tasks.Task.Delay(200);
                            OnboardNext_Click(this, new System.Windows.Input.MouseButtonEventArgs(
                                System.Windows.Input.Mouse.PrimaryDevice, Environment.TickCount,
                                System.Windows.Input.MouseButton.Left) { RoutedEvent = System.Windows.Input.Mouse.MouseDownEvent });
                        }

                        Log.Info("自测", "引导 14 步走完，没有崩溃");
                    }
                    catch (Exception ex) { Log.Error("自测", "引导自测失败", ex); }
                }), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            if (Environment.GetEnvironmentVariable("SV_TEXT_TEST") == "1")
                Dispatcher.BeginInvoke(new Action(() => RunTextSearchTest()), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            if (Environment.GetEnvironmentVariable("SV_SEM_SIMILAR_TEST") == "1")
                Dispatcher.BeginInvoke(new Action(() => RunSemanticSimilarTest()), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            if (Environment.GetEnvironmentVariable("SV_SEMANTIC_TEST") == "1")
                Dispatcher.BeginInvoke(new Action(() => RunSemanticTest()), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            if (Environment.GetEnvironmentVariable("SV_CLAP_BENCH") == "1")
                Dispatcher.BeginInvoke(new Action(() => RunClapBench()), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            if (Environment.GetEnvironmentVariable("SV_CLAP_BATCH") == "1")
                Dispatcher.BeginInvoke(new Action(() => RunClapBatchProbe()), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            if (Environment.GetEnvironmentVariable("SV_CLAP_SHAPE") == "1")
                Dispatcher.BeginInvoke(new Action(() => RunClapShapeProbe()), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            if (Environment.GetEnvironmentVariable("SV_MEL_DUMP") == "1")
                Dispatcher.BeginInvoke(new Action(() => RunMelDump()), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            // 自测（SV_TRANSLATE_TEST=1）：把翻译对话框打开，方便截图核对引擎区布局
            // SV_SHOT=<目录>：窗口挪到屏幕外，给 README 生成当前版本截图
            if (Environment.GetEnvironmentVariable("SV_SHOT") is { Length: > 0 } shotDir)
                Dispatcher.BeginInvoke(new Action(() => RunShotMode(shotDir)), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            if (Environment.GetEnvironmentVariable("SV_TRANSLATE_TEST") == "1")
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    var items = _all.Take(3).ToList();
                    if (items.Count > 0) Dialogs.TranslateDialog.Ask(this, items, _store)?.Show();
                }), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            if (Environment.GetEnvironmentVariable("SV_CLAP_TEST") == "1")
                Dispatcher.BeginInvoke(new Action(() => RunClapProbe()), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            if (Environment.GetEnvironmentVariable("SV_TABS_TEST") == "1")
                Dispatcher.BeginInvoke(new Action(() => RunTabsProbe()), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            if (Environment.GetEnvironmentVariable("SV_EMBED_BENCH") == "1")
                Dispatcher.BeginInvoke(new Action(() => RunEmbedBench()), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            if (Environment.GetEnvironmentVariable("SV_QUICK_TEST") == "1")
                Dispatcher.BeginInvoke(new Action(() => ShowQuickSearch()), System.Windows.Threading.DispatcherPriority.Background);

            // 自测（SV_DRAG_PROBE=1）：在窗口正中放一块"影子卡片"，确认 DragLayer 真的能画出来
            if (Environment.GetEnvironmentVariable("SV_DRAG_PROBE") == "1")
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    var dummy = new System.Windows.Controls.Border
                    {
                        Width = 220,
                        Height = 120,
                        CornerRadius = new CornerRadius(10),
                        Background = (System.Windows.Media.Brush)FindResource("AccentSoft"),
                        BorderBrush = (System.Windows.Media.Brush)FindResource("Accent"),
                        BorderThickness = new Thickness(2),
                        Child = new System.Windows.Controls.TextBlock
                        {
                            Text = "影子卡片自测",
                            HorizontalAlignment = HorizontalAlignment.Center,
                            VerticalAlignment = VerticalAlignment.Center,
                            FontSize = 16
                        }
                    };

                    dummy.Measure(new Size(220, 120));
                    dummy.Arrange(new Rect(0, 0, 220, 120));

                    var probe = new Controls.CardGhost(dummy, DragLayer);
                    probe.Show(new Point(ActualWidth / 2, ActualHeight / 2));

                    Log.Info("自测", $"影子卡片探针 layervis={DragLayer?.Visibility} 子项={DragLayer?.Children.Count} 尺寸={DragLayer?.ActualWidth:0}x{DragLayer?.ActualHeight:0}");
                }), System.Windows.Threading.DispatcherPriority.ApplicationIdle);

            Log.Info("外壳", $"托盘={_store.TrayEnabled} 自启={_store.AutostartEnabled} 语言={Lang.Effective} 热键={HotKey.ActiveName}");
        }
        catch (Exception ex)
        {
            Log.Warn("外壳", "初始化失败", ex);
        }
    }

    private void RegisterHotKey()
    {
        var custom = (_store.HotKeyMods, _store.HotKeyVk) is var (m, v) && v != 0 && m != 0
            ? ((uint Mods, uint Vk, string Name)?)((m, v, _store.HotKeyName))
            : null;

        Log.Info("热键", $"store 热键值 mods={_store.HotKeyMods} vk={_store.HotKeyVk} name={_store.HotKeyName}");
        HotKey.Register(this, ShowQuickSearch, custom);
    }

    /// <summary>设置改过之后重新套一遍。</summary>
    private void ApplyShellSettings()
    {
        if (_store.TrayEnabled)
        {
            if (_tray is null)
            {
                _tray = new Tray();
                _tray.Install(this, RestoreFromTray, ShowQuickSearch, QuitApp);
            }
        }
        else
        {
            _tray?.Dispose();
            _tray = null;
        }

        Lang.Set("zh-Hans");   // 只做简体中文
        Lang.ApplyTo(this);

        // 空态、卡片这些是稍后才建出来的，等一拍再补套一次
        Dispatcher.BeginInvoke(new Action(() => Lang.ApplyTo(this)),
            System.Windows.Threading.DispatcherPriority.ApplicationIdle);
    }

    private void HideToTray()
    {
        Hide();
        Log.Info("外壳", "收进托盘");
    }

    private void RestoreFromTray()
    {
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    private void QuitApp()
    {
        _quitting = true;
        HotKey.Unregister();
        _tray?.Dispose();
        _tray = null;
        CloseQuickWindow();
        Application.Current.Shutdown();
    }

    /// <summary>
    /// 关掉藏在后台的快捷浮窗：它没有 Owner，只要还活着，进程就不会退出。
    /// 先停播（Dismiss）再 Close，两句都包 try —— 退出路径上不许再抛。
    /// </summary>
    private void CloseQuickWindow()
    {
        var quick = _quick;
        _quick = null;
        if (quick is null) return;

        try { quick.Dismiss(); } catch { }
        try { quick.Close(); } catch { }
    }

    // ── 快捷搜索（全库）──────────────────────────────────────

    private void ShowQuickSearch()
    {
        if (_quick is null)
        {
            _quick = new QuickWindow();
            _quick.Bind(QuickSearch, new QuickWindow.AudioBridge
            {
                Play = QuickPlay,
                Pause = QuickPause,
                Resume = QuickResume,
                Stop = QuickStop
            });

            // 浮窗里的两个开关 / 拖角尺寸：改了就落盘（都默认关，老配置缺字段也还是关）
            _quick.OptionsChanged += (autoHideOnDrag, hoverPreview) =>
            {
                _store.QuickAutoHideOnDrag = autoHideOnDrag;
                _store.QuickHoverPreview = hoverPreview;
                _store.Save();
                Log.Info("快捷搜索", $"选项 拖出后隐藏={autoHideOnDrag} 悬停试听={hoverPreview}");
            };
            _quick.SizeCommitted += (width, height) =>
            {
                _store.QuickWidth = width;
                _store.QuickHeight = height;
                _store.Save();
                Log.Info("快捷搜索", $"尺寸 {width:0}×{height:0}");
            };

            // 播完（单次模式 / 外部停播）要浮窗把播放态和 Hint 复位；事件在音频线程上
            _audio.PlaybackEnded += () =>
                Dispatcher.BeginInvoke(new Action(() => _quick?.NotifyPlaybackEnded()));
        }

        // 热键一次开、再按一次关：关的时候必须把循环试听一起停掉
        if (_quick.IsVisible)
        {
            _quick.Dismiss();
            Log.Action("shell", "quick-close");
            return;
        }

        _quick.ApplyOptions(_store.QuickWidth, _store.QuickHeight,
                            _store.QuickAutoHideOnDrag, _store.QuickHoverPreview);
        _quick.Refresh();
        _quick.PlaceAtCursor();
        _quick.Show();
        _quick.Activate();
        Log.Action("shell", "quick-open");
        Log.Info("外壳", $"快捷搜索打开：全库 {GlobalAssets().Count} 条");
    }

    /// <summary>所有库的所有音效（懒加载，导入/删库后失效）。</summary>
    private List<AssetItem> GlobalAssets()
    {
        if (_globalAssets is not null) return _globalAssets;

        try
        {
            _globalAssets = _db.FilesAll().Select(CreateAsset).ToList();
            Log.Info("外壳", $"全库缓存建立：{_globalAssets.Count} 条");
        }
        catch (Exception ex)
        {
            Log.Warn("外壳", "全库缓存失败", ex);
            _globalAssets = new List<AssetItem>();
        }
        return _globalAssets;
    }

    /// <summary>导入/删库/改名后调用：下次打开浮窗重建全库缓存。</summary>
    private void InvalidateGlobalAssets() => _globalAssets = null;

    private List<QuickWindow.Item> QuickSearch(string q)
    {
        var list = new List<QuickWindow.Item>();
        try
        {
            var query = SearchQuery.Parse(q);
            foreach (var a in GlobalAssets())
            {
                if (q.Length > 0 && !query.Matches(a)) continue;

                list.Add(new QuickWindow.Item
                {
                    Path = a.FilePath,
                    Name = a.DisplayName,
                    Meta = a.Meta,
                    Ext = a.ExtText
                });

                if (list.Count >= 80) break;
            }
        }
        catch (Exception ex) { Log.Warn("快捷搜索", "查询失败", ex); }
        return list;
    }

    /// <summary>浮窗循环试听：返回 false（解码 / 设备失败）时浮窗自己复位播放态并提示。</summary>
    private bool QuickPlay(string path)
    {
        try
        {
            if (!_audio.Play(path, loop: true)) return false;
            PlayerLabel.Text = System.IO.Path.GetFileName(path);
            return true;
        }
        catch (Exception ex)
        {
            Log.Warn("快捷搜索", "播放失败", ex);
            return false;
        }
    }

    /// <summary>浮窗「暂停」：引擎的 Pause 是淡出（不出声但保留播放头），Resume 再淡回来。</summary>
    private void QuickPause()
    {
        try { _audio.Pause(); }
        catch (Exception ex) { Log.Warn("快捷搜索", "暂停失败", ex); }
    }

    private void QuickResume()
    {
        try { _audio.Resume(); }
        catch (Exception ex) { Log.Warn("快捷搜索", "继续失败", ex); }
    }

    /// <summary>浮窗停播：Esc / × / 拖出 / 热键再按一次 / 悬停离开列表都走这里。</summary>
    private void QuickStop()
    {
        try
        {
            _audio.Stop();
            PlayerLabel.Text = "悬停任意音效即可循环试听";
        }
        catch (Exception ex) { Log.Warn("快捷搜索", "停止失败", ex); }
    }
}
