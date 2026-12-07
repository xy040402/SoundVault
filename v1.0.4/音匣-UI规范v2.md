# 音匣 SoundVault · UI 规范 v2（可执行版）

> **这份文档是给"改代码的会话"看的执行规格**，不是审美说明。
> 目标：把"看着不规范"变成"编译器和我都拦得住"。
> 适用代码：`D:\deepseek harness workspace\SoundVault\v1.0.4\v1.0.4.4\src\SoundVault.App`（WPF .NET 10）
> 定稿日期：2026-12-04（已按 **1.0.4.4** 复核）
>
> **1.0.4.3 → 1.0.4.4 的实际变化（已核对）**
> - 删除：`Vst3/Vst3Module.cs`、`Vst3Native.cs`、`Vst3Scanner.cs`、`Vst3ScanProbe.cs`（死代码，§10 那条"删死代码"已做）
> - 新增：`Services/AudioFingerprint.cs`（319 行，音频指纹 v2）、`MainWindow.Similar.cs`（250 行，相似搜索）
> - **UI 层零改动**：19 XAML + 146 C#，字号 17 种、Margin 121 种、写死颜色 52 处、18 个内联按钮模板、9 处靠左按钮行 —— 与 1.0.4.3 **完全一致**，且行号未变。所以本规范所有数字与行号可以直接用。

---

## 0. 执行协议（先读，违反即返工）

1. **一次只做一批**（§8 的 B0…B6）。做完一批 → 跑检查脚本 → 输出报告 → **停下等确认**。不许连做两批。
2. **不许顺手改没点名的文件**。发现的其它问题写进报告末尾「顺手发现」列表，不要动手。
3. **每批必须保证**：`dotnet build` 通过、程序能启动、现有功能不回归。
4. **不许自己发明新值**。§3 的 token 表里没有的尺寸/字号/颜色，一律不允许出现在业务代码里；确实需要新值 → 写进报告，由人决定后加进 token 表。
5. **不许复制第三方软件（SoundSeeker）的代码**。本规格只借用"尺度与规则"，所有实现必须自己写。
6. 改完每批，报告格式固定：
   ```
   【批次 Bn】改动文件：…
   验收项逐条自测结果：…
   检查脚本输出：…
   顺手发现（未动）：…
   回退方式：…
   ```

---

## 1. 现状基线（不要重复造轮子）

### 1.1 你已经有的东西（要在其上扩展，别另起一套）

| 类别 | 位置 | 已有内容 |
|---|---|---|
| 颜色 token | `Themes/Dark.xaml` / `Themes/Light.xaml`（35 个 `SolidColorBrush`） | `WindowBg` `PanelBg` `PanelBorder` `CardBg` `CardHover` `CardBorder` `HoverBg` `MenuBg` `OverlayBg` `OverlayBorder` `SearchBg` `ToolbarBg` `PanelAltBg` `Divider` `ScrollThumb` `WindowEdge` `TextPrimary` `TextSecondary` `TextTertiary` `Accent` `AccentSoft` `AccentBorder` `AccentSoftHover` `OnAccent` `OnPill` `Wave` `WavePlayed` `Playhead` `WavePlate` `Danger` `WarnBg` `OnWarn` `ShadowColor` `AmbientA/B/C` `PlayDotBg` `CardActiveBg` |
| 圆角 | 同上 | `R6` `R7` `R8` `R9` `R10` `R12`（`CornerRadius` 资源） |
| 分区字号 | `App.xaml` | `FontSide` 11.5 · `FontCard` 13 · `FontCardMeta` 10 · `FontList` 11.5 · `FontListMeta` 10 · `FontDetail` 11.5 · `FontDetailSmall` 10.5 |
| 尺寸 | `App.xaml` | `RowHeight` 46 · `CardHeight` 156 · `CardCellHeight` 170 |
| 主色派生 | `Services/AccentTheme.cs` | 基色 → `Accent` / `AccentSoft`(α0x24) / `AccentBorder`(α0x80) / `AccentSoftHover`(α0x3A) / `OnAccent`（按 Rec.709 亮度 >0.55 用深字）/ `WavePlayed` / `AmbientA` |
| 已有组件样式 | `App.xaml` | 隐式 `CheckBox`、隐式 `ScrollBar`、隐式 `ComboBox`/`ComboBoxItem`、`ThemedComboToggle`、`DialogGhostBtn`、`DialogPrimaryBtn`、`ThinSlider` |
| 表面派生 | `Services/SurfaceTheme.cs` | 面板透明度/圆角缩放 |

**结论：颜色层、主色派生、部分组件已经是"系统"了。缺的是尺寸层（字号/间距/时长）的统一来源 + 组件收敛 + 落地检查。**

### 1.2 必须消灭的数字（2026-12-04 扫描 `src/`，19 XAML + 148 C#）

| 维度 | 现状 | 目标 |
|---|---|---|
| 字号字面量 | **17 种**（8 / 8.5 / 9 / 9.5 / 10 / 10.5 / 11 / 11.5 / 12 / 13 / 14 / 14.5 / 15 / 17 …），C# 里另有 22 处 | **0 处字面量**，全部走 §3.1 的 9 个 token |
| Margin 组合 | **121 种**；落在 4 的倍数上仅 **69%** | 白名单 **≤20 种**（§3.3），>95% 落 4px 网格 |
| Padding 组合 | **39 种** | 白名单 **≤10 种** |
| 圆角字面量 | **12 种**（1/2/3/4/5/6/7/8/13/14/6,6,0,0/7,7,0,0） | **0 处字面量**，只用 `R2/R4/R6/R8/R10/R12` |
| 写死颜色 | XAML **52 处 / 21 色值** + C# `Color.From*` **60 处** | **0 处** |
| 按钮实现 | **33 种**（18 个内联 `ControlTemplate` + 15 个具名样式） | **4 档**（§5.1） |
| 同行多控件容器 | 横向 `StackPanel` + 按钮 + 无对齐 **9 处** | **0 处**（工具栏图标簇白名单除外，§6.1） |
| `TextTrimming` 覆盖 | 426 个 TextBlock 里只有 **24 个（6%）** | 默认开启（§7.1） |
| 动效时长 | XAML 里 `Duration=` **0 处**（动画全在 C# 各写各的） | 4 档常量（§3.5） |

> **复核记录（2026-12-04，对 1.0.4.4）**：以上 9 项指标与 1.0.4.3 逐项一致；`scan-button-rows.py` 的 9 处"靠左按钮行"行号也未变（见 §6.1）。唯一变化是删了 `Vst3/` 4 个文件、加了 `AudioFingerprint.cs` + `MainWindow.Similar.cs`（不涉及 XAML 样式）。
> 后续若代码已改动，先重跑 `ui-audit.py <仓库src路径>` 取新数，再对照 §3 执行。

---

## 2. 唯一来源架构（B0 批要建的东西）

### 2.1 文件与合并顺序

```
Themes/
  Metrics.xaml      ← 新建：尺寸 / 字号 / 间距 / 圆角别名 / 时长（与皮肤无关）
  Dark.xaml         ← 已有：只放颜色（皮肤 A）
  Light.xaml        ← 已有：只放颜色（皮肤 B）
  Components.xaml   ← 新建：所有控件样式与模板（只引用 token，不写死值）
Services/
  Motion.cs         ← 新建：时长常量 + 关键帧补间工厂
  ZLayers.cs        ← 新建：自绘层序号（唯一来源）
App.xaml            ← 合并顺序必须是：Metrics → Dark(或 Light) → Components
```

```xml
<!-- App.xaml 的 MergedDictionaries 改成这个顺序，顺序不能错 -->
<ResourceDictionary.MergedDictionaries>
    <ResourceDictionary Source="Themes/Metrics.xaml"/>
    <ResourceDictionary Source="Themes/Dark.xaml"/>       <!-- 切主题时整体替换这一条 -->
    <ResourceDictionary Source="Themes/Components.xaml"/>
</ResourceDictionary.MergedDictionaries>
```

**硬规则**：业务 XAML / C# 里出现下面任何一种，都算违规 ——
`FontSize="数字"`、`CornerRadius="数字"`、`Margin="自由写"`（不在 §3.3 白名单）、`Background="#..."`、`Foreground="#..."`、`Width="数字"`（按钮类）、`Duration="0:0:0.x"`。

### 2.2 `Themes/Metrics.xaml`（完整，可直接落地）

