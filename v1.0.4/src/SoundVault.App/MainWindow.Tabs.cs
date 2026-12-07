using System;
using System.IO;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using SoundVault.App.Models;
using SoundVault.App.Services;

namespace SoundVault.App;

/// <summary>
/// v1.0.4：中间顶部的浏览器式页签。
///
/// 规则（owner 定）：
/// - 默认一个页签；点 ＋ 或右键「在新标签页打开」才多开；
/// - 关掉最后一个 → 自动留一个空「目录」页签，窗口不关；
/// - 最多 20 个；
/// - 重启后恢复全部页签和当前页签；
/// - 每个页签记住：视图地址、搜索词、排序，以及**本次运行内**的滚动位置和选中项。
/// </summary>
public partial class MainWindow
{
    private const int MaxTabs = 20;

    private readonly List<ViewTab> _tabs = new();
    private readonly ObservableCollection<TabRow> _tabRows = new();
    private int _activeTab = -1;

    /// <summary>搜索框被清空后，下一次输入应当**开新页签**（v1.0.4）。</summary>
    private bool _searchPendingNewTab;

    /// <summary>页签的滚动/选中现场（只在这次运行内有效，不写盘）。</summary>
    private readonly Dictionary<string, (double Offset, List<string> Selected)> _tabMemory = new();

    /// <summary>页签列表绑定的行（标题 + 是否选中）。</summary>
    public sealed class TabRow : INotifyPropertyChanged
    {
        private string _title = "";
        private bool _isActive;

        public string Id { get; init; } = "";

