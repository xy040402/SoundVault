using System.IO;
using System.Text.Json;
using SoundVault.App.Models;

namespace SoundVault.App.Services;

public sealed class UserAsset
{
    public int Rating { get; set; }
    public bool Favorite { get; set; }
}

/// <summary>用户数据：导入过的素材包、评分/收藏、主题。存 %LocalAppData%\SoundVault\store.json</summary>
/// <summary>群组：手动把几个音效攒成一组（存绝对路径，跨文件夹/跨库都行）。</summary>
public sealed class Collection
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Name { get; set; } = "新群组";
    public List<string> Paths { get; set; } = new();

    /// <summary>父群组 Id；空 = 顶层（v1.0.4：群组可以建子群组，像文件夹一样）。</summary>
    public string ParentId { get; set; } = "";

    /// <summary>侧栏上的标记色（#RRGGBB）；空 = 用主题主色（v1.0.4）。</summary>
    public string Color { get; set; } = "";

    /// <summary>整文件夹加入群组：存目录（含子文件夹）（v1.0.4）。</summary>
    public List<string> Folders { get; set; } = new();

    /// <summary>
    /// 被单独排除的音效（v1.0.4.2）：即使落在群组挂的文件夹里，也不在这个群组显示。
    /// 用于「整个文件夹进来，但其中某几条不想要」。
    /// </summary>
    public List<string> ExcludedPaths { get; set; } = new();
}