```xml
<ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                    xmlns:sys="clr-namespace:System;assembly=System.Runtime">

    <!-- ============ 一、字号阶梯（9 个 token，禁止字面量） ============ -->
    <!-- 语义：10 角标/微元数据 · 10.5 详情小字 · 11.5 正文次级 · 13 正文/卡片主值
             14 输入值/弹窗标题 · 16 分区标题 · 18 页面大标题 · 22 页级标题 -->
    <sys:Double x:Key="FontCardMeta">10</sys:Double>       <!-- 已有键，保留 -->
    <sys:Double x:Key="FontListMeta">10</sys:Double>       <!-- 已有键，保留 -->
    <sys:Double x:Key="FontDetailSmall">10.5</sys:Double>  <!-- 已有键，保留 -->
    <sys:Double x:Key="FontSide">11.5</sys:Double>         <!-- 已有键，保留 -->
    <sys:Double x:Key="FontList">11.5</sys:Double>         <!-- 已有键，保留 -->
    <sys:Double x:Key="FontDetail">11.5</sys:Double>       <!-- 已有键，保留 -->
    <sys:Double x:Key="FontCard">13</sys:Double>           <!-- 已有键，保留 -->
    <sys:Double x:Key="FontInput">14</sys:Double>          <!-- 新增：输入值 / 弹窗标题 -->
    <sys:Double x:Key="FontSection">16</sys:Double>        <!-- 新增：分区标题 -->
    <sys:Double x:Key="FontTitle">18</sys:Double>          <!-- 新增：页面/弹窗大标题 -->
    <sys:Double x:Key="FontPage">22</sys:Double>           <!-- 新增：页级标题（极少用） -->

    <!-- 行高（只有 4 档）：正文 20 / 紧凑 18 / 卡片 22 / 段落 24 -->
    <sys:Double x:Key="LineBody">20</sys:Double>
    <sys:Double x:Key="LineTight">18</sys:Double>
    <sys:Double x:Key="LineCard">22</sys:Double>
    <sys:Double x:Key="LinePara">24</sys:Double>

    <!-- ============ 二、间距阶梯（4px 基线，5 档 + 2 个半档） ============ -->
    <sys:Double x:Key="S1">4</sys:Double>
    <sys:Double x:Key="S2">8</sys:Double>
    <sys:Double x:Key="S3">12</sys:Double>
    <sys:Double x:Key="S4">16</sys:Double>
    <sys:Double x:Key="S5">20</sys:Double>
    <sys:Double x:Key="S6">24</sys:Double>
    <sys:Double x:Key="S7">2</sys:Double>   <!-- 半档：图标与文字之间的微距 -->

    <!-- 常用 Thickness 预设（业务里优先用这些，而不是手写四元组） -->
    <Thickness x:Key="Pad.Btn">12,0</Thickness>
    <Thickness x:Key="Pad.BtnIcon">0</Thickness>
    <Thickness x:Key="Pad.Input">10,0</Thickness>
    <Thickness x:Key="Pad.Card">12</Thickness>
    <Thickness x:Key="Pad.Panel">16</Thickness>
    <Thickness x:Key="Pad.Dialog">24</Thickness>
    <Thickness x:Key="Pad.Row">8,0</Thickness>
    <Thickness x:Key="Pad.SideRow">8,0</Thickness>
    <Thickness x:Key="Gap.H">8,0,0,0</Thickness>     <!-- 水平间隔 8 -->
    <Thickness x:Key="Gap.H2">0,0,8,0</Thickness>    <!-- 水平间隔 8（右侧） -->
    <Thickness x:Key="Stack.12">0,12,0,0</Thickness> <!-- 垂直堆叠 12 -->
    <Thickness x:Key="Stack.16">0,16,0,0</Thickness>
    <Thickness x:Key="Stack.20">0,20,0,0</Thickness>

    <!-- ============ 三、圆角阶梯（6 级；R6–R12 已有，补 R2/R4） ============ -->
    <CornerRadius x:Key="R2">2</CornerRadius>
    <CornerRadius x:Key="R4">4</CornerRadius>
    <!-- R6 / R7 / R8 / R9 / R10 / R12 已在 Dark.xaml 定义，保留不动 -->
    <!-- 用法：kbd/进度内芯=R2 · 小方块/胶囊头=R4 · 输入框/页内按钮=R6
             · 面板/下拉=R8 · 大面板=R10 · 弹窗/大卡片=R12 · 圆形=高度/2 -->

    <!-- ============ 四、控件高度（只有 4 档） ============ -->
    <sys:Double x:Key="H.Control">26</sys:Double>   <!-- 页内小控件：按钮/下拉/开关 -->
    <sys:Double x:Key="H.Field">28</sys:Double>     <!-- 输入框 / 页内主按钮 -->
    <sys:Double x:Key="H.Dialog">30</sys:Double>    <!-- 弹窗按钮 -->
    <sys:Double x:Key="H.Row">32</sys:Double>       <!-- 列表行（4×8） -->
    <!-- ⚠️ 补：勾选框行高、滑块轨道容器最小高度也是 26 —— 见 §13.1（2026-12-05 实测后补） -->

    <!-- ============ 五、动效时长（4 档） ============ -->
    <Duration x:Key="Dur.Fast">0:0:0.15</Duration>  <!-- hover / 底色 -->
    <Duration x:Key="Dur.Base">0:0:0.2</Duration>   <!-- 浮层淡入 / 提示进出 -->
    <Duration x:Key="Dur.Slow">0:0:0.32</Duration>  <!-- 面板滑入 / 引导环 -->
    <Duration x:Key="Dur.Slower">0:0:0.45</Duration><!-- 整块布局让位 -->

    <!-- ============ 六、阴影（3 档，暗色全为 none） ============ -->
    <DropShadowEffect x:Key="Shadow.Float"  BlurRadius="16" ShadowDepth="4" Direction="270" Opacity="0.28" Color="Black"/>
    <DropShadowEffect x:Key="Shadow.Popup"  BlurRadius="24" ShadowDepth="8" Direction="270" Opacity="0.4"  Color="Black"/>
    <DropShadowEffect x:Key="Shadow.Dialog" BlurRadius="32" ShadowDepth="10" Direction="270" Opacity="0.5" Color="Black"/>
</ResourceDictionary>
```

> ⚠️ `DropShadowEffect` 不能加 `x:Shared="False"` 之外的复用限制，且**不可 Frozen 后改**；若同一 Effect 实例被多处引用导致报错，改成每处用 `{DynamicResource Shadow.Popup}` 即可。

### 2.3 `Services/Motion.cs`（完整）

```csharp
using System;
using System.Windows;
using System.Windows.Media.Animation;

namespace SoundVault.App.Services;

/// <summary>
/// 动效唯一来源：4 档时长 + 一条标准曲线。
/// 标准曲线 = cubic-bezier(0.4, 0, 0.2, 1)（物料标准曲线），
/// 在 WPF 里用 KeySpline(0.4, 0, 0.2, 1) 精确等价，不是近似。
/// 系统关闭"动画效果"时（ClientAreaAnimation=false）全部降级为直接赋值。
/// </summary>
public static class Motion
{
    public static readonly TimeSpan Fast   = TimeSpan.FromMilliseconds(150);
    public static readonly TimeSpan Base   = TimeSpan.FromMilliseconds(200);
    public static readonly TimeSpan Slow   = TimeSpan.FromMilliseconds(320);
    public static readonly TimeSpan Slower = TimeSpan.FromMilliseconds(450);

    private static readonly KeySpline Standard = new(0.4, 0, 0.2, 1);

    public static bool Enabled => SystemParameters.ClientAreaAnimation;

    /// <summary>把任意 double 依赖属性补间到目标值（走标准曲线）。</summary>
    public static void Tween(Animatable target, DependencyProperty prop, double to, TimeSpan? dur = null)
    {
        if (!Enabled)
        {
            target.BeginAnimation(prop, null);
            target.SetValue(prop, to);
            return;
        }
        var d = dur ?? Base;
        var anim = new DoubleAnimationUsingKeyFrames { Duration = d, FillBehavior = FillBehavior.HoldEnd };
        anim.KeyFrames.Add(new SplineDoubleKeyFrame(to, d, Standard));
        target.BeginAnimation(prop, anim);
    }

    /// <summary>透明度淡入/淡出。</summary>
    public static void Fade(UIElement el, double to, TimeSpan? dur = null)
    {
        if (!Enabled) { el.BeginAnimation(UIElement.OpacityProperty, null); el.Opacity = to; return; }
        var d = dur ?? Base;
        var anim = new DoubleAnimationUsingKeyFrames { Duration = d, FillBehavior = FillBehavior.HoldEnd };
        anim.KeyFrames.Add(new SplineDoubleKeyFrame(to, d, Standard));
        el.BeginAnimation(UIElement.OpacityProperty, anim);
    }
}
```

### 2.4 `Services/ZLayers.cs`

```csharp
namespace SoundVault.App.Services;

/// 自绘层序号唯一来源（Panel.ZIndex 只允许用这些常量）
public static class ZLayers
{
    public const int Inline      = 1;      // 行内浮起元素
    public const int Floating    = 10;     // 悬浮按钮
    public const int Dropdown    = 100;    // 下拉 / 右键菜单
    public const int DragGhost   = 900;    // 拖拽预览 / 落点提示
    public const int Modal       = 1000;   // 模态遮罩
    public const int Toast       = 5000;   // toast
    public const int Hint        = 9500;   // 引导提示气泡
    public const int Spotlight   = 99999;  // 新手引导聚光灯
}
```

---

## 3. Token 表（唯一数值来源）

### 3.1 字号（9 个 token，字面量 = 0）

| token | px | 用在哪 | 字重 |
|---|---|---|---|
| `FontCardMeta` / `FontListMeta` | 10 | 角标、微元数据、波形读数、状态指示 | 400 |
| `FontDetailSmall` | 10.5 | 详情栏小字、次级说明 | 400 |
| `FontSide` / `FontList` / `FontDetail` | 11.5 | 侧栏、列表、详情正文 | 400/500 |
| `FontCard` | 13 | 卡片主值、正文基准 | 400/500 |
| `FontInput` | 14 | 输入值、弹窗标题 | 400/600 |
| `FontSection` | 16 | 分区标题 | 600 |
| `FontTitle` | 18 | 页面/弹窗大标题 | 600 |
| `FontPage` | 22 | 页级标题（极少） | 600/700 |

