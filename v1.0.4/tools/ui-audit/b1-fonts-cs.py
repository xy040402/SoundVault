# -*- coding: utf-8 -*-
"""B1 字号迁移（C# 侧）：把 `FontSize = <数字>` 换成 Typo.<token>。

用法： python tools/ui-audit/b1-fonts-cs.py [src路径] [--apply]
"""
import os
import re
import sys

ROOT = os.path.abspath(sys.argv[1] if len(sys.argv) > 1 and not sys.argv[1].startswith("-")
                       else os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "..", "src"))
APPLY = "--apply" in sys.argv

MAP = {
    "8": "CardMeta", "8.5": "CardMeta", "9": "CardMeta", "9.5": "CardMeta", "10": "CardMeta",
    "10.5": "DetailSmall",
    "11": "Side", "11.5": "Side",
    "12": "Card", "12.5": "Card", "13": "Card",
    "13.5": "Input", "14": "Input", "14.5": "Input", "15": "Input",
    "16": "Section", "17": "Section",
    "18": "Title", "22": "Page", "30": "Title",
}

PAT = re.compile(r'FontSize\s*=\s*([0-9]+(?:\.[0-9]+)?)\b')
SKIP_FILES = ("Typo.cs",)


def main():
    hits = []

    for base, dirs, files in os.walk(ROOT):
        low = base.lower()
        if os.sep + "obj" in low or os.sep + "bin" in low:
            continue
        for f in files:
            if not f.endswith(".cs") or f in SKIP_FILES:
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
                return "FontSize = Typo.%s" % token

            new = PAT.sub(repl, text)

            if new != text:
                if APPLY:
                    if "using SoundVault.App.Services;" not in new and "namespace SoundVault.App.Services" not in new:
                        # 文件里已有 using 段就加一条，否则用全限定名最省事
                        new = new.replace("FontSize = Typo.", "FontSize = Services.Typo.")
                    with open(p, "w", encoding="utf-8") as fh:
                        fh.write(new)

    print("C# FontSize 字面量命中 %d 处%s" % (len(hits), "（已写入）" if APPLY else "（预演）"))
    for rel, v, token in hits[:25]:
        print("  %-46s %-5s -> Typo.%s" % (rel, v, token))


if __name__ == "__main__":
    sys.exit(main())
