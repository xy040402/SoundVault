using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using SoundVault.App.Dialogs;
using SoundVault.App.Models;
using SoundVault.App.Services;

namespace SoundVault.App;

/// <summary>
/// v1.0.4：收藏改成「用户自建的收藏夹」。
///
/// - 收藏夹有名字（魔法、打斗、环境…），可以建很多个；
/// - 收藏走**右键菜单**「收藏到 ▸」，卡片上的爱心已去掉；
/// - 旧的「爱心收藏」在第一次启动时整体迁进一个叫「我的收藏」的收藏夹（只迁一次）。
/// </summary>
public partial class MainWindow
{
    /// <summary>旧的爱心收藏 → 「我的收藏」（只跑一次）。</summary>
    private void EnsureFavMigration()
    {
        if (_store.FavMigrated) return;

        try
        {
            var old = _store.AccentFavorites
                .Where(p => !string.IsNullOrWhiteSpace(p))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (old.Count > 0 && !_store.FavFolders.Any(f => f.Name == "我的收藏"))
            {
                var folder = new FavFolder { Name = "我的收藏" };
                folder.Paths.AddRange(old);
                _store.FavFolders.Add(folder);

                Services.Log.Info("收藏", $"旧爱心收藏 {old.Count} 条已迁入「我的收藏」");
            }

            _store.FavMigrated = true;
            _store.Save();
        }
        catch (Exception ex)
        {
            CrashLog("迁移旧收藏失败：" + ex);
        }
    }

    // ── 收藏夹的新建 / 改名 / 删除 ─────────────────────────────
    private void FavFolderNew_Click(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        CreateFavFolder(preset: null);
    }

    private void CreateFavFolder(string? preset)
    {
        var name = InputDialog.Ask(this, "新建收藏夹", "收藏夹名称", preset ?? "", "建好");
        if (string.IsNullOrWhiteSpace(name)) return;
        name = name.Trim();

        if (_store.FavFolders.Any(f => string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase)))
        {
            ShowToast("已经有一个叫「" + name + "」的收藏夹了");
            return;
        }

        _store.FavFolders.Add(new FavFolder { Name = name });
        _store.Save();
        BuildFavTree();
        ShowToast("已新建收藏夹：" + name);
    }

    private FavFolder? FindFavFolder(string id)
        => _store.FavFolders.FirstOrDefault(f => string.Equals(f.Id, id, StringComparison.OrdinalIgnoreCase));

    /// <summary>把一条音效放进某个收藏夹（同时记进 AccentFavorites，老过滤逻辑继续可用）。</summary>
    private void AddToFavFolder(AssetItem item, FavFolder folder)
    {
        if (!folder.Paths.Any(p => string.Equals(p, item.FilePath, StringComparison.OrdinalIgnoreCase)))
            folder.Paths.Add(item.FilePath);

        if (!_store.AccentFavorites.Any(p => string.Equals(p, item.FilePath, StringComparison.OrdinalIgnoreCase)))
            _store.AccentFavorites.Add(item.FilePath);

        _store.Save();
        BuildFavTree();
        ShowToast($"已收藏到「{folder.Name}」：{item.DisplayName}");
    }

    private void RemoveFromFavFolder(AssetItem item, FavFolder folder)
    {
        folder.Paths.RemoveAll(p => string.Equals(p, item.FilePath, StringComparison.OrdinalIgnoreCase));

        // 别的收藏夹里也没有了 → 从总表里去掉
        bool still = _store.FavFolders.Any(f => f.Paths.Any(p => string.Equals(p, item.FilePath, StringComparison.OrdinalIgnoreCase)));
        if (!still)
            _store.AccentFavorites.RemoveAll(p => string.Equals(p, item.FilePath, StringComparison.OrdinalIgnoreCase));

        _store.Save();
        BuildFavTree();
        ShowToast($"已从「{folder.Name}」移除");
    }

    /// <summary>右键音效 →「收藏到 ▸」二级菜单。</summary>
    private void BuildFavMenu(MenuItem parent, params AssetItem[] items)
    {
        parent.Items.Clear();

        foreach (var folder in _store.FavFolders)
        {
            var target = folder;
            var mi = new MenuItem { Header = target.Name };
            mi.Click += (_, _) =>
            {
                foreach (var it in items) AddToFavFolder(it, target);
            };
            parent.Items.Add(mi);
        }

        if (parent.Items.Count > 0) parent.Items.Add(new Separator());

        var newFav = new MenuItem { Header = "新建收藏夹并收藏…" };
        newFav.Click += (_, _) =>
        {
            var name = InputDialog.Ask(this, "新建收藏夹", "收藏夹名称", "", "建好并收藏");
            if (string.IsNullOrWhiteSpace(name)) return;
            name = name.Trim();
            if (_store.FavFolders.Any(f => string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase)))
            {
                ShowToast("已经有一个叫「" + name + "」的收藏夹了");
                return;
            }
            var folder = new FavFolder { Name = name };
            _store.FavFolders.Add(folder);
            foreach (var it in items) AddToFavFolder(it, folder);
        };
        parent.Items.Add(newFav);

        // 已经在某个收藏夹里 → 给一个移除入口
        if (items.Length == 1 && _store.FavFolders.FirstOrDefault(f => f.Paths.Any(p =>
                string.Equals(p, items[0].FilePath, StringComparison.OrdinalIgnoreCase))) is { } holder)
        {
            parent.Items.Add(new Separator());
            var rm = new MenuItem { Header = $"从「{holder.Name}」移除" };
            rm.Click += (_, _) => RemoveFromFavFolder(items[0], holder);
            parent.Items.Add(rm);
        }

        parent.IsEnabled = true;
    }
}