**字重只用 4 档**：400 正文值 / 500 按钮与标签 / 600 标题与选中 / 700 仅品牌与超大数字。

**旧值 → 新 token 映射（改代码时照这张表替换）**

| 旧字面量 | 改成 |
|---|---|
| 8 / 8.5 / 9 / 9.5 / 10 | `FontCardMeta`（10） |
| 10.5 | `FontDetailSmall` |
| 11 / 11.5 | `FontSide`（11.5） |
| 12 / 12.5 / 13 | `FontCard`（13） |
| 13.5 / 14 / 14.5 / 15 | `FontInput`（14） |
| 17 | `FontSection`（16）；若是弹窗大标题用 `FontTitle`（18） |

> 注意：`FontSide/FontList/FontDetail` 是**分区字号**（设置里可调），保持独立键名，别合并成一个 —— 那是你的功能优势。

### 3.2 行高（4 档）

| token | px | 用在哪 |
|---|---|---|
| `LineTight` | 18 | 单行列表、紧凑行 |
| `LineBody` | 20 | 正文默认 |
| `LineCard` | 22 | 卡片标题 |
| `LinePara` | 24 | 段落说明、空状态描述 |

### 3.3 间距：**白名单**（只允许这 20 种 Margin 组合）

4px 基线。业务里只能出现下表组合（Left,Top,Right,Bottom）：

| 用途 | Margin | 说明 |
|---|---|---|
| 无 | `0` | 默认 |
| 顶部微距 | `0,2,0,0` | 图标下沿 |
| 顶部小距 | `0,4,0,0` | 紧邻元素 |
| 顶部标准 | `0,8,0,0` | 段落间 |
| 顶部大距 | `0,12,0,0` | 区块内分组 |
| 顶部区块 | `0,16,0,0` | 卡片内大分组 |
| 顶部章节 | `0,20,0,0` | 卡片之间 |
| 底部标准 | `0,0,0,8` | 底部留白 |
| 右侧标准 | `0,0,8,0` | 水平按钮间隔 |
| 右侧小距 | `0,0,4,0` | 图标与文字 |
| 左侧缩进 | `8,0,0,0` | 子项缩进 |
| 左侧大缩进 | `16,0,0,0` | 二级子项 |
| 水平标准 | `8,0,8,0` | 行内左右留白 |
| 水平宽 | `12,0,12,0` | 面板左右 |
| 面板 | `12` | 面板内边距（四边） |
| 弹窗 | `24` | 弹窗体边距（四边） |
| 卡片内部 | `10,8,10,8` | 卡片文本区 |
| 行内 | `8,0` | 表格单元格 |
| 居中行 | `0,6,0,6` | 纵向居中微调 |
| 全距 | `16` | 大区块 |

**禁止**：`0,14,0,0`（不是 4 的倍数）、`6,0,0,0`、`0,10,0,0`、`22,18,22,16` 这类自由值 —— 改代码时按"最近的白名单项"替换（14→12 或 16，10→8 或 12，6→4 或 8）。

### 3.4 圆角（6 级）

| token | 值 | 用在哪 |
|---|---|---|
| `R2` | 2 | kbd、进度条内芯 |
| `R4` | 4 | 小方块（颜色块、复选框 14×14）、胶囊头 |
| `R6` | 6 | **主力**：输入框、页内按钮、下拉 |
| `R8` | 8 | 面板、toast、提示气泡、弹窗按钮 |
| `R10` | 10 | 大面板、悬浮条 |
| `R12` | 12 | 弹窗、大卡片、聚光灯环 |

旧值映射：`1→R2`、`2→R2`、`3→R4`、`4→R4`、`5→R6`、`7→R6`、`9→R10`、`13/14→R12`、`6,6,0,0 / 7,7,0,0`（单边圆角）→ 保留写法但数值取 `6` / `8`（`CornerRadius="6,6,0,0"` 里直接用字面量是允许的例外，因为 WPF 没有单边 token）。

### 3.5 动效（4 档 + 1 条曲线）

| 场景 | 时长 | 属性 |
|---|---|---|
| hover 底色 / 边框 / 图标变色 | `Dur.Fast` 150ms | background / border / foreground |
| 浮层淡入、提示气泡进出 | `Dur.Base` 200ms | opacity |
| 面板滑入、引导聚光灯环位移 | `Dur.Slow` 320ms | opacity / Canvas.Left·Top / Rect |
| 整块布局让位（详情栏展开） | `Dur.Slower` 450ms | width / translate |

曲线只有一条：`cubic-bezier(0.4, 0, 0.2, 1)`（`Motion.Standard`）。
**只允许对 `opacity / transform / 颜色 / Canvas.Left·Top` 做动画**；不要动画 `Height/Width/Margin`（唯一例外：引导遮罩）。

### 3.6 层级（9 层）

见 §2.4 `ZLayers`。业务里禁止出现裸数字 `Panel.ZIndex="99"`。

### 3.7 颜色派生规则（保持你已有的 `AccentTheme`，只补两条）

1. 交互色六件套必须全部从基色派生：`Accent` / `AccentSoft`(14%) / `AccentBorder`(50%) / `AccentSoftHover`(23%) / `OnAccent`（亮度判定）/ `WavePlayed`。**禁止手写新的 Accent 变体色**。
2. 语义色（`Danger` / `WarnBg` / `OnWarn`）跨主题锁死，不跟主色变。
3. **写死颜色清零**（当前 112 处）：`#FFC8D0DE`×11 → `TextSecondary`；`#FF1B2130`/`#FF2A3040` → `MenuBg`/`PanelBg`；`#FF8A93A6` → `TextTertiary`；`#FF22C55E`/`#FFFCA5A5` → `Danger` 或语义色；`#DDEDE9FF`/`#CCFFFFFF`/`#99FFFFFF` → `OverlayBorder`/`Divider`/`WindowEdge`。

---

## 4. 状态语法（5 条，全站统一）

| 状态 | 唯一表达方式 | 禁止 |
|---|---|---|
| **hover** | 只改 `Background`（→ `HoverBg` 或 `CardHover`）；必要时改 `Foreground` | 改 padding/border/位置/尺寸；加阴影 |
| **selected** | 2px 内描边轨道：`BorderBrush=Accent` + `BorderThickness=2`，或 `Background=AccentSoft` | 加粗边框（会撑大 2px，破坏对齐）；改字号 |
| **focus** | 仅键盘：`IsKeyboardFocused` 时显示 2px `Accent` 环（`Margin="-3"` 的外扩 Border）；输入框只改 `BorderBrush` | 鼠标点击也显示焦点环；用 `IsFocused`（鼠标也会触发） |
| **disabled** | `Opacity=0.45` + `Cursor=Arrow` | 改灰颜色、加删除线 |
| **drag-target** | 落点用 2px `Accent` 竖线/描边，拖动源 `Opacity=0.35` | 缩放动画、颜色闪烁 |

**焦点环模板片段（所有自绘控件共用）**

```xml
<Border x:Name="ring" CornerRadius="{TemplateBinding CornerRadius}"
        BorderBrush="{DynamicResource Accent}" BorderThickness="2"
        Margin="-3" Visibility="Collapsed" IsHitTestVisible="False"/>
<!-- 触发器 -->
<Trigger Property="IsKeyboardFocused" Value="True">
    <Setter TargetName="ring" Property="Visibility" Value="Visible"/>
</Trigger>
```

---

## 5. 组件矩阵

> 每个组件给出：**样式 key / 尺寸 / 内边距 / 圆角 / 状态 / 替代掉哪些旧写法**。
> 表格里没列的组件，先沿用现有样式，B5 批再补。

### 5.1 按钮（4 档，替代 33 种）

| key | 高度 | 内边距 | 圆角 | 背景 | 文字 | 用在哪 | 替代掉 |
|---|---|---|---|---|---|---|---|
| `BtnPrimary` | 28（弹窗 30） | 12,0 | R6（弹窗 R8） | `Accent` | `OnAccent` | 主操作，一行只放一个，放最右 | `DialogPrimaryBtn`、`PrimaryBtn`、`BtnPrimary`(旧同名) |
| `BtnGhost` | 28（弹窗 30） | 12,0 | R6（弹窗 R8） | 透明 + 1px `PanelBorder` | `TextPrimary` | 次操作（取消/返回） | `DialogGhostBtn`、`GhostBtn`、`BtnGhost`(旧) |
| `BtnText` | 24 | 8,0 | R6 | 透明 | `TextSecondary` | 行内文字按钮（详情栏、链接式） | `BtnText`、`CrumbBtn`、`Btn` |
| `BtnIcon` | 26×26 | 0 | R6 | 透明 | `TextSecondary` | 图标按钮（工具栏、面板头） | `IconBtn`、`CloseBtn`、`PlainTabButton` |

统一行为（写进模板，业务层不再各写）：
- hover：`Background` → `HoverBg`（Primary 用 `AccentSoftHover`）
- pressed：`Opacity 0.72`
- disabled：`Opacity 0.45` + `Cursor=Arrow`
- focus：键盘 2px 环
- **不写 `Width`**，用 `MinWidth`（Primary/Ghost 72，Text 56，Icon 26）

