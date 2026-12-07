using System.Windows;
using System.Windows.Media;

namespace SoundVault.App.Services;

/// <summary>
/// 换肤后重新绘制"自绘控件"。
///
/// `OnRender` 画的控件（旋钮、频谱、电平、曲线）不会因为资源字典换掉就自动重画，
/// 屏幕上会留着上一套皮肤的像素（浅色主题下看到淡青色旋钮就是这个原因）。
/// </summary>
public static class ThemeRepaint
{
    public static void All()
    {
        if (Application.Current is null) return;

        foreach (Window w in Application.Current.Windows) Repaint(w);
    }

    private static void Repaint(DependencyObject root)
    {
        int count = VisualTreeHelper.GetChildrenCount(root);

        if (root is FrameworkElement fe) fe.InvalidateVisual();

        for (int i = 0; i < count; i++) Repaint(VisualTreeHelper.GetChild(root, i));
    }
}
