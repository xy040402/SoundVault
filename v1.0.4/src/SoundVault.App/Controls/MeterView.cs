using System;
using System.Windows;
using System.Windows.Media;
using SoundVault.App.Services;

namespace SoundVault.App.Controls;

/// <summary>
/// 电平表：分段电平条 + 峰值保持线 + dB 刻度。
/// 用法：<see cref="Set(double, double)"/> 传峰值与 RMS（dBFS）。
/// 颜色分段：-18 以下绿、-18…-6 黄、-6 以上红（和常见 DAW 一致）。
/// </summary>
public sealed class MeterView : FrameworkElement
{
    private const int Segments = 32;

    private double _peakDb = -120;
    private double _rmsDb = -120;
    private double _holdDb = -120;
    private DateTime _holdAt = DateTime.MinValue;

    public MeterView()
    {
        Height = 26;
        ClipToBounds = true;
        IsHitTestVisible = false;
    }

    /// <summary>更新读数（dBFS）。峰值保持会在 1.5 秒内慢慢回落。</summary>
    public void Set(double peakDb, double rmsDb)
    {
        _peakDb = Math.Clamp(peakDb, -70, 6);
        _rmsDb = Math.Clamp(rmsDb, -70, 6);

        if (_peakDb >= _holdDb || (DateTime.UtcNow - _holdAt).TotalSeconds > 1.5)
        {
            _holdDb = Math.Max(_peakDb, _holdDb - 1.0);
            _holdAt = DateTime.UtcNow;
        }

        InvalidateVisual();
    }

    private static double Norm(double db) => Math.Clamp((db + 60) / 60.0, 0, 1);

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 40 || h < 12) return;

        var bg = GraphBrush.Get(this, "SearchBg", Palette.Neutral);
        var border = GraphBrush.Get(this, "PanelBorder", Palette.Neutral);
        var faint = GraphBrush.Get(this, "TextTertiary", Palette.Neutral);

        const double labelH = 10;
        double barH = Math.Max(6, h - labelH);
        double barW = w;

        dc.DrawRoundedRectangle(bg, new Pen(border, 1), new Rect(0, 0, barW, barH), 4, 4);

        double segW = barW / Segments;
        double peakN = Norm(_peakDb);
        double rmsN = Norm(_rmsDb);

        var green = Palette.Neutral;
        var yellow = Palette.Neutral;
        var red = Palette.Neutral;

        for (int i = 0; i < Segments; i++)
        {
            double t = (i + 1) / (double)Segments;
            if (t > peakN) break;

            // 段位置 → 对应的 dB，用于配色
            double db = -60 + t * 60;
            var color = db > -6 ? red : db > -18 ? yellow : green;

            bool rmsLit = t <= rmsN;
            var brush = new SolidColorBrush(color) { Opacity = rmsLit ? 0.95 : 0.45 };
            brush.Freeze();

            dc.DrawRectangle(brush, null,
                new Rect(i * segW + 1, 3, Math.Max(1, segW - 1.5), barH - 6));
        }

        // 峰值保持线
        if (_holdDb > -59)
        {
            double x = Math.Clamp(Norm(_holdDb) * barW, 1, barW - 1);
            dc.DrawRectangle(Brushes.White, null, new Rect(x - 1, 2, 2, barH - 4));
        }

        // 刻度：-48 / -24 / -12 / -6 / 0
        foreach (var db in new[] { -48, -24, -12, -6, 0 })
        {
            double x = Norm(db) * barW;
            var ft = new FormattedText(db.ToString(), System.Globalization.CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight, new Typeface("Segoe UI"), 7.5, faint, 1.0);

            double tx = Math.Clamp(x - ft.Width / 2, 0, barW - ft.Width);
            dc.DrawText(ft, new Point(tx, barH));
        }
    }
}
