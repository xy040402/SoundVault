# -*- coding: utf-8 -*-
"""按 音匣-UI规范v2.md 静态扫 XAML：Margin / Padding / 高度 / 宽度 / 圆角 / 字号。

用法：
    python tools/ui-audit/spec-scan.py            # 汇总 + Top 违规
    python tools/ui-audit/spec-scan.py --list      # 逐条列出
"""
import io
import os
import re
import sys
from collections import Counter, defaultdict

ROOT = r"D:\deepseek harness workspace\SoundVault\v1.0.4\v1.0.4.4\src\SoundVault.App"

# 规范 §3.3 的 20 种 Margin 白名单
MARGIN_OK = {
    "0", "0,0,0,0",
    "0,2,0,0", "0,4,0,0", "0,8,0,0", "0,12,0,0", "0,16,0,0", "0,20,0,0",
    "0,0,0,8", "0,0,8,0", "0,0,4,0",
    "8,0,0,0", "16,0,0,0",
    "8,0,8,0", "12,0,12,0",
    "12", "24",
    "10,8,10,8", "8,0", "0,6,0,6", "16",
}

# 规范 §12.1 / §12.2 的落地数值
PADDING_OK = {
    "0", "0,0,0,0",
    "8,0", "8,0,8,0", "10,0", "10,0,10,0", "12,0", "11,0,5,0",
    "8", "10", "12", "16", "14,0,14,0",
}

HEIGHT_OK = {"26", "28", "30", "32", "36", "40", "44", "46", "156", "170", "172", "18", "20", "22", "24", "34", "48"}

PAT_MARGIN = re.compile(r'(?<![\w.])Margin="([^"]+)"')
PAT_PADDING = re.compile(r'(?<![\w.])Padding="([^"]+)"')
PAT_HEIGHT = re.compile(r'(?<![\w.])Height="([0-9.]+)"')
PAT_FONT = re.compile(r'(?<![\w.])FontSize="([0-9.]+)"')


def walk():
    for base, _dirs, files in os.walk(ROOT):
        if "\\obj" in base or "\\bin" in base:
            continue
        for f in files:
            if f.endswith(".xaml"):
                yield os.path.join(base, f)


def main():
    show_all = "--list" in sys.argv

    margin_hits = defaultdict(list)
    padding_hits = defaultdict(list)
    height_hits = defaultdict(list)
    font_hits = defaultdict(list)

    for path in walk():
        rel = os.path.relpath(path, ROOT)
        for n, line in enumerate(io.open(path, encoding="utf-8").read().split("\n"), 1):
            if line.strip().startswith("<!--"):
                continue
            for m in PAT_MARGIN.finditer(line):
                v = m.group(1).strip()
                if "{" in v:
                    continue
                margin_hits[v].append("%s:%d" % (rel, n))
            for m in PAT_PADDING.finditer(line):
                v = m.group(1).strip()
                if "{" in v:
                    continue
                padding_hits[v].append("%s:%d" % (rel, n))
            for m in PAT_HEIGHT.finditer(line):
                v = m.group(1).strip()
                height_hits[v].append("%s:%d" % (rel, n))
            for m in PAT_FONT.finditer(line):
                font_hits[m.group(1).strip()].append("%s:%d" % (rel, n))

    print("== 字面量 FontSize（应为 0）")
    for v, where in sorted(font_hits.items()):
        print("  %-6s %d 处" % (v, len(where)))
    if not font_hits:
        print("  无")

    print("\n== 不在白名单的 Margin（规范 §3.3 只允许 20 种）")
    bad = {v: w for v, w in margin_hits.items() if v not in MARGIN_OK}
    total_bad = sum(len(w) for w in bad.values())
    print("  白名单外组合 %d 种 / %d 处（总 %d 种 / %d 处）"
          % (len(bad), total_bad, len(margin_hits), sum(len(w) for w in margin_hits.values())))
    for v, w in sorted(bad.items(), key=lambda kv: -len(kv[1]))[:15]:
        print("  %-14s %2d 处  %s" % (v, len(w), ", ".join(w[:4]) + (" …" if len(w) > 4 else "")))

    print("\n== 不在白名单的 Padding")
    badp = {v: w for v, w in padding_hits.items() if v not in PADDING_OK}
    print("  白名单外 %d 种 / %d 处" % (len(badp), sum(len(w) for w in badp.values())))
    for v, w in sorted(badp.items(), key=lambda kv: -len(kv[1]))[:12]:
        print("  %-14s %2d 处  %s" % (v, len(w), ", ".join(w[:4]) + (" …" if len(w) > 4 else "")))

    print("\n== 非常见固定高度（规范 §12.2：26/28/30/32…）")
    odd = {v: w for v, w in height_hits.items() if v not in HEIGHT_OK}
    for v, w in sorted(odd.items(), key=lambda kv: -len(kv[1])):
        print("  Height=%-6s %2d 处  %s" % (v, len(w), ", ".join(w[:3]) + (" …" if len(w) > 3 else "")))

    if show_all:
        print("\n== 全部 Margin 组合")
        for v, w in sorted(margin_hits.items(), key=lambda kv: -len(kv[1])):
            mark = "" if v in MARGIN_OK else "  ← 白名单外"
            print("  %-14s %2d 处%s" % (v, len(w), mark))


if __name__ == "__main__":
    main()
