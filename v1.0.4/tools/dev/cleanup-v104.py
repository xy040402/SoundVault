# -*- coding: utf-8 -*-
"""整理 v1.0.4 工程：只留「源代码 + 文档 + 安装包」，1.0.4.5 额外保留可运行产物。

规则
  · 所有版本：删 bin / obj / _local（编译中间产物与可运行副本）
  · 1.0.4.4：把 _local\\dist 里的安装包搬到版本根目录，再删 _local
  · 1.0.4.5：保留 _local\\dist（可运行：app\\音匣.exe + Setup.exe），只删 _local\\build 与 bin/obj
  · 1.0.4.1~.3 没有安装包，只有单文件 exe —— 按"删可运行内容"的规则，exe 一并删掉

不备份：这些都是可重新编译的产物（安装包已单独留出）。删之前先打印清单。
用法：python cleanup-v104.py [--apply]
"""
import os
import shutil
import sys

ROOT = r"D:\deepseek harness workspace\SoundVault\v1.0.4"
APPLY = "--apply" in sys.argv

OLD = ["v1.0.4", "v1.0.4.1", "v1.0.4.2", "v1.0.4.3", "v1.0.4.4"]
CURRENT = None      # 1.0.4.5 全部保留，不动


def dir_size(p):
    total = 0
    for base, _, files in os.walk(p):
        for f in files:
            try:
                total += os.path.getsize(os.path.join(base, f))
            except OSError:
                pass
    return total


def find_build_dirs(root):
    hits = []
    for base, dirs, _ in os.walk(root):
        for d in list(dirs):
            if d in ("bin", "obj", ".vs", "TestResults"):
                hits.append(os.path.join(base, d))
                dirs.remove(d)
    return hits


def remove(path, label):
    size = dir_size(path) if os.path.isdir(path) else os.path.getsize(path)
    print("  %s %-58s %8.1f MB" % ("删" if APPLY else "将删", label, size / 1024 / 1024))
    if APPLY:
        if os.path.isdir(path):
            shutil.rmtree(path, ignore_errors=True)
        else:
            os.remove(path)
    return size


def main():
    total_before = dir_size(ROOT)
    saved = 0

    for v in OLD:
        vdir = os.path.join(ROOT, v)
        if not os.path.isdir(vdir):
            continue

        print("\n" + v)

        # ① 先捞安装包（1.0.4.4 / 1.0.4.5 在 _local\dist 下）
        dist = os.path.join(vdir, "_local", "dist")
        if os.path.isdir(dist):
            for f in os.listdir(dist):
                if f.lower().endswith("setup.exe"):
                    dst = os.path.join(vdir, f)
                    if not os.path.exists(dst):
                        print("  留 %-58s ← _local\\dist" % f)
                        if APPLY:
                            shutil.copy2(os.path.join(dist, f), dst)

        # ② bin / obj
        for d in find_build_dirs(vdir):
            saved += remove(d, os.path.relpath(d, vdir))

        # ③ _local
        local = os.path.join(vdir, "_local")
        if os.path.isdir(local):
            if v == CURRENT:
                build = os.path.join(local, "build")
                if os.path.isdir(build):
                    saved += remove(build, "_local\\build（中间产物，dist 保留）")
            else:
                saved += remove(local, "_local（编译产物与可运行副本）")

    after = dir_size(ROOT) if APPLY else total_before - saved

    print("\n清理前 %.0f MB → 清理后 %.0f MB（省 %.0f MB）"
          % (total_before / 1024 / 1024, after / 1024 / 1024, (total_before - after) / 1024 / 1024))

    if not APPLY:
        print("（预演；加 --apply 真正删）")


if __name__ == "__main__":
    main()
