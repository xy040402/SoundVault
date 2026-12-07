using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using SoundVault.App.Models;
using SoundVault.App.Services;

namespace SoundVault.App;

/// <summary>
/// v1.0.4 第一批小件：选中历史（Alt+← / Alt+→）、定位到当前选中（⌖）、左栏折叠（Ctrl+B）。
/// 需求：<c>v1.0.4/需求-1.0.4.md</c> 4.13 / 4.14。
/// 设计要点：
/// 1. 历史按「一次选中」记一步，多选算一步，同一个音效连点不重复记；
/// 2. 打开文件夹 / 切库 / 自动连播都**不**记（否则历史会被塞满）；
/// 3. 目标不在当前视图时（切走了库、换了文件夹、被搜索过滤掉），自动把视图叫回来再定位；
/// 4. 定位只用「选中 + 滚到可见 + 提示」，不改排序、不改筛选、不动原文件。
/// </summary>
public partial class MainWindow
{
    // ── 选中历史（v1.0.4：跨页签）────────────────────────────
    /// <summary>
    /// 一步历史 = 「在哪个页签 + 那个页签的视图地址 + 点了哪些音效」。
    /// 只记**点下去**的选中（悬停不算），切页签本身不入栈。
    /// </summary>
    private sealed class NavEntry
    {
        public string TabId = "";
        public string Kind = "library";
        public string LibRoot = "";
        public string FolderPath = "";
        public string CollectionId = "";
        public string Query = "";
        public string[] Paths = Array.Empty<string>();
    }

    /// <summary>后退栈：每一步是一次「点选」。</summary>
    private readonly List<NavEntry> _navBack = new();

    /// <summary>前进栈：只有刚后退过才有内容，和浏览器一致。</summary>
    private readonly List<NavEntry> _navForward = new();

    private const int NavMax = 50;

    /// <summary>程序自己在恢复选中时置位，避免把「跳转」又记成新的一步。</summary>
    private bool _navSuppress;

    /// <summary>选中变了就记一步。由 <c>ApplySelection()</c> 调用。</summary>
    private void TrackSelection()
    {
        if (_navSuppress) return;
        if (_selected.Count == 0) return;

        var paths = _selected
            .Select(a => a.FilePath)
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        // 把当前页签的地址刷新一遍，然后连同"哪个页签"一起记下来
        CaptureActiveTab();
        var t = (_activeTab >= 0 && _activeTab < _tabs.Count) ? _tabs[_activeTab] : null;

        var entry = new NavEntry
        {
            TabId = t?.Id ?? "",
            Kind = t?.Kind ?? "library",
            LibRoot = t?.LibRoot ?? "",
            FolderPath = t?.FolderPath ?? "",
            CollectionId = t?.CollectionId ?? "",
            Query = t?.Query ?? "",
            Paths = paths
        };

        // 同一个页签里连点同一个音效，不重复记
        if (_navBack.Count > 0 && SameEntry(_navBack[^1], entry)) return;

        _navBack.Add(entry);
        if (_navBack.Count > NavMax) _navBack.RemoveAt(0);
        _navForward.Clear();          // 点了新的东西，前进栈作废
        RefreshNavButtons();
    }

    private static bool SameEntry(NavEntry a, NavEntry b)
        => string.Equals(a.TabId, b.TabId, StringComparison.OrdinalIgnoreCase) && SamePaths(a.Paths, b.Paths);

    private static bool SamePaths(string[] a, string[] b)
    {
        if (a.Length != b.Length) return false;
        for (int i = 0; i < a.Length; i++)
            if (!string.Equals(a[i], b[i], StringComparison.OrdinalIgnoreCase)) return false;
        return true;
    }

    private void RefreshNavButtons()
    {
        if (NavBackBtn is not null) NavBackBtn.IsEnabled = _navBack.Count > 0;
        if (NavForwardBtn is not null) NavForwardBtn.IsEnabled = _navForward.Count > 0;
    }

    private void NavBack_Click(object sender, RoutedEventArgs e) => NavBack();

    private void NavForward_Click(object sender, RoutedEventArgs e) => NavForward();

