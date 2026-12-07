using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace SoundVault.App.Services;

/// <summary>
/// 需求 4.12 尾巴：iXML 写回（v1.0.4.3）。
///
/// 做法与 bext 不同：iXML 是个**可变长**块，原地改不了长度，所以：
/// 1. 先把整个文件读出来，按 RIFF 顺序枚举所有块；
/// 2. 找有没有 `iXML` 块：有就替换内容，没有就插在 `bext` 后面（没有 bext 就插在 `fmt ` 后面）；
/// 3. 写到同目录的临时文件（音频数据块**原样按字节复制**，不解码不重编码），
///    原文件先备份到 `data/cache/ixml-backup/`，再用临时文件替换。
///
/// 只碰 RIFF 结构，不动 PCM 数据，因此音质与长度都不变（除多出几十~几百字节的 iXML 块）。
/// </summary>
public static class IxmlMeta
{
    public const string ChunkId = "iXML";

    public static string BackupDir => Path.Combine(AppPaths.DataDir, "cache", "ixml-backup");

    /// <summary>读现有 iXML 内容；没有返回 null。</summary>
    public static string? ReadIxml(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var br = new BinaryReader(fs);

            if (fs.Length < 12) return null;
            if (new string(br.ReadChars(4)) != "RIFF") return null;
            br.ReadInt32();
            if (new string(br.ReadChars(4)) != "WAVE") return null;

            long pos = 12;
            while (pos + 8 <= fs.Length)
            {
                fs.Position = pos;
                string id = new string(br.ReadChars(4));
                int size = br.ReadInt32();
                long dataStart = pos + 8;

                if (id == ChunkId && size > 0 && dataStart + size <= fs.Length)
                {
                    fs.Position = dataStart;
                    var bytes = br.ReadBytes(size);
                    return Encoding.UTF8.GetString(bytes).TrimEnd('\0');
                }

                pos = dataStart + size + (size % 2);
            }
        }
        catch { }

