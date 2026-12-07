# -*- coding: utf-8 -*-
"""死代码扫描：列出"全仓只有自己那一处声明、没有任何引用的类型"。

用法：python tools/code-audit/deadcode-scan.py [根目录]
只做只读统计，不删任何东西；删之前要人工确认（有些是 XAML 里按名字/类型引用的）。
"""
import os
import re
import sys

ROOT = sys.argv[1] if len(sys.argv) > 1 else r"D:\deepseek harness workspace\SoundVault\v1.0.4\v1.0.4.5\src\SoundVault.App"

DECL = re.compile(r"^\s*(?:public|internal)?\s*(?:sealed\s+|abstract\s+|static\s+|partial\s+)*"
                  r"(?:class|record|struct|interface|enum)\s+([A-Za-z_][A-Za-z0-9_]*)", re.MULTILINE)


def read_all():
    files = {}

    for base, dirs, names in os.walk(ROOT):
        dirs[:] = [d for d in dirs if d not in ("bin", "obj")]

        for n in names:
            if n.endswith((".cs", ".xaml")):
                path = os.path.join(base, n)

                try:
                    files[path] = open(path, encoding="utf-8", errors="ignore").read()
                except OSError:
                    pass

    return files


def main():
    files = read_all()
    decls = {}

    for path, text in files.items():
        if path.endswith(".g.cs"):          # XAML 生成文件不参与
            continue

        for m in DECL.finditer(text):
            decls.setdefault(m.group(1), []).append(path)

    dead = []

    for name, where in decls.items():
        # 只保留"只在一个文件里声明一次"的类型
        if len(where) != 1:
            continue

        owner = where[0]
        hits = 0

        for path, text in files.items():
            if path.endswith(".g.cs"):
                continue

            n = len(re.findall(r"\b" + re.escape(name) + r"\b", text))

            if path == owner:
                n -= 1                      # 减去声明本身

            hits += max(0, n)

        if hits == 0:
            dead.append((name, os.path.relpath(owner, ROOT)))

    print("疑似无人引用的类型 %d 个：" % len(dead))

    for name, path in sorted(dead, key=lambda x: x[1]):
        print("  %-28s %s" % (name, path))


if __name__ == "__main__":
    main()
