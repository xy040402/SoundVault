using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using SoundVault.App.Models;
using SoundVault.App.Services;

namespace SoundVault.App;

/// <summary>
/// v1.0.4：左栏「收藏」页——**和「目录」完全同一套行样式**（扁平列表 + 缩进 + 三角）。
///
/// 行结构：
///   收藏夹（0 层，有三角，点开列出里面的音效）
///     └ 音效（1 层，无三角，点了在右侧定位）
///
/// 不再用 WPF 原生 TreeView（那套自带浅底、粗箭头，和整体风格不一致）。
/// </summary>
public partial class MainWindow
{
    /// <summary>收藏页的一行（供 FavRowTpl 绑定）。</summary>
    public sealed class FavRow
    {
        public string Name { get; init; } = "";
        public string CountText { get; init; } = "";
        public Thickness IndentMargin { get; init; }
        public string ChevronGlyph { get; init; } = "";
        public Visibility DotVisibility { get; init; } = Visibility.Collapsed;
        public Visibility MenuVisibility { get; init; } = Visibility.Collapsed;
        public bool IsFolder { get; init; }
        public bool IsExpanded { get; init; }
        public string FolderId { get; init; } = "";
        public string FilePath { get; init; } = "";
    }

    private readonly ObservableCollection<FavRow> _favRows = new();
    private readonly HashSet<string> _favExpanded = new(StringComparer.OrdinalIgnoreCase);

    private void BuildFavTree()
    {
        if (FavList is null) return;

        _favRows.Clear();

        if (FavEmptyHint is not null)
            FavEmptyHint.Visibility = _store.FavFolders.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        foreach (var folder in _store.FavFolders.OrderBy(f => f.Name, StringComparer.CurrentCulture))
        {
            bool open = _favExpanded.Contains(folder.Id);

            _favRows.Add(new FavRow
            {
                Name = folder.Name,
                CountText = folder.Paths.Count.ToString(),
                IndentMargin = new Thickness(0, 0, 6, 0),
                ChevronGlyph = folder.Paths.Count > 0 ? (open ? "\uE70D" : "\uE76C") : "",
                DotVisibility = Visibility.Visible,
                MenuVisibility = Visibility.Visible,
                IsFolder = true,
                IsExpanded = open,
                FolderId = folder.Id
            });

            if (!open) continue;

            foreach (var p in folder.Paths.OrderBy(x => Path.GetFileName(x), StringComparer.CurrentCulture))
            {
                _favRows.Add(new FavRow
                {
                    Name = Path.GetFileNameWithoutExtension(p),
                    IndentMargin = new Thickness(26, 0, 6, 0),
                    IsFolder = false,
                    FolderId = folder.Id,
                    FilePath = p
                });
            }
        }

        if (!ReferenceEquals(FavList.ItemsSource, _favRows)) FavList.ItemsSource = _favRows;
    }

    private void FavList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (FavList.SelectedItem is not FavRow row) return;

