using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using SoundVault.App.Services;

namespace SoundVault.App.Dialogs;

/// <summary>
/// Ctrl+Alt+S 呼出的快捷搜索窗：
/// 打字过滤 · 回车试听 · 空格 播 / 暂停 · Ctrl+C 复制文件 · 拖出去放进 DAW · Esc 关闭。
/// 所有隐藏路径（Esc / × / 拖出 / 热键再按一次）都先停掉循环试听。
/// </summary>
public partial class QuickWindow : Window
{
    public sealed class Item
    {
        public string Path { get; init; } = "";
        public string Name { get; init; } = "";
        public string Meta { get; init; } = "";
        public string Ext { get; init; } = "";
    }

    /// <summary>浮窗要用的播放能力（主窗口接到 AudioEngine 上）。</summary>
    public sealed class AudioBridge
    {
        /// <summary>循环试听；返回 false = 解码 / 设备失败。</summary>
        public required Func<string, bool> Play { get; init; }
        public required Action Pause { get; init; }
        public required Action Resume { get; init; }
        public required Action Stop { get; init; }
    }

    private Func<string, List<Item>>? _search;
    private Func<string, bool>? _play;
    private Action? _pause;
    private Action? _resume;
    private Action? _stop;

    private readonly QuickPlaybackState _playback = new();
    private readonly DispatcherTimer _hoverTimer = new() { Interval = TimeSpan.FromMilliseconds(150) };
    private readonly DispatcherTimer _hintTimer = new() { Interval = TimeSpan.FromMilliseconds(1800) };

    private Point _press;
    private Item? _dragItem;
    private bool _canDrag;

    private Item? _hoverItem;
    private bool _hoverPreview;
    private bool _autoHideOnDrag;
    private bool _optionsLoading;

    private bool _resizing;
    private Point _resizeFrom;
    private double _resizeW;
    private double _resizeH;

    public QuickWindow()
    {
        InitializeComponent();
        Loaded += (_, _) => Box.Focus();

        _hoverTimer.Tick += (_, _) => HoverTick();
        _hintTimer.Tick += (_, _) => { _hintTimer.Stop(); UpdateHint(); };
    }

    /// <summary>用户改了「拖出后隐藏 / 悬停试听」：由主窗口写回 store.json。</summary>
    public event Action<bool, bool>? OptionsChanged;

    /// <summary>用户拖角改完尺寸（已落 4px 网格、夹在工作区内）：由主窗口写回 store.json。</summary>
    public event Action<double, double>? SizeCommitted;

    public void Bind(Func<string, List<Item>> search, AudioBridge audio)
    {
        _search = search;
        _play = audio.Play;
        _pause = audio.Pause;
        _resume = audio.Resume;
        _stop = audio.Stop;
    }

    /// <summary>每次打开前套一遍：记忆尺寸 + 两个开关（默认都关）。</summary>
    public void ApplyOptions(double width, double height, bool autoHideOnDrag, bool hoverPreview)
    {
        _optionsLoading = true;
        try
        {
            AutoHideToggle.IsChecked = autoHideOnDrag;
            HoverToggle.IsChecked = hoverPreview;
            _autoHideOnDrag = autoHideOnDrag;
            _hoverPreview = hoverPreview;

            // 上屏前只做网格 + 最小尺寸；屏幕工作区的夹紧在 PlaceAtCursor 里做
            var (w, h) = QuickWindowLayout.FitSize(width, height, double.PositiveInfinity, double.PositiveInfinity);
            Width = w;
            Height = h;
        }
        finally { _optionsLoading = false; }
    }

    /// <summary>停播 + 隐藏：Esc / × / 热键再按一次都走这里。</summary>
    public void Dismiss()
    {
        StopPlayback();
        Hide();
    }

    /// <summary>主窗口接到 AudioEngine.PlaybackEnded：放完了就把播放态和 Hint 复位。</summary>
    public void NotifyPlaybackEnded()
    {
        if (!_playback.Ended()) return;

        _hoverTimer.Stop();
        _hoverItem = null;
        UpdateHint();
    }

