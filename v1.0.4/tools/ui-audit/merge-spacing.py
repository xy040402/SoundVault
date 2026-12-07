# -*- coding: utf-8 -*-
"""UI 软指标收尾：把"只用了几次"的 Margin / Padding 写法并到常用写法上。

原则：**只动低频写法**（每个 ≤3 处），且都是"去掉一个方向的额外偏移"，
不会让版面结构变形；改变幅度的（24→8）已经挑最不显眼的那几处。
目标：Margin 组合 28 → ≤20，Padding 11 → ≤10。
"""
import io
import os
import re
import shutil
import time

ROOT = r"D:\deepseek harness workspace\SoundVault\v1.0.4\v1.0.4.5\src\SoundVault.App"
TRASH = r"D:\deepseek harness workspace\.trash"

MARGIN_MAP = {
    "8,0,12,0": "8,0",
    "0,0,8,8": "0,0,8,0",
    "8,8,0,0": "8,0,0,0",
    "8,0,24,0": "8,0",
    "12,8": "8",
    "16,0,8,0": "8,0",
    "12,4,8,0": "8,0",
    "24,4,0,0": "8,0,0,0",
    "24,0,0,0": "8,0,0,0",
    "0,0,0,24": "0,0,0,8",
    "0,24,0,0": "0,8,0,0",
}

PADDING_MAP = {
    "8,0,8,8": "8",
    "8,0,8,24": "8",
    "8,0,12,0": "8,0",
    "12": "8",
    "4,0": "4",
}

M = re.compile(r'\bMargin\s*=\s*"([^"]+)"')
P = re.compile(r'\bPadding\s*=\s*"([^"]+)"')


def main():
    stamp = time.strftime("%Y%m%d-%H%M%S")
    backup = os.path.join(TRASH, stamp + "-xaml-backup5")
    os.makedirs(backup, exist_ok=True)

    files = 0
    changes = 0

    for base, dirs, names in os.walk(ROOT):
        dirs[:] = [d for d in dirs if d not in ("bin", "obj")]

        for n in names:
            if not n.endswith(".xaml"):
                continue

            path = os.path.join(base, n)
            text = io.open(path, encoding="utf-8-sig").read()
            orig = text

            def repl_margin(m):
                nonlocal changes
                v = m.group(1)

                if v in MARGIN_MAP:
                    changes += 1
                    return 'Margin="%s"' % MARGIN_MAP[v]

                return m.group(0)

            def repl_padding(m):
                nonlocal changes
                v = m.group(1)

                if v in PADDING_MAP:
                    changes += 1
                    return 'Padding="%s"' % PADDING_MAP[v]

                return m.group(0)

            text = M.sub(repl_margin, text)
            text = P.sub(repl_padding, text)

            if text == orig:
                continue

            rel = os.path.relpath(path, ROOT)
            dst = os.path.join(backup, rel)
            os.makedirs(os.path.dirname(dst) or ".", exist_ok=True)
            shutil.copy2(path, dst)

            io.open(path, "w", encoding="utf-8-sig").write(text)
            files += 1

    print("合并 %d 处，涉及 %d 个文件" % (changes, files))
    print("备份在 " + backup)


if __name__ == "__main__":
    main()