    private void NavBack()
    {
        if (_navBack.Count == 0) { ShowToast("没有更早的选中记录"); return; }

        if (_selected.Count > 0)
        {
            // 栈顶就是「现在选中的这条」：把它挪到前进栈，退到它前面一条
            _navForward.Add(_navBack[^1]);
            _navBack.RemoveAt(_navBack.Count - 1);

            if (_navBack.Count == 0)
            {
                // 只有这一条记录，没得更早：原样放回去
                _navBack.Add(_navForward[^1]);
                _navForward.RemoveAt(_navForward.Count - 1);
                ShowToast("没有更早的选中记录");
                RefreshNavButtons();
                return;
            }
        }
        // 当前没有选中（比如刚切了页签）时，栈顶就是「上一个」，直接定位它

        RestoreEntry(_navBack[^1], "上一个");
        RefreshNavButtons();
    }

    private void NavForward()
    {
        if (_navForward.Count == 0) { ShowToast("没有可以前进的记录"); return; }

        var target = _navForward[^1];
        _navForward.RemoveAt(_navForward.Count - 1);
        _navBack.Add(target);

        RestoreEntry(target, "下一个");
        RefreshNavButtons();
    }

    // ── 跨页签还原一步历史 ─────────────────────────────────
    /// <summary>
    /// 先切到那一步所在的页签（页签已被关掉就按地址重建一个），
    /// 再把搜索词/视图对齐，最后选中并滚到那条音效。
    /// </summary>
    private void RestoreEntry(NavEntry e, string word)
    {
        if (e is null || e.Paths.Length == 0) return;

        _navSuppress = true;
        try
        {
            int idx = _tabs.FindIndex(t => string.Equals(t.Id, e.TabId, StringComparison.OrdinalIgnoreCase));

            if (idx >= 0)
            {
                // 页签还在：切过去（如果本来就在这个页签，就只对齐地址）
                if (idx != _activeTab)
                {
                    CaptureActiveTab();
                    _activeTab = idx;
                    ApplyTab(_tabs[idx], remember: false);
                    RefreshTabRows();
                }
            }
            else
            {
                // 页签已经关掉了：按当时的地址重建一个
                OpenViewInNewTab(BuildTabState(e));
            }

            // 关键：视图里找不到这条（搜索词被改过、页签地址漂了、或刚切过来的页签不是那个视图）
            // → 按历史里的地址**就地重建视图**，否则只会弹提示、页面不动
            if (FindInView(e.Paths[0]) is null)
                ApplyTab(BuildTabState(e), remember: false);

            SelectPaths(e.Paths, word);
        }
        finally { _navSuppress = false; }
    }

    /// <summary>把一条历史还原成 ViewTab 地址。</summary>
    private static ViewTab BuildTabState(NavEntry e) => new()
    {
        Title = string.IsNullOrWhiteSpace(e.Query) ? TabTitleFor(e) : e.Query,
        Kind = string.IsNullOrWhiteSpace(e.Kind) ? "library" : e.Kind,
        LibRoot = e.LibRoot,
        FolderPath = e.FolderPath,
        CollectionId = e.CollectionId,
        Query = e.Query
    };

    private static string TabTitleFor(NavEntry e)
    {
        if (!string.IsNullOrWhiteSpace(e.FolderPath))
            return System.IO.Path.GetFileName(e.FolderPath.TrimEnd('\\', '/'));
        if (!string.IsNullOrWhiteSpace(e.LibRoot))
            return System.IO.Path.GetFileName(e.LibRoot.TrimEnd('\\', '/'));
        return "目录";
    }

    /// <summary>在当前视图里选中这些路径并滚到可见（调用方负责 _navSuppress）。</summary>
    private void SelectPaths(string[] paths, string word)
    {
        if (paths.Length == 0) return;

        if (FindInView(paths[0]) is null) SwitchToPath(paths[0]);

        var items = paths.Select(FindInView).Where(x => x is not null).Cast<AssetItem>().ToList();
        if (items.Count == 0) { ShowToast("这个音效已不在库中"); return; }

        _selection.SelectOnly(items[0]);
        foreach (var extra in items.Skip(1)) _selection.Add(extra);
        ApplySelection();                       // 内部带 _navSuppress，不会重复记历史
        AssetList.ScrollIntoView(items[0]);
        ShowToast($"已回到{word}：{items[0].DisplayName}");
    }

    // ── 定位到当前选中（⌖）────────────────────────────────
    private void NavLocate_Click(object sender, RoutedEventArgs e) => LocateCurrent();

