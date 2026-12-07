using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using SoundVault.App.Services;
using System.Windows.Shapes;

namespace SoundVault.App;

/// <summary>
/// 新手引导：首次启动时按顺序高亮几块区域，讲清"这里是什么、能做什么"。
/// 六步：搜索 → 左栏 → 卡片区 → 右键菜单 → 播放条 → 设置。看完写 store.Onboarded=true。
/// </summary>
public partial class MainWindow
{
    /// <summary>Target = 高亮哪个控件；Prepare = 高亮前先把它所在的面板/页签准备好。</summary>
    private sealed record TourStep(Func<FrameworkElement?> Target, string Title, string Body, Action? Prepare = null,
                                   Func<FrameworkElement?>? Target2 = null);

    /// <summary>右栏步骤用：确保右栏开着、并切到指定页（有选中就顺便选第一条，好让内容有东西）。</summary>
    private void TourPrepareDetail(string tab)
    {
        // 右栏那几步需要有"选中的音效"才有东西可框：
        // 如果当前视图是库根（只有文件夹卡片，_all 是空），先切到「全部音效」再选第一条。
        if (_all.Count == 0)
        {
            LoadAllView();
            UpdateLayout();
        }

        if (_all.Count > 0 && _detailItem is null)
        {
            _selection.SelectOnly(_all[0]);
            ApplySelection();
        }

        if (!_detailOpen) OpenDetail();
        ShowDetailTab(tab, save: false);
        UpdateLayout();
    }

    /// <summary>右栏「手填 UCS 分类」那一步：先把两个下拉滚进可视区，否则框不住（在外面）。</summary>
    private void TourPrepareUcsRow()
    {
        TourPrepareDetail("info");

        try
        {
            DetailUcsCat?.BringIntoView();
            UpdateLayout();
            DetailUcsSub?.BringIntoView();
            UpdateLayout();
        }
        catch { }
    }
    private TourStep[] _onboardSteps = Array.Empty<TourStep>();
    private int _onboardIndex;