public sealed class Store
{
    public List<string> Libraries { get; set; } = new();
    public Dictionary<string, UserAsset> Assets { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>库的显示名（路径 → 自定义名字）；没设就用文件夹名。</summary>
    public Dictionary<string, string> LibraryNames { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public string Theme { get; set; } = "dark";
    public double Volume { get; set; } = 0.85;
    public bool Normalize { get; set; }
    public string? DeviceId { get; set; }
    /// <summary>主色（#RRGGBB）；空 = 用主题默认色。</summary>
    public string? Accent { get; set; }

    /// <summary>主色历史（最近用过的，最新在前）与手动收藏的颜色，外观页里点一下就能换回来。</summary>
    public List<string> AccentHistory { get; set; } = new();
    public List<string> AccentFavorites { get; set; } = new();
    /// <summary>面板玻璃强度 0–1（0.5 = 设计原值）。</summary>
    public double Glass { get; set; } = 0.5;
    /// <summary>手动群组。</summary>
    public List<Collection> Collections { get; set; } = new();
    /// <summary>每个文件最后一次播放的时间（UTC ticks），用于"最近播放"。</summary>
    public Dictionary<string, long> PlayedAt { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>每个文件最后一次被拖出去用掉的时间（UTC ticks）。</summary>
    /// <summary>显示名清洗规则（一行一条，匹配就剥掉最后一个短横线之后的那段）。</summary>
    public List<string> CleanupRules { get; set; } = new() { "版权", "素材" };
    /// <summary>是否已经看过新手引导。</summary>
    public bool Onboarded { get; set; }
    /// <summary>左栏宽度（像素）。</summary>


    public double SidebarWidth { get; set; } = 244;

    /// <summary>左栏是否收起（v1.0.4：Ctrl+B 或标题栏按钮切换，收起后记住）。</summary>
    public bool SidebarCollapsed { get; set; }

    /// <summary>左栏停在哪一页：nav = 目录，groups = 群组（v1.0.4）。</summary>
    public string SidePane { get; set; } = "nav";

    /// <summary>文件夹（目录页里的子文件夹）各自的标记色，键=完整路径，值=#RRGGBB（v1.0.4.2）。</summary>
    public Dictionary<string, string> FolderColors { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>v1.0.4：用户自建的收藏夹列表。</summary>
    public List<FavFolder> FavFolders { get; set; } = new();

    /// <summary>旧的"群组+文件夹条目"是否已经迁成子群组（只迁一次，防止层层套娃）。</summary>
    public bool GroupMigrated { get; set; }

    /// <summary>旧的"爱心收藏"是否已经迁到「我的收藏」（只迁一次）。</summary>
    public bool FavMigrated { get; set; }

    /// <summary>
    /// 群组里"文件夹挂进来"的成员是否已经展开成逐条文件（v1.0.4.3，只做一次）。
    /// 做一次就够：之后每条都是散件，用户删掉的那条不能再被扫描补回来。
    /// </summary>
    public bool FolderMembersExpanded { get; set; }

    /// <summary>标签分组的顺序（SuperTag 面板用；组里有没有标签都记着）。</summary>
    public List<string> TagGroups { get; set; } = new();

    /// <summary>标签面板顶部那排颜色（可加可删，重启后还在）。</summary>
    public List<string> TagPalette { get; set; } = new();

    /// <summary>中间顶部的浏览器式页签（v1.0.4）。</summary>
    public List<ViewTab> Tabs { get; set; } = new();

    /// <summary>当前页签下标（v1.0.4）。</summary>
    public int ActiveTab { get; set; }

    /// <summary>窗口置顶。</summary>

    public bool Topmost { get; set; }
    /// <summary>导出文件命名模板（占位符见 ExportNames）。</summary>

    public string ExportTemplate { get; set; } = "{n:00}_{name}";
    /// <summary>圆角倍率（1 = 设计原值，0 = 直角）。</summary>
    public double Radius { get; set; } = 1.0;
    /// <summary>Windows 11 云母（Mica）底板；系统不支持会自动退回。</summary>
    public bool Mica { get; set; }

    /// <summary>滚轮是否走平滑动画（关掉就是一步到位）。</summary>
    public bool ScrollAnim { get; set; } = true;

    /// <summary>滚动动画时长（毫秒）。100 = 快，140 = 标准，220 = 缓。</summary>
    public int ScrollAnimMs { get; set; } = 140;

    /// <summary>右侧详情栏的宽度（选中卡片时展开到这么宽）。</summary>
    public double DetailWidth { get; set; } = 320;

    /// <summary>右侧详情栏是否展开（用户点 × 收起后记住，下次不再自动弹）。</summary>
    public bool DetailVisible { get; set; } = true;

    /// <summary>右栏「详细信息」面板是否显示（v1.0.4）。</summary>
    public bool DetailShowInfo { get; set; } = true;

    /// <summary>右栏「标签」面板是否显示（v1.0.4）。</summary>
    public bool DetailShowTags { get; set; } = true;

    /// <summary>右栏当前停在哪一页：info / tags（v1.0.4）。</summary>
    public string DetailTab { get; set; } = "info";

    /// <summary>列表视图（true）还是卡片网格（false）。</summary>
    public bool ListView { get; set; }

    /// <summary>关窗后留在托盘。</summary>
    public bool TrayEnabled { get; set; }

    /// <summary>开机自启。</summary>
    public bool AutostartEnabled { get; set; }

    /// <summary>界面语言：auto / zh-Hans / zh-Hant / en。</summary>
    public string LangCode { get; set; } = "auto";

    /// <summary>自定义全局热键（0/0 = 用默认组合）。</summary>
    public uint HotKeyMods { get; set; }
    public uint HotKeyVk { get; set; }
    public string HotKeyName { get; set; } = "";

    /// <summary>
    /// 快捷浮窗的宽度 / 高度（DIP，用前会强制落 4px 网格并夹进屏幕工作区）。
    /// 老配置里没有这两个字段 → 用默认 900×620（= 原设计尺寸）。
    /// </summary>
    public double QuickWidth { get; set; } = 900;
    public double QuickHeight { get; set; } = 620;

    /// <summary>快捷浮窗：拖到 DAW / 资源管理器松手后自动隐藏（默认关）。</summary>
    public bool QuickAutoHideOnDrag { get; set; }

    /// <summary>快捷浮窗：鼠标悬停约 150ms 自动试听，离开列表即停（默认关）。</summary>
    public bool QuickHoverPreview { get; set; }

    /// <summary>列表视图里名称列的宽度（可拖动）。</summary>
    public double NameColWidth { get; set; } = 220;

    /// <summary>搜索框下面的常用词，最多 12 个。</summary>
    public List<string> QuickTerms { get; set; } = new() { "转场", "冲击", "脚步", "雨", "氛围", "钢琴", "中国风" };

    /// <summary>每个排序键各自的升降方向（键在，值 true = 降序）。</summary>
    public Dictionary<string, bool> SortDirs { get; set; } = new();

    /// <summary>鼠标悬停是否自动试听（设置里可关）。</summary>
    public bool HoverPreview { get; set; } = true;

    /// <summary>卡片/列表的副标题里挂一个 UCS 分类标签（v1.0.4.3，默认关）。</summary>
    public bool ShowUcsBadge { get; set; }

    /// <summary>界面整体缩放（0.9 / 1.0 / 1.1 / 1.25）。需求 4.16 第一步。</summary>
    public double UiScale { get; set; } = 1.0;

    /// <summary>中间列表视图的行高（紧凑 40 / 标准 46 / 宽松 56）。</summary>
    public double ListRowHeight { get; set; } = 46;

    /// <summary>卡片高度基数（小 136 / 标准 156 / 大 180）；开了 UCS 标签会再加高。</summary>
    public double CardHeightBase { get; set; } = 156;

    /// <summary>界面字体族（需求 4.16 第三步）；空 = 用默认的微软雅黑 UI。</summary>
    public string UiFontFamily { get; set; } = "";

    /// <summary>变调是否锁定整半音（右栏音频处理的那个开关）。</summary>
    public bool ProcPitchInteger { get; set; }

    /// <summary>v1.0.4.3：自定义效果预设（名字 → EffectRecipe JSON）。</summary>
    public Dictionary<string, string> FxPresets { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>v1.0.4.3：每条音效自己的效果链（路径 → {export,monitor} JSON）。</summary>
    public Dictionary<string, string> FxChains { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>旋钮拖动灵敏度（每像素占满量程的比例）。默认 0.0012。</summary>
    public double KnobSensitivity { get; set; } = 0.0012;

    /// <summary>试听时先渲染多少秒（效果台）。</summary>
    public double FxPreviewSeconds { get; set; } = 8;


    /// <summary>拖出到 DAW/剪辑软件时，是否把这条音效的导出链一起渲染进去。</summary>
    public bool DragAppliesExportChain { get; set; } = true;

    /// <summary>更新源地址（需求 4.7）：http(s) 的 JSON 地址，或本地文件路径。</summary>
    public string UpdateFeedUrl { get; set; } = "";

    /// <summary>LLM 翻译（需求 4.10 第二层）：供应商 + BaseURL + Key + 模型。</summary>
    public string LlmProviderId { get; set; } = "deepseek";
    public string LlmBaseUrl { get; set; } = "";
    public string LlmApiKey { get; set; } = "";
    public string LlmModel { get; set; } = "";
    public double LlmTemperature { get; set; } = 0.2;

    /// <summary>
    /// 语义索引策略（M3）：
    ///   "off"  = 完全关掉；
    ///   "new"  = 只建新导入的（**升级后的默认**，老库不动）；
    ///   "full" = 全量后台（历史库也补）。
    /// </summary>
    public string SemanticMode { get; set; } = "new";

    /// <summary>索引强度：eco / normal / fast。</summary>
    public string SemanticSpeed { get; set; } = "eco";

    /// <summary>把 Store 里的 LLM 设置打包成服务用的小对象。</summary>
    public Services.LlmSettings ToLlmSettings() => new()
    {
        ProviderId = LlmProviderId,
        BaseUrl = LlmBaseUrl,
        ApiKey = LlmApiKey,
        Model = LlmModel,
        Temperature = LlmTemperature
    };

    /// <summary>分区字号倍率（需求 4.16 第二步）：左栏 / 卡片 / 列表 / 右栏。</summary>
    public double FontSideScale { get; set; } = 1.0;
    public double FontCardScale { get; set; } = 1.0;
    public double FontListScale { get; set; } = 1.0;
    public double FontDetailScale { get; set; } = 1.0;

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private static string Dir => AppPaths.DataDir;   // 便携模式下会指到 exe 旁边的 data\

    private static string FilePath => AppPaths.StorePath;

    /// <summary>文件改名后把评分/收藏的键也跟着挪（不然用户数据就丢了）。</summary>
    public void RenameAsset(string oldPath, string newPath)
    {
        if (Assets.TryGetValue(oldPath, out var v))
        {
            Assets.Remove(oldPath);
            Assets[newPath] = v;
        }
        if (LibraryNames.Count > 0)
        {
            var keys = LibraryNames.Keys.Where(k => k.StartsWith(oldPath + "\\", StringComparison.OrdinalIgnoreCase)).ToList();
            foreach (var k in keys)
            {
                var v2 = LibraryNames[k];
                LibraryNames.Remove(k);
                LibraryNames[newPath + k[oldPath.Length..]] = v2;
            }
        }
    }

    /// <summary>记一笔播放/使用时间，并把表裁到 2000 条以内。</summary>
    public void Touch(string path)
    {
        var map = PlayedAt;
        map[path] = DateTime.UtcNow.Ticks;
        if (map.Count > 2000)
        {
            var keep = map.OrderByDescending(kv => kv.Value).Take(1500).ToList();
            map.Clear();
            foreach (var kv in keep) map[kv.Key] = kv.Value;
        }
    }

    public static Store Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var json = File.ReadAllText(FilePath);
                var s = JsonSerializer.Deserialize<Store>(json, Json);
                if (s is not null)
                {
                    s.Assets = new Dictionary<string, UserAsset>(s.Assets, StringComparer.OrdinalIgnoreCase);
                    s.LibraryNames = new Dictionary<string, string>(s.LibraryNames, StringComparer.OrdinalIgnoreCase);

                    // 旧版本的默认群组叫"我的集合"，v1.0.4.4 起术语统一成"我的群组"
                    bool renamed = false;
                    foreach (var c in s.Collections)
                    {
                        if (string.Equals(c.Name, "我的集合", StringComparison.Ordinal))
                        {
                            c.Name = "我的群组";
                            renamed = true;
                        }
                    }

                    if (renamed)
                    {
                        try { s.Save(); } catch { /* 写不进去也不影响本次使用 */ }
                    }

                    return s;
                }
            }
        }
        catch { /* 配置坏了就重置，不能拦住启动 */ }
        return new Store();
    }

    /// <summary>
    /// 删库时把这个库名下的用户数据一起清掉：评分/收藏、播放记录、以及群组里的引用。
    /// 不清的话，重新导入同一个文件夹会"记得"上次的评分 —— 用户看到的是脏数据。
    /// </summary>
    public (int Assets, int Played, int CollectionItems) PurgeLibrary(string root)
    {
        string prefix;
        try { prefix = Path.GetFullPath(root).TrimEnd('\\') + "\\"; }
        catch { prefix = root.TrimEnd('\\') + "\\"; }

        bool Under(string p) => p.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);

        int assets = 0, played = 0, colItems = 0;

        foreach (var k in Assets.Keys.Where(Under).ToList()) { Assets.Remove(k); assets++; }
        foreach (var k in PlayedAt.Keys.Where(Under).ToList()) { PlayedAt.Remove(k); played++; }

        foreach (var c in Collections) colItems += c.Paths.RemoveAll(Under);

        Save();
        return (assets, played, colItems);
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Dir);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, Json));
        }
        catch { }
    }

    /// <summary>库的显示名：有自定义就用自定义，否则用文件夹名。</summary>
    public string NameOf(string root) =>
        LibraryNames.TryGetValue(root, out var alias) && !string.IsNullOrWhiteSpace(alias)
            ? alias
            : Path.GetFileName(root);

    public UserAsset For(string path)
    {
        if (!Assets.TryGetValue(path, out var ua))
        {
            ua = new UserAsset();
            Assets[path] = ua;
        }
        return ua;
    }
}






