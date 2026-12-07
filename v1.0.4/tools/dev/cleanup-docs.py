# -*- coding: utf-8 -*-
"""整理仓库 docs/：删掉用不到的东西（先备份到 .trash）。

判断依据：README / CHANGELOG / v1.0.4 文档里**真正被引用**的留下，其余历史截图、
设计候选、内部交接便条、与 Releases 重复的正文都删。
"""
import os
import shutil
import sys
import time

S = r"D:\deepseek harness workspace\SoundVault"
DOCS = os.path.join(S, "docs")
TRASH = r"D:\deepseek harness workspace\.trash"
APPLY = "--apply" in sys.argv

backup = os.path.join(TRASH, time.strftime("%Y%m%d-%H%M%S") + "-docs-cleanup")

# 目录（整删）
dirs = [
    "screenshots",
]

# 文件
files = [
    "release-notes-1.0.2.md",
    "release-notes-1.0.3.md",
    "上下文交接-20261202.md",
    "1.0.2-修复清单.md",
    "设计文档.md",
    # 旧界面截图（README 已换 1.0.4 的新图；07/08 已被 15-AI与语义 取代）
    "images/04-右键菜单.png",
    "images/05-标签页.png",
    "images/07-设置面板.png",
    "images/08-外观对话框.png",
    "images/08-外观页.png",
    # logo 设计候选（final 已定稿）
    "logo/对比.png",
]

# logo 方案候选 + 其余方案 png
for n in os.listdir(os.path.join(DOCS, "logo")):
    if n.startswith("方案") and n.lower().endswith(".png"):
        files.append("logo/" + n)


def size_of(p):
    if os.path.isfile(p):
        return os.path.getsize(p)
    total = 0
    for base, _, fs in os.walk(p):
        for f in fs:
            total += os.path.getsize(os.path.join(base, f))
    return total


def main():
    total = 0
    for d in dirs:
        p = os.path.join(DOCS, d)
        if not os.path.isdir(p):
            continue
        s = size_of(p)
        n = sum(len(fs) for _, _, fs in os.walk(p))
        print("删目录 %-20s %d 个文件 %6.1f MB" % (d, n, s / 1024 / 1024))
        total += s
        if APPLY:
            dst = os.path.join(backup, d)
            os.makedirs(os.path.dirname(dst), exist_ok=True)
            shutil.move(p, dst)

    for f in sorted(set(files)):
        p = os.path.join(DOCS, f.replace("/", os.sep))
        if not os.path.isfile(p):
            continue
        s = size_of(p)
        print("删文件 %-28s %6.1f MB" % (f, s / 1024 / 1024))
        total += s
        if APPLY:
            dst = os.path.join(backup, f.replace("/", os.sep))
            os.makedirs(os.path.dirname(dst), exist_ok=True)
            shutil.move(p, dst)

    print("\n合计 %.1f MB" % (total / 1024 / 1024))
    if APPLY:
        print("备份在 " + backup)
    else:
        print("（预演；加 --apply 真删）")


if __name__ == "__main__":
    main()
