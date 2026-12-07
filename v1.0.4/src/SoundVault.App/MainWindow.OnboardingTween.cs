using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace SoundVault.App;

/// <summary>
/// 新手引导的**补间**（v1.0.4.5 手感）：原来每一步是"清空重画"，聚光框和四块压暗直接瞬移，
/// 47 步走下来就是一路硬跳。这里改成动画：聚光框从上一处滑到下一处（180 ms，ease-out），
/// 四块压暗跟着一起收放。
///
/// 做法上不再每步 Clear()：元素建一次，之后只改动画目标值。
/// </summary>
public partial class MainWindow
{
    private Rectangle? _spotRing;
    private Rectangle? _dimTop, _dimBottom, _dimLeft, _dimRight;
    private readonly Brush _dimBrush = new SolidColorBrush(Color.FromArgb(0x99, 0, 0, 0));

    private const int SpotAnimMs = 180;

    private bool _spotSeeded;   // 第一次摆位置时不走动画

    private static void Anim(FrameworkElement el, DependencyProperty prop, double to)
    {
        if (double.IsNaN(to)) to = 0;

        // 取**当前实际值**（含正在跑的动画）当起点，这样聚光框才会"从上一步的位置滑过来"；
        // 之前用 ReadLocalValue 拿到的是基准值（永远是我们第一次 SetValue 的 0），
        // 所以每步都从左上角/右上角蹦出来（owner 反馈的现象）。
        double from = 0;

        if (el.GetValue(prop) is double cur && !double.IsNaN(cur)) from = cur;

        // 第一次碰到这个属性时，先把基准值落地，避免 WPF 拿 NaN 当 origin（会抛 AnimationException）
        if (el.ReadLocalValue(prop) is not double)
            el.SetValue(prop, from);

        var anim = new DoubleAnimation
        {
            From = from,
            To = to,
            Duration = TimeSpan.FromMilliseconds(SpotAnimMs),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            FillBehavior = FillBehavior.HoldEnd
        };

        el.BeginAnimation(prop, anim);
    }

    private void LayoutSpotlightTweened(FrameworkElement? target, FrameworkElement? target2 = null)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w <= 0 || h <= 0) return;

        Rect spot = new(0, 0, 0, 0);
        bool first = true;

        foreach (var el in new[] { target, target2 })
        {
            if (el is null || !el.IsVisible || el.ActualWidth <= 0) continue;

            try
            {
                var p = el.TranslatePoint(new Point(0, 0), this);
                var r = new Rect(p.X - 8, p.Y - 8, el.ActualWidth + 16, el.ActualHeight + 16);

                spot = first ? r : Rect.Union(spot, r);
                first = false;
            }
            catch { }
        }

        if (spot.Width < 8) spot = new Rect(w / 2 - 1, h / 2 - 1, 2, 2);

        spot.Intersect(new Rect(0, 0, w, h));
        if (spot.IsEmpty) spot = new Rect(w / 2 - 1, h / 2 - 1, 2, 2);

        // 只建一次
        if (_spotRing is null)
        {
            _dimBrush.Freeze();

            _dimTop = new Rectangle { Fill = _dimBrush };
            _dimBottom = new Rectangle { Fill = _dimBrush };
            _dimLeft = new Rectangle { Fill = _dimBrush };
            _dimRight = new Rectangle { Fill = _dimBrush };

            _spotRing = new Rectangle
            {
                Stroke = (Brush)FindResource("Accent"),
                StrokeThickness = 2,
                RadiusX = 12,
                RadiusY = 12
            };

            SpotCanvas.Children.Add(_dimTop);
            SpotCanvas.Children.Add(_dimBottom);
            SpotCanvas.Children.Add(_dimLeft);
            SpotCanvas.Children.Add(_dimRight);
            SpotCanvas.Children.Add(_spotRing);
        }

        void Place(Rectangle r, double x, double y, double rw, double rh)
        {
            if (!_spotSeeded)
            {
                r.SetValue(Canvas.LeftProperty, x);
                r.SetValue(Canvas.TopProperty, y);
                r.SetValue(FrameworkElement.WidthProperty, Math.Max(0, rw));
                r.SetValue(FrameworkElement.HeightProperty, Math.Max(0, rh));
                return;
            }

            Anim(r, Canvas.LeftProperty, x);
            Anim(r, Canvas.TopProperty, y);
            Anim(r, FrameworkElement.WidthProperty, Math.Max(0, rw));
            Anim(r, FrameworkElement.HeightProperty, Math.Max(0, rh));
        }

        Place(_dimTop!, 0, 0, w, Math.Max(0, spot.Top));
        Place(_dimBottom!, 0, spot.Bottom, w, Math.Max(0, h - spot.Bottom));
        Place(_dimLeft!, 0, spot.Top, Math.Max(0, spot.Left), Math.Max(0, spot.Height));
        Place(_dimRight!, spot.Right, spot.Top, Math.Max(0, w - spot.Right), Math.Max(0, spot.Height));

        Place(_spotRing!, spot.Left, spot.Top, spot.Width, spot.Height);

        // 说明卡**统一固定在底部**（owner 要求：不要有的在上有的在下）。
        // 目标本身贴在最底部（试听条胶囊）时，卡片确实可能压住一点——
        // 那种情况宁可让用户看到"框在下面"，也不要卡片乱跳位置。
        try
        {
            if (OnboardCard is not null)
            {
                OnboardCard.VerticalAlignment = VerticalAlignment.Bottom;
                OnboardCard.Margin = new Thickness(0, 0, 0, 24);
            }
        }
        catch { }

        _spotSeeded = true;

        if (Environment.GetEnvironmentVariable("SV_TOUR_TRACE") == "1")
            Services.Log.Info("引导补间", $"目标 spot=({spot.Left:0},{spot.Top:0}) 尺寸=({spot.Width:0}×{spot.Height:0}) " +
                                            $"环当前=({_spotRing!.GetValue(Canvas.LeftProperty)},{_spotRing.GetValue(Canvas.TopProperty)})");
    }

    private void ClearSpotlight()
    {
        SpotCanvas.Children.Clear();
        _spotRing = null;
        _dimTop = _dimBottom = _dimLeft = _dimRight = null;
    }
}