        if (row.IsFolder)
        {
            if (FindFavFolder(row.FolderId) is { } folder) ShowFavFolder(folder);
        }
        else
        {
            ShowFavoriteAndLocate(row.FilePath);
        }
    }

    /// <summary>三角：只展开/收起，不切换视图。</summary>
    private void FavChevron_Click(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if ((sender as FrameworkElement)?.DataContext is not FavRow row || !row.IsFolder) return;

        if (_favExpanded.Contains(row.FolderId)) _favExpanded.Remove(row.FolderId);
        else _favExpanded.Add(row.FolderId);

        BuildFavTree();
    }

    /// <summary>行尾 ⋯：重命名 / 删除。</summary>
    private void FavFolderMenu_Click(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if ((sender as FrameworkElement)?.DataContext is not FavRow row) return;
        if (FindFavFolder(row.FolderId) is { } folder) ShowFavFolderMenu(folder, sender as FrameworkElement);
    }

    /// <summary>中间显示某个收藏夹里的音效。</summary>
    private void ShowFavFolder(FavFolder folder)
    {
        LoadFavoritesView(folder.Paths, folder.Name);
        SyncActiveTabFromView();
        CaptureActiveTab();
        SaveTabs();
    }

    /// <summary>中间显示收藏，并选中/滚到这一条。</summary>
    private void ShowFavoriteAndLocate(string path)
    {
        var hit = FindInView(path);
        if (hit is null)
        {
            var owner = _store.FavFolders.FirstOrDefault(f =>
                f.Paths.Any(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase)));
            LoadFavoritesView(owner?.Paths, owner?.Name);
            hit = FindInView(path);
        }

        if (hit is null) { ShowToast("这条收藏已经不在库里了"); return; }

        _navSuppress = true;
        try
        {
            _selection.SelectOnly(hit);
            ApplySelection();
            AssetList.ScrollIntoView(hit);
        }
        finally { _navSuppress = false; }

        ShowToast("已定位：" + hit.DisplayName);
    }

    // ── 右键：收藏夹 vs 里面的音效 ────────────────────────────
    private void FavList_RightClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is not DependencyObject src) return;
        var item = ItemsControl.ContainerFromElement(FavList, src) as ListBoxItem;
        if (item?.DataContext is not FavRow row) return;

        if (row.IsFolder)
        {
            if (FindFavFolder(row.FolderId) is not { } folder) return;
            e.Handled = true;
            ShowFavFolderMenu(folder, item);
            return;
        }

        e.Handled = true;
        var menu = new ContextMenu();

        var open = new MenuItem { Header = "定位这条" };
        open.Click += (_, _) => ShowFavoriteAndLocate(row.FilePath);
        menu.Items.Add(open);

        var owner = _store.FavFolders.FirstOrDefault(f => f.Id == row.FolderId)
                    ?? _store.FavFolders.FirstOrDefault(f => f.Paths.Any(p => string.Equals(p, row.FilePath, StringComparison.OrdinalIgnoreCase)));
        if (owner is not null)
        {
            var rm = new MenuItem { Header = $"从「{owner.Name}」移除" };
            rm.Click += (_, _) =>
            {
                var asset = FindInView(row.FilePath)
                            ?? _all.FirstOrDefault(a => string.Equals(a.FilePath, row.FilePath, StringComparison.OrdinalIgnoreCase));
                if (asset is not null) RemoveFromFavFolder(asset, owner);
            };
            menu.Items.Add(rm);
        }

        menu.PlacementTarget = item;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint;
        menu.IsOpen = true;
    }

    private void ShowFavFolderMenu(FavFolder folder, FrameworkElement? target)
    {
        var menu = new ContextMenu();

        var rename = new MenuItem { Header = "重命名收藏夹…" };
        rename.Click += (_, _) => RenameFavFolder(folder);
        menu.Items.Add(rename);

        var del = new MenuItem { Header = "删除收藏夹" };
        del.Click += (_, _) => DeleteFavFolder(folder);
        menu.Items.Add(del);

        menu.PlacementTarget = target ?? FavList;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint;
        menu.IsOpen = true;
    }

    // ── 收藏夹改名 / 删除 ────────────────────────────────────
    private void RenameFavFolder(FavFolder folder)
    {
        var name = Dialogs.InputDialog.Ask(this, "重命名收藏夹", "收藏夹名称", folder.Name, "改好");
        if (string.IsNullOrWhiteSpace(name)) return;

        name = name.Trim();
        if (_store.FavFolders.Any(f => f.Id != folder.Id && string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase)))
        {
            ShowToast("已经有一个叫「" + name + "」的收藏夹了");
            return;
        }

        folder.Name = name;
        _store.Save();
        BuildFavTree();
        ShowToast("已改名为：" + name);
    }

    private void DeleteFavFolder(FavFolder folder)
    {
        if (!Dialogs.MessageDialog.Confirm(this, "删除收藏夹", $"删除「{folder.Name}」？里面的 {folder.Paths.Count} 条收藏会从收藏夹里移除（音效文件本身不会动）。")) return;

        _store.FavFolders.Remove(folder);
        _favExpanded.Remove(folder.Id);

        foreach (var p in folder.Paths)
        {
            bool still = _store.FavFolders.Any(f => f.Paths.Any(x => string.Equals(x, p, StringComparison.OrdinalIgnoreCase)));
            if (!still) _store.AccentFavorites.RemoveAll(x => string.Equals(x, p, StringComparison.OrdinalIgnoreCase));
        }

        _store.Save();
        BuildFavTree();
        ShowToast("已删除收藏夹：" + folder.Name);
    }
}
