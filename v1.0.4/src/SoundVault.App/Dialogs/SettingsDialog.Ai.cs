using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using SoundVault.App.Services;

namespace SoundVault.App.Dialogs;

/// <summary>
/// 设置里的第 6 页「AI 与语义」（v1.0.4.5）：
///   · 语义索引：什么时候建（仅新导入 / 全量 / 关）+ 强度
///   · 文字模型：状态 + 一键下载（120 MB，一次性）
///   · 翻译引擎：供应商 / 模型 / Key / 拉模型列表
///
/// 这一页只是把 Store 里的开关摆出来；真正的执行在 SemanticScheduler 与翻译对话框。
/// </summary>
public partial class SettingsDialog
{
    private bool _aiPageInit;

    private static string TextModelFile =>
        Path.Combine(AppPaths.DataDir, "models", "text_model_quantized.onnx");

    private void LoadAiPage()
    {
        try
        {
            // 语义：模式与强度
            foreach (ComboBoxItem it in SemModeBox.Items)
                if ((it.Tag as string) == _store.SemanticMode) SemModeBox.SelectedItem = it;

            if (SemModeBox.SelectedItem is null) SemModeBox.SelectedIndex = 0;

            foreach (ComboBoxItem it in SemSpeedBox.Items)
                if ((it.Tag as string) == _store.SemanticSpeed) SemSpeedBox.SelectedItem = it;

            if (SemSpeedBox.SelectedItem is null) SemSpeedBox.SelectedIndex = 0;

            if (!_aiPageInit)
            {
                SemModeBox.SelectionChanged += (_, _) => SaveSemanticMode();
                SemSpeedBox.SelectionChanged += (_, _) => SaveSemanticSpeed();

                LlmProviderBox.ItemsSource = LlmCatalog.Providers;

                var current = LlmCatalog.Find(_store.LlmProviderId);
                LlmProviderBox.SelectedItem = current;
                RefreshLlmModels(current.ExampleModels.ToList(), _store.LlmModel);
                LlmKeyBox.Password = _store.LlmApiKey;

                _aiPageInit = true;
            }

            RefreshTextModelState();
            RefreshLlmState();
        }
        catch (Exception ex)
        {
            Log.Warn("设置", "AI 页初始化失败", ex);
        }
    }

    private void SaveSemanticMode()
    {
        if (SemModeBox.SelectedItem is ComboBoxItem it && it.Tag is string mode)
        {
            _store.SemanticMode = mode;
            Log.Info("设置", "语义索引模式 → " + mode);
        }
    }

    private void SaveSemanticSpeed()
    {
        if (SemSpeedBox.SelectedItem is ComboBoxItem it && it.Tag is string speed)
        {
            _store.SemanticSpeed = speed;
            Log.Info("设置", "语义索引强度 → " + speed);
        }
    }

    private void RefreshTextModelState()
    {
        if (TextModelText is null) return;

        var f = new FileInfo(TextModelFile);

        if (f.Exists && f.Length > 100 * 1024 * 1024)
        {
            TextModelText.Text = $"已安装（{f.Length / 1024 / 1024} MB）。搜索框输入 ~玻璃碎 就能按意思找。";
            TextModelBtn.Content = "重新下载";
        }
        else
        {
            TextModelText.Text = "还没装。装好之后：搜索框输入 ~玻璃碎 回车，按意思找音效。";
            TextModelBtn.Content = "下载文字模型";
        }
    }

    private async void TextModel_Click(object sender, RoutedEventArgs e)
    {
        TextModelBtn.IsEnabled = false;
        TextModelText.Text = "正在下载…（可以关掉设置页，下载会继续）";

        try
        {
            await MainWindow.DownloadTextModelForSettingsAsync(msg => Dispatcher.Invoke(() => TextModelText.Text = msg));
        }
        catch (Exception ex)
        {
            TextModelText.Text = "下载失败：" + ex.Message;
        }
        finally
        {
            TextModelBtn.IsEnabled = true;
            RefreshTextModelState();
        }
    }

    // ── LLM ──────────────────────────────────────────────

    private void LlmProvider_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_aiPageInit) return;
        if (LlmProviderBox.SelectedItem is not LlmProviderInfo p) return;

        _store.LlmProviderId = p.Id;
        _store.LlmModel = "";
        _store.LlmBaseUrl = "";

        RefreshLlmModels(p.ExampleModels.ToList(), null);
        RefreshLlmState();
    }

    private void RefreshLlmModels(IReadOnlyList<string> models, string? select)
    {
        LlmModelBox.ItemsSource = models;

        var pick = !string.IsNullOrWhiteSpace(select) ? select : models.FirstOrDefault();

        if (pick is not null) LlmModelBox.Text = pick;
    }

    private void RefreshLlmState()
    {
        if (LlmStateText is null) return;

        var p = LlmCatalog.Find(_store.LlmProviderId);
        bool ready = !string.IsNullOrWhiteSpace(LlmModelBox.Text) && (!p.NeedsKey || LlmKeyBox.Password.Length > 0);

        LlmStateText.Text = ready ? $"已配置：{p.Name} · {LlmModelBox.Text}" : $"{p.Name}：还没配好（不配也可以，翻译会用离线词表）";
    }

    private async void LlmFetch_Click(object sender, RoutedEventArgs e)
    {
        var p = LlmProviderBox.SelectedItem as LlmProviderInfo ?? LlmCatalog.Find(_store.LlmProviderId);

        var settings = new LlmSettings
        {
            ProviderId = p.Id,
            ApiKey = LlmKeyBox.Password,
            Model = LlmModelBox.Text?.Trim() ?? ""
        };

        LlmFetchBtn.IsEnabled = false;
        LlmStateText.Text = "正在拉取…";

        try
        {
            var models = await LlmClientFactory.Create(settings).ListModelsAsync(settings, System.Threading.CancellationToken.None);
            RefreshLlmModels(models, settings.Model);
            LlmStateText.Text = models.Count == 0 ? "这家没返回列表（可手动填模型名）" : $"拉到 {models.Count} 个模型";

            _store.LlmApiKey = settings.ApiKey;
            _store.LlmModel = LlmModelBox.Text ?? "";
        }
        catch (Exception ex)
        {
            LlmStateText.Text = "拉取失败：" + ex.Message;
        }
        finally
        {
            LlmFetchBtn.IsEnabled = true;
        }
    }
}
