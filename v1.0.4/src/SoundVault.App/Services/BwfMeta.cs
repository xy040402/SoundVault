using System;
using System.IO;
using System.Text;

namespace SoundVault.App.Services;

/// <summary>
/// BWF（WAV）的 bext 元数据：**只在已存在 bext 块时原地改 Description**（v1.0.4.3）。
/// 不改文件长度、不重写 RIFF 结构，所以对播放/工程引用零影响；
/// 没有 bext 的文件直接跳过（宁可不写，也不去动人家的文件结构）。
///
/// bext 块里 Description 是固定的 256 字节（ASCII），所以超过 255 个字符会被截断。
/// </summary>
public static class BwfMeta
{
    public const int DescriptionLength = 256;

    /// <summary>读 Description；没有 bext 返回 null。</summary>
    public static string? ReadDescription(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var br = new BinaryReader(fs);

            if (fs.Length < 12) return null;
            if (new string(br.ReadChars(4)) != "RIFF") return null;
            br.ReadInt32();                       // riff size
            if (new string(br.ReadChars(4)) != "WAVE") return null;

            long pos = 12;
            while (pos + 8 <= fs.Length)
            {
                fs.Position = pos;
                string id = new string(br.ReadChars(4));
                int size = br.ReadInt32();
                long dataStart = pos + 8;

                if (id == "bext" && size >= DescriptionLength)
                {
                    fs.Position = dataStart;
                    var bytes = br.ReadBytes(DescriptionLength);
                    return Encoding.ASCII.GetString(bytes).TrimEnd('\0', ' ');
                }

                pos = dataStart + size + (size % 2);   // 块按偶数字节对齐
            }
        }
        catch { }

        return null;
    }

    /// <summary>有没有 bext 块（决定能不能安全原地写）。</summary>
    public static bool HasBext(string path) => ReadDescription(path) is not null;

    /// <summary>把描述写进 bext 的 Description（256 字节定长，原地覆盖）。</summary>
    public static bool TryWriteDescription(string path, string description, out string oldValue)
    {
        oldValue = "";

        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read);
            using var br = new BinaryReader(fs);
            using var bw = new BinaryWriter(fs);

            if (fs.Length < 12) return false;
            if (new string(br.ReadChars(4)) != "RIFF") return false;
            br.ReadInt32();
            if (new string(br.ReadChars(4)) != "WAVE") return false;

            long pos = 12;
            while (pos + 8 <= fs.Length)
            {
                fs.Position = pos;
                string id = new string(br.ReadChars(4));
                int size = br.ReadInt32();
                long dataStart = pos + 8;

                if (id == "bext")
                {
                    if (size < DescriptionLength) return false;   // 结构不对，宁可不碰

                    fs.Position = dataStart;
                    oldValue = Encoding.ASCII.GetString(br.ReadBytes(DescriptionLength)).TrimEnd('\0', ' ');

                    var text = (description ?? "").Replace("\r", " ").Replace("\n", " ");
                    var bytes = new byte[DescriptionLength];
                    var src = Encoding.ASCII.GetBytes(text.Length > DescriptionLength - 1 ? text[..(DescriptionLength - 1)] : text);
                    Array.Copy(src, bytes, src.Length);           // 余下补 0

                    fs.Position = dataStart;
                    bw.Write(bytes);
                    bw.Flush();
                    return true;
                }

                pos = dataStart + size + (size % 2);
            }
        }
        catch { }

        return false;
    }
}
