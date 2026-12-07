# -*- coding: utf-8 -*-
"""B2：把具名按钮样式的整段模板换成 BasedOn 空壳（保留 key 名，调用点不用改）。

用法： python tools/ui-audit/b2-shells.py [--apply]
"""
import os
import re
import sys

ROOT = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "..", "src", "SoundVault.App")
APPLY = "--apply" in sys.argv

# 文件 → {样式 key: (BasedOn, 额外 setter 文本)}
TABLE = {
    "Dialogs/UcsPickDialog.xaml": {
        "BtnGhost": ("DialogGhostBtn", ""),
        "BtnPrimary": ("DialogPrimaryBtn", ""),
    },
    "MainWindow.xaml": {
        "IconBtn": ("BtnIcon", '''
            <Setter Property="MinWidth" Value="32"/>
            <Setter Property="FontFamily" Value="Segoe MDL2 Assets"/>
            <Setter Property="FontSize" Value="{DynamicResource FontCardMeta}"/>
            <Setter Property="Focusable" Value="False"/>'''),
        "CloseBtn": ("IconBtn", """
            <Setter Property="MinWidth" Value="26"/>"""),
    },
}

STYLE_RE = r'<Style x:Key="%s" TargetType="Button">.*?</Style>'


def main():
    for rel, styles in TABLE.items():
        path = os.path.normpath(os.path.join(ROOT, rel))

        if not os.path.exists(path):
            print("跳过（不存在）：" + rel)
            continue

        with open(path, encoding="utf-8", errors="replace") as fh:
            text = fh.read()

        for key, (based_on, extra) in styles.items():
            pattern = re.compile(STYLE_RE % re.escape(key), re.S)
            m = pattern.search(text)

            if not m:
                print("跳过（未找到样式）：%s → %s" % (rel, key))
                continue

            shell = ('<Style x:Key="%s" TargetType="Button" BasedOn="{StaticResource %s}">%s\n'
                     '        </Style>' % (key, based_on, extra))

            text = text[:m.start()] + shell + text[m.end():]
            print("已改壳：%s → %s（BasedOn %s）" % (rel, key, based_on))

        if APPLY:
            with open(path, "w", encoding="utf-8") as fh:
                fh.write(text)

    return 0


if __name__ == "__main__":
    sys.exit(main())