    private void InitOnboarding()
    {
        _onboardSteps = new[]
        {
            // ── 搜索 ───────────────────────────────────────────
            new TourStep(() => SearchBox, "① 搜索框",
                "打中文（开门）、打拼音首字母（bdx → 拔刀相向）、打英文概念（恐怖 / 中世纪 / 工业）都能搜。\n空格分隔多个词 = 并且。",
                () => { ShowSidePane("nav"); SearchBox.Focus(); }),

            new TourStep(() => SearchHelpBtn, "② 过滤语法说明",
                "点「?」看全部语法：\n#标签 · star:>=4 · dur:<2s · sr:>48k · ch:2 · type:wav · ucs:AIRBLow"),

            new TourStep(() => ContentArea, "③ 「可能相关」是什么",
                "搜索时如果字面命中的很少，会按概念 / 相似度补一屏「可能相关」：\n" +
                "卡片会变淡、副标题标「可能相关」，结果标题右侧的小药丸可以收起来。"),

            // ── 工具条 ─────────────────────────────────────────
            new TourStep(() => ViewPill, "④ 视图切换",
                "卡片 / 列表一键切。列表里名称列可以拖宽（双击复位），宽度会记住。"),

            new TourStep(() => SortPill, "⑤ 排序",
                "按名称 / 时长 / 评分 / 采样率 / 添加时间排序，再点一次反向。"),

            new TourStep(() => ExportPill, "⑥ 批量导出",
                "命名模板（如 {n:00}_{name}）+ 保留目录结构 + 生成 CSV 清单。"),

            new TourStep(() => DepthPill, "⑦ 扫描深度",
                "只看当前层，还是连子文件夹一起递归。库很大时用「只看当前层」更快。"),

            // ── 左栏 ───────────────────────────────────────────
            new TourStep(() => SideNavTab, "⑧ 目录",
                "库 → 文件夹 → 音效，点一层看一层；面包屑可以点回上层。",
                () => ShowSidePane("nav")),

            new TourStep(() => SidebarScroll, "⑨ 库的「⋯」菜单",
                "重命名 / 重新扫描 / 移除这个库（移除只是不显示，文件不会被动）。",
                () => ShowSidePane("nav")),

            new TourStep(() => SideGroupTab, "⑩ 群组",
                "自己编组，可跨文件夹跨库；支持子群组、拖动排序、颜色。",
                () => ShowSidePane("groups")),

            new TourStep(() => CollectionList, "⑪ 群组的右键",
                "新建子群组 / 上移下移 / 只看 UCS 分类… / 清除 UCS 过滤 / 重命名 / 删除。\n没打开任何页签时，中间默认是「全部音效」。",
                () => ShowSidePane("groups")),

            new TourStep(() => SideUcsTab, "⑫ UCS：浏览分类",
                "按行业标准 UCS 看素材：左边一级分类，点一个就展开二级，右边数字是条数。",
                () => ShowSidePane("ucs")),

            new TourStep(() => UcsList, "⑬ UCS：它从哪来",
                "官方 v8.2.1 全表：82 个一级 / 753 个二级。识别只读文件名，不会改、不会写你的文件。\n" +
                "手填的分类优先，其次才按文件名推断。",
                () => ShowSidePane("ucs")),

            new TourStep(() => ContentArea, "⑭ UCS：批量分类与交付",
                "选中素材右键：整个文件夹设 UCS 分类 / 按文件夹推断；\n" +
                "交付时用「导出 UCS 清单（CSV）」「按 UCS 重命名…（可撤销）」「把 UCS 写进 iXML」（写前自动备份）。",
                () => ShowSidePane("ucs")),

            new TourStep(() => SideFavTab, "⑮ 收藏：在哪",
                "收藏是跨库汇总：不管在哪个库、哪个文件夹，点过收藏的都聚在这里。",
                () => ShowSidePane("fav")),

            new TourStep(() => SideFavTab, "⑯ 收藏：怎么加",
                "卡片上的爱心已经去掉了，现在有两种加法：右键「收藏到」→「我的收藏」，或右栏详细信息里的「收藏」按钮。",
                () => ShowSidePane("fav")),
            new TourStep(() => ContentArea, "⑭ 卡片：悬停即试听",
                "鼠标停在卡片上就开始循环播放（设置里可关）；移开就停。",
                () => { ShowSidePane("nav", save: false); LoadAllView(); }),

            new TourStep(() => ContentArea, "⑮ 卡片：单击 = 选中",
                "单击卡片选中它，右栏会显示这条的详细信息；Ctrl / Shift 点可以多选。"),

            new TourStep(() => ContentArea, "⑯ 卡片：星标评分",
                "卡片右上角那排星星，点第几颗就是几分；再点同一颗可以往回降。"),

            new TourStep(() => ContentArea, "⑰ 卡片：＋ 标签",
                "卡片底部「＋ 标签」点一下就能给这条打标签（也可以把右栏的标签胶囊拖到卡片上）。"),

            new TourStep(() => ContentArea, "⑱ 卡片：波形拖播放头",
                "在卡片波形上按住左右拖 = 拖动播放位置；试听时播放头会高亮。"),

            new TourStep(() => ContentArea, "⑲ 右键菜单：批量操作全在这",
                "加群组 / 收藏到 / 评分 / 音频处理 / 收集到文件夹 / 翻译元数据 /\nUCS 清单·重命名·写 iXML / 复制文件·路径 / 批量重命名 / 导出。"),

            // ── 右栏：详细信息 ─────────────────────────────────
            new TourStep(() => DetailTabInfoBtn, "⑳ 右栏：三个页签",
                "详细信息 / 标签 / 音频处理，点页签切换；右栏宽度可以拖，右下角方块按钮（Ctrl+D）可以收起。",
                () => TourPrepareDetail("info")),

            new TourStep(() => DetailWave, "㉑ 右栏波形：划选区",
                "在波形上按住拖 = 划一段；松手后只循环这一段。",
                () => TourPrepareDetail("info")),

            new TourStep(() => DetailSelRow, "㉒ 入点 / 出点",
                "按 I 标入点、O 标出点、X 清空，两头的框里会写出时间。\n选好之后可以直接按住波形上那段选区拖进 DAW，也可以用「导出选区」单独存成一个文件。",
                () => TourPrepareDetail("info")),

            new TourStep(() => DetailStars, "㉓ 右栏打分",
                "这里也能打分；和卡片上的星星是同一个分数。",
                () => TourPrepareDetail("info")),

            new TourStep(() => DetailFavBtn, "㉔ 右栏收藏",
                "点「收藏 / 取消收藏」把这条加进收藏页。",
                () => TourPrepareDetail("info")),

            new TourStep(() => DetailUcsCat, "㉕ 手填 UCS 分类",
                "一级下拉 + 二级下拉（官方全表）；只写索引库，不动文件。选「（按文件名）」交回自动识别。",
                () => TourPrepareUcsRow(), () => DetailUcsSub),

            new TourStep(() => DetailDesc, "㉖ 描述",
                "自己写一句话说明，存在索引库里；也能参与搜索。",
                () => TourPrepareDetail("info")),

            // ── 右栏：标签 ─────────────────────────────────────
            new TourStep(() => TagPalette, "㉗ 标签：调色板",
                "这一排是新建标签时用的颜色。「＋」可以填 #RRGGBB 或 R,G,B；右键色块可以删掉它，整排会记住。",
                () => TourPrepareDetail("tags")),

            new TourStep(() => TagGroupList, "㉘ 标签：分组框",
                "每个分组一个框：点分组名折叠 / 展开，＋ 在组里新建标签，右键分组可以改名 / 删除，按住分组名拖动可排序。",
                () => TourPrepareDetail("tags")),

            new TourStep(() => TagGroupList, "㉙ 标签：打标",
                "选中音效后点胶囊 = 打上（再点一次去掉）；Ctrl 多选可以一起打。已经打上的胶囊会亮。",
                () => TourPrepareDetail("tags")),

            new TourStep(() => TagGroupList, "㉚ 标签：右键管理",
                "右键胶囊：颜色 / 移到分组 / 改名 / 删除；颜色菜单和文件夹取色是同一套（色块 + 中文名 + 打勾）。",
                () => TourPrepareDetail("tags")),

            new TourStep(() => TagFilterBtn, "㉛ 标签：筛选",
                "点亮它，再点任意标签 = 中间立刻筛出带这个标签的音效；再点一次退出筛选模式。",
                () => TourPrepareDetail("tags")),

            // ── 右栏：效果台（音频处理页已并入这里）────────────
            new TourStep(() => DetailTabFxBtn, "㉜ 效果台：总览",
                "两条链：监听链只影响试听、导出链才烘进文件。预设下拉可以一键套场景（远处/大厅/电话…）。",
                () => TourPrepareDetail("fx")),

            new TourStep(() => FxExportPanel, "㉝ 加块与排序",
                "「＋ 块」挑效果；按住卡片标题栏可以拖动换顺序，右上角 ↑↓ 也行。顺序会改变音色。",
                () => TourPrepareDetail("fx")),

            new TourStep(() => FxExportPanel, "㉞ 图形界面",
                "均衡是曲线（拖节点改频率/增益、滚轮改 Q）；压缩是传输曲线；失真看塑形曲线；滤波拖两条截止线。",
                () => TourPrepareDetail("fx")),

            new TourStep(() => FxExportPanel, "㉟ 旋钮与试听",
                "数值都用旋钮：上下拖改值、Shift 精调、滚轮步进、双击或右键回默认。改完松手会自动重渲试听。",
                () => TourPrepareDetail("fx")),

            new TourStep(() => FxExportPanel, "㊱ A/B 与导出",
                "「存为 A / B」两套方案来回切；满意后「导出处理后的文件…」得到 24-bit WAV。",
                () => TourPrepareDetail("fx")),


            // ── 播放条 ─────────────────────────────────────────
            new TourStep(() => PlayBtn, "㊲ 播放 / 暂停",
                "点它或按空格播放当前选中条；再点暂停。"),

            new TourStep(() => PlayerProgress, "㊳ 播放进度",
                "显示当前播放位置，拖它可以跳转。"),

            new TourStep(() => SemanticPill, "㊴ 语义索引（按意思找）",
                "它把每条素材听一遍，记成一组「音色指纹」，之后就能按意思找：右键「找相似（语义）…」，\n" +
                "或在搜索框写 ~玻璃碎 回车。\n\n" +
                "刚装好是「待建立」，不会自己开跑 —— 点一下就开始；播放音频、你正在操作、电池低时它会自动让路。\n" +
                "右键还能选「仅新导入 / 全量后台 / 关掉」和三档强度。"),

            new TourStep(() => LoopPill, "㊵ 循环模式",
                "三种：整段循环 / 智能循环（自动跳过首尾的静音，接得更干净）/ 单次播放。"),

            new TourStep(() => NormPill, "㊶ 响度归一化",
                "按 LUFS 把不同素材拉到接近的响度再试听——只影响试听，不改文件。"),

            new TourStep(() => VolTrack, "㊷ 试听音量",
                "拖这条滑条调音量。"),

            new TourStep(() => DevicePill, "㊸ 输出设备",
                "多声卡 / 监听音箱时在这里切换输出设备。"),

            new TourStep(() => DetailToggleBtn, "㊹ 收起 / 展开右栏",
                "点它或按 Ctrl+D；收起后主列表会自动补宽。"),

            // ── 设置 ───────────────────────────────────────────
            new TourStep(() => SettingsBtn, "㊺ 设置",
                "外观（深浅色 / 主色 / 透明度 / 圆角）、界面尺寸（缩放·行高·卡片·四区字号·字体）、\n" +
                "检查更新（自带更新源，点一下就行）、数据与日志（诊断包 / 重建索引 / 便携模式）。\n\n" +
                "完整说明见软件目录下的《使用说明书.md》。"),
        };
    }

