# -*- coding: utf-8 -*-
"""验证 RIFF INFO 文本编码：确认这些素材的 INAM/ICMT 是 GBK 而不是 UTF-8。

用法：python tools/ui-audit/info-encoding-check.py "<wav 路径>"
"""
import struct
import sys


def chunks(buf):
    pos = 12

    while pos + 8 <= len(buf):
        cid = buf[pos:pos + 4]
        size = struct.unpack("<I", buf[pos + 4:pos + 8])[0]
        body = buf[pos + 8:pos + 8 + size]
        yield cid, body
        pos += 8 + size + (size & 1)


def show(name, raw):
    raw = raw.rstrip(b"\x00")

    for enc in ("utf-8", "gbk", "latin-1"):
        try:
            text = raw.decode(enc)
        except UnicodeDecodeError:
            print("  %-6s %-8s 解码失败" % (name, enc))
            continue

        print("  %-6s %-8s %r" % (name, enc, text))


def main():
    path = sys.argv[1]
    buf = open(path, "rb").read()

    for cid, body in chunks(buf):
        if cid == b"LIST" and body[:4] == b"INFO":
            pos = 4

            while pos + 8 <= len(body):
                sub = body[pos:pos + 4]
                size = struct.unpack("<I", body[pos + 4:pos + 8])[0]
                raw = body[pos + 8:pos + 8 + size]
                show(sub.decode("latin-1"), raw)
                pos += 8 + size + (size & 1)

        if cid == b"bext":
            show("bext.descr", body[:256])


if __name__ == "__main__":
    main()