        return null;
    }

    /// <summary>
    /// 合并写入：文件里已有 iXML 时，**只改这几个字段，其它原样保留**（原厂/别的软件写的字段不能冲掉）。
    /// </summary>
    public static string Merge(string? existingXml, string note, string? category, string? subCategory)
    {
        if (string.IsNullOrWhiteSpace(existingXml))
            return BuildXml(note, category, subCategory);

        try
        {
            var doc = System.Xml.Linq.XDocument.Parse(existingXml);
            var root = doc.Root;

            if (root is null || !string.Equals(root.Name.LocalName, "BWFXML", StringComparison.OrdinalIgnoreCase))
                return BuildXml(note, category, subCategory);

            void Put(string name, string? value)
            {
                if (string.IsNullOrWhiteSpace(value)) return;

                var el = root.Elements().FirstOrDefault(e => string.Equals(e.Name.LocalName, name, StringComparison.OrdinalIgnoreCase));

                if (el is null) root.Add(new System.Xml.Linq.XElement(name, value));
                else el.Value = value!;
            }

            Put("IXML_VERSION", root.Elements().Any(e => string.Equals(e.Name.LocalName, "IXML_VERSION", StringComparison.OrdinalIgnoreCase)) ? null : "1.5");
            Put("NOTE", note);
            Put("CATEGORY", category);
            Put("SUBCATEGORY", subCategory);

            return doc.Declaration is null
                ? "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n" + doc.ToString()
                : doc.ToString();
        }
        catch
        {
            return BuildXml(note, category, subCategory);   // 原内容不是合法 XML 就退回最小结构
        }
    }

    /// <summary>生成一段最小可用的 iXML。</summary>
    public static string BuildXml(string note, string? category, string? subCategory)
    {
        var sb = new StringBuilder();
        sb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n");
        sb.Append("<BWFXML>\n");
        sb.Append("  <IXML_VERSION>1.5</IXML_VERSION>\n");

        if (!string.IsNullOrWhiteSpace(note))
            sb.Append("  <NOTE>").Append(Escape(note)).Append("</NOTE>\n");

        if (!string.IsNullOrWhiteSpace(category))
            sb.Append("  <CATEGORY>").Append(Escape(category!)).Append("</CATEGORY>\n");

        if (!string.IsNullOrWhiteSpace(subCategory))
            sb.Append("  <SUBCATEGORY>").Append(Escape(subCategory!)).Append("</SUBCATEGORY>\n");

        sb.Append("</BWFXML>\n");
        return sb.ToString();
    }

    private static string Escape(string s)
        => (s ?? "").Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");

    /// <summary>
    /// 写入 iXML。成功返回 true；失败给 <paramref name="error"/>。
    /// 原文件会先备份（备份文件名带时间戳），再被替换。
    /// </summary>
    public static bool TryWrite(string path, string xml, out string error)
    {
        error = "";

        try
        {
            var payload = Encoding.UTF8.GetBytes(xml ?? "");
            if (payload.Length == 0) { error = "内容为空"; return false; }

            var chunks = ReadChunks(path, out string head);
            if (chunks is null) { error = "不是标准 WAV（RIFF/WAVE 头不对）"; return false; }

            // 换掉已有的 iXML，没有就按顺序插
            int replaced = chunks.RemoveAll(c => c.Id == ChunkId);

            int insertAt = chunks.FindIndex(c => c.Id == "bext");
            if (insertAt < 0) insertAt = chunks.FindIndex(c => c.Id == "fmt ");
            if (insertAt < 0) insertAt = 0;
            else insertAt += 1;

            chunks.Insert(insertAt, new Chunk(ChunkId, payload));

            Directory.CreateDirectory(BackupDir);
            string backup = Path.Combine(BackupDir,
                Path.GetFileName(path) + "." + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".bak");
            File.Copy(path, backup, overwrite: true);

            string tmp = path + ".tmp-ixml";
            WriteWav(tmp, head, chunks);

            File.Move(tmp, path, overwrite: true);
            Log.Info("iXML", $"写入 {Path.GetFileName(path)}（{(replaced > 0 ? "替换" : "新增")}，{payload.Length} 字节）；备份={Path.GetFileName(backup)}");
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            Log.Warn("iXML", "写失败 " + path, ex);
            return false;
        }
    }

    private sealed record Chunk(string Id, byte[] Data);

    private static List<Chunk>? ReadChunks(string path, out string head)
    {
        head = "";

        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var br = new BinaryReader(fs);

        if (fs.Length < 12) return null;

        string riff = new string(br.ReadChars(4));
        br.ReadInt32();
        string wave = new string(br.ReadChars(4));
        if (riff != "RIFF" || wave != "WAVE") return null;

        head = riff + "/" + wave;

        var list = new List<Chunk>();
        long pos = 12;

        while (pos + 8 <= fs.Length)
        {
            fs.Position = pos;
            string id = new string(br.ReadChars(4));
            int size = br.ReadInt32();

            if (size < 0) break;

            long dataStart = pos + 8;
            int avail = (int)Math.Min(size, fs.Length - dataStart);
            fs.Position = dataStart;
            var data = br.ReadBytes(avail);

            list.Add(new Chunk(id, data));
            pos = dataStart + size + (size % 2);
        }

        return list;
    }

    private static void WriteWav(string target, string head, List<Chunk> chunks)
    {
        using var fs = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None);
        using var bw = new BinaryWriter(fs);

        long total = 0;
        foreach (var c in chunks) total += 8 + c.Data.Length + (c.Data.Length % 2);

        bw.Write(Encoding.ASCII.GetBytes("RIFF"));
        bw.Write((int)total + 4);
        bw.Write(Encoding.ASCII.GetBytes("WAVE"));

        foreach (var c in chunks)
        {
            bw.Write(Encoding.ASCII.GetBytes(c.Id));
            bw.Write(c.Data.Length);
            bw.Write(c.Data);
            if (c.Data.Length % 2 == 1) bw.Write((byte)0);
        }
    }
}