```xml
<!-- Components.xaml：按钮基类 + 4 档，直接落地 -->
<Style x:Key="Btn.Base" TargetType="Button">
    <Setter Property="Height" Value="{DynamicResource H.Field}"/>
    <Setter Property="MinWidth" Value="72"/>
    <Setter Property="Padding" Value="{DynamicResource Pad.Btn}"/>
    <Setter Property="FontSize" Value="{DynamicResource FontCard}"/>
    <Setter Property="FontWeight" Value="500"/>
    <Setter Property="Cursor" Value="Hand"/>
    <Setter Property="FocusVisualStyle" Value="{x:Null}"/>
    <Setter Property="Foreground" Value="{DynamicResource TextPrimary}"/>
    <Setter Property="Background" Value="Transparent"/>
    <Setter Property="BorderBrush" Value="{DynamicResource PanelBorder}"/>
    <Setter Property="BorderThickness" Value="1"/>
    <Setter Property="Template">
        <Setter.Value>
            <ControlTemplate TargetType="Button">
                <Grid>
                    <Border x:Name="bd" CornerRadius="{DynamicResource R6}"
                            Background="{TemplateBinding Background}"
                            BorderBrush="{TemplateBinding BorderBrush}"
                            BorderThickness="{TemplateBinding BorderThickness}"
                            Padding="{TemplateBinding Padding}">
                        <ContentPresenter HorizontalAlignment="Center" VerticalAlignment="Center"/>
                    </Border>
                    <Border x:Name="ring" CornerRadius="{DynamicResource R6}" Margin="-3"
                            BorderBrush="{DynamicResource Accent}" BorderThickness="2"
                            Visibility="Collapsed" IsHitTestVisible="False"/>
                </Grid>
                <ControlTemplate.Triggers>
                    <Trigger Property="IsMouseOver" Value="True">
                        <Setter TargetName="bd" Property="Background" Value="{DynamicResource HoverBg}"/>
                    </Trigger>
                    <Trigger Property="IsPressed" Value="True">
                        <Setter Property="Opacity" Value="0.72"/>
                    </Trigger>
                    <Trigger Property="IsKeyboardFocused" Value="True">
                        <Setter TargetName="ring" Property="Visibility" Value="Visible"/>
                    </Trigger>
                    <Trigger Property="IsEnabled" Value="False">
                        <Setter Property="Opacity" Value="0.45"/>
                        <Setter Property="Cursor" Value="Arrow"/>
                    </Trigger>
                </ControlTemplate.Triggers>
            </ControlTemplate>
        </Setter.Value>
    </Setter>
</Style>

<Style x:Key="BtnPrimary" TargetType="Button" BasedOn="{StaticResource Btn.Base}">
    <Setter Property="Background" Value="{DynamicResource Accent}"/>
    <Setter Property="Foreground" Value="{DynamicResource OnAccent}"/>
    <Setter Property="BorderThickness" Value="0"/>
</Style>

<Style x:Key="BtnGhost" TargetType="Button" BasedOn="{StaticResource Btn.Base}"/>

<Style x:Key="BtnText" TargetType="Button" BasedOn="{StaticResource Btn.Base}">
    <Setter Property="Height" Value="24"/>
    <Setter Property="MinWidth" Value="56"/>
    <Setter Property="Padding" Value="{DynamicResource Pad.Row}"/>
    <Setter Property="Foreground" Value="{DynamicResource TextSecondary}"/>
    <Setter Property="BorderThickness" Value="0"/>
</Style>

<Style x:Key="BtnIcon" TargetType="Button" BasedOn="{StaticResource Btn.Base}">
    <Setter Property="Width" Value="26"/>
    <Setter Property="Height" Value="26"/>
    <Setter Property="MinWidth" Value="0"/>
    <Setter Property="Padding" Value="0"/>
    <Setter Property="Foreground" Value="{DynamicResource TextSecondary}"/>
    <Setter Property="BorderThickness" Value="0"/>
</Style>

<!-- 弹窗里的按钮：高度 30 / 圆角 R8（在 Dialog 局部资源里覆盖即可） -->
<Style x:Key="Btn.Dialog" TargetType="Button" BasedOn="{StaticResource BtnGhost}">
    <Setter Property="Height" Value="{DynamicResource H.Dialog}"/>
</Style>
```

**迁移做法**：`App.xaml` 里原有的 `DialogGhostBtn` / `DialogPrimaryBtn` 改成 `BasedOn="{StaticResource BtnGhost}"` / `BtnPrimary` 的空壳（保留 key 名，避免 27 个 Dialog 全改），内联 18 个 `ControlTemplate` 逐个删除、改引用 `BtnPrimary/BtnGhost`。

### 5.2 输入框 / 下拉 / 复选 / 开关

| 组件 | 尺寸 | 圆角 | 状态 | 备注 |
|---|---|---|---|---|
| TextBox | H 28 | R6 | focus 只改 `BorderBrush=Accent` | 背景 `SearchBg`，边框 `PanelBorder`，文字 `TextPrimary` |
| ComboBox | H 28 | R6 | 浮层 `Shadow.Float` + `R8` | 你已有完整模板，只把写死的 `6` 改 `R6`、字号改 `FontCard` |
| CheckBox | 框 14×14 | R4 | 勾选填 `Accent`，勾 `OnAccent` | 你已有隐式样式，**删掉各 Dialog 里的 5 套副本** |
| ToggleButton/开关 | 36×20 | 胶囊 | 开=`Accent`，关=`PanelBorder` | 统一一个 key `Toggle.Switch` |
| Segmented（分段） | H 26 | R6 外层 | 选中 = `AccentSoft` + 文字 `TextPrimary` | 用 `UniformGrid Rows="1"` 等分 |

### 5.3 容器与浮层

| 组件 | 规格 |
|---|---|
| 面板 `Card` | `Background=CardBg`、`BorderBrush=CardBorder`、`BorderThickness=1`、`CornerRadius=R8`、`Padding={DynamicResource Pad.Card}` |
| 弹窗 `Dialog` | 宽度三档 **400 / 520 / 680**；`Padding=24`；`CornerRadius=R12`；`Shadow.Dialog`；标题 `FontTitle`/600；正文 `FontCard`/`LineBody`；底部按钮区见 §6.1 |
| 提示 `Tooltip` | 背景 `MenuBg`、边框 `CardBorder`、`R6`、`Padding=8,6`、字号 `FontDetailSmall`、`Shadow.Float` |
| 右键菜单 | `MenuBg`、`CardBorder`、`R8`、`Padding=4`、项高 28、项 `R4`、hover `HoverBg` |
| Toast | 底部居中、`R8`、`Padding=12,8`、`Shadow.Popup`、4 秒自动消失、**可点"撤销"** |
| 空状态 | 图标 42–48、标题 `FontSection`/600、描述 `FontCard`/`LinePara`/`TextSecondary`、**1–2 个动作按钮（BtnGhost/BtnPrimary）** |
| Skeleton | `PanelBg` 底 + `AccentSoft` 呼吸（1.4s ease-in-out infinite），圆角 `R4` |
| 进度条 | 高 4、`R2`、轨道 `PanelBg`、进度 `Accent`、**不确定态**用移动条（1.4s） |

---

## 6. 布局语义

### 6.1 一行多控件只有三种合法形态

| 形态 | 用在哪 | 容器 | 规则 |
|---|---|---|---|
| **等分 Split** | 两个同等重要的按钮（保存/取消、上一步/下一步） | `Grid` 两列 `*` + `8` + `*` | 按钮 `HorizontalAlignment="Stretch"`；gutter 用**列**，不用各自 Margin |
| **动作簇 End** | 对话框底部 | `Grid` 三列 `*` / `Auto` / `Auto` | 整簇靠右；主操作最右；间距 8 |
| **分段 Segmented** | tab / 模式切换 | 等分星号列 或 `UniformGrid Rows="1"` | 每段等宽；选中态同一条 2px 轨道 |

**必须改的 9 处**（横向 `StackPanel` + 按钮 + 未声明对齐）：
`MainWindow.xaml:1181 / 1193 / 1318 / 2118 / 2220`、`SettingsDialog.xaml:369 / 837`、`SetupWindow.xaml:232 / 249`

> ⚠️ **白名单**：`MainWindow.xaml:1193`（5 个图标按钮）是工具栏图标簇，**靠左是对的，不许改**。判断标准：一组 `BtnIcon` = 工具栏，保持靠左；出现 `BtnPrimary`/`BtnGhost` = 动作行，必须按上面三形态。

**等分模板**

```xml
<Grid Margin="{DynamicResource Stack.16}">
    <Grid.ColumnDefinitions>
        <ColumnDefinition Width="*"/>
        <ColumnDefinition Width="8"/>
        <ColumnDefinition Width="*"/>
    </Grid.ColumnDefinitions>
    <Button Grid.Column="0" Style="{StaticResource BtnGhost}"   Content="取消" HorizontalAlignment="Stretch"/>
    <Button Grid.Column="2" Style="{StaticResource BtnPrimary}" Content="保存" HorizontalAlignment="Stretch"/>
</Grid>
```

**动作簇模板**

```xml
<Grid Margin="{DynamicResource Stack.20}">
    <Grid.ColumnDefinitions>
        <ColumnDefinition Width="*"/>
        <ColumnDefinition Width="Auto"/>
        <ColumnDefinition Width="Auto"/>
    </Grid.ColumnDefinitions>
    <Button Grid.Column="1" Style="{StaticResource Btn.Dialog}" Content="取消" Margin="{DynamicResource Gap.H2}"/>
    <Button Grid.Column="2" Style="{StaticResource BtnPrimary}" Content="确定" MinWidth="72" Height="30"/>
</Grid>
```