    /// <summary>放到光标所在屏幕的 y+12% 处，并把记忆尺寸夹进这块屏幕的工作区。</summary>
    public void PlaceAtCursor()
    {
        try
        {
            var wa = WorkAreaDip();

            var (w, h) = QuickWindowLayout.FitSize(Width, Height, wa.Width, wa.Height);
            Width = w;
            Height = h;

            var (left, top) = QuickWindowLayout.ClampPosition(
                wa.Left + (wa.Width - w) / 2,
                wa.Top + wa.Height * 0.12,
                w, h, wa.Left, wa.Top, wa.Width, wa.Height);

            Left = left;
            Top = top;
        }
        catch { WindowStartupLocation = WindowStartupLocation.CenterScreen; }
    }

    public void Refresh()
    {
        var q = Box.Text.Trim();
        var list = _search?.Invoke(q) ?? new List<Item>();
        List.ItemsSource = list;
        if (list.Count > 0) List.SelectedIndex = 0;

        HotKeyTag.Text = string.IsNullOrEmpty(HotKey.ActiveName) ? "热键未注册" : HotKey.ActiveName + " 开 / 关";

        UpdateHint();
    }

    private void Box_TextChanged(object sender, TextChangedEventArgs e) => Refresh();

    // ── Hint ────────────────────────────────────────────────

    /// <summary>Hint 只在这两种之间切：正在播 / 暂停 → 播放提示；否则 → 结果条数提示。</summary>
    private void UpdateHint()
    {
        string playing = _playback.Hint();
        Hint.Text = playing.Length > 0 ? playing : BaseHint();
    }

    private string BaseHint()
    {
        var q = Box.Text.Trim();
        int n = List.Items.Count;

        return q.Length == 0
            ? "共 " + n + " 条 · 打字过滤 · 回车播停 · 列表空格播停 · 再按一次热键关闭"
            : n + " 条 · 回车播停 · 列表空格播停 · 拖到 DAW · Esc 关闭";
    }

    /// <summary>临时提示（复制成功之类）：1.8 秒后回到正常 Hint。</summary>
    private void ShowTempHint(string text)
    {
        Hint.Text = text;
        _hintTimer.Stop();
        _hintTimer.Start();
    }

    // ── 键盘：Esc / 空格 / Ctrl+C ────────────────────────────

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { Dismiss(); e.Handled = true; return; }

        // 铁律：光标在搜索框里，空格永远只属于输入（空框也一样，中文输入法候选也要用）
        if (e.Key == Key.Space
            && QuickWindowInput.ShouldSpaceTogglePlayback(
                   IsTextInputFocused(),
                   Keyboard.FocusedElement is ButtonBase))
        {
            TogglePlaySelected();
            e.Handled = true;
            return;
        }