    private void MaybeStartOnboarding()
    {
        if (_store.Onboarded) return;
        StartOnboarding();
    }

    /// <summary>从头开始（首次启动或设置里手动重看）。</summary>
    public void StartOnboarding()
    {
        if (_onboardSteps.Length == 0) InitOnboarding();
        _onboardIndex = 0;
        OnboardLayer.Visibility = Visibility.Visible;
        ShowOnboardStep();
    }

    private void ShowOnboardStep()
    {
        if (_onboardIndex < 0 || _onboardIndex >= _onboardSteps.Length) { EndOnboarding(); return; }

        var step = _onboardSteps[_onboardIndex];

        // 右栏那几步要先把它所在的面板/页签准备好，否则高亮不到
        try { step.Prepare?.Invoke(); } catch { }
        UpdateLayout();

        OnboardTitle.Text = step.Title;
        OnboardBody.Text = step.Body;
        OnboardStep.Text = $"{_onboardIndex + 1} / {_onboardSteps.Length}";
        OnboardNextText.Text = _onboardIndex == _onboardSteps.Length - 1 ? "完成" : "下一步";
        OnboardPrev.Visibility = _onboardIndex == 0 ? Visibility.Collapsed : Visibility.Visible;

        LayoutSpotlight(step.Target(), step.Target2?.Invoke());
    }

    /// <summary>把目标区域以外的部分压暗，并在目标周围画一圈强调色。</summary>
    private void LayoutSpotlight(FrameworkElement? target, FrameworkElement? target2 = null)
    {
        // v1.0.4.5：走补间版（聚光框从上一处滑到下一处，不再每步清空重画）
        // target2 非空时取并集（例：手填 UCS 的一级 + 二级下拉一起框住）
        LayoutSpotlightTweened(target, target2);
    }


    private void EndOnboarding()
    {
        OnboardLayer.Visibility = Visibility.Collapsed;
        SpotCanvas.Children.Clear();
        if (_store.Onboarded) return;
        _store.Onboarded = true;
        _store.Save();
    }

    private void OnboardNext_Click(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        _onboardIndex++;
        if (_onboardIndex >= _onboardSteps.Length) EndOnboarding();
        else ShowOnboardStep();
    }

    private void OnboardPrev_Click(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (_onboardIndex == 0) return;
        _onboardIndex--;
        ShowOnboardStep();
    }

    private void OnboardSkip_Click(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        EndOnboarding();
    }
}