**硬规则**：按钮类控件**不写 `Width`**（17 处现存，全部删掉改 `MinWidth`）。

### 6.2 表格 / 列表

- 行高固定 `H.Row` = 32（4×8）；卡片高 `CardHeight`=156、`CardCellHeight`=170 保持。
- 数值列（时长/采样率/声道/评分）**右对齐 + `Typography.NumeralAlignment="Tabular"`**。
- 空值统一 `—`，样式 `TextTertiary` + `Opacity=0.5`（不要留白）。
- 操作列**不省略**（`TextTrimming="None"`），其余文本列默认省略（§7.1）。

### 6.3 面板折叠

详情栏/侧栏展开收起时：
- 内容区宽度**固定**（用 `--detail-open-w` 等价物：`Width` 绑定到常量，不要随动画宽度重算），避免文字边收边换行（这是"网页抽屈感"的根源）。
- 折叠动画走 `Dur.Slower`，只动 `Width`/`TranslateTransform`，不同时动字号/内边距。

### 6.4 对话框三档尺寸

| 档 | 宽度 | 用在哪 |
|---|---|---|
| S | 400 | 确认框、输入框（InputDialog、MessageDialog） |
| M | 520 | 设置/导出/翻译（ExportDialog、TranslateDialog） |
| L | 680 | 批量操作/日志（BatchRenameDialog、LogExportDialog） |

统一结构：`标题(FontTitle) → 说明(FontCard, TextSecondary) → 内容 → 分隔线(Divider) → 动作簇(End)`。

---

## 7. 文本策略

### 7.1 截断（默认开启，例外显式声明）

在 `Components.xaml` 加**隐式 TextBlock 样式**：

```xml
<Style TargetType="TextBlock">
    <Setter Property="TextTrimming" Value="CharacterEllipsis"/>
    <Setter Property="TextWrapping" Value="NoWrap"/>
    <Setter Property="Foreground" Value="{DynamicResource TextPrimary}"/>
    <Setter Property="FontSize" Value="{DynamicResource FontCard}"/>
    <Setter Property="LineHeight" Value="{DynamicResource LineBody}"/>
</Style>
```

- 需要换行的地方显式写 `TextWrapping="Wrap"`（现状只有 45 个，B1 批补到该有的位置）。
- 长路径/URL 用 `TextWrapping="Wrap"` + `TextTrimming="None"`。
- 单行省略的地方**必须**给 `ToolTip`（内容同文本），否则用户看不到全名。

### 7.2 中文四条硬规则（沿用并强制）

1. 中文标签**禁止**在窄容器里自动换行成竖排 → `TextWrapping="NoWrap"` + 省略号。
2. 面板最小宽度用 `MinWidth`（不要 `Width`），避免中文被压到断字。
3. 中英混排时数字/英文用同字号（不要为英文单独调小一档）。
4. 中文文案的标点用全角（`，。：`），不要中英标点混用。

### 7.3 数字与单位

- 时长 `0:04.2`、采样率 `48 kHz`、位数 `24 bit` —— 全部 `Tabular` 数字。
- 数值列右对齐；单位与数值之间**一个空格**；单位用 `TextTertiary`。

### 7.4 相似搜索的展示规范（1.0.4.4 已有 `AudioFingerprint` + `MainWindow.Similar`）

`Services/AudioFingerprint.cs` 是**指纹（v2：24 个对数频段包络 + 高频重心 + 频谱平坦度 + 过零率 + 起音时间 + 瞬态密度 + 时长）**，不是模型。这很好——它天然"可解释"。展示时按下面三条做，才能在观感上追平商业软件：

| 规则 | 做法 | 理由 |
|---|---|---|
| **永远排在字面结果之后** | 相似结果单独一段，前面用分隔条 + 标题「**可能相关**：听起来像，但名字里没有这个词」 | 不能让相似结果混进精确结果里，否则用户会怀疑"这软件连名字都搜不准" |
| **分数必须可见** | 每条结果右侧显示相似度百分比或 `0.83` 小字（`FontCardMeta` + `TextTertiary`），hover 给 tooltip 说明"按频段轮廓 / 亮度 / 时长综合" | 商业软件（SoundSeeker）返回 `clap_score`/`text_score` 并展示；黑箱结果用户不信 |
| **可一键关闭** | 搜索框右侧或结果区头部给一个"相似"开关（`Toggle.Switch`），关闭后行为与今天完全一致 | 相似结果有噪声，专业用户必须能关 |

补充：
- 相似结果的卡片**不做渐变/特殊底色**（会显脏），只用副标题一行 `FontCardMeta`/`TextTertiary` 标注相似度。
- 相似度阈值不要写死在代码里 → 进设置（默认 0.55，范围 0.3–0.9），并在设置项下写一句"调高更严"。
- 相似搜索是**额外一次计算**：不要阻塞主搜索渲染，结果后到就后插入（记住 §4 的"不许抖动"：插入时不要让已渲染的行跳动）。

---

## 8. 迁移批次（一批一验收，不许连做）

### B0 · 建唯一来源（半天，不改任何页面）

1. 新建 `Themes/Metrics.xaml`（§2.2）、`Themes/Components.xaml`（先只放 §5.1 的 5 个按钮样式 + 隐式 TextBlock）、`Services/Motion.cs`、`Services/ZLayers.cs`。
2. `App.xaml` 的 `MergedDictionaries` 按 §2.1 顺序合并。
3. `DialogGhostBtn` / `DialogPrimaryBtn` 改为基于 `BtnGhost` / `BtnPrimary` 的空壳（保留 key 名）。
4. **不改进任何页面的样式引用**。

**验收**：`dotnet build` 通过；程序启动与之前完全一样（截图对比）；`DialogGhostBtn` 等旧 key 仍被 27 个 Dialog 正常引用。

### B1 · 清障（1 天，观感立刻变）

1. **写死颜色 112 → 0**（按 §3.7 的映射表；先跑脚本列出全部位置）。
2. **半步字号归一**（按 §3.1 映射表：8.5/9.5/11.5 之外的字面量全部替换为 token；XAML 里 `FontSize="数字"` 清零）。
3. **隐式 TextBlock 生效后**，把"本该换行"的地方补 `TextWrapping="Wrap"`（重点：空状态描述、详情栏说明、日志正文）。

**验收**：
- `ui-audit.py`：写死颜色 = 0、`FontSize="数字"` = 0
- 切深/浅主题，逐页看无"颜色不跟随"
- 页面整体看起来"齐了"（字号不再有半步跳变）

### B2 · 按钮收敛（1–2 天）

1. 删除 18 个内联 `ControlTemplate`，改引用 `BtnPrimary/BtnGhost/BtnText/BtnIcon`。
2. 15 个具名样式改为 `BasedOn` 空壳，或直接删掉、调用点换成 4 档之一。
3. 按钮 `Width=` 17 处删掉，改 `MinWidth`。

**验收**：`ui-audit.py`：`ControlTemplate TargetType="Button"` = 1、具名按钮样式 ≤6；任意两个结构相似的弹窗，按钮位置/顺序一致。

### B3 · 布局语义（半天）

修 §6.1 的 9 处（工具栏白名单除外），按等分/动作簇模板重写。

**验收**：`scan-button-rows.py` 的"无对齐"项 = 0（白名单除外）；设置页与对话框的按钮行左右对齐一致。

### B4 · 组件收敛剩余（1–2 天）

- CheckBox：删 5 套副本，只留 `App.xaml` 隐式样式（框 14×14、`R4`）。
- ListBoxItem：5 套 → 1 套（行高 32、hover `HoverBg`、选中 `AccentSoft` + 2px 内描边）。
- ScrollBar：3 套 → 1 套（宽 9、`ScrollThumb`、`R4`）；滑块/Thumb 6 套 → 1 套。
- Slider：`ThinSlider` 保留为标准。

**验收**：`ui-audit.py`：`ControlTemplate` 计数里 CheckBox=1、ListBoxItem=1、ScrollBar=1、Thumb=1。

### B5 · 页面归位 + 动效统一（2–3 天）

1. 所有手写 `Duration` / `BeginAnimation` 改走 `Motion.Tween` / `Motion.Fade`。
2. 所有 `Panel.ZIndex="数字"` 改 `ZLayers` 常量。
3. 对话框三档尺寸归位（§6.4），统一结构。
4. 空状态统一（图标 + 标题 + 描述 + 1–2 个动作）。
5. Toast 统一（底部居中 + 撤销按钮）。

**验收**：`Duration="` 在 XAML 里 = 0；`Panel.ZIndex="数字"` = 0；所有对话框宽度属于 {400,520,680}。

### B6 · 上检查（1 小时）

把 §9 的脚本挂到 `build.ps1` 里（或提交前手动跑），并在 `README`/`开发记录` 里写一句"提交前必须跑 UI 检查"。

**验收**：故意写一个 `FontSize="12.5"`，构建脚本报错并指出文件行号。

---

## 9. 检查脚本与阈值

脚本已存在：`D:\deepseek harness workspace\SoundSeeker\_work\scripts\ui-audit.py`、`scan-button-rows.py`。
B0 批要做的是**把它们复制进仓库**（例如 `tools/ui-audit.py`）并加"阈值判定 + 非零退出码"：