        public string Title
        {
            get => _title;
            set { _title = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Title))); }
        }

        public bool IsActive
        {
            get => _isActive;
            set { _isActive = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsActive))); }
        }

        public event PropertyChangedEventHandler? PropertyChanged;
    }

    // ── 初始化 / 持久化 ────────────────────────────────────────
    private void InitTabs()
    {
        _tabs.Clear();
        _tabMemory.Clear();

        foreach (var t in _store.Tabs.Take(MaxTabs))
            _tabs.Add(t.Clone());

        if (_tabs.Count == 0)
        {
            _tabs.Add(new ViewTab { Title = "全部音效", Kind = "all" });
        }

        _activeTab = Math.Clamp(_store.ActiveTab, 0, _tabs.Count - 1);
        TabStrip.ItemsSource = _tabRows;
        RefreshTabRows();
        ApplyTab(_tabs[_activeTab], remember: false);
    }

    /// <summary>把当前视图写进正在使用的那个页签（切走 / 关闭 / 退出前都调一次）。</summary>
    private void CaptureActiveTab()
    {
        if (_activeTab < 0 || _activeTab >= _tabs.Count) return;

        var t = _tabs[_activeTab];
        t.Kind = _viewKind switch
        {
            ViewKind.All => "all",
            ViewKind.Recent => "recent",
            ViewKind.Favorites => "favorites",
            ViewKind.Tags or ViewKind.TagDetail => "tags",
            ViewKind.Collection => "collection",
            ViewKind.Folder => "folder",
            ViewKind.Similar => "similar",
            _ => "library"
        };

        t.LibRoot = _viewLibRoot == "*" ? "" : _viewLibRoot;
        t.FolderPath = _currentFolder?.Path ?? "";

        // 文件夹视图若是"全局作用域"打开的（_viewLibRoot="*"），按路径反推库根，
        // 否则恢复时 ShowLibrary("") 失败会直接掉到"全部音效"
        if (t.Kind == "folder" && t.LibRoot.Length == 0 && t.FolderPath.Length > 0)
            t.LibRoot = LibraryRootOfPath(t.FolderPath);

        if (t.Kind == "similar")
        {
            t.SimilarTo = _similarAnchor;
            t.SimilarPaths = string.Join("|", _similarOrder.Take(300));
        }
        t.CollectionId = _currentCollection?.Id ?? "";
        // 搜索页签的关键词是"冻结"的：不跟着搜索框的临时输入走，只有创建页签时才写
        if (_searchMode && t.Kind != "search") t.Kind = "search";
        if (t.Kind != "search") t.Query = "";
        t.SortMode = (int)_sortMode;
        t.SortDesc = _sortDesc;

        // 标题：搜索页签**绝不**在这里改（否则会被"搜索"这个视图标题覆盖掉）
        if (t.Kind != "search" && !string.IsNullOrWhiteSpace(ContentTitle?.Text))
            t.Title = ContentTitle.Text.Trim();

        // 本次运行内的现场
        double off = AssetScrollViewer?.VerticalOffset ?? 0;
        var sel = _selected.Select(a => a.FilePath).ToList();
        _tabMemory[t.Id] = (off, sel);
    }

    /// <summary>把当前视图标题同步到活动页签（侧栏切 群组/UCS/收藏 时用，避免页签标题停在旧库名）。</summary>
    private void SyncActiveTabTitle()
    {
        if (_activeTab < 0 || _activeTab >= _tabs.Count || _activeTab >= _tabRows.Count) return;

        var title = (ContentTitle?.Text ?? "").Trim();
        if (title.Length == 0) return;

        _tabs[_activeTab].Title = title;

        if (_tabRows[_activeTab].Title != title) _tabRows[_activeTab].Title = title;
    }
    private void SaveTabs()
    {
        _store.Tabs = _tabs.Select(t => t.Clone()).ToList();
        _store.ActiveTab = _activeTab;
        _store.Save();
    }

    private void RefreshTabRows()
    {
        _tabRows.Clear();
        for (int i = 0; i < _tabs.Count; i++)
        {
            _tabRows.Add(new TabRow
            {
                Id = _tabs[i].Id,
                Title = string.IsNullOrWhiteSpace(_tabs[i].Title) ? "目录" : _tabs[i].Title,
                IsActive = i == _activeTab
            });
        }

        // 布局跑完再量当前页签的位置，给底线的"断口"定位
        Dispatcher.BeginInvoke(new Action(UpdateContentTabLine), DispatcherPriority.Loaded);
    }

    // ── 切换 / 新建 / 关闭 ────────────────────────────────────
    private void Tab_Click(object sender, RoutedEventArgs e)
    {
        // 点哪个页签，键盘焦点就落在它身上 —— 焦点环（照抄 Btn.Base 的 ring）靠这个亮
        (sender as UIElement)?.Focus();

        if ((sender as FrameworkElement)?.DataContext is not TabRow row) return;
        int i = _tabs.FindIndex(t => t.Id == row.Id);
        if (i < 0) return;

        if (i == _activeTab)
        {
            e.Handled = true;
            return;
        }

        e.Handled = true;
        CaptureActiveTab();
        _searchPendingNewTab = false;      // 换页签时取消"下一个词开新页签"的待办
        _activeTab = i;
        ApplyTab(_tabs[i]);

        // 只更新既有行的选中标记，**不要重建** _tabRows：
        // 一重建，刚点的那个 Button 就被销毁，键盘焦点随之丢失，焦点环立刻消失（只在按住时出现）。
        for (int k = 0; k < _tabRows.Count && k < _tabs.Count; k++)
            _tabRows[k].IsActive = k == _activeTab;

        SaveTabs();

        // 兜底：把焦点重新落到当前页签的按钮上
        Dispatcher.BeginInvoke(new Action(() =>
        {
            var hit = _tabRows.Count > _activeTab ? _tabRows[_activeTab] : null;
            if (hit is null || TabStrip is null) return;

            foreach (var b in FindVisualChildren<Button>(TabStrip))
            {
                if (ReferenceEquals(b.DataContext, hit)) { b.Focus(); break; }
            }
        }), System.Windows.Threading.DispatcherPriority.Background);
    }

    /// <summary>在可视树里找某一类元素（页签条按 DataContext 定位按钮用）。</summary>
    private static System.Collections.Generic.IEnumerable<T> FindVisualChildren<T>(DependencyObject? root)
        where T : DependencyObject
    {
        if (root is null) yield break;

        int n = System.Windows.Media.VisualTreeHelper.GetChildrenCount(root);

        for (int i = 0; i < n; i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(root, i);

            if (child is T hit) yield return hit;

            foreach (var deep in FindVisualChildren<T>(child)) yield return deep;
        }
    }

    private void TabClose_Click(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if ((sender as FrameworkElement)?.DataContext is not TabRow row) return;
        CloseTab(_tabs.FindIndex(t => t.Id == row.Id));
    }

    private void CloseTab(int index)
    {
        if (index < 0 || index >= _tabs.Count) return;

        var closing = _tabs[index];
        _tabMemory.Remove(closing.Id);
        _tabs.RemoveAt(index);

        if (_tabs.Count == 0)
        {
            // 最后一个：留一个「全部音效」页签，窗口不关（v1.0.4.3：不再默认落第一个库）
            _tabs.Add(new ViewTab { Title = "全部音效", Kind = "all" });
            _activeTab = 0;
            ApplyTab(_tabs[0], remember: false);
        }
        else
        {
            if (_activeTab > index) _activeTab--;
            else if (_activeTab == index) _activeTab = Math.Clamp(index, 0, _tabs.Count - 1);

            ApplyTab(_tabs[_activeTab], remember: false);
        }

        RefreshTabRows();
        SaveTabs();
    }

    private void TabNew_Click(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        // v1.0.4.3：新建页签默认「全部音效」（不是落到第一个库）
        OpenViewInNewTab(new ViewTab { Title = "全部音效", Kind = "all" });
    }

    /// <summary>按给定地址开一个新页签并切过去（超过上限就复用最后一个）。</summary>
    /// <summary>按文件夹路径反推它属于哪个库（取最长前缀匹配）。</summary>
    private string LibraryRootOfPath(string folderPath)
    {
        if (string.IsNullOrEmpty(folderPath)) return "";

        string best = "";

        foreach (var root in _libs.Keys)
        {
            if (root.Length == 0) continue;
            if (!folderPath.StartsWith(root, StringComparison.OrdinalIgnoreCase)) continue;
            if (root.Length > best.Length) best = root;
        }

        return best;
    }

    private void OpenViewInNewTab(ViewTab state)
    {
        CaptureActiveTab();

        if (_tabs.Count >= MaxTabs)
        {
            _activeTab = _tabs.Count - 1;
            _tabs[_activeTab] = state.Clone();
        }
        else
        {
            _tabs.Add(state.Clone());
        // 诊断（SV_TABS_LOG=1）：页签数量/标题
        if (Environment.GetEnvironmentVariable("SV_TABS_LOG") == "1")
            Services.Log.Info("页签追踪", "新增后 数=" + _tabs.Count + " 标题=" + string.Join(" / ", _tabs.Select(x => x.Title)));
            _activeTab = _tabs.Count - 1;
        }

        ApplyTab(_tabs[_activeTab], remember: false);
        RefreshTabRows();
        SaveTabs();
    }

    /// <summary>右键文件夹 → 在新标签页打开。</summary>
    private void OpenFolderInNewTab(FolderItem folder)
    {
        OpenViewInNewTab(new ViewTab
        {
            Title = folder.Name,
            Kind = "folder",
            FolderPath = folder.Path,
            LibRoot = LibraryOf(folder)?.RootPath ?? ""
        });
    }

    // ── 应用一个页签的地址 ───────────────────────────────────
    private void ApplyTab(ViewTab t, bool remember = true)
    {
        if (t is null) return;

        _searchPendingNewTab = false;

        // **强制重载**：切页签就是"按地址重新加载一次"。
        // 少了这一步会踩 BeginView 的去重：相似页签不写 _viewSig，于是从相似切回同一个库/文件夹时，
        // BeginView 认为"已经在显示它"直接返回 false → 界面停在相似内容上（owner 报的那个 bug）。
        InvalidateViewSig();

        // 不是搜索页签 → 先把搜索状态清干净，免得切过来又被填上上一次的关键词
        if (t.Kind != "search")
        {
            _searchMode = false;
            if (SearchBox is not null && SearchBox.Text.Length > 0)
            {
                _suppressSearch = true;
                try { SearchBox.Text = ""; }
                finally { _suppressSearch = false; }
            }
        }

        try
        {
            switch (t.Kind)
            {
                case "all": LoadAllView(); break;
                case "recent": LoadRecentView(); break;
                case "played": LoadPlayedView(); break;
                case "favorites": LoadFavoritesView(); break;
                case "tags": LoadTagsView(); break;
                case "ucs":
                    {
                        var q = t.Query ?? "";
                        int bar = q.IndexOf('|');
                        string cat = bar < 0 ? q : q[..bar];
                        string? sub = bar < 0 ? null : q[(bar + 1)..];
                        LoadUcsView(cat, sub);
                        BuildUcsTree();
                        break;
                    }
                case "collection":
                    if (FindCollection(t.CollectionId) is { } col) LoadCollectionView(col);
                    else LoadAllView();
                    break;

                case "similar":
                    LoadSimilarView(t.SimilarTo,
                        (t.SimilarPaths ?? "").Split('|', StringSplitOptions.RemoveEmptyEntries).ToList(),
                        string.IsNullOrWhiteSpace(t.Title) ? "相似音效" : t.Title);
                    break;

                case "search":
                    // 搜索页签：把关键词填回搜索框（抑制一次 TextChanged），再切到搜索视图
                    _searchMode = true;
                    if (SearchBox is not null)
                    {
                        _suppressSearch = true;
                        try { SearchBox.Text = t.Query; }
                        finally { _suppressSearch = false; }
                    }
                    LoadSearchView();
                    if (SaveSearchPill is not null) SaveSearchPill.Visibility = Visibility.Visible;
                    break;

                case "folder":
                    {
                        bool trace = Environment.GetEnvironmentVariable("SV_TABS_LOG") == "1";
                        bool done = false;

                        if (trace)
                            Services.Log.Info("页签追踪",
                                $"恢复文件夹 kind={t.Kind} lib={t.LibRoot} path={t.FolderPath} 存在={Directory.Exists(t.FolderPath)}");

                        // ① 路径优先：只要磁盘上还在，就按路径逐层下钻（不依赖左栏树是否展开过）
                        if (!string.IsNullOrEmpty(t.FolderPath) && Directory.Exists(t.FolderPath))
                        {
                            try { done = SwitchToPath(t.FolderPath); }
                            catch (Exception ex) { Services.Log.Warn("页签追踪", "按路径下钻失败", ex); }
                        }

                        // ② 退一步用树节点
                        if (!done && TryFindFolder(t.FolderPath) is { } found)
                        {
                            try { OpenFolder(found); done = true; }
                            catch (Exception ex) { Services.Log.Warn("页签追踪", "按节点打开失败", ex); }
                        }

                        // ③ 再退一步：只回到库根
                        if (!done && !string.IsNullOrEmpty(t.LibRoot)) { ShowLibrary(t.LibRoot); done = true; }
                        if (!done) LoadAllView();

                        if (trace)
                            Services.Log.Info("页签追踪", $"恢复文件夹结果 done={done} 现在 kind={_viewKind} 标题={ContentTitle?.Text}");

                        break;
                    }

                default:
                    if (!string.IsNullOrEmpty(t.LibRoot)) ShowLibrary(t.LibRoot);
                    else LoadAllView();
                    break;
            }

            // 自检：说好要显示文件夹，结果不是文件夹 → 说明恢复失败，别让界面停在旧视图上
            if (t.Kind == "folder" && _viewKind != ViewKind.Folder)
            {
                Services.Log.Warn("页签追踪", $"文件夹页签没恢复成功（现在 kind={_viewKind} path={t.FolderPath}），退回全部音效");
                LoadAllView();
            }

            // 排序
            if (t.SortMode is >= 0 and <= 3)
            {
                _sortMode = t.SortMode;
                _sortDesc = t.SortDesc;
                UpdateSortLabel();
                ApplyFilter();
            }

            // 搜索词（在已经切到的视图里筛）
            if (!string.IsNullOrWhiteSpace(t.Query) && SearchBox is not null)
            {
                SearchBox.Text = t.Query;
                ApplyFilter();
            }

            if (!remember) return;

            // 本次运行内的现场：滚动位置 + 选中项
            if (_tabMemory.TryGetValue(t.Id, out var mem))
            {
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    try
                    {
                        AssetScrollViewer?.ScrollToVerticalOffset(mem.Offset);
                        if (mem.Selected.Count > 0)
                        {
                            var hit = _all.Where(a => mem.Selected.Contains(a.FilePath, StringComparer.OrdinalIgnoreCase)).ToList();
                            if (hit.Count > 0)
                            {
                                _navSuppress = true;
                                try
                                {
                                    _selection.SelectOnly(hit[0]);
                                    foreach (var extra in hit.Skip(1)) _selection.Add(extra);
                                    ApplySelection();
                                }
                                finally { _navSuppress = false; }
                            }
                        }
                    }
                    catch { }
                }), DispatcherPriority.Background);
            }
        }
        catch (Exception ex)
        {
            CrashLog("切换页签失败：" + ex);
            ShowToast("这个页签打不开了，已回到全部音效");
            LoadAllView();
        }
    }

    /// <summary>视图换了之后，把页签标题同步成当前视图的名字（像浏览器标签页那样）。</summary>
    private void SyncActiveTabFromView()
    {
        try
        {
            if (_activeTab < 0 || _activeTab >= _tabs.Count || _activeTab >= _tabRows.Count) return;

            // v1.0.4：标题和地址必须同时写，否则会出现"标题是 A、内容是 B"（导入库时最明显）
            var snap = SnapshotView();

            _tabs[_activeTab].Kind = snap.Kind;
            _tabs[_activeTab].LibRoot = snap.LibRoot;
            _tabs[_activeTab].FolderPath = snap.FolderPath;
            _tabs[_activeTab].CollectionId = snap.CollectionId;
            _tabs[_activeTab].Query = snap.Query;
            _tabs[_activeTab].Title = snap.Title;

            if (!string.IsNullOrWhiteSpace(snap.Title) && _tabRows[_activeTab].Title != snap.Title)
                _tabRows[_activeTab].Title = snap.Title;
        }
        catch { }
    }

    // ── 搜索框：回车立刻搜、Esc 清空、输入法状态别卡住 ─────────────
    private void SearchBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            _imeComposing = false;          // 中文输入法选完字后这个标志会一直挂着，这里顺手复位
            RunSearchNow();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            _imeComposing = false;
            ClearSearch();
            e.Handled = true;
        }
    }

    private void SearchBox_PreviewKeyUp(object sender, KeyEventArgs e)
    {
        // 非组字按键就说明组字已经结束，别让 _imeComposing 一直为真（那会导致后面输入全被吞）
        if (e.Key != Key.ImeProcessed) _imeComposing = false;
    }

    /// <summary>
    /// v1.0.4：搜索单独占一个页签（对齐需求原文「先搜魔法出现一个顶部小标，再搜别的再出一个」）。
    /// 原页签保持不动，不会像以前那样被改名。
    /// </summary>
    private void OpenSearchTab(string query)
    {
        var q = (query ?? "").Trim();
        if (q.Length == 0) return;

        string title = q.Length > 24 ? q[..24] + "…" : q;
        OpenViewInNewTab(new ViewTab { Title = title, Kind = "search", Query = q });
    }

    /// <summary>立刻按当前搜索框内容搜一次（不等防抖）。</summary>
    private void RunSearchNow()
    {
        var q = SearchBox?.Text?.Trim() ?? "";

        if (q.Length == 0)
        {
            // 空框按回车：什么都不做（不动页签、不动结果）
            return;
        }

        // v1.0.4.5：`~` 开头 = 语义文字搜（"~玻璃碎"），不是普通关键词搜
        if (q.StartsWith("~", StringComparison.Ordinal) && q.Length > 1)
        {
            _ = RunSemanticTextSearchAsync(q[1..].Trim());
            return;
        }

        // 回车 = 一次"搜索提交"：关键词和当前搜索页签不同 → 开新页签（不会把「打斗」改成「战斗」）；
        // 一样 → 就地刷新
        bool sameQuery = _searchMode
                         && _activeTab >= 0 && _activeTab < _tabs.Count
                         && string.Equals(_tabs[_activeTab].Query, q, StringComparison.OrdinalIgnoreCase);

        if (!sameQuery)
        {
            OpenSearchTab(q);
            return;
        }

        ApplyFilter();
        SyncActiveTabFromView();
        CaptureActiveTab();
        SaveTabs();
    }

    /// <summary>页签太多时用滚轮横向滚。</summary>
    private void TabStrip_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (sender is not ScrollViewer sv) return;
        sv.ScrollToHorizontalOffset(sv.HorizontalOffset - e.Delta);
        e.Handled = true;
    }

    private void TabScroll_ScrollChanged(object sender, ScrollChangedEventArgs e) => UpdateContentTabLine();

    private void ContentTabStrip_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateContentTabLine();

    /// <summary>
    /// 量**标签本体**（不是列表项容器，容器含 4px 右边距，会让断口比标签宽、看起来线没接上），
    /// 把它的横向范围喂给底线控件：底线在 [left, left+width] 断开，正好顶住标签的左右边框。
    /// </summary>
    private void UpdateContentTabLine()
    {
        if (ContentTabLine is null || TabStrip is null || TabScroll is null) return;

        try
        {
            if (_activeTab < 0 || _activeTab >= TabStrip.Items.Count)
            {
                ContentTabLine.GapOnly = false;
                ContentTabLine.InvalidateVisual();
                return;
            }

            if (TabStrip.ItemContainerGenerator.ContainerFromIndex(_activeTab) is not DependencyObject container)
            {
                ContentTabLine.GapOnly = false;
                ContentTabLine.InvalidateVisual();
                return;
            }

            // 容器里第一个可视子元素 = 标签那个 Border（容器本身带 Margin，不能用它）
            FrameworkElement? tab = null;
            int n = System.Windows.Media.VisualTreeHelper.GetChildrenCount(container);
            for (int i = 0; i < n; i++)
            {
                if (System.Windows.Media.VisualTreeHelper.GetChild(container, i) is FrameworkElement fe)
                {
                    tab = fe;
                    break;
                }
            }
            if (tab is null) { ContentTabLine.GapOnly = false; ContentTabLine.InvalidateVisual(); return; }

            var p = tab.TransformToAncestor(TabScroll).Transform(new Point(0, 0));
            ContentTabLine.ActiveLeft = Math.Round(p.X);
            ContentTabLine.ActiveWidth = Math.Round(tab.ActualWidth);   // ActualWidth 不含 Margin
            ContentTabLine.ShowActiveBox = false;
            ContentTabLine.GapOnly = true;
            ContentTabLine.InvalidateVisual();
        }
        catch
        {
            ContentTabLine.GapOnly = false;
        }
    }

    /// <summary>按路径在已加载的库树里找文件夹节点（懒加载到的层级才算）。</summary>
    private FolderItem? TryFindFolder(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;

        // 统一去掉尾部斜杠再比（库根、文件夹路径都可能带/不带）
        string norm = path.TrimEnd('\\', '/');

        foreach (var lib in _libs.Values)
        {
            if (lib.Root is null || string.IsNullOrEmpty(lib.RootPath)) continue;

            string rootNorm = lib.RootPath.TrimEnd('\\', '/');
            if (!norm.StartsWith(rootNorm, StringComparison.OrdinalIgnoreCase)) continue;
            if (string.Equals(norm, rootNorm, StringComparison.OrdinalIgnoreCase)) return lib.Root;

            var node = lib.Root;
            while (node is not null)
            {
                if (string.Equals(node.Path.TrimEnd('\\', '/'), norm, StringComparison.OrdinalIgnoreCase)) return node;

                EnsureChildren(node);
                var next = node.Children.FirstOrDefault(c =>
                    norm.StartsWith(c.Path.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase));
                if (next is null) break;
                node = next;
            }
        }

        return null;
    }
}





