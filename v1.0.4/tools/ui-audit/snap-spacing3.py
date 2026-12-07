# -*- coding: utf-8 -*-
"""UI 硬指标第三遍（保守版）：把 Margin / Padding 收进白名单，但**绝不拉坏版面**。

规则：
    · 白名单 = 出现最多的 N 种写法 + 必须保留 "0"
    · 未知写法 → 吸附到最接近的白名单写法，但**四值 L1 距离 > 4 就不动**
      （宁可多留一种写法，也不把 32px 的间距压成 12px）
    · 只动 Margin / Padding 的字面值，别的属性一律不碰
"""
import io
import os
import re
import shutil
import sys
import time
from collections import Counter

ROOT = sys.argv[1] if len(sys.argv) > 1 else r"D:\deepseek harness workspace\SoundVault\v1.0.4\v1.0.4.5\src\SoundVault.App"
TRASH = r"D:\deepseek harness workspace\.trash"
LIMIT = 20
MAX_DISTANCE = 4

ATTR_RE = re.compile(r'\b(Margin|Padding)\s*=\s*"([^"]+)"')
NUM_RE = re.compile(r'^\s*(-?\d+(?:\.\d+)?)\s*$')


def values(s):
    if any(t in s for t in ("Auto", "{", "Binding", "StaticResource", "DynamicResource")):
        return None

    out = []

    for p in s.split(","):
        m = NUM_RE.match(p)
        if not m:
            return None
        out.append(int(float(m.group(1))))

    if len(out) == 1:
        return [out[0]] * 4
    if len(out) == 2:
        return [out[0], out[1], out[0], out[1]]
    if len(out) == 4:
        return out

    return None


def render(v):
    l, t, r, b = v

    if l == t == r == b:
        return str(l)
    if l == r and t == b:
        return "%d,%d" % (l, t)

    return "%d,%d,%d,%d" % (l, t, r, b)


def main():
    files = []
    counter = Counter()

    for base, dirs, names in os.walk(ROOT):
        dirs[:] = [d for d in dirs if d not in ("bin", "obj")]

        for n in names:
            if not n.endswith(".xaml"):
                continue

            path = os.path.join(base, n)
            text = io.open(path, encoding="utf-8").read()
            files.append((path, text))

            for m in ATTR_RE.finditer(text):
                if values(m.group(2)) is not None:
                    counter[m.group(2)] += 1

    # 白名单：高频写法本身（归一成最短写法）+ "0"
    allow = Counter()

    for s, n in counter.items():
        allow[render(values(s))] += n

    top = [s for s, _ in allow.most_common(LIMIT)]

    if "0" not in top:
        top.append("0")

    allow_vec = {s: values(s) for s in top}

    def nearest(v):
        best, bestd = None, 10 ** 9

        for s, av in allow_vec.items():
            d = sum(abs(a - b) for a, b in zip(v, av))
            if d < bestd:
                best, bestd = s, d

        return best, bestd

    stamp = time.strftime("%Y%m%d-%H%M%S")
    backup = os.path.join(TRASH, f"{stamp}-xaml-backup4")
    os.makedirs(backup, exist_ok=True)

    changed = 0
    skipped = 0

    for path, text in files:
        hits = [0]

        def repl(m):
            nonlocal skipped
            v = values(m.group(2))
            if v is None:
                return m.group(0)

            shortest = render(v)
            if shortest != m.group(2):
                hits[0] += 1
                return '%s="%s"' % (m.group(1), shortest)

            if shortest in allow_vec:
                return m.group(0)

            best, d = nearest(v)

            if d > MAX_DISTANCE:
                skipped += 1
                return m.group(0)

            hits[0] += 1
            return '%s="%s"' % (m.group(1), best)

        new_text = ATTR_RE.sub(repl, text)

        if new_text == text:
            continue

        rel = os.path.relpath(path, ROOT)
        dst = os.path.join(backup, rel)
        os.makedirs(os.path.dirname(dst) or ".", exist_ok=True)
        shutil.copy2(path, dst)

        io.open(path, "w", encoding="utf-8").write(new_text)
        changed += hits[0]

    print("白名单 %d 种：%s" % (len(top), " | ".join(top)))
    print("改写 %d 处；因距离过大跳过 %d 处（保版面）" % (changed, skipped))
    print("备份在 " + backup)


if __name__ == "__main__":
    main()
