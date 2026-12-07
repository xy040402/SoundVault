# -*- coding: utf-8 -*-
"""B2 续：把两个页签样式改成 BasedOn 空壳（选中态由 Btn.Base 的 Tag 触发器统一负责）。

用法： python tools/ui-audit/b2-tabs.py [--apply]
"""
import os
import re
import sys

ROOT = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "..", "src", "SoundVault.App")
APPLY = "--apply" in sys.argv

TARGETS = {
    "DetailTabButton": '''
        <Style x:Key="DetailTabButton" TargetType="Button" BasedOn="{StaticResource BtnText}">
            <Setter Property="Height" Value="26"/>
            <Setter Property="MinWidth" Value="0"/>
            <Setter Property="Padding" Value="9,0"/>
            <Setter Property="FontWeight" Value="400"/>
            <Setter Property="Foreground" Value="{DynamicResource TextTertiary}"/>
        </Style>''',
    "PlainTabButton": '''
        <Style x:Key="PlainTabButton" TargetType="Button" BasedOn="{StaticResource BtnText}">
            <Setter Property="Height" Value="26"/>
            <Setter Property="MinWidth" Value="0"/>
            <Setter Property="Padding" Value="9,0"/>
            <Setter Property="FontWeight" Value="400"/>
            <Setter Property="Foreground" Value="{DynamicResource TextSecondary}"/>
        </Style>''',
}


def main():
    path = os.path.join(ROOT, "MainWindow.xaml")

    with open(path, encoding="utf-8", errors="replace") as fh:
        text = fh.read()

    for key, shell in TARGETS.items():
        start = text.find('<Style x:Key="%s"' % key)
        if start < 0:
            print("未找到样式：" + key)
            continue

        end = text.find("</Style>", start)
        if end < 0:
            print("样式未闭合：" + key)
            continue

        end += len("</Style>")
        text = text[:start] + shell.strip() + text[end:]
        print("已改壳：" + key)

    if APPLY:
        with open(path, "w", encoding="utf-8") as fh:
            fh.write(text)
        print("已写入 MainWindow.xaml")
    else:
        print("预演（未写入）")

    return 0


if __name__ == "__main__":
    sys.exit(main())
