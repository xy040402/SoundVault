using System.Collections.ObjectModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using SoundVault.App.Audio;
using SoundVault.App.Controls;
using SoundVault.App.Dialogs;
using SoundVault.App.Models;
using SoundVault.App.Services;

namespace SoundVault.App;

/// <summary>视图与列表装配（拆分出来的，逻辑未改）</summary>
public partial class MainWindow
{
    private List<(string Label, FolderItem? Target, Action? Act)> TrailFor(FolderItem? node)
    {
        var trail = new List<(string, FolderItem?, Action?)>();
        var root = _lib?.Root;
        if (root is null) return trail;

        trail.Add((ShortLabel(root.Name, 20), root, null));

        if (node is null) return trail;      // 库根：就一段，且不可点

        var chain = new List<FolderItem>();
        for (var n = node; n is not null && !n.IsLibrary; n = n.Parent) chain.Insert(0, n);

        for (int i = 0; i < chain.Count; i++)
        {
            bool last = i == chain.Count - 1;
            trail.Add((chain[i].Name, last ? null : chain[i], null));
        }

        trail[0] = (ShortLabel(root.Name, 20), root, null);
        return trail;
    }
    private void ShowCrumbs(List<(string Label, FolderItem? Target, Action? Act)> parts)
    {
        CrumbBar.Children.Clear();

        for (int i = 0; i < parts.Count; i++)
        {
            if (i > 0)
            {
                var sep = new TextBlock
                {
                    Text = "›",
                    Margin = new Thickness(1, 0, 1, 0),
                    Opacity = 0.55,
                    FontSize = Typo.Card,
                    VerticalAlignment = VerticalAlignment.Center
                };
                sep.SetResourceReference(TextBlock.ForegroundProperty, "TextTertiary");
                CrumbBar.Children.Add(sep);
            }

            bool last = i == parts.Count - 1;
            var (label, target, act) = parts[i];

            var text = new TextBlock
            {
                Text = label,
                FontSize = Typo.Side,
                FontWeight = last ? FontWeights.SemiBold : FontWeights.Normal,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = 240
            };

            // 用 SetResourceReference 而不是 FindResource：这样换主题时会自动跟着变，
            // 不会留下一块"白字写在白底上"的残影（v0.18.1 修）
            text.SetResourceReference(TextBlock.ForegroundProperty, last ? "TextPrimary" : "TextSecondary");

            if (last || (target is null && act is null))
            {
                text.Margin = new Thickness(5, 2, 5, 2);
                CrumbBar.Children.Add(text);
                continue;
            }

            var box = new Border
            {
                Style = (Style)FindResource("CrumbBtn"),
                Child = text,
                ToolTip = target?.Path ?? label
            };
            var nav = target;
            var run = act;
            box.MouseLeftButtonDown += (_, e) =>
            {
                e.Handled = true;
                if (Environment.GetEnvironmentVariable("SV_CRUMB_LOG") == "1")
                {
                    try { File.AppendAllText(Path.Combine(Path.GetTempPath(), "sv-crumb.txt"), "click: " + label + Environment.NewLine); }
                    catch { }
                }
                if (run is not null) run();
                else if (nav is not null) NavigateTo(nav);
            };
            CrumbBar.Children.Add(box);
        }

        // 面包屑画完就同步页签标题 —— 但必须延后一拍：
        // 有的视图（ShowUcsLanding）是先 ShowCrumbs 再写 ContentTitle，同步早了会抄到上一个视图的标题。
        Dispatcher.BeginInvoke(new Action(SyncActiveTabTitle), System.Windows.Threading.DispatcherPriority.Background);
    }
    private void NavigateTo(FolderItem? node)
    {
        if (node is null) return;

        if (node.IsLibrary) { ShowLibrary(node.Path); return; }
        OpenFolder(node);
    }
    private void ShowLibrary(string root)
    {
        if (!BeginView("lib|" + root)) return;
        if (!_libs.TryGetValue(root, out var lib) || lib.Root is null) return;

        ClearSearch();
        _lib = lib;
        _viewLibRoot = root;
        _globalScope = false;
        _currentFolder = null;
        _viewKind = ViewKind.Library;
        ClearQuickSelection();          // 树里的"根"亮着，快捷入口就不该亮

        var children = lib.Root.Children;
        _subFolders.Clear();
        foreach (var f in children) _subFolders.Add(f);

        _all.Clear();
        _view.ResetWith(Array.Empty<AssetItem>());
        _selection.Clear();   // #51：模型也清，否则下次 Ctrl 点会带上旧视图的项
        _selected.Clear();
        _anchor = null;

        // 库根本身直放的音频（P2 之后库根和子文件夹可以同时有内容）
        List<FileRow> rootRows;
        try { rootRows = _db?.FilesInDir(root) ?? new List<FileRow>(); }
        catch (Exception ex) { CrashLog("读取库根目录文件失败：" + ex); rootRows = new List<FileRow>(); }

        // 两段都显示：上面文件夹卡片，下面根目录音频卡片
        SetAssets(rootRows);
        ApplyContentLayout(showFolders: children.Count > 0, showAssets: rootRows.Count > 0);

        ContentTitle.Text = lib.Name;
        ContentStat.Text = children.Count > 0
            ? (rootRows.Count > 0
                ? $"{children.Count} 个文件夹 · {rootRows.Count} 个音效（根目录）"
                : $"{children.Count} 个文件夹 · {lib.TotalFiles} 个音效")
            : (rootRows.Count > 0 ? $"{rootRows.Count} 个音效（根目录）" : "0 个音效");

        if (children.Count == 0 && rootRows.Count == 0) ShowFirstRunEmpty();
        else HideEmptyViews();

        ShowCrumbs(TrailFor(null));
        SyncSidebarSelection(lib.Root);
    }
    private void ApplyContentLayout(bool showFolders, bool showAssets, bool showTags = false)
    {
        // 诊断开关：SV_LAYOUT_TRACE=1 时每次切视图记一行布局数字（平时不写，免得刷日志）
        try
        {
            if (Environment.GetEnvironmentVariable("SV_LAYOUT_TRACE") == "1")
                Services.Log.Info("布局",
                    $"folders={showFolders} assets={showAssets} tags={showTags} " +
                    $"all={_all.Count} view={_view.Count} kind={_viewKind} " +
                    $"folderRow={FolderRowDef.Height} assetRow={AssetRowDef.Height} " +
                    $"list={AssetList.Visibility}/{AssetList.ActualWidth:0}x{AssetList.ActualHeight:0} " +
                    $"folderScroll={FolderScroll.Visibility} tagScroll={TagPageScroll.Visibility} " +
                    $"win={ActualWidth:0}x{ActualHeight:0}");
        }
        catch { }

        // 标签页跨两行显示：两行高度必须有一行是 *，否则 RowSpan 的 ScrollViewer 高度是 0（v0.8 的坑）
        if (showTags)
        {
            FolderRowDef.Height = new GridLength(1, GridUnitType.Star);
            AssetRowDef.Height = new GridLength(0);
            FolderScroll.Visibility = Visibility.Collapsed;
            AssetList.Visibility = Visibility.Collapsed;
            TagPageScroll.Visibility = Visibility.Visible;
            return;
        }

        bool foldersFill = showFolders && !showAssets;

        FolderRowDef.Height = !showFolders ? new GridLength(0)
                            : foldersFill ? new GridLength(1, GridUnitType.Star)
                            : GridLength.Auto;
        AssetRowDef.Height = showAssets ? new GridLength(1, GridUnitType.Star) : new GridLength(0);

        TagPageScroll.Visibility = Visibility.Collapsed;
        FolderScroll.Visibility = showFolders ? Visibility.Visible : Visibility.Collapsed;
        FolderScroll.MaxHeight = foldersFill ? double.PositiveInfinity : 182;   // ≈ 两行卡片
        AssetList.Visibility = showAssets ? Visibility.Visible : Visibility.Collapsed;
    }
    private void OpenFolder(FolderItem folder)
    {
        if (!BeginView("folder|" + folder.Path)) return;
        ClearSearch();
        _favoritesOnly = false;
        _currentFolder = folder;
        _viewKind = ViewKind.Folder;
        _globalScope = false;
        _viewLibRoot = LibraryOf(folder)?.RootPath ?? _lib?.RootPath ?? "";
        ClearQuickSelection();          // 进了文件夹，快捷入口的高亮要退掉

        EnsureChildren(folder);
        if (folder.HasChildren) folder.IsExpanded = true;   // 和资源管理器一样：进去就展开

        _subFolders.Clear();
        foreach (var c in folder.Children) _subFolders.Add(c);

        ContentTitle.Text = folder.Name;
        ShowCrumbs(TrailFor(folder));

        RebuildSidebarCore();       // 刚载入的子级 / 展开状态要反映到左栏
        SyncSidebarSelection(folder);

        List<FileRow> rows;
        try
        {
            rows = _db is null
                ? new List<FileRow>()
                : _deep ? _db.FilesUnderDir(folder.Path) : _db.FilesInDir(folder.Path);
        }
        catch (Exception ex)
        {
            CrashLog("从索引读文件夹失败：" + ex);
            rows = new List<FileRow>();
        }

        SetAssets(rows);

        bool hasFolders = folder.Children.Count > 0;
        ApplyContentLayout(hasFolders, _all.Count > 0);

        // 文件夹里"既有子文件夹又有音频"时，统计要说清楚是两段
        ContentStat.Text = hasFolders
            ? (_all.Count > 0 ? $"{folder.Children.Count} 个文件夹 · {_all.Count} 个音效" : $"{folder.Children.Count} 个文件夹")
            : $"{_all.Count} 个音效";
        if (!hasFolders && _all.Count == 0)
            ShowEmptyView("这个文件夹里没有音频", "把工具栏的「深度」打开，可以把子文件夹里的音效也列出来。");
        else HideEmptyViews();
    }
    private void LoadAllView()
    {
        if (!BeginView("all")) return;
        if (_libs.Count == 0)
        {
            // 空库也要把视图状态切过去，否则会留着上一个视图的标题/内容
            _viewKind = ViewKind.All;
            _favoritesOnly = false;
            _currentFolder = null;
            _currentCollection = null;
            ContentTitle.Text = "全部音效";
            ContentStat.Text = "0 个音效";
            CrumbBar.Children.Clear();
            ShowFirstRunEmpty();
            SyncActiveTabTitle();
            return;
        }

        ClearSearch();
        _viewKind = ViewKind.All;
        _favoritesOnly = false;
        _globalScope = true;                  // 快捷入口 = 全部库，不只当前这个
        _viewLibRoot = "*";
        _currentFolder = null;

        PrepareQuickView("全部音效");
        SetAssets(ReadAllRows());
        ContentStat.Text = $"{_all.Count} 个音效 · {_libs.Count} 个库";
    }
    /// <summary>v1.0.4.4：相似音效页签 —— 按给定顺序显示"听起来像"的素材。</summary>
    private void LoadSimilarView(string queryPath, List<string> ordered, string title)
    {
        ClearSearch();
        _viewKind = ViewKind.Similar;          // 别标成 All：否则切回页签会变成"全部音效"
        _favoritesOnly = false;
        _globalScope = true;
        _viewLibRoot = "*";
        _currentFolder = null;

        // 记住"以谁为基准 + 结果顺序"，页签切走再切回来要靠它重建
        _similarAnchor = queryPath;
        _similarOrder = ordered.ToList();

        PrepareQuickView(title);

        var order = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < ordered.Count; i++) order[ordered[i]] = i;

