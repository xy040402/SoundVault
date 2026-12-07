# -*- coding: utf-8 -*-
"""对话框 XAML 静态复查：找浅色/深色都会踩的硬编码与漏样式。

用法：python tools/ui-audit/dialog-scan.py
"""
import io
import os
import re

ROOT = r"D:\deepseek harness workspace\SoundVault\v1.0.4\v1.0.4.4\src\SoundVault.App"

# WPF 具名颜色画刷（走系统调色板，不跟主题走）
NAMED = {
    "White", "Black", "Gray", "LightGray", "DarkGray", "Red", "Green", "Blue",
    "Orange", "Yellow", "Transparent",
}

PAT_HEX = re.compile(r'"#[0-9A-Fa-f]{3,8}"')
PAT_BRUSH_ATTR = re.compile(r'(?:Background|Foreground|BorderBrush|Fill|Stroke)="([^"]+)"')
PAT_BUTTON = re.compile(r'<Button\b[^>]*>')
PAT_STYLE_KEY_USE = re.compile(r'\{(?:Dynamic|Static)Resource ([A-Za-z0-9_.]+)\}')


def walk():
    for base, _dirs, files in os.walk(ROOT):
        if "\\obj" in base or "\\bin" in base:
            continue

        for f in files:
            if f.endswith(".xaml"):
                yield os.path.join(base, f)


def main():
    problems = []

    for path in walk():
        rel = os.path.relpath(path, ROOT)
        if rel.startswith("Themes"):
            continue  # 主题文件本来就是色值表，不算问题
        lines = io.open(path, encoding="utf-8").read().split("\n")

        for n, line in enumerate(lines, 1):
            if line.strip().startswith("<!--"):
                continue

            # ① 写死颜色
            for m in PAT_HEX.finditer(line):
                problems.append((rel, n, "写死颜色 " + m.group(0), line.strip()))

            # ② 具名颜色画刷
            for m in PAT_BRUSH_ATTR.finditer(line):
                val = m.group(1).strip()

                if val in NAMED and val != "Transparent":
                    problems.append((rel, n, "具名颜色 " + val, line.strip()))

            # ③ Button 没套 Style（同一行没有 Style=，且后面 3 行内也没有 <Button.Style>）
            if PAT_BUTTON.search(line) and "Style=" not in line:
                look = "\n".join(lines[n - 1:n + 3])

                if "<Button.Style>" not in look:
                    problems.append((rel, n, "Button 未套样式", line.strip()))

    if not problems:
        print("没有发现问题")
        return

    print("发现 %d 处：" % len(problems))
    cur = None

    for rel, n, kind, text in problems:
        if rel != cur:
            print("\n== " + rel)
            cur = rel

        print("  %4d  %-18s %s" % (n, kind, text[:110]))


if __name__ == "__main__":
    main()