    /// <summary>
    /// 准星按钮：把「现在选中的那条」滚回视野。没选中就找正在播的；
    /// 都没有时（v1.0.4）跨页签回到**最近点过的那一条**。
    /// </summary>
    private void LocateCurrent()
    {
        // 1) 当前视图里有选中 → 就地滚过去
        var target = _selected.FirstOrDefault();

        // 2) 没有选中 → 回到「最近点过的那个音效」，可能要先切页签
        if (target is null)
        {
            if (_navBack.Count > 0) { RestoreEntry(_navBack[^1], "上次点过的"); return; }

            target = _nowPlaying ?? _detailItem;
            if (target is null) { ShowToast("先选中一个音效，或者让一段放起来"); return; }
        }

        if (FindInView(target) is not null)
        {
            AssetList.ScrollIntoView(target);
            ShowToast("已定位：" + target.DisplayName);
            return;
        }

        if (!SwitchToPath(target.FilePath)) { ShowToast("这个音效已不在库中"); return; }

        var hit = FindInView(target.FilePath);
        if (hit is null) { ShowToast("这个音效已不在库中"); return; }

        _navSuppress = true;
        try
        {
            _selection.SelectOnly(hit);
            ApplySelection();
        }
        finally { _navSuppress = false; }

        AssetList.ScrollIntoView(hit);
        ShowToast("已定位：" + hit.DisplayName);
    }

    // ── 在当前视图里找，找不到就切视图 ─────────────────────
    private AssetItem? FindInView(string path) => _all.FirstOrDefault(
        a => string.Equals(a.FilePath, path, StringComparison.OrdinalIgnoreCase));

    private AssetItem? FindInView(AssetItem likeThis) => FindInView(likeThis.FilePath);

    /// <summary>
    /// 把视图切到「包含这个文件的那一层文件夹」并返回是否成功。
    /// 会清空搜索（否则目标被过滤掉永远找不到），这一点和设计一致。
    /// </summary>
    private bool SwitchToPath(string path)
    {
        if (string.IsNullOrEmpty(path)) return false;

        // 找包含它的库；嵌套库时取路径最长的那个根，别选错
        LibraryItem? hit = null;
        foreach (var lib in _libs.Values)
        {
            var root = lib.RootPath;
            if (string.IsNullOrEmpty(root)) continue;
            if (!IsUnder(path, root)) continue;
            if (hit is null || root.Length > hit.RootPath.Length) hit = lib;
        }
        if (hit?.RootPath is null) return false;

        if (!string.Equals(_viewLibRoot, hit.RootPath, StringComparison.OrdinalIgnoreCase))
            ShowLibrary(hit.RootPath);       // 里面会 ClearSearch()

        var node = _lib?.Root;
        if (node is null) return false;

        // 逐层往下钻到最深的那个父文件夹
        while (true)
        {
            EnsureChildren(node);
            var next = node.Children.FirstOrDefault(c => IsUnder(path, c.Path));
            if (next is null) break;
            node = next;
        }

        // 左栏树是懒加载的：子节点还没建出来时，上面的循环只能停在库根。
        // 这时按路径再找一次节点，找到就直接打开 —— 否则"库根"会被当成目标文件夹，页签标题也变成库名。
        if (!string.Equals(node.Path, path, StringComparison.OrdinalIgnoreCase))
        {
            if (TryFindFolder(path) is { } direct) node = direct;
        }

        if (!ReferenceEquals(node, _currentFolder))
        {
            if (node.IsLibrary) ShowLibrary(node.Path);
            else OpenFolder(node);
        }

        return FindInView(path) is not null;
    }

    private static bool IsUnder(string path, string dir)
    {
        if (string.IsNullOrEmpty(dir)) return false;
        var d = dir.TrimEnd('\\');
        return path.StartsWith(d + "\\", StringComparison.OrdinalIgnoreCase);
    }

    // ── 左栏折叠（Ctrl+B）─────────────────────────────────
    private bool _sidebarCollapsed;

    private void SidebarToggle_Click(object sender, RoutedEventArgs e) => ToggleSidebar();

    private void ToggleSidebar() => ApplySidebarCollapsed(!_sidebarCollapsed, save: true);

