# -*- coding: utf-8 -*-
"""按 WCAG 计算浅色皮肤的关键对比度，找出"看不见"的组合。

用法：python tools/ui-audit/contrast-light.py
"""
import io
import re

LIGHT = r"D:\deepseek harness workspace\SoundVault\v1.0.4\v1.0.4.4\src\SoundVault.App\Themes\Light.xaml"
DARK = r"D:\deepseek harness workspace\SoundVault\v1.0.4\v1.0.4.4\src\SoundVault.App\Themes\Dark.xaml"

PAT = re.compile(r'x:Key="([^"]+)"\s+Color="(#[0-9A-Fa-f]{6,8})"')


def parse(path):
    out = {}
    for m in PAT.finditer(io.open(path, encoding="utf-8").read()):
        out[m.group(1)] = m.group(2)
    return out


def rgba(hexv):
    h = hexv.lstrip("#")

    if len(h) == 6:
        h = "FF" + h

    a = int(h[0:2], 16) / 255.0
    r, g, b = (int(h[i:i + 2], 16) for i in (2, 4, 6))
    return a, r, g, b


def over(fg, bg):
    """半透明前景叠到背景上，得到实际看到的颜色。"""
    a, r, g, b = rgba(fg)
    _, br, bgc, bb = rgba(bg)

    return (round(r * a + br * (1 - a)), round(g * a + bgc * (1 - a)), round(b * a + bb * (1 - a)))


def lum(rgb):
    def ch(c):
        c = c / 255.0
        return c / 12.92 if c <= 0.03928 else ((c + 0.055) / 1.055) ** 2.4

    r, g, b = (ch(x) for x in rgb)
    return 0.2126 * r + 0.7152 * g + 0.0722 * b


def ratio(a, b):
    la, lb = lum(a), lum(b)
    hi, lo = max(la, lb), min(la, lb)
    return (hi + 0.05) / (lo + 0.05)


def main():
    light = parse(LIGHT)
    dark = parse(DARK)

    # 背景链：窗口底 → 面板 → 卡片
    win = light.get("WindowBg", "#FFFFFF")
    panel = light.get("PanelBg", "#FFFFFF")
    card = light.get("CardBg", "#FFFFFF")

    base = over(win, "#FFFFFFFF")
    panel_on = over(panel, "#FFFFFFFF")
    card_on = over(card, "#FFFFFFFF")

    print("== 浅色：底色实色")
    print("  WindowBg →", base)
    print("  PanelBg  →", panel_on)
    print("  CardBg   →", card_on)

    pairs = [
        ("TextPrimary", "文本·主", card_on),
        ("TextSecondary", "文本·次", card_on),
        ("TextTertiary", "文本·三", card_on),
        ("TextPrimary", "文本·主(窗口)", base),
        ("TextTertiary", "文本·三(窗口)", base),
        ("Accent", "强调色(卡片)", card_on),
        ("TextSecondary", "文本·次(面板)", panel_on),
    ]

    print("\n== 对比度（WCAG，正文 ≥4.5，次要 ≥3.0）")
    for key, label, bg in pairs:
        fg = over(light[key], "#FFFFFF") if key in light else None

        if fg is None:
            print("  %-18s 缺少 token" % key)
            continue

        print("  %-22s %-6s  vs %-16s = %.2f" % (key, light[key], label, ratio(fg, bg)))

    print("\n== 边框/分隔线（要能看见，≥1.3 一般可辨）")
    for key in ("PanelBorder", "CardBorder", "Divider", "WindowEdge", "ScrollThumb"):
        if key not in light:
            continue

        fg = over(light[key], "#FFFFFF")
        print("  %-14s %-10s on窗=%.2f  on卡=%.2f" %
              (key, light[key], ratio(fg, base), ratio(fg, card_on)))


if __name__ == "__main__":
    main()
