# -*- coding: utf-8 -*-
"""B4：收敛 CheckBox / ScrollBar / Thumb 重复模板。

做三件事：
  1. 删掉内联 <CheckBox.Template>…</CheckBox.Template>（改用 App.xaml 的隐式 CheckBox）
  2. 把具名 CheckBox 样式改成 BasedOn 隐式样式的空壳
  3. 删掉 SettingsDialog / MainWindow 里重复的 ScrollBar 与 Thumb 样式

用法： python tools/ui-audit/b4-controls.py [--apply]
"""
import os
import re
import sys

ROOT = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "..", "src", "SoundVault.App")
APPLY = "--apply" in sys.argv

INLINE_CB = re.compile(r'\s*<CheckBox\.Template>.*?</CheckBox\.Template>', re.S)

# 具名 CheckBox 样式整体替换成空壳
CB_SHELLS = {
    "Dialogs/LogExportDialog.xaml": "DarkCheck",
    "Dialogs/SettingsDialog.xaml": "Check",
}

# 整个 <Style ...> 块删除（重复的滚动条 / 滑块把手）
DROP_STYLES = [
    ("Dialogs/SettingsDialog.xaml", r'<Style TargetType="ScrollBar">'),
    ("MainWindow.xaml", r'<Style x:Key="ScrollThumbStyle" TargetType="Thumb">'),
    ("MainWindow.xaml", r'<Style TargetType="ScrollBar">'),
]


def drop_style(text, header):
    start = text.find(header)
    if start < 0:
        return text, False
    end = text.find("</Style>", start)
    if end < 0:
        return text, False
    end += len("</Style>")
    # 顺手吃掉后面的空行
    while end < len(text) and text[end] in "\r\n":
        end += 1
    return text[:start] + text[end:], True


def main():
    for rel in ("Dialogs/ExportDialog.xaml", "Dialogs/ThemeDialog.xaml"):
        path = os.path.normpath(os.path.join(ROOT, rel))
        text = open(path, encoding="utf-8").read()
        new, n = INLINE_CB.subn("", text)
        print("%-34s 内联 CheckBox 模板删除 %d 处" % (rel, n))
        if APPLY and new != text:
            open(path, "w", encoding="utf-8").write(new)

    for rel, key in CB_SHELLS.items():
        path = os.path.normpath(os.path.join(ROOT, rel))
        text = open(path, encoding="utf-8").read()
        start = text.find('<Style x:Key="%s" TargetType="CheckBox">' % key)
        if start < 0:
            print("%-34s 未找到样式 %s" % (rel, key))
            continue
        end = text.find("</Style>", start) + len("</Style>")
        shell = ('<Style x:Key="%s" TargetType="CheckBox" BasedOn="{StaticResource {x:Type CheckBox}}"/>'
                 % key)
        text = text[:start] + shell + text[end:]
        print("%-34s %s → 空壳（BasedOn 隐式 CheckBox）" % (rel, key))
        if APPLY:
            open(path, "w", encoding="utf-8").write(text)

    for rel, header in DROP_STYLES:
        path = os.path.normpath(os.path.join(ROOT, rel))
        text = open(path, encoding="utf-8").read()
        text, ok = drop_style(text, header)
        print("%-34s 删除样式块 %s：%s" % (rel, header[:46], "OK" if ok else "未找到"))
        if APPLY and ok:
            open(path, "w", encoding="utf-8").write(text)

    print("预演完成" if not APPLY else "已写入")


if __name__ == "__main__":
    sys.exit(main())
