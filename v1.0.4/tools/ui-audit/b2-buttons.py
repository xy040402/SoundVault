# -*- coding: utf-8 -*-
"""B2：把"每个按钮各带一份内联 ControlTemplate"改成引用全局弹窗档。

用法： python tools/ui-audit/b2-buttons.py [src路径] [--apply]

规则：
  - 匹配 <Button ...> ... <Button.Template><ControlTemplate TargetType="Button">…</ControlTemplate></Button.Template> </Button>
  - 模板里出现 Accent 背景 → DialogPrimaryBtn，否则 DialogGhostBtn
  - 保留 Click / x:Name / Margin / Visibility / AutomationProperties.Name / IsEnabled
  - Content：模板里有 TextBlock Text="X" 就用 X，否则沿用原来的 Content 属性
"""
import os
import re
import sys

ROOT = os.path.abspath(sys.argv[1] if len(sys.argv) > 1 and not sys.argv[1].startswith("-")
                       else os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "..", "src"))
APPLY = "--apply" in sys.argv

BLOCK = re.compile(
    r'<Button\b(?P<attrs>(?:(?!</Button>).)*?)<Button\.Template>.*?</Button\.Template>\s*</Button>',
    re.S)

KEEP = ("x:Name", "Click", "Margin", "Visibility", "AutomationProperties.Name", "IsEnabled")


def build(attrs, body):
    # 按原模板高度/底色挑档位：小按钮 → BtnText；主色 → DialogPrimaryBtn；其余 → DialogGhostBtn
    h = re.search(r'Height="([0-9]+)"', body)
    height = int(h.group(1)) if h else 30

    if "Accent" in body:
        style = "DialogPrimaryBtn"
    elif height <= 24:
        style = "BtnText"
    else:
        style = "DialogGhostBtn"

    text = None
    m = re.search(r'<TextBlock[^>]*\bText="([^"]+)"', body)
    if m:
        text = m.group(1)

    if text is None:
        m = re.search(r'\bContent="([^"]+)"', attrs)
        if m:
            text = m.group(1)

    parts = ['<Button']
    for key in KEEP:
        m = re.search(r'\b' + re.escape(key) + r'="([^"]*)"', attrs)
        if m:
            parts.append('%s="%s"' % (key, m.group(1)))

    parts.append('Style="{StaticResource %s}"' % style)
    if text:
        parts.append('Content="%s"' % text)

    return " ".join(parts) + "/>"


def main():
    changed = []

    for base, dirs, files in os.walk(ROOT):
        low = base.lower()
        if os.sep + "obj" in low or os.sep + "bin" in low:
            continue
        for f in files:
            if not f.endswith(".xaml"):
                continue

            p = os.path.join(base, f)
            with open(p, encoding="utf-8", errors="replace") as fh:
                text = fh.read()

            def repl(m):
                new = build(m.group("attrs"), m.group(0))
                changed.append((os.path.relpath(p, ROOT), new[:90]))
                return new

            new_text = BLOCK.sub(repl, text)

            if new_text != text and APPLY:
                with open(p, "w", encoding="utf-8") as fh:
                    fh.write(new_text)

    print("内联按钮模板命中 %d 处%s" % (len(changed), "（已写入）" if APPLY else "（预演）"))
    for rel, snippet in changed:
        print("  %-44s %s" % (rel, snippet))


if __name__ == "__main__":
    sys.exit(main())
