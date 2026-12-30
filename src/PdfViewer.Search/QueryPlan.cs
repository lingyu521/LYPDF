// SPDX-License-Identifier: GPL-3.0-only
using System.Text;
namespace PdfViewer.Search;

internal readonly record struct QueryPlan(string Packet)
{
    // Binary UTF-16 packet: (flags, units, text) per term. '|' binds adjacent alternatives.
    const int Not = 1, Or = 2, Literal = 4, Name = 8, Glob = 16, Path = 32, Drive = 64;
    public static QueryPlan Parse(string input, bool nameOnly = false)
    {
        if (input.Length > 2048) throw new ArgumentException("最多输入 2048 个字符");
        if (input.Length == 0) return new("");
        var packet = new StringBuilder(input.Length + 32);
        int i = 0, terms = 0; bool alt = false;
        while (i < input.Length)
        {
            if (char.IsWhiteSpace(input[i])) { i++; continue; }
            if (input[i] == '|')
            {
                if (terms == 0 || alt) throw new ArgumentException("请在 | 两侧输入关键词");
                alt = true; i++; continue;
            }
            if (++terms > 16) throw new ArgumentException("最多输入 16 组关键词");
            int flags = (alt ? Or : 0) | (nameOnly ? Name : 0); alt = false;
            if (input[i] == '!') { flags |= Not; i++; }
            if (input.AsSpan(i).StartsWith("nopath:", StringComparison.OrdinalIgnoreCase)) { flags |= Name; i += 7; }
            int pos = packet.Length;
            packet.Append("\0\0");
            bool quoted = false;
            while (i < input.Length)
            {
                char c = input[i];
                if (!quoted && (char.IsWhiteSpace(c) || c == '|')) break;
                i++;
                if (c == '"') { quoted = !quoted; flags |= Literal; continue; }
                if (c == 0) throw new ArgumentException("关键词中有无效字符");
                if (c is '*' or '?') flags |= Glob;
                if (c == '\\') flags |= Path;
                packet.Append(c);
            }
            if (quoted) throw new ArgumentException("请补上右侧双引号");
            int n = packet.Length - pos - 2;
            if (n == 0) throw new ArgumentException("请补充搜索关键词");
            if ((flags & Literal) != 0) flags &= ~Glob;
            if (n >= 2 && char.IsAsciiLetter(packet[pos + 2]) && packet[pos + 3] == ':') flags |= Path | Drive;
            packet[pos] = (char)flags; packet[pos + 1] = (char)n;
        }
        if (alt) throw new ArgumentException("请在 | 后输入另一个关键词");
        return new(packet.ToString());
    }
}