    /// <param name="save">启动时恢复状态传 false，不要立刻回写配置。</param>
    /// <summary>左栏宽度补间进行中：此时 SizeChanged 的宽度是中间值，不能写进配置。</summary>
    private bool _sidebarAnimating;

    private void ApplySidebarCollapsed(bool collapsed, bool save)
    {
        _sidebarCollapsed = collapsed;

        if (collapsed)
        {
            // 收起前把当前宽度记下来：优先用面板的设定宽度（动画中的 ActualWidth 是中间值，不能存）
            double w = !double.IsNaN(SidebarPanel.Width) && SidebarPanel.Width >= 150
                ? SidebarPanel.Width
                : SidebarPanel.ActualWidth;

            if (w >= 150 && w <= 560) _store.SidebarWidth = Math.Round(w);

            SidebarColumn.MinWidth = 0;
            SidebarColumn.MaxWidth = 560;
            // 先钉住当前宽度，再切 Auto —— 否则切过去的瞬间按内容重新量一次，看起来就是"跳一下"
            SidebarPanel.Width = SidebarPanel.ActualWidth;
            SidebarColumn.Width = GridLength.Auto;     // 宽度交给面板自己，面板 Width 才能补间

            // 补间：面板宽度收到 0；动画期间栅格化缓存（否则每帧重排几百行会卡），收完再藏
            _sidebarAnimating = true;
            Services.Animation.PanelTween.PinContent(SidebarPanel, SidebarPanel.ActualWidth);
            Services.Animation.PanelTween.AnimateElementWidth(SidebarPanel, 0, Motion.Slow, () =>
            {
                _sidebarAnimating = false;
                Services.Animation.PanelTween.UnpinContent(SidebarPanel);

                if (!_sidebarCollapsed)
                {
                    return;                         // 动画期间又被展开了，别藏
                }

                SidebarPanel.Visibility = Visibility.Collapsed;
                SidebarColumn.Width = new GridLength(0);       // 交还列：收起后列宽就是 0
            });

            if (SidebarSplitter is not null) SidebarSplitter.Visibility = Visibility.Collapsed;

            if (SidebarToggleBtn is not null)
            {
                SidebarToggleBtn.Content = "\uE76C";          // ›
                SidebarToggleBtn.ToolTip = "展开左栏（Ctrl+B）";
            }
        }
        else
        {
// 下限 244：再窄四个页签（目录/群组/UCS/收藏）会被挤掉，行名也会被截断
            if (_store.SidebarWidth < 244) _store.SidebarWidth = 244;
            double w = Math.Clamp(_store.SidebarWidth, 244, 560);
            SidebarColumn.MinWidth = 0;
            SidebarColumn.MaxWidth = 560;
            SidebarColumn.Width = GridLength.Auto;

            SidebarPanel.Visibility = Visibility.Visible;
            _sidebarAnimating = true;
            Services.Animation.PanelTween.PinContent(SidebarPanel, w);
            Services.Animation.PanelTween.AnimateElementWidth(SidebarPanel, w, Motion.Slow, () =>
            {
                _sidebarAnimating = false;
                Services.Animation.PanelTween.UnpinContent(SidebarPanel);

                // 交还宽度控制权：面板取消固定宽，列改回像素宽 —— 之后拖分隔条才是原生行为
                SidebarPanel.Width = double.NaN;
                SidebarColumn.Width = new GridLength(w);
                SidebarColumn.MinWidth = 244;
            });

            if (SidebarSplitter is not null) SidebarSplitter.Visibility = Visibility.Visible;

            if (SidebarToggleBtn is not null)
            {
                SidebarToggleBtn.Content = "\uE700";          // ☰
                SidebarToggleBtn.ToolTip = "收起左栏（Ctrl+B）";
            }
        }

        if (save)
        {
            _store.SidebarCollapsed = collapsed;
            _store.Save();
        }
    }

    /// <summary>Alt+← / Alt+→（Alt 按下时方向键走 SystemKey）。返回 true 表示已处理。</summary>
    private bool HandleNavKeys(KeyEventArgs e)
    {
        if ((Keyboard.Modifiers & ModifierKeys.Alt) == 0) return false;

        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key == Key.Left) { NavBack(); e.Handled = true; return true; }
        if (key == Key.Right) { NavForward(); e.Handled = true; return true; }
        return false;
    }
}
