# -*- coding: utf-8 -*-
"""B1 字号迁移：把业务 XAML 里的 FontSize 字面量换成 token（规范 §3.1 映射表）。

用法： python tools/ui-audit/b1-fonts.py [仓库 src 路径] [--apply]

不加 --apply 只打印将要改的行。
"""
import os
import re
import sys

ROOT = os.path.abspath(sys.argv[1] if len(sys.argv) > 1 and not sys.argv[1].startswith("-")
                       else os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "..", "src"))
APPLY = "--apply" in sys.argv

# 规范 §3.1 旧值 → token
MAP = {
    "8": "FontCardMeta", "8.5": "FontCardMeta", "9": "FontCardMeta",
    "9.5": "FontCardMeta", "10": "FontCardMeta",
    "10.5": "FontDetailSmall",
    "11": "FontSide", "11.5": "FontSide",
    "12": "FontCard", "12.5": "FontCard", "13": "FontCard",
    "13.5": "FontInput", "14": "FontInput", "14.5": "FontInput", "15": "FontInput",
    "16": "FontSection", "17": "FontSection",
    "18": "FontTitle", "22": "FontPage", "30": "FontTitle",
}

FONT_RE = re.compile(r'FontSize\s*=\s*"([0-9.]+)"')

# 这些文件是 token 的定义处，不能替换
SKIP = ("metrics.xaml", "components.xaml", "dark.xaml", "light.xaml")


def main():
    hits = []
    changed = 0

    for base, dirs, files in os.walk(ROOT):
        low = base.lower()
        if os.sep + "obj" in low or os.sep + "bin" in low:
            continue
        for f in files:
            if not f.endswith(".xaml") or f.lower() in SKIP:
                continue

            p = os.path.join(base, f)
            with open(p, encoding="utf-8", errors="replace") as fh:
                text = fh.read()

            def repl(m):
                v = m.group(1)
                token = MAP.get(v)
                if token is None:
                    return m.group(0)
                hits.append((os.path.relpath(p, ROOT), v, token))
                return 'FontSize="{DynamicResource %s}"' % token

            new = FONT_RE.sub(repl, text)

            if new != text:
                changed += 1
                if APPLY:
                    with open(p, "w", encoding="utf-8") as fh:
                        fh.write(new)

    print("FontSize 字面量命中 %d 处，涉及 %d 个文件%s" %
          (len(hits), changed, "（已写入）" if APPLY else "（预演，未写入）"))

    for rel, v, token in hits[:25]:
        print("  %-52s %-5s -> %s" % (rel, v, token))
    if len(hits) > 25:
        print("  … 其余 %d 处省略" % (len(hits) - 25))

    unknown = [h for h in hits if h[1] not in MAP]
    if unknown:
        print("未映射的值（需人工决定）：")
        for rel, v, token in unknown[:10]:
            print("  %s  %s" % (rel, v))

    return 0


if __name__ == "__main__":
    sys.exit(main())
