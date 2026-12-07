# -*- coding: utf-8 -*-
"""死代码扫描（第二批）：找"只有定义、没有调用"的**私有方法**和**私有字段**。

和第一批的区别：第一批扫的是类型（class/record），这批扫成员。
只读，不删；XAML 事件处理器（名字出现在 xaml 里）会被自动排除。
"""
import os
import re
import sys

ROOT = sys.argv[1] if len(sys.argv) > 1 else r"D:\deepseek harness workspace\SoundVault\v1.0.4\v1.0.4.5\src\SoundVault.App"

METHOD = re.compile(
    r"^[ \t]*(?:private|internal)\s+(?:static\s+|async\s+|override\s+|sealed\s+|new\s+)*"
    r"(?:void|bool|int|long|double|float|string|Task|Task<[^>]+>|IEnumerable<[^>]+>|List<[^>]+>|[A-Z][A-Za-z0-9_<>,.? ]*)"
    r"\s+([A-Za-z_][A-Za-z0-9_]*)\s*\(", re.MULTILINE)

FIELD = re.compile(
    r"^[ \t]*(?:private|internal)\s+(?:static\s+|readonly\s+|volatile\s+|const\s+)*"
    r"[A-Za-z_][A-Za-z0-9_<>,.?\[\] ]*\s+(_[A-Za-z0-9_]+)\s*(?:=|;)", re.MULTILINE)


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
    xaml_text = "\n".join(t for p, t in files.items() if p.endswith(".xaml"))
    dead_methods, dead_fields = [], []

    for path, text in files.items():
        if not path.endswith(".cs") or path.endswith(".g.cs"):
            continue

        for m in METHOD.finditer(text):
            name = m.group(1)
            hits = sum(len(re.findall(r"\b" + re.escape(name) + r"\b", t))
                       for p, t in files.items() if p.endswith(".cs") and not p.endswith(".g.cs"))

            in_xaml = re.search(r"\b" + re.escape(name) + r"\b", xaml_text) is not None

            # hits 包含定义本身一次
            if hits <= 1 and not in_xaml:
                dead_methods.append((name, os.path.relpath(path, ROOT)))

        for m in FIELD.finditer(text):
            name = m.group(1)
            hits = sum(len(re.findall(r"\b" + re.escape(name) + r"\b", t))
                       for p, t in files.items() if p.endswith(".cs") and not p.endswith(".g.cs"))

            in_xaml = re.search(r"\b" + re.escape(name) + r"\b", xaml_text) is not None

            if hits <= 1 and not in_xaml:
                dead_fields.append((name, os.path.relpath(path, ROOT)))

    print("疑似没人调用的私有方法 %d 个：" % len(dead_methods))

    for name, path in sorted(dead_methods, key=lambda x: x[1]):
        print("  %-38s %s" % (name, path))

    print("\n疑似没人用的私有字段 %d 个：" % len(dead_fields))

    for name, path in sorted(dead_fields, key=lambda x: x[1]):
        print("  %-38s %s" % (name, path))


if __name__ == "__main__":
    main()
