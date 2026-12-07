# -*- coding: utf-8 -*-
"""UI 硬指标第二遍：把 Margin / Padding 压到**一把尺子**上。

第一遍只吸附 4px（100% 命中了），但组合数还是 66/22 —— 因为数值跨度太多（4/8/12/16/20/24/32…）。
这一遍做两件事：
    1) 阶梯化：1–6→4，7–12→8，13–18→12，19–26→16，27–34→24，34+→32（远大于 32 的一律 32）
    2) 写法压缩：`4,4,4,4` → `4`；`0,8,0,8` → `0,8`；`4,8,4,8` → `4,8`（WPF 的简写形式）
这样同一套间距只会剩下十几种写法。
"""
import io
import os
import re
import shutil
import sys
import time

ROOT = sys.argv[1] if len(sys.argv) > 1 else r"D:\deepseek harness workspace\SoundVault\v1.0.4\v1.0.4.5\src\SoundVault.App"
TRASH = r"D:\deepseek harness workspace\.trash"

ATTR_RE = re.compile(r'\b(Margin|Padding)\s*=\s*"([^"]+)"')
NUM_RE = re.compile(r'^\s*(-?\d+(?:\.\d+)?)\s*$')

LADDER = [(6, 4), (12, 8), (18, 12), (26, 16), (34, 24), (10 ** 9, 32)]


def ladder(v: float) -> int:
    if v == 0:
        return 0

    sign = -1 if v < 0 else 1
    a = abs(v)

    for limit, target in LADDER:
        if a <= limit:
            return sign * target

    return sign * 32


def fmt(nums) -> str:
    return ",".join(str(n) for n in nums)


def compress(nums):
    """WPF Margin 支持 1/2/4 值写法，压成最短的等价形式。"""
    if len(nums) != 4:
        return nums

    l, t, r, b = nums

    if l == t == r == b:
        return [l]

    if l == r and t == b:          # 左右相同、上下相同
        return [l, t]

    return [l, t, r, b]


def fix_value(raw: str) -> str:
    if any(t in raw for t in ("Auto", "{", "Binding", "StaticResource", "DynamicResource")):
        return raw

    nums = []

    for p in raw.split(","):
        m = NUM_RE.match(p)
        if not m:
            return raw              # 混了别的东西就不动
        nums.append(ladder(float(m.group(1))))

    return fmt(compress(nums))


def main():
    stamp = time.strftime("%Y%m%d-%H%M%S")
    backup = os.path.join(TRASH, f"{stamp}-xaml-backup2")
    os.makedirs(backup, exist_ok=True)

    files = attrs = 0

    for base, dirs, names in os.walk(ROOT):
        dirs[:] = [d for d in dirs if d not in ("bin", "obj")]

        for n in names:
            if not n.endswith(".xaml"):
                continue

            path = os.path.join(base, n)
            text = io.open(path, encoding="utf-8").read()
            hits = [0]

            def repl(m):
                new = fix_value(m.group(2))
                if new != m.group(2):
                    hits[0] += 1
                return '%s="%s"' % (m.group(1), new)

            new_text = ATTR_RE.sub(repl, text)

            if new_text == text:
                continue

            rel = os.path.relpath(path, ROOT)
            dst = os.path.join(backup, rel)
            os.makedirs(os.path.dirname(dst) or ".", exist_ok=True)
            shutil.copy2(path, dst)

            io.open(path, "w", encoding="utf-8").write(new_text)
            files += 1
            attrs += hits[0]

    print("第二遍：改了 %d 个文件、%d 处" % (files, attrs))
    print("备份在 " + backup)


if __name__ == "__main__":
    main()