        // 搜索框里选中了字就让它正常复制文本，不抢
        if (e.Key == Key.C && Keyboard.Modifiers == ModifierKeys.Control && !HasTextSelection())
        {
            CopySelectedFile();
            e.Handled = true;
        }
    }

    private void Box_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Down) { Move(1); e.Handled = true; return; }
        if (e.Key == Key.Up) { Move(-1); e.Handled = true; return; }
        if (e.Key == Key.Enter) { TogglePlaySelected(); e.Handled = true; }
    }

    private void List_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { TogglePlaySelected(); e.Handled = true; }
    }

    private void List_DoubleClick(object sender, MouseButtonEventArgs e) => TogglePlaySelected();

    private static bool IsTextInputFocused() => Keyboard.FocusedElement is TextBoxBase;

    /// <summary>搜索框里选中了文本 → Ctrl+C 走系统的文本复制。</summary>
    private static bool HasTextSelection() =>
        Keyboard.FocusedElement is TextBox tb && tb.SelectionLength > 0;

    // 标题栏拖动 / 关闭
    private void Header_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        try { DragMove(); } catch { }
    }

    /// <summary>
    /// 点搜索框的放大镜 / 外框留白：必须真的把光标送进 Box。
    /// 否则焦点还留在列表上，用户"以为点在搜索框"、按空格却在控制播放。
    /// </summary>
    private void SearchBoxArea_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;

        e.Handled = true;
        Box.Focus();
        Box.CaretIndex = Box.Text.Length;
    }

    private void Close_Click(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        Dismiss();
    }

    private void Move(int delta)
    {
        if (List.Items.Count == 0) return;
        int i = Math.Clamp(List.SelectedIndex + delta, 0, List.Items.Count - 1);
        List.SelectedIndex = i;
        List.ScrollIntoView(List.Items[i]);
    }

    /// <summary>空格 / 回车 / 双击：同一条 播放 → 暂停 → 继续；换了条目就直接切过去播。</summary>
    private void TogglePlaySelected()
    {
        var it = List.SelectedItem as Item;
        if (it is null)
        {
            if (List.Items.Count == 0) return;
            List.SelectedIndex = 0;
            it = List.SelectedItem as Item;
        }
        if (it is null) return;

        Run(_playback.Toggle(it.Path, it.Name));
    }

    /// <summary>把纯逻辑算出的动作落到音频引擎上，并刷新 Hint。</summary>
    private void Run(QuickPlayAction action)
    {
        switch (action)
        {
            case QuickPlayAction.Play:
                {
                    string name = _playback.Name ?? "";
                    if (_play is null || !_play(_playback.Path ?? ""))
                    {
                        _playback.Stop();
                        Hint.Text = "无法播放：" + name;
                        return;
                    }
                    break;
                }

            case QuickPlayAction.Pause: _pause?.Invoke(); break;
            case QuickPlayAction.Resume: _resume?.Invoke(); break;
            case QuickPlayAction.Stop: _stop?.Invoke(); break;
            default: return;
        }

        UpdateHint();
    }

    /// <summary>停掉循环试听并把播放态清干净（隐藏 / 拖出 / 离开列表都走这里）。</summary>
    private void StopPlayback()
    {
        _hoverTimer.Stop();
        _hoverItem = null;

        if (_playback.Stop() == QuickPlayAction.Stop) _stop?.Invoke();
        UpdateHint();
    }

    /// <summary>Ctrl+C：把当前条目的文件对象放进剪贴板（和主窗口右键「复制文件」一致）。</summary>
    private void CopySelectedFile()
    {
        if (List.SelectedItem is not Item it || string.IsNullOrEmpty(it.Path)) return;

        // 索引里可能留着已经被移走的文件：先确认还在，别往剪贴板塞一个空路径
        if (!System.IO.File.Exists(it.Path))
        {
            ShowTempHint("文件不存在：" + it.Name);
            return;
        }

        try
        {
            var files = new System.Collections.Specialized.StringCollection { it.Path };
            Clipboard.SetFileDropList(files);
            ShowTempHint("已复制文件：" + it.Name + " · 可直接粘贴进 DAW");
        }
        catch (Exception ex)
        {
            Log.Warn("快捷搜索", "复制文件失败", ex);
            ShowTempHint("复制失败：" + ex.Message);
        }
    }

    // ── 两个开关（默认都关）──────────────────────────────────

    private void Options_Changed(object sender, RoutedEventArgs e)
    {
        if (_optionsLoading) return;

        _autoHideOnDrag = AutoHideToggle.IsChecked == true;
        _hoverPreview = HoverToggle.IsChecked == true;

        if (!_hoverPreview)
        {
            _hoverTimer.Stop();
            _hoverItem = null;
        }

        OptionsChanged?.Invoke(_autoHideOnDrag, _hoverPreview);
    }

    // ── 悬停试听（约 150ms 防抖）──────────────────────────────

    private void Item_MouseEnter(object sender, MouseEventArgs e)
    {
        if (!_hoverPreview) return;
        if ((sender as FrameworkElement)?.DataContext is not Item it) return;

        _hoverItem = it;
        _hoverTimer.Stop();
        _hoverTimer.Start();
    }

    private void Item_MouseLeave(object sender, MouseEventArgs e)
    {
        if (!_hoverPreview) return;
        if (!ReferenceEquals((sender as FrameworkElement)?.DataContext, _hoverItem)) return;

        _hoverItem = null;
        _hoverTimer.Stop();
    }

    private void List_MouseLeave(object sender, MouseEventArgs e)
    {
        if (!_hoverPreview) return;

        _hoverItem = null;
        _hoverTimer.Stop();
        StopPlayback();          // 离开列表就停：悬停试听只服务于"扫一遍听"
    }

    private void HoverTick()
    {
        _hoverTimer.Stop();
        if (!_hoverPreview || _hoverItem is null) return;
        if (Mouse.LeftButton == MouseButtonState.Pressed) return;                 // 正在拖 / 正在点
        if (_playback.IsCurrent(_hoverItem.Path) && _playback.State == QuickPlayState.Playing) return;

        Run(_playback.Start(_hoverItem.Path, _hoverItem.Name));
    }

    // ── 拖到 DAW / 资源管理器 ───────────────────────────────

    private void List_PreviewDown(object sender, MouseButtonEventArgs e)
    {
        var src = e.OriginalSource as DependencyObject;
        var container = ItemsControl.ContainerFromElement(List, src) as ListBoxItem;
        _dragItem = container?.DataContext as Item;
        _press = e.GetPosition(this);
        _canDrag = _dragItem is not null;

        // 点行就把键盘焦点交给这一行：焦点留在搜索框里的话，空格会打进 Box 而不是播/停。
        // 放在 Preview 阶段、选中与拖拽之前做，不影响 ListBox 自己的选行和 DragDrop 起手。
        if (container is not null && !container.IsKeyboardFocusWithin)
        {
            try { container.Focus(); } catch { }
        }
    }

    private void List_PreviewMove(object sender, MouseEventArgs e)
    {
        if (!_canDrag || _dragItem is null || e.LeftButton != MouseButtonState.Pressed) return;

        var p = e.GetPosition(this);
        if (Math.Abs(p.X - _press.X) < 6 && Math.Abs(p.Y - _press.Y) < 6) return;

        _canDrag = false;
        string path = _dragItem.Path;
        if (string.IsNullOrEmpty(path)) return;

        // 拖出去之前先停循环试听，否则松手放进 DAW 后浮窗里还在响
        StopPlayback();

        // 和主窗口一致：FileDrop，DAW / 资源管理器 / 剪辑软件都能接
        var data = new DataObject(DataFormats.FileDrop, new[] { path });

        // 拖的时候自己半透明并取消置顶，否则浮窗挡住 DAW，松手落在浮窗上，DAW 收不到
        bool topmost = Topmost;
        try
        {
            Topmost = false;
            Opacity = 0.35;
            SetClickThrough(true);        // 让鼠标事件穿过浮窗，落到下面的 DAW 上
            DragDrop.DoDragDrop(List, data, DragDropEffects.Copy);
        }
        finally
        {
            SetClickThrough(false);
            Opacity = 1;
            Topmost = topmost;

            // 拖出后自动隐藏（QuickAutoHideOnDrag，默认关）
            if (_autoHideOnDrag) Dismiss();
        }
    }

    private void List_PreviewUp(object sender, MouseButtonEventArgs e) => _canDrag = false;

    // ── 拖右下角改尺寸 ──────────────────────────────────────
    // 这个窗口是 AllowsTransparency + 无边框：不用 WindowChrome（那种组合在透明窗口上
    // 拖边缩放会掉帧/黑边），直接用鼠标算差值改宽高，顺带把 4px 网格和最小尺寸管住。

    private void Grip_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        e.Handled = true;

        _resizing = true;
        _resizeFrom = PointToScreen(e.GetPosition(this));
        _resizeW = Width;
        _resizeH = Height;

        try { Grip.CaptureMouse(); } catch { }
    }

    private void Grip_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_resizing) return;
        if (e.LeftButton != MouseButtonState.Pressed) { EndResize(); return; }

        var p = PointToScreen(e.GetPosition(this));
        var dpi = VisualTreeHelper.GetDpi(this);
        double w = _resizeW + (p.X - _resizeFrom.X) / dpi.DpiScaleX;
        double h = _resizeH + (p.Y - _resizeFrom.Y) / dpi.DpiScaleY;

        var wa = WorkAreaDip();
        double maxW = Math.Max(QuickWindowLayout.MinWidth, wa.Left + wa.Width - Left);
        double maxH = Math.Max(QuickWindowLayout.MinHeight, wa.Top + wa.Height - Top);

        var (fw, fh) = QuickWindowLayout.FitSize(w, h, maxW, maxH);
        Width = fw;
        Height = fh;
    }

    private void Grip_MouseUp(object sender, MouseButtonEventArgs e) => EndResize();

    private void Grip_LostCapture(object sender, MouseEventArgs e) => EndResize();

    private void EndResize()
    {
        if (!_resizing) return;
        _resizing = false;

        try { Grip.ReleaseMouseCapture(); } catch { }

        var (w, h) = QuickWindowLayout.FitSize(Width, Height, double.PositiveInfinity, double.PositiveInfinity);
        Width = w;
        Height = h;

        // 变大后右下可能压出屏幕：位置再夹一次
        var wa = WorkAreaDip();
        var (left, top) = QuickWindowLayout.ClampPosition(Left, Top, w, h, wa.Left, wa.Top, wa.Width, wa.Height);
        Left = left;
        Top = top;

        SizeCommitted?.Invoke(w, h);
    }

    /// <summary>当前光标所在屏幕的工作区（DIP，已排除任务栏）。</summary>
    private (double Left, double Top, double Width, double Height) WorkAreaDip()
    {
        try
        {
            var wa = System.Windows.Forms.Screen.FromPoint(System.Windows.Forms.Cursor.Position).WorkingArea;
            var dpi = VisualTreeHelper.GetDpi(this);

            return (wa.Left / dpi.DpiScaleX, wa.Top / dpi.DpiScaleY,
                    wa.Width / dpi.DpiScaleX, wa.Height / dpi.DpiScaleY);
        }
        catch
        {
            var wa = SystemParameters.WorkArea;
            return (wa.Left, wa.Top, wa.Width, wa.Height);
        }
    }

    // ── 拖拽时让窗口"透明"给鼠标：WS_EX_TRANSPARENT ──────────
    private const int GwlExStyle = -20;
    private const int WsExTransparent = 0x00000020;
    private const int WsExLayered = 0x00080000;

    private void SetClickThrough(bool on)
    {
        try
        {
            var h = new System.Windows.Interop.WindowInteropHelper(this).Handle;
            if (h == IntPtr.Zero) return;

            int style = GetWindowLong(h, GwlExStyle);
            int next = on
                ? style | WsExTransparent | WsExLayered
                : style & ~WsExTransparent;

            if (next != style) SetWindowLong(h, GwlExStyle, next);
        }
        catch { }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "SetWindowLongW")]
    private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

    /// <summary>按住窗口空白处可以拖动（搜索框和列表里不拖）。</summary>
    private void Window_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;

        var src = e.OriginalSource as DependencyObject;
        if (FindAncestor<TextBox>(src) is not null) return;
        if (FindAncestor<ListBox>(src) is not null) return;
        if (FindAncestor<CheckBox>(src) is not null) return;
        if (src is not null && SearchBoxArea.IsAncestorOf(src)) return;   // 搜索框容器只负责聚焦 Box

        try { DragMove(); } catch { }
    }

    private static T? FindAncestor<T>(DependencyObject? node) where T : DependencyObject
    {
        while (node is not null)
        {
            if (node is T hit) return hit;
            node = VisualTreeHelper.GetParent(node);
        }
        return null;
    }
}