| 指标 | 阈值 | 不满足时 |
|---|---|---|
| 写死颜色（XAML `#` + C# `Color.From*`） | `= 0` | 退出码 1 |
| `FontSize="数字"`（XAML） | `= 0` | 退出码 1 |
| `CornerRadius="数字"`（排除单边圆角 `a,a,b,b`） | `= 0` | 退出码 1 |
| Margin 组合种类 | `≤ 20` | 警告 |
| Margin 落 4px 网格比例 | `≥ 95%` | 警告 |
| `ControlTemplate TargetType="Button"` 数量 | `= 1` | 退出码 1 |
| `Panel.ZIndex="数字"` | `= 0` | 退出码 1 |
| 横向 StackPanel + 按钮 + 无对齐 | `= 0`（白名单除外） | 退出码 1 |

> 白名单实现建议：脚本里维护 `ALLOWLIST = {("MainWindow.xaml", 1193)}`，并在注释里写清原因（工具栏图标簇）。

---

## 10. 禁止清单

| 禁止 | 原因 |
|---|---|
| 在业务 XAML/C# 里写 `FontSize="数字"` / `#RRGGBB` / `CornerRadius="数字"` / 自由 Margin | 这就是"草台"的源头；一破例就回退 |
| 给按钮写 `Width` | 换语言/字号/DPI 就歪；用容器分配 |
| 把工具栏图标簇改成等分 | 工具栏靠左是正确语义 |
| 删掉分区字号（`FontSide/FontList/FontDetail`）合并成一个 | 那是你的功能优势（四区独立可调） |
| 一次性重写全站 XAML | 必须分批，否则无法定位回归 |
| 为对齐商业软件而换技术栈 / 引入 WebView | 74 MB 单文件是护城河 |
| 删 Mica / 环境光 / 鼠标光晕 | 差异化；只需让它们退到背景、不参与信息层级 |
| 用 `IsFocused` 做焦点环 | 鼠标点击也会触发；必须 `IsKeyboardFocused` |
| 复制 SoundSeeker 的代码 | 只借尺度与规则，实现自己写 |

---

## 11. 附录

### 11.1 现有资源键全表（替换时查这个，别造新名）

**颜色**：`WindowBg` `PanelBg` `PanelBorder` `CardBg` `CardHover` `CardBorder` `HoverBg` `MenuBg` `OverlayBg` `OverlayBorder` `SearchBg` `ToolbarBg` `PanelAltBg` `Divider` `ScrollThumb` `WindowEdge` `TextPrimary` `TextSecondary` `TextTertiary` `Accent` `AccentSoft` `AccentBorder` `AccentSoftHover` `OnAccent` `OnPill` `Wave` `WavePlayed` `Playhead` `WavePlate` `Danger` `WarnBg` `OnWarn` `ShadowColor` `AmbientA/B/C` `PlayDotBg` `CardActiveBg` `PillHoverBg`

**圆角**：`R6` `R7` `R8` `R9` `R10` `R12`（新增 `R2` `R4`）
**字号**：`FontSide` `FontCard` `FontCardMeta` `FontList` `FontListMeta` `FontDetail` `FontDetailSmall`（新增 `FontInput` `FontSection` `FontTitle` `FontPage`）
**尺寸**：`RowHeight` `CardHeight` `CardCellHeight`（新增 `H.Control` `H.Field` `H.Dialog` `H.Row`）
**样式**：`ThemedComboToggle` `DialogGhostBtn` `DialogPrimaryBtn` `ThinSlider` + 隐式 `CheckBox` `ScrollBar` `ComboBox` `ComboBoxItem`

### 11.2 违规速查（当前 1.0.4.4 的主要集中地）

| 现象 | 集中在 |
|---|---|
| 17 种字号 | `MainWindow.xaml`（69 处 11px、51 处 10px、40 处 10.5px） |
| 12 种圆角 | `App.xaml`、`MainWindow.xaml`、`SetupWindow.xaml`、各 Dialog |
| 52 处写死颜色（21 色值） | `MainWindow.xaml` 为主，`#FFC8D0DE` 11 次（文字色，切亮主题必露馅） |
| 33 种按钮 | 18 个内联模板散落在 `Dialogs/*.xaml`（`InputDialog`、`MessageDialog` 各自带一套） |
| 9 处靠左按钮行 | `MainWindow.xaml:1181/1193/1318/2118/2220`、`SettingsDialog.xaml:369/837`、`SetupWindow.xaml:232/249` |
| 5 套 CheckBox、5 套 ListBoxItem、3 套 ScrollBar、6 套 Thumb | `MainWindow.xaml` + 各 Dialog |

> 复核（1.0.4.4）：上表全部仍成立；新增的 `AudioFingerprint.cs`（319 行）与 `MainWindow.Similar.cs`（250 行）**不含 XAML 样式**，但 `MainWindow.Similar.cs` 里如果内嵌了 UI 文本/尺寸，请按 §3 的 token 处理，不要在 C# 里写 `FontSize=12`。建议顺手检查：
> ```powershell
> Select-String -Path "…\src\SoundVault.App\MainWindow.Similar.cs" -Pattern 'FontSize\s*=\s*[0-9]|Color\.From|new Thickness\([0-9]'
> ```

### 11.3 参考实现（已编译验证，可对照但不要照抄业务逻辑）