        List<FileRow> rows;
        try
        {
            rows = (_db?.FilesAll() ?? new List<FileRow>())
                .Where(f => order.ContainsKey(f.Path))
                .OrderBy(f => order[f.Path])
                .ToList();
        }
        catch (Exception ex) { CrashLog("读取相似列表失败：" + ex); rows = new List<FileRow>(); }

        SetAssets(rows);

        string qname = System.IO.Path.GetFileNameWithoutExtension(queryPath);
        ContentStat.Text = $"{_all.Count} 个 · 与「{qname}」听起来相近 · 按相似度排序";
    }
    private void LoadRecentView()
    {
        if (_libs.Count == 0)
        {
            // 空库也要把视图状态切过去，否则会留着上一个视图的标题/内容
            _viewKind = ViewKind.Recent;
            _favoritesOnly = false;
            _currentFolder = null;
            _currentCollection = null;
            ContentTitle.Text = "最近导入";
            ContentStat.Text = "0 个音效";
            CrumbBar.Children.Clear();
            ShowFirstRunEmpty();
            SyncActiveTabTitle();
            return;
        }

        ClearSearch();
        _viewKind = ViewKind.Recent;
        _favoritesOnly = false;
        _globalScope = true;
        _viewLibRoot = "*";
        _currentFolder = null;

        PrepareQuickView("最近导入");

        List<FileRow> rows;
        try { rows = _db?.FilesRecentAll(300) ?? new List<FileRow>(); }
        catch (Exception ex) { CrashLog("读取最近导入失败：" + ex); rows = new List<FileRow>(); }

        SetAssets(rows);
        ContentStat.Text = $"{_all.Count} 个音效 · 按导入时间倒序 · {_libs.Count} 个库";
    }
    private void LoadPlayedView()
    {
        if (_libs.Count == 0)
        {
            // 空库也要把视图状态切过去，否则会留着上一个视图的标题/内容
            _viewKind = ViewKind.Recent;
            _favoritesOnly = false;
            _currentFolder = null;
            _currentCollection = null;
            ContentTitle.Text = "最近播放";
            ContentStat.Text = "0 个音效";
            CrumbBar.Children.Clear();
            ShowFirstRunEmpty();
            SyncActiveTabTitle();
            return;
        }

        ClearSearch();
        _viewKind = ViewKind.Recent;
        _favoritesOnly = false;
        _globalScope = true;
        _viewLibRoot = "*";
        _currentFolder = null;

        PrepareQuickView("最近播放");

        List<FileRow> rows;
        try { rows = _db?.FilesAll() ?? new List<FileRow>(); }
        catch (Exception ex) { CrashLog("读取最近播放失败：" + ex); rows = new List<FileRow>(); }

        var ordered = rows
            .Where(r => _store.PlayedAt.ContainsKey(r.Path))
            .OrderByDescending(r => _store.PlayedAt[r.Path])
            .Take(200)
            .ToList();

        SetAssets(ordered);
        ContentStat.Text = _all.Count == 0
            ? "还没有播放记录，悬停卡片试听一个就会记下"
            : $"{_all.Count} 个音效 · 按最近播放排序";
    }
    private void LoadFavoritesView(IEnumerable<string>? onlyPaths = null, string? titleOverride = null)
    {
        if (onlyPaths is null && titleOverride is null && !BeginView("fav")) return;
        if (_libs.Count == 0)
        {
            // 空库也要把视图状态切过去，否则会留着上一个视图的标题/内容
            _viewKind = ViewKind.Favorites;
            _favoritesOnly = true;
            _currentFolder = null;
            _currentCollection = null;
            ContentTitle.Text = "收藏";
            ContentStat.Text = "0 个收藏";
            CrumbBar.Children.Clear();
            ShowFirstRunEmpty();
            SyncActiveTabTitle();
            return;
        }

        ClearSearch();
        _viewKind = ViewKind.Favorites;
        _globalScope = true;
        _viewLibRoot = "*";
        _currentFolder = null;

        PrepareQuickView(string.IsNullOrWhiteSpace(titleOverride) ? "收藏" : titleOverride);

        _favoritesOnly = true;                 // ApplyFilter 里按收藏过滤

        // 只把"确实收藏过"的行铺成卡片：收藏页不该把全库 6650 条都过一遍（也不会再显示"6650 个音效"）
        var favPaths = new HashSet<string>(
            _store.Assets.Where(kv => kv.Value.Favorite).Select(kv => kv.Key),
            StringComparer.OrdinalIgnoreCase);

        if (onlyPaths is not null) favPaths.IntersectWith(onlyPaths);

        var favRows = ReadAllRows().Where(r => favPaths.Contains(r.Path)).ToList();

        SetAssets(favRows,
            onlyPaths is not null
                ? (favRows.Count == 0 ? "这个收藏夹还是空的 · 右键音效 →「收藏到」" : $"{favRows.Count} 个收藏")
                : (favRows.Count == 0 ? $"0 个收藏 · {_libs.Count} 个库" : $"{favRows.Count} 个收藏 · {_libs.Count} 个库"),
            () =>
            {
                if (favRows.Count == 0)
                    ShowEmptyView("还没有收藏", "点卡片右上角的爱心即可收藏，收藏过的声音都会集中在这里。", "\uE734",
                             "去浏览全部音效", () => LoadAllView());
                else HideEmptyViews();
            });

        return;

        // v1.0.4：只看某个收藏夹里的这些路径
        if (onlyPaths is not null)
        {
            var set = new HashSet<string>(onlyPaths, StringComparer.OrdinalIgnoreCase);
            var keep = _all.Where(a => set.Contains(a.FilePath)).ToList();
            _all.Clear();
            foreach (var it in keep) _all.Add(it);
        var swPost = System.Diagnostics.Stopwatch.StartNew();
            ApplyFilter();
        }

        // v1.0.4：收藏夹视图只说"几条"，不提库数（以前照搬跨库收藏的统计，会出现"0 个收藏 · 1 个库"）
        if (onlyPaths is not null)
            ContentStat.Text = _view.Count == 0
                ? "这个收藏夹还是空的 · 右键音效 →「收藏到」"
                : $"{_view.Count} 个收藏";
        else
            ContentStat.Text = $"{_view.Count} 个收藏 · {_libs.Count} 个库";

        if (_view.Count == 0)
            ShowEmptyView("还没有收藏", "点卡片右上角的爱心即可收藏，收藏过的声音都会集中在这里。", "\uE734",
                             "去浏览全部音效", () => LoadAllView());
        else HideEmptyViews();
    }
    private void PrepareQuickView(string title)
    {
        ContentTitle.Text = title;
        ApplyContentLayout(false, true);

        // 跨库视图的路径里不该出现某一个库的名字
        var trail = _globalScope ? new List<(string Label, FolderItem? Target, Action? Act)>() : TrailFor(null);
        trail.Add((title, null, null));
        ShowCrumbs(trail);

        ClearSidebarSelection();               // 快捷入口自己亮就够了，树里不再选任何节点
    }
    // ── 视图指纹（性能）：同一份视图被重复载入时直接跳过 ────────
    // 背景：切左栏页签会恢复"上次的中间视图"，如果它正好是「全部音效」，
    // 就会把 6650 条重新铺一遍（≈600–980ms）。这里按"视图种类 + 目标"去重。
    private string _viewSig = "";

    /// <summary>数据变了（扫描/导入/删除）后必须清掉指纹，否则界面不刷新。</summary>
    private void InvalidateViewSig() => _viewSig = "";

    /// <summary>尝试进入某个视图；若当前已经是它，返回 false 表示不用重载。</summary>
    private bool BeginView(string sig)
    {
        if (string.Equals(_viewSig, sig, StringComparison.Ordinal)) return false;
        _viewSig = sig;
        return true;
    }

    /// <summary>
    /// 把一批索引行铺成卡片。
    /// B 批优化：**分批铺**（先出首屏，剩下的分片继续），大目录不再一次卡住 UI；
    /// 标签按片批量查，不逐张查。
    /// </summary>
    /// <summary>
    /// 把一批索引行铺成卡片。
    /// 实测（6650 条）：建对象 ~31ms、筛选排序 ~13ms、塞列表 ~4ms —— 一口气铺完就够快，
    /// 所以不再分片/不再显示"载入"进度；真正重的是索引库里的 UCS 计算，已经挪到扫描期。
    /// </summary>
    private void SetAssets(List<FileRow> rows, string? statOverride = null, Action? after = null)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();

        _all.Clear();
        _selection.Clear();   // #51：模型也清，否则下次 Ctrl 点会带上旧视图的项
        _selected.Clear();
        _anchor = null;

        Dictionary<string, List<string>> tags = new(StringComparer.OrdinalIgnoreCase);
        if (_db is not null)
        {
            try { tags = _db.TagsByPath(rows.Select(r => r.Path)); }
            catch (Exception ex) { CrashLog("读取标签失败：" + ex.Message); }
        }

        long tagsMs = sw.ElapsedMilliseconds;

        foreach (var r in rows)
        {
            var item = CreateAsset(r);
            if (tags.TryGetValue(r.Path, out var list)) item.SetTags(list);
            _all.Add(item);
        }

        long createMs = sw.ElapsedMilliseconds - tagsMs;

        ApplyFilter();
        RebuildItemIndex();       // path → 卡片索引，补波形时用它直接定位
        if (_selected.Count == 0) ShowDetail(null);   // 换视图后右栏不该留着旧内容
        int missing = _all.Count(x => x.IsMissing);
        ContentStat.Text = statOverride ?? (missing > 0 ? $"{_all.Count} 个音效 · {missing} 个丢失" : $"{_all.Count} 个音效");

        AssetScrollViewer?.ScrollToTop();

        Services.Log.Info("性能", $"set-assets 行数={rows.Count} 总 {sw.ElapsedMilliseconds} ms（标签 {tagsMs} / 建对象 {createMs}）");

        after?.Invoke();
    }
    private AssetItem CreateAsset(FileRow r)
    {
        _store.Assets.TryGetValue(r.Path, out var ua);

        string meta;
        if (!r.Ok) meta = "无法解析";
        else
        {
            string sr = r.SampleRate % 1000 == 0 ? $"{r.SampleRate / 1000}k" : $"{r.SampleRate / 1000.0:0.#}k";
            meta = $"{r.DurationMs / 1000.0:0.00}s · {sr} · {r.Bits}bit · {r.Channels}ch";
        }

        // B 批优化：UCS 只算一次（原来一行要调两次 ResolveUcs）
        var fileName = Path.GetFileName(r.Path);
        var ucs = ResolveUcs(r.Path, fileName);

        return new AssetItem
        {
            Index = ParseIndex(r.Path),
            DisplayName = ParseDisplayName(r.Path),
            FileName = fileName,
            FilePath = r.Path,
            DurationMs = r.DurationMs,
            SampleRate = r.SampleRate,
            Channels = r.Channels,
            Bits = r.Bits,
            Extension = Path.GetExtension(r.Path).ToLowerInvariant(),
            IsMissing = r.Missing,
            MetaBase = meta,
            Meta = meta,
            UcsBadgeText = UcsBadgeOf(r.Path, fileName),
            UcsCat = ucs.Cat,
            UcsSub = ucs.Sub,
            Rating = ua?.Rating ?? 0,
            IsFavorite = ua?.Favorite ?? false,
            PeaksBytes = r.Peaks
        };
    }
    private void ShowEmpty()
    {
        // 删库后必须把旧内容清干净：否则文件夹卡片会残留在右边，和空状态叠在一起（v0.36 修）
        _subFolders.Clear();
        _view.ResetWith(Array.Empty<AssetItem>());
        _all.Clear();
        _selection.Clear();   // #51：模型也清，否则下次 Ctrl 点会带上旧视图的项
        _selected.Clear();
        _anchor = null;
        _currentFolder = null;

        ApplyContentLayout(true, false);
        ShowFirstRunEmpty();
        ContentTitle.Text = "全部音效";      // 删光库后仍回到「全部音效」，不要停在旧标题
        ContentStat.Text = "0 个音效";
        CrumbBar.Children.Clear();

        // 底栏频谱/电平是"保留最后一帧"的，数据全清后必须主动清掉，否则删完库还挂着上一条音效的波形
        try { GlobalSpectrum?.Clear(); ResetBarMeter(); } catch { }

        SyncActiveTabTitle();
    }
    private Action? _emptyAction;

    private void ShowEmptyView(string title, string body, string glyph = "\uE8B7",
                              string? actionLabel = null, Action? action = null)
    {
        _emptyAction = action;

        if (EmptyViewActionBtn is not null)
        {
            EmptyViewActionBtn.Content = actionLabel ?? "";
            EmptyViewActionBtn.Visibility = action is null ? Visibility.Collapsed : Visibility.Visible;
        }

        EmptyViewIcon.Text = glyph;
        EmptyViewTitle.Text = title;
        EmptyViewBody.Text = body;
        EmptyView.Visibility = Visibility.Visible;
        EmptyState.Visibility = Visibility.Collapsed;
    }
    private void ReloadCurrentView(string root)
    {
        if (!string.Equals(_viewLibRoot, root, StringComparison.OrdinalIgnoreCase)) return;
        if (_searchMode) { LoadSearchView(); UpdateSearchStat(); return; }

        switch (_viewKind)
        {
            case ViewKind.Folder when _currentFolder is not null: OpenFolder(_currentFolder); break;
            case ViewKind.All: LoadAllView(); break;
            case ViewKind.Recent: LoadRecentView(); break;
            case ViewKind.Favorites: LoadFavoritesView(); break;
            case ViewKind.TagDetail when _currentTag is not null: OpenTag(_currentTag); break;
            case ViewKind.Tags: LoadTagsView(); break;
            case ViewKind.Groups: _viewSig = ""; ShowGroupsLanding(); break;
            case ViewKind.Ucs: LoadUcsView(_ucsCat, _ucsSub); break;
            default: if (_lib is not null) ShowLibrary(_lib.RootPath); break;
        }
    }
    private void LoadCollectionView(Collection col, string? dir = null)
    {
        if (dir is null && !BeginView("coll|" + col.Id)) return;
        ClearSearch();
        _viewKind = ViewKind.Collection;
        _currentCollection = col;
        _collectionDir = dir;
        _favoritesOnly = false;
        _currentFolder = null;
        _globalScope = true;                       // 群组跨库：面包屑里不该出现某一个库的名字
        _viewLibRoot = "*";

        var tree = CollectGroupTree(col);

        // ── 面包屑：群组 › 群组名 › 子文件夹（和目录一样，每段可点回上层）
        var trail = new List<(string Label, FolderItem? Target, Action? Act)>();
        trail.Add(("群组", null, null));
        trail.Add((col.Name, null, () => LoadCollectionView(col)));
        if (!string.IsNullOrEmpty(dir))
            trail.Add((System.IO.Path.GetFileName(dir.TrimEnd('\\', '/')), null, null));
        ShowCrumbs(trail);

        // 子群组 = 只挂一个文件夹、自己没有子群组 → 直接显示那个文件夹里的音效（v1.0.4.2 修正）
        // 之前还要求 Paths.Count == 0，导致"夹了一个散音效"的子群组又退回卡片视图，
        // 而那张卡片画的正是它自己（刀剑动作 › 刀剑动作），看起来就是"点了没变化"。
        if (string.IsNullOrEmpty(dir)
            && col.Folders.Count == 1
            && System.IO.Directory.Exists(col.Folders[0])
            && !_store.Collections.Any(x => string.Equals(x.ParentId, col.Id, StringComparison.OrdinalIgnoreCase)))
        {
            // 自己的散条目在子视图里也要带上（否则那一条会"消失"）
            LoadCollectionView(col, col.Folders[0]);
            return;
        }
        if (string.IsNullOrEmpty(dir))
        {
            // ① 群组根：把"整文件夹"条目当文件夹卡片显示（被包含的子目录不重复列）
            ContentTitle.Text = col.Name;

            var all = tree.Folders.Select(d => d.TrimEnd('\\', '/'))
                                  .Where(System.IO.Directory.Exists)
                                  .Distinct(StringComparer.OrdinalIgnoreCase)
                                  .ToList();

            var top = all.Where(d => !all.Any(o => !string.Equals(o, d, StringComparison.OrdinalIgnoreCase)
                                                     && IsUnder(d, o)))
                         .OrderBy(d => System.IO.Path.GetFileName(d), Services.NaturalComparer.Instance)
                         .ToList();

            FillGroupFolders(top);

            // 群组成员是逐条文件；已经在某个文件夹卡片下的不重复列出来
            var loosePaths = tree.Paths
                                 .Where(p => !all.Any(d => IsUnder(p, d) || string.Equals(p, d, StringComparison.OrdinalIgnoreCase)))
                                 .ToList();
            var loose = _db?.FilesByPaths(loosePaths) ?? new List<FileRow>();

            ApplyContentLayout(showFolders: top.Count > 0, showAssets: loose.Count > 0);
            SetAssets(loose);

            ContentStat.Text = top.Count > 0
                ? $"{top.Count} 个文件夹 · {loose.Count} 个单独加入的音效"
                : $"{loose.Count} 个音效";
        }
        else
        {
            // ② 进入了群组里的某个文件夹：显示它的子文件夹卡片 + 音效
            ContentTitle.Text = System.IO.Path.GetFileName(dir.TrimEnd('\\', '/'));

            // 子文件夹：只有在群组里真的有成员落在里面时才画卡片
            var subs = System.IO.Directory.GetDirectories(dir)
                              .Where(d => tree.Paths.Any(p => IsUnder(p, d)))
                              .OrderBy(d => System.IO.Path.GetFileName(d), Services.NaturalComparer.Instance)
                              .ToList();

            FillGroupFolders(subs);

            // 群组在这个文件夹里的成员（逐条），子文件夹里的单独算
            var memberPaths = tree.Paths
                                  .Where(p => IsUnder(p, dir) && !subs.Any(d => IsUnder(p, d)))
                                  .ToList();

            List<FileRow> files;
            try { files = _db?.FilesByPaths(memberPaths) ?? new List<FileRow>(); }
            catch (Exception ex) { CrashLog("读取群组文件夹失败：" + ex); files = new List<FileRow>(); }

            if (Environment.GetEnvironmentVariable("SV_GROUP_LOG") == "1")
                Services.Log.Info("群组", $"视图 群组={col.Name} dir={System.IO.Path.GetFileName(dir)} 显示={files.Count}");

            ApplyContentLayout(showFolders: subs.Count > 0, showAssets: true);
            SetAssets(files);
            ContentStat.Text = subs.Count > 0 ? $"{subs.Count} 个文件夹 · {files.Count} 个音效" : $"{files.Count} 个音效";
        }

        ApplyCollectionUcsFilterToView();   // 4.12 尾巴：群组内只看某个 UCS 分类
        if (_all.Count == 0 && _subFolders.Count == 0)
            ShowEmptyView("这个群组还是空的", "选中音效或整个文件夹，右键「加入到群组」或「整个文件夹加入群组…」。", "\uE8B7");
        else
            HideEmptyViews();
    }

    /// <summary>把一组目录变成文件夹卡片（缩略色按名字分配，和目录那边观感一致）。</summary>
    private void FillGroupFolders(List<string> dirs)
    {
        _subFolders.Clear();
        var palette = new[]
        {
            "#5AAAFE", "#B47CFF", "#FFB74D", "#4DD0A0", "#FF6B9D", "#7C8CFF", "#FF8A65", "#8BC34A"
        };
        int i = 0;

        // 卡片上的数字 = 群组里**真的属于这个文件夹**的散条目条数（v1.0.4.3）。
        // 群组成员是逐条文件，删一条就少一条，卡片和左栏用的是同一个数。
        var memberPaths = _currentCollection is null
            ? new List<string>()
            : CollectGroupTree(_currentCollection).Paths;

        foreach (var d in dirs)
        {
            int count = memberPaths.Count(p => IsUnder(p, d) || string.Equals(p, d, StringComparison.OrdinalIgnoreCase));

            // v1.0.4.2：卡片颜色必须和左栏那个圆点一致 —— 先找"指向这个文件夹的子群组"的颜色，
            // 再退回文件夹自己的颜色表，最后才是主题强调色。
            var owner = _currentCollection is null ? null :
                _store.Collections.FirstOrDefault(c =>
                    string.Equals(c.ParentId, _currentCollection.Id, StringComparison.OrdinalIgnoreCase) &&
                    c.Folders.Any(x => string.Equals(x, d, StringComparison.OrdinalIgnoreCase)));

            var brush = !string.IsNullOrWhiteSpace(owner?.Color)
                ? BrushOf(owner!.Color, TryBrush("Accent") ?? System.Windows.Media.Brushes.Gray)
                : FolderBrush(d);

            _subFolders.Add(new FolderItem
            {
                Name = System.IO.Path.GetFileName(d.TrimEnd('\\', '/')),
                Path = d,
                ThumbBrush = brush,
                FileCount = count
            });
            i++;
        }
    }
    private void LoadSearchView()
    {
        InvalidateViewSig();
        if (_libs.Count == 0)
        {
            // 空库也要把视图状态切过去，否则会留着上一个视图的标题/内容
            _viewKind = ViewKind.All;
            _favoritesOnly = false;
            _currentFolder = null;
            _currentCollection = null;
            ContentTitle.Text = "全部音效";
            ContentStat.Text = "0 个音效";
            CrumbBar.Children.Clear();
            ShowFirstRunEmpty();
            SyncActiveTabTitle();
            return;
        }

        ContentTitle.Text = "搜索";
        _globalScope = true;                  // 搜索跨库：多库时不至于只搜到一个库
        _viewLibRoot = "*";
        ApplyContentLayout(false, true);

        var trail = _globalScope ? new List<(string Label, FolderItem? Target, Action? Act)>() : TrailFor(null);
        trail.Add(("搜索", null, null));
        ShowCrumbs(trail);

        // P3：整库卡片只建一次（换库或数据变了才重建），再次搜索是 0 成本
        var items = SearchItems();

        _all.Clear();
        _selection.Clear();
        _selected.Clear();
        _anchor = null;
        foreach (var it in items) _all.Add(it);

        _lastFilterText = "";
        _lastFilterResult = null;
        var swPost = System.Diagnostics.Stopwatch.StartNew();
        ApplyFilter();
    }

    private void UpdateSearchStat()
    {
        if (!_searchMode) return;

        string q = SearchBox.Text.Trim();
        int hits = _view.Count - (_showRelated ? _relatedCount : 0);
        if (hits < 0) hits = 0;

        ContentStat.Text = _relatedCount > 0
            ? $"{_view.Count} 个结果 · “{q}”（命中 {hits} · 可能相关 {_relatedCount}）"
            : $"{_view.Count} 个结果 · “{q}”";

        if (RelatedChip is not null && RelatedChipText is not null)
        {
            RelatedChip.Visibility = _relatedCount > 0 ? Visibility.Visible : Visibility.Collapsed;
            RelatedChipText.Text = _showRelated ? "隐藏可能相关" : $"显示可能相关 {_relatedCount} 条";
        }

        if (_view.Count == 0)
            ShowEmptyView("没有找到匹配的音效", "换个关键词，或者用 #标签 / star:>=4 / dur:<2s 这类过滤语法。", "\uE721");
        else
            HideEmptyViews();
    }

    /// <summary>4.1：显示 / 隐藏「可能相关」那一段。</summary>
    private void RelatedChip_Click(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        _showRelated = !_showRelated;
        var swPost = System.Diagnostics.Stopwatch.StartNew();
        ApplyFilter();
        e.Handled = true;
    }
    private void ApplyFilter()
    {
        if (_view is null) return;

        // #51：过滤/排序逻辑搬进 SearchViewModel（可单测），这里只负责取数据和塞列表
        _search.FavoritesOnly = _favoritesOnly;
        _search.SortMode = _sortMode;
        _search.SortDescending = _sortDesc;
        _search.SetText(SearchBox.Text);

        // P3 增量：只是多打了几个字、排序和收藏没变 → 在上一批结果里再筛，不用扫全库
        bool sameShape = _lastFilterResult is not null
                         && _lastFilterSort == (int)_sortMode && _lastFilterDesc == _sortDesc && _lastFilterFav == _favoritesOnly;
        bool extends = sameShape && _lastFilterText.Length > 0
                       && SearchBox.Text.Trim().StartsWith(_lastFilterText, StringComparison.OrdinalIgnoreCase);

        var source = extends ? (IEnumerable<AssetItem>)_lastFilterResult! : _all;
        var swApply = System.Diagnostics.Stopwatch.StartNew();
        var filtered = _search.Apply(source);

        _lastFilterText = SearchBox.Text.Trim();
        _lastFilterResult = filtered;
        _lastFilterSort = (int)_sortMode;
        _lastFilterDesc = _sortDesc;
        _lastFilterFav = _favoritesOnly;

        // 4.1：字面命中之外再补一截「可能相关」——概念词表（恐怖 → zombie growl）+ 本地相似度
        int relatedCount = 0;
        var query = SearchBox.Text.Trim();

        if (_searchMode && query.Length >= 1)
        {
            var have = new HashSet<string>(filtered.Select(x => x.FilePath), StringComparer.OrdinalIgnoreCase);

            foreach (var x in filtered) x.IsRelatedHint = false;
            foreach (var x in _all) if (!have.Contains(x.FilePath)) x.IsRelatedHint = false;

            var extras = new List<AssetItem>();

            // ① 概念扩展：中文概念 → 英文关键词组
            char[] seps = { ' ', '\t' };
            var words = query.Split(seps, StringSplitOptions.RemoveEmptyEntries)
                             .Where(w => !w.Contains(':') && !w.StartsWith("#"))
                             .ToList();

            var conceptKeywords = Services.Concepts.KeywordsFor(words);

            if (conceptKeywords.Count > 0)
            {
                foreach (var a in _all)
                {
                    if (have.Contains(a.FilePath)) continue;

                    string hay = (a.DisplayName + " " + string.Join(" ", a.Tags)).ToLowerInvariant();
                    if (conceptKeywords.Any(k => hay.Contains(k, StringComparison.OrdinalIgnoreCase)))
                    {
                        extras.Add(a);
                        have.Add(a.FilePath);
                        if (extras.Count >= 80) break;
                    }
                }
            }

            // ② 本地相似度（只在字面命中很少时才补，避免噪声）
            if (filtered.Count <= 2 && query.Length >= 2)
            {
                foreach (var a in Services.FuzzyMatch.Pick(query, _all, have))
                {
                    if (have.Contains(a.FilePath)) continue;
                    extras.Add(a);
                    have.Add(a.FilePath);
                }
            }

            // ③ 语义补充（v1.0.4.5）：字面命中很少时，用 CLAP 文本塔按"意思"再补一批
            //    只有文本模型已经加载过才走这条路（没加载 = 0 开销，不会偷偷读 120 MB）
            if (filtered.Count <= 2 && query.Length >= 2 && _showRelated)
                AppendSemanticExtras(query, have, extras);

            foreach (var x in extras) x.IsRelatedHint = true;
            relatedCount = extras.Count;

            if (_showRelated && extras.Count > 0)
                filtered = filtered.Concat(extras).ToList();
        }

        _fuzzyCount = relatedCount;
        _relatedCount = relatedCount;

        long applyMs = swApply.ElapsedMilliseconds;
        swApply.Restart();
        _view.ResetWith(filtered);
        long viewMs = swApply.ElapsedMilliseconds;
        if (_all.Count > 2000) Services.Log.Info("性能", $"apply-filter 输入={_all.Count} 筛选排序={applyMs} ms 塞列表={viewMs} ms");

        // v1.0.4：没有内容时把右下角那颗浮动导航收起来，别压在空态上
        if (NavFloat is not null)
            NavFloat.Visibility = _view.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        // 诊断：SV_GRIP_LOG=1 时，视图换完把每行的名称列宽/手柄横向位置记一笔
        if (Environment.GetEnvironmentVariable("SV_GRIP_LOG") == "1")
            Dispatcher.BeginInvoke(new Action(LogGripRows), System.Windows.Threading.DispatcherPriority.Loaded);

        // v1.0.4：视图变了，页签标题跟着变
        SyncActiveTabFromView();

        // 有内容却一条都没筛出来 → 告诉用户是"搜索没命中"，而不是让他盯着空屏
        if (_view.Count == 0 && _all.Count > 0)
            ShowEmptyView("没有匹配的音效", "换个关键词试试；把搜索框里的字删掉就能看到全部。\n也支持过滤语法：#标签、star:>=4、dur:<2s、sr:>48k、ch:2、type:wav、ucs:AIR（点搜索框里的「?」看说明）。", "\uE721");
        else if (_view.Count > 0)
            HideEmptyViews();
    }
    private void LoadTagsView()
    {
        ClearSearch();
        _globalScope = true;
        _viewKind = ViewKind.Tags;
        _favoritesOnly = false;
        _currentFolder = null;

        ContentTitle.Text = "标签";
        _viewLibRoot = "*";
        ApplyContentLayout(false, false, showTags: true);

        var trail = _globalScope ? new List<(string Label, FolderItem? Target, Action? Act)>() : TrailFor(null);
        trail.Add(("标签", null, null));
        ShowCrumbs(trail);

        ClearSidebarSelection();
        RefreshTagPage();
    }
    
}





public partial class MainWindow
{
    private void EmptyViewAction_Click(object sender, System.Windows.RoutedEventArgs e)
    {
        var act = _emptyAction;
        HideEmptyViews();
        act?.Invoke();
    }

    private void ToastUndo_Click(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        e.Handled = true;

        var act = _toastUndo;
        _toastUndo = null;

        if (ToastUndo is not null) ToastUndo.Visibility = System.Windows.Visibility.Collapsed;

        act?.Invoke();
    }
}
