using System;
using System.ComponentModel;

namespace SoundVault.App.Services;

/// <summary>
/// 全局布局数值（v1.0.4）。
///
/// 为什么要有这个类：列表行是虚拟化的，行模板里想拿"窗口上某个值"用
/// <c>RelativeSource AncestorType=Window</c> 在部分场景下解析不到（实测：每行的名称列宽度
/// 各按自己的内容自适应，手柄横向位置因此一行一个样）。改成绑定一个**静态实例**，
/// 模板在哪一层都能解析，而且值一变所有行（含之后才生成的）同时更新。
/// </summary>
public sealed class Layout : INotifyPropertyChanged
{
    public static readonly Layout Current = new();

    private Layout() { }

    private double _nameColWidth = 220;

    /// <summary>列表视图里「名称」列的宽度（像素）。</summary>
    public double NameColWidth
    {
        get => _nameColWidth;
        set
        {
            if (Math.Abs(_nameColWidth - value) < 0.01) return;
            _nameColWidth = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(NameColWidth)));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}