`D:\deepseek harness workspace\SoundSeeker\demo\wpf-spotlight\`
- `SpotlightOverlay.cs`：`Exclude` 几何挖洞遮罩 + `RectAnimationUsingKeyFrames` 补间
- `TourEngine.cs`：步骤引擎（气泡补间、目标跟随、键盘、已读持久化、`ClientAreaAnimation` 降级）

### 11.4 一句话验收口径

> **改完之后，同一类控件在任何页面都应该"长得一样、动得一样、错得一样"。**
> 判断标准不是"更好看"，而是：把两个页面的同类控件截图并排，肉眼找不出差异。

---

*本规范的所有数值与违例统计来自 2026-12-04 对 `v1.0.4.3\src` 的自动扫描（19 XAML + 148 C#）。代码若已改动，请先重跑 `ui-audit.py` 取新数，再对照本规范的 token 表执行。*

---

## 12. 落地补充（1.0.4.4 执行中新增，2026-12-05）

> 具体数值以仓库内 `SoundVault/v1.0.4/UI-落地规则.md` 为准；这一节只放"必须记住的结论"。

### 12.1 间距（最终采用的一套）

| 关系 | 数值 |
|---|---|
| 卡片内边距 | 16 |
| 卡片 → 卡片 | 16 |
| 卡片标题 → 第一行内容 | 8 |
| 说明文字 / 分隔线 → 下一组控件 | 12 |
| 同一组内相邻项 | 8 |
| 段落之间 | 8 |
| 图标与文字 | 2 |

### 12.2 控件高度

图标按钮 26 · 药丸/下拉 26 · 按钮与输入框 28 · 弹窗按钮 30。
宽度按内容给：组合键 128、3~4 位数字 52、百分数 46。

### 12.3 ⚠️ 样式 setter 里不要放资源引用

`Themes/Components.xaml` 的样式里写 `Value="{StaticResource H.Field}"` 会**静默变成空字符串**，
控件测量时抛 `"" 不是属性 "Height" 的有效值`，窗口打不开（设置窗口曾因此"未响应"）。
→ 尺寸在 `Components.xaml` 里直接写字面值；颜色仍用 `{DynamicResource …}`。

### 12.4 排查纪律

为定位问题临时改的代码**必须当场改回**。曾把设置页 `Check` 样式改成空壳忘了回滚，
导致勾选框变白方块、文字错位，直接暴露给 owner。

### 12.5 自查方式

- 指标：`python tools\ui-audit\ui-audit.py`（6 项硬门槛必须全 0）
- 看界面：真实抓屏（`System.Drawing.CopyFromScreen`）或 `SV_FX_SHOT` 渲染主窗口；
  **WPF 对未显示的 Window 做 `RenderTargetBitmap` 只能拿到白纸**，别再走那条路。

### 12.6 宽度（按内容给，不写拍脑袋值）

| 场景 | 宽度 |
|---|---|
| 组合键 / 短值输入 | 128 |
| 3~4 位数字（R/G/B、数量） | 52 |
| 百分数 | 46 |
| 弹窗宽度（三档） | 400 / 520 / 680 |

### 12.7 组件唯一来源（改之前先确认没有第二份）

| 组件 | 唯一来源 |
|---|---|
| 按钮 4 档 | `Themes/Components.xaml`：`BtnPrimary` / `BtnGhost` / `BtnText` / `BtnIcon`；全站只有 1 个 Button 模板，圆角靠 `ui:Ui.Corner` 覆盖 |
| 药丸 | `Components.xaml`：`Pill` / `Pill.Text` / `Pill.On` |
| 勾选框 | `App.xaml` 隐式 `CheckBox`（14×14 / R4 / 选中 Accent）；各弹窗用 `BasedOn="{StaticResource {x:Type CheckBox}}"` 空壳 |
| 滚动条 / 滑块把手 | `App.xaml` 隐式 `ScrollBar` / `Thumb`（不许复制模板） |
| 层级 | `Services/ZLayers.cs`（不写裸 `Panel.ZIndex`） |
| 动效 | `Services/Motion.cs`（Fast/Base/Slow/Slower + 标准曲线） |

### 12.8 批次进度（2026-12-05）

| 批次 | 状态 |
|---|---|
| B0 建唯一来源 | ✅ Metrics / Components / Motion / ZLayers / Presets |
| B1 清障 | ✅ 写死颜色 0、`FontSize` 字面量 0 |
| B2 按钮收敛 | ✅ Button 模板 1、具名样式 6 个，全部 BasedOn 空壳 |
| B3 布局语义 | ✅ 靠左按钮行 0 |
| B4 组件收敛 | 🟡 CheckBox 1、ScrollBar 1；`Thumb 4`、`ListBoxItem 5`、`Slider 3`、`GridSplitter 2` 待合 |
| B5 布局/动效/对话框/Toast | ⬜ Margin 组合 113 种，按页分批 |
| B6 检查接进构建 | ⬜ 把 `ui-audit.py` 挂进 `build.ps1` |

### 12.9 改完必跑

```powershell
cd "D:\deepseek harness workspace\SoundVault\v1.0.4\v1.0.4.4"
python tools\ui-audit\ui-audit.py
dotnet build src\SoundVault.App\SoundVault.App.csproj -c Release -v q --nologo
dotnet run --project tests\SoundVault.Tests -c Release --nologo
```
看界面用真实抓屏（`System.Drawing.CopyFromScreen`）或 `SV_FX_SHOT`；**不要用离屏渲染 Window**，只能得到白纸。

---

## 13. 执行手段升级（2026-12-05，接入 XamlMcp 后修订）

> 这一节是**对前面各节的修正与补充**；冲突时以本节为准。

### 13.1 旧规范漏掉的数值（实测后补）

之前的 §2.2 / §3 只规定了"控件高度 4 档"，但**没有规定行内控件的最小点击高度**，
结果设置页勾选框按内容撑成 15.3px，滑块轨道 20px —— 手感和视觉都不达标。补：

| 控件 | 最小高度 | 说明 |
|---|---|---|
| `CheckBox`（含文字行） | **26** | 用 `MinHeight`，不要靠内容撑；`HorizontalAlignment=Left`，不许拉满整行 |
| `Slider` 轨道容器 | **26** | 轨道本身仍 4px，外面留足点击区 |
| 单行 `TextBox` / `ComboBox` | **28** | 与按钮同档 |
| 图标按钮 | **26** | 宽高一致 |

同时把已落地的修正记在这里：
- 勾选框：14×14 方块 + R4 + Accent 勾；行高 26；左对齐
- 滑块：轨道容器 26；Thumb 14×14 R4
- HEX 输入外层：96×28 / R6

### 13.2 自查闭环（必须走这条路，不许再"看着差不多"）

改 UI 的标准动作现在是四步，缺一不可：

1. **改代码**
2. **读真实数值**（XamlMcp，只对 Debug 构建生效）：
   ```powershell
   $env:XAML_MCP="1"; $env:SV_SETTINGS_TEST="1"
   # 启动 Debug 版后：
   python tools\xamlmcp-client\client.py list-apps
   python tools\xamlmcp-client\client.py call props   # 参数走 XAMLMCP_ARGS 环境变量
   python .scratch\ui-pages.py                        # 逐页点导航 + 批量读 Margin/Padding/Height/Actual
   ```
3. **看截图**：`screenshot` 工具，或屏幕抓取后裁剪（`System.Drawing.CopyFromScreen`）
4. **跑指标**：`python tools\ui-audit\ui-audit.py`（6 项硬门槛必须全 0）

注意：`AttachXamlMcp()` 带 `[Conditional("DEBUG")]`，**发行版不含任何监听代码**；
它的用途只是让 AI 能读可视树、属性和截图。

### 13.3 新增的规则来源（放在工作区 `tools/`）

| 来源 | 用途 | 怎么用 |
|---|---|---|
| `tools/ui-ux-pro-max/` | WPF 栈指南 900+ 条 + UX 规则 + 配色/字体/风格数据 | `python tools\ui-ux-pro-max\scripts\search.py "form validation" --stack wpf` |
| `tools/agent-skills/desktop-window-layout-architect/` | 多面板几何契约、chrome 密度、宽/中/窄三档 | 写布局前读 `SKILL.md` + `references/` |
| `tools/agent-skills/native-app-designer/` 等 4 个 | 原生观感、跨平台、UX 摩擦、窄窗降级 | 同上 |
| `tools/xamlmcp-client/` | 读运行中界面 | 见 13.2 |

**桌面布局的硬规则（取自 desktop-window-layout-architect，适用于音匣）**
- 同一任务的关联内容放**一个主窗口的分栏**里，不要为每块开新窗
- 跟随当前选择、需要实时更新的，用**右侧 inspector**，不要弹窗
- 主内容区优先：工具区先压缩/隐藏，再考虑缩主内容
- 面板最小宽度写死，宽度不够时**换布局档位**，不要靠百分比硬切后互相压
- 底栏不放关键操作

### 13.4 批次进度（更新）

| 批次 | 状态 |
|---|---|
| B0–B3 | ✅ 完成 |
| B4 组件收敛 | 🟡 `CheckBox` 1、`ScrollBar` 1、滑块轨道 26；新增 `List.Row` 并把 `UcsPickDialog` 收进去；`Thumb` 4 份、`ListBoxItem` 4 份待合（各有选中药丸/无边框卡片行等差异，需逐处视觉对比） |
| B5 布局/尺寸 | ✅ 设置六页、主界面三栏、对话框三档宽度、空状态、Toast 全部过一遍 |
| B6 检查进构建 | ⬜ |

### 13.5 对话框宽度归位（已执行）

**三档宽度**：`400`（小/确认）· `520`（常规）· `680`（宽/列表）

| 对话框 | 归位后 | 说明 |
|---|---|---|
| InputDialog / LogExportDialog / ProgressDialog / SupportDialog | **400** | 单字段、短文案、进度、赞赏 |
| ExportDialog / MessageDialog / ThemeDialog / TranslateDialog | **520** | 常规内容 |
| BatchRenameDialog / UcsPickDialog | **680** | 左右两列或长列表 |

**例外（保持原宽，不算违规）**
| 窗口 | 宽度 | 原因 |
|---|---|---|
| `SettingsDialog` | 760 | 它是"设置窗口"（左导航 176 + 内容），不是对话框；压到 680 会把内容区挤到 ~470 |
| `QuickWindow` | 900 | 独立快捷窗，尺寸由使用场景决定 |

规则：新增对话框只能取 400 / 520 / 680 三档；确实需要别的宽度 → 先在此表登记为例外。

### 13.6 空状态与提示（B5 收尾，2026-12-05）

**空状态**（`ShowEmptyView`）
- 结构固定：图标 · 标题 · 描述 · **最多一个动作按钮**
- 签名：`ShowEmptyView(title, body, glyph, actionLabel, action)`；不传动作时按钮自动隐藏
- 已接动作：收藏空状态「去浏览全部音效」、群组空状态「新建群组」
- 其余空状态（搜索无结果、标签空、UCS 分类空）先只给文案，动作按需要再加

**操作提示（Toast）**
- **位置保持顶部居中**（原规范 §8 写的是底部，但 1.0.4 已因"底部被列表和浮动按钮遮挡"改成顶部，
  属于产品决定，记录在此作为对 §8 的修正）
- 新增**撤销**：`ShowToast(msg, "撤销", () => {...})`；点撤销执行回调并立即收起
- 已接撤销：收藏 / 取消收藏
- 提示仍不拦截点击（`IsHitTestVisible` 仅为让「撤销」可点）

### 13.7 模板收敛：按语义分组，而不是"合成一个"

原 §8 B4 的目标写的是 `Thumb`/`ListBoxItem` 各 **1 份**。实测后发现这些模板的差异是**有意为之**的，
强行合并会破坏交互语义。修订为"按语义分组，组内必须唯一"：

| 元素 | 目标份数 | 说明 |
|---|---|---|
| `Thumb`（滑块把手） | **1** | `Slider.Thumb`：14×14 / R4 / 主色；已收 `App.xaml`、`SettingsDialog`、`ThemeDialog` 三处 |
| `Thumb`（滚动条把手） | **1** | 跟随 `ScrollBar` 模板，`ScrollThumb` 填充 / R4 |
| `CheckBox` | 1 | 已达成 |
| `ScrollBar` | 1 | 已达成 |
| `ListBoxItem`（弹窗可选行） | 1 | `List.Row`：高 32 / 8,0 / 悬停 HoverBg / 选中 AccentSoft；`UcsPickDialog` 已收 |
| `ListBoxItem`（导航行，带指示条） | 1 | 规划 `List.NavRow`：左侧 3px 主色条表示选中（左栏树行、设置左导航共用） |
| `ListBoxItem`（无边框内容行） | 1 | 规划 `List.Plain`：无底色/无边框，仅处理悬停与选中透明度（资产列表、快捷搜索窗共用） |

判定标准改为：**同一语义组内只能有一份模板**；跨组差异必须在样式名上体现（`List.Row` / `List.NavRow` / `List.Plain`），
并在审计脚本里按"组"统计，而不是全站一刀切。

### 13.8 页签统一：全站一种页签画法（2026-12-05）

三处页签原本是两套画法：左栏（目录/群组/UCS/收藏）与右栏（详细信息/标签/效果）用**下划线**，
中间内容页签（浏览器式）用**三边框 + 卡片底色**——后者会让页签和下方内容"糊在一起"。

**统一为下划线（唯一画法）**
| 元素 | 规则 |
|---|---|
| 页签条底部 | 1px `Divider` 通线，横贯整行 |
| 选中页签 | 2px `Accent` 下划线（R2 圆角），压在通线上（**常驻**） |
| 点中页签时 | `Btn.Base` 模板自带的 **2px `Accent` 焦点环**（由 `IsKeyboardFocused` 触发），焦点移走即消失 |
| 实现要求 | **页签必须是 `Button` + `DetailTabButton` 样式**（左/中/右三处一致），模板里不许自绘下划线/焦点环 |
| 选中文字 | `TextPrimary`；未选中 `TextSecondary` |
| 悬停 | 底色 `HoverBg`（不改边框） |
| 圆角 | 统一 `R6`；不再使用 `6,6,0,0`（贴靠面板画法，已废弃） |

以后新增页签区域必须复用这套：通线 + 2px 强调色下划线，不许再用卡片底色或三边框。

### 13.9 按钮行：一律等分整行（2026-12-05，owner 定）

**规则**：同一行的动作按钮**不靠左堆叠**，而是把整行宽度等分。

| 一行几个 | 每个宽度 | 间距 |
|---|---|---|
| 2 | 各 `1/2` | 8 |
| 3 | 各 `1/3` | 8 |
| N | 各 `1/N` | 8 |

- 两端顶到容器内边距，**右侧不留空档**
- 实现：`Grid` + `Width="*"` 列，最后一个不带右外边距（`Margin="0,0,8,0"`，末列 `0`）
- 按钮/胶囊加 `HorizontalAlignment="Stretch"`，文字 `HorizontalAlignment="Center"`
- ⚠️ 不要用 `UniformGrid` + 每格 `Margin="4,0"` 的做法（可见宽度会因末格无外边距而差 8px）
- 例外：图标簇工具栏（§6.1 白名单）、单按钮行、按内容宽度的行内小按钮（如「+ 块」）

**已落地**：效果面板底部三行（存为 A／存为 B／A 对比；拖出带效果／试听 8s；试听／导出）。
## 口径：严格（owner 2026-12-05 拍板）

§3.3 的白名单外 Margin 一律压到 4px 网格（2→0/4、6→4/8、10→8/12、14→12/16、18→16/20），
不许"保留 2px 光学微调"。验收要求：Margin 组合 ≤25、4px 网格比例 ≥95%。
执行时按文件分批，每批截图对比（左栏 / 中间 / 右栏 / 对话框各一张），一批一验收。

---

## 14. 空态契约（2026-12-05，由三个线上 bug 反推）

> 起因：删光库之后连着出了三个问题——§83 空态不切视图、§84 早退分支不改状态、§85 目录默认视图是空操作。
> 它们的共同点是：**"没有库 / 没有选中 / 没有搜索结果"这三种边界，代码只画了提示，没把视图状态切过去。**

### 14.1 三种空态，必须同时做三件事

| 空态 | 触发 | 必须做的事 |
|---|---|---|
| **无库** | `_libs.Count == 0` | ① 设 `_viewKind` ② 写 `ContentTitle` / `ContentStat` ③ 清面包屑 + `SyncActiveTabTitle()` |
| **无选中** | 右栏 `_detailItem == null` | 显示「选一个音效」，并且**不要留下上一个音效的数据**（波形/频谱/电平都清） |
| **无搜索结果** | 搜索命中 0 条 | 标题显示关键词，统计写 "0 个"，并给出「清除搜索」入口 |

### 14.2 三条禁止

1. **禁止只画空态提示就 return** —— 至少把 `_viewKind`、标题、统计、面包屑改成本视图的。
   （正确写法见 `LoadAllView` / `LoadFavoritesView` 的 `_libs.Count == 0` 分支）
2. **禁止让"默认视图"是空操作** —— 每个侧栏页签的默认分支必须有兜底（如目录无库时 `LoadAllView()`）。
3. **禁止让上一视图的瞬时数据留在屏幕上** —— 频谱、电平、播放头这些"保留最后一帧"的控件，
   在数据源被清空（删库 / 清空收藏 / 切换页签）时必须显式 `Clear()`。

### 14.3 自查清单（改视图相关代码时逐条过）

- [ ] 删掉最后一个库 → 点四个左栏页签，标题/统计/面包屑/页签标题**都对得上当前页签**
- [ ] 无库状态下点「目录」落到「全部音效」，点「收藏」落到「收藏」，不串页
- [ ] 右栏空态：波形、频谱、峰值/RMS/LUFS 都是空的
- [ ] 搜索 0 条：中间显示空态、统计写 0、页签标题是关键词
- [ ] 页签恢复的快照与当前页签不匹配时，用 `PaneShows(pane)` 兜底重建

### 14.4 视图归属判定（`PaneShows`）

| 页签 | 允许的 `ViewKind` |
|---|---|
| 目录 `nav` | Library / All / Recent / Folder / Tags / TagDetail / Collection |
| 收藏 `fav` | Favorites |
| 群组 `groups` | Groups |
| UCS `ucs` | Ucs |

不匹配 → 重建该页签默认视图；默认视图也不能是空操作（见 14.2 第 2 条）。

---

## 15. 换肤契约（2026-12-05，浅色模式返工后补）

> 起因：浅色模式连着出了五类问题（白卡片白字、云母不跟着换、边框看不见、选中态发蓝灰、切主题后部分面板还留着旧皮肤）。
> 共同点是**"颜色被固化"**，而不是"颜色选错了"。

### 15.1 三层颜色，各自怎么取

| 层 | 怎么写 | 换肤时 |
|---|---|---|
| XAML 里的属性 | `{DynamicResource TextPrimary}` | ✅ 自动 |
| **代码里赋色** | `el.SetResourceReference(Prop, "Key")`（= `Services.UiRes.Set`） | ✅ 自动 |
| **代码里赋色（错）** | `el.Background = (Brush)FindResource("Key")` | ❌ 本地值，**不会变** |

**硬规矩**：代码里给控件上色，一律走 `UiRes.Set(...)`；`FindResource` 只用于"取一个值来算"，不许直接赋给属性。

### 15.2 自绘控件要主动重画

`OnRender` 画的（旋钮 / 频谱 / 电平 / EQ 曲线 / 滤波曲线 / 波形）不会因为字典换掉就重绘 ——
必须在 `ApplyTheme` 末尾调 `ThemeRepaint.All()`（遍历可视树 `InvalidateVisual`）。

### 15.3 代码搭的界面：换肤就整块重建

效果卡、左栏树这类"代码里搭出来、且颜色写进子控件"的界面，重建比逐个改引用省事也更彻底。
`ApplyTheme` 末尾统一重建：`RebuildFxPanes` / `RebuildSidebar` / `RebuildTagSwatches` / `RefreshNavButtons` / `RefreshTabRows`，
全部包 `try/catch`（面板没打开时不影响）。

### 15.4 悬停/选中不要"替换背景"

- 按钮悬停：**叠一层** `BtnHoverTint`（深色 `#1AFFFFFF` / 浅色 `#14000000`），不替换 `Background`；
  替换的话主操作按钮（强调色底 + 白字）在浅色下会被刷成白色 → "按钮消失"。
