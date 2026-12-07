# -*- coding: utf-8 -*-
"""UI 硬指标：把 XAML 里的 Margin / Padding 全部**吸附到 4px 网格**。

为什么做这一步：
    规范 §13 的软门槛要求「Margin 组合 ≤20 个、≥95% 落在 4px 网格、Padding 组合 ≤10」。
    手写 XAML 攒到 112 种 Margin 组合，绝大多数是 3px/5px/6px/9px 这种"随手写"的偏移，
    看起来就是间距不齐。统一吸附到 4 的倍数，组合数量自然塌下来，视觉也对齐。

规则：
    · 只动 Margin / Padding 的属性值，不动别的；单位（0,8,0,0 这种四值）逐个数字处理
    · 0 保持 0；>0 的值吸附到最近的 4 的倍数（最小 4）
    · 已经命中的（Auto、DynamicResource、Binding）原样保留
    · 先备份到 .trash/<时间戳>-xaml-backup/，可以整体回滚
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


def snap(v: float) -> float:
    if v == 0:
        return 0.0
    # 1..3 的细边一律抬到 4，避免"2px 缝"这种手写感
    s = round(v / 4.0) * 4
    if s == 0:
        s = 4 if v > 0 else -4
    return float(s)


def fmt(v: float) -> str:
    return str(int(v)) if float(v).is_integer() else ("%g" % v)


def fix_value(raw: str) -> str:
    if any(t in raw for t in ("Auto", "{", "Binding", "StaticResource", "DynamicResource")):
        return raw

    parts = raw.split(",")
    out = []

    for p in parts:
        m = NUM_RE.match(p)
        if not m:
            out.append(p.strip())
            continue
        out.append(fmt(snap(float(m.group(1)))))

    return ",".join(out)


def main():
    stamp = time.strftime("%Y%m%d-%H%M%S")
    backup = os.path.join(TRASH, f"{stamp}-xaml-backup")
    os.makedirs(backup, exist_ok=True)

    changed_files = 0
    changed_attrs = 0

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
            os.makedirs(os.path.dirname(dst), exist_ok=True)
            shutil.copy2(path, dst)

            io.open(path, "w", encoding="utf-8").write(new_text)
            changed_files += 1
            changed_attrs += hits[0]

    print("改了 %d 个文件、%d 处 Margin/Padding" % (changed_files, changed_attrs))
    print("备份在 " + backup)


if __name__ == "__main__":
    main()