- 卡片选中：描边用**原始主色**（不压深）+ 2px + 一层 `AccentSoft` 底；
  压深后的主色发灰，白底上看不出"选中"。

### 15.5 对比度实测（浅色）

| 组合 | 对比度 | 结论 |
|---|---|---|
| TextPrimary / 卡片 | 18.1 | ✅ |
| TextSecondary / 卡片 | 8.0 | ✅ |
| TextTertiary / 卡片 | 4.6 | ✅ |
| Accent（压深后）/ 卡片 | ≥5.9 | ✅ |
| CardBorder / 窗口底 | 1.47 | 🟡 靠底色差补 |
| Divider / 窗口底 | 1.37 | 🟡 |

工具：`tools/ui-audit/contrast-light.py`。

---

## 16. 1.0.4.4 落地清单（2026-12-05 收尾快照）

### 16.1 主题 token（Dark / Light 各 53 个 key，必须成对）

本轮新增两个：

| token | 深色 | 浅色 | 用途 |
|---|---|---|---|
| `BtnHoverTint` | `#1AFFFFFF` | `#14000000` | 按钮悬停叠色（不替换背景） |
| `QrPlate` | `#FFFFFFFF` | `#FFFFFFFF` | 二维码底板（两套皮肤都纯白，扫码率优先） |

### 16.2 检查门槛现状

| 指标 | 现值 | 阈值 |
|---|---|---|
| 写死颜色 | 0 | 0 ✅ |
| FontSize 字面量 | 0 | 0 ✅ |
| CornerRadius 字面量 | 0 | 0 ✅ |
| Button ControlTemplate | 1 | 1 ✅ |
| Panel.ZIndex 字面量 | 0 | 0 ✅ |
| 靠左按钮行 | 0 | 0 ✅ |
| Margin 组合 | 112 | ≤20 ⚠️ |
| Margin 4px 网格 | 36.5% | ≥95% ⚠️ |
| Padding 组合 | 36 | ≤10 ⚠️ |

### 16.3 单测

`dotnet run --project tests\SoundVault.Tests -c Release` → **117 通过 / 0 失败**
（本轮新增 3 项：GBK 元数据解码）

### 16.4 对话框静态复查

`tools/ui-audit/dialog-scan.py`：扫"写死颜色 / 具名颜色 / Button 漏样式 / Style 当刷子"。
非主题文件**归零**（最后两处：SupportDialog 的二维码底板 → `QrPlate`；两个对话框的按钮漏样式 → `BtnGhost/BtnPrimary`）。
