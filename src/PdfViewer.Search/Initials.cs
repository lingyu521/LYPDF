// SPDX-License-Identifier: GPL-3.0-only
using System.Runtime.InteropServices;
namespace PdfViewer.Search;

// Derived from the default mainland reading in Unicode Unihan kMandarin.
// The input spans exactly one original folder or one leaf. No reading crosses a boundary.
internal static unsafe class Initials
{
    static readonly byte[] Map = Load();
    static byte[] Load()
    {
        using var s = typeof(Initials).Assembly.GetManifestResourceStream("PdfViewer.Search.Initials") ?? throw new InvalidDataException();
        var m = new byte[0x34000]; s.ReadExactly(m); return m;
    }
    internal static void Ready() => _ = Map.Length;
    [UnmanagedCallersOnly]
    internal static int Project(char* p, int len, byte* dst)
    {
        try
        {
            for (int i = 0; i < len; i++)
            {
                char c = p[i], next = i + 1 < len ? p[i + 1] : '\0', prev = i > 0 ? p[i - 1] : '\0';
                if (char.IsSurrogatePair(c, next))
                {
                    int scalar = char.ConvertToUtf32(c, next);
                    dst[i] = scalar < Map.Length ? Map[scalar] : (byte)0;
                    dst[++i] = 1; continue;
                }
                dst[i] = c switch
                {
                    '重' when next is '庆' or '慶' or '复' or '複' or '合' or '新' or '叠' or '疊' or '建' or '做' or '绘' or '排' => (byte)'c',
                    '重' when next is '力' or '量' or '载' or '點' or '点' or '心' or '型' or '要' || prev is '承' or '配' or '荷' or '起' => (byte)'z',
                    '行' when prev is '银' or '銀' or '同' || next is '业' or '業' or '列' or '高' => (byte)'h',
                    '行' when prev is '步' or '人' or '车' or '車' or '通' or '下' or '上' || next is '政' or '走' or '人' or '驶' or '駛' => (byte)'x',
                    '长' or '長' when next is '度' or '边' or '沙' or '春' or '安' or '江' or '城' or '廊' or '宽' or '轴' || prev is '总' or '全' or '加' or '延' or '超' => (byte)'c',
                    '长' or '長' when prev is '院' or '站' or '组' or '局' or '校' or '所' or '生' or '增' => (byte)'z',
                    '乐' or '樂' when prev is '音' or '声' || next is '器' or '队' or '厅' => (byte)'y',
                    '厦' or '廈' when next is '门' or '門' => (byte)'x',
                    '厦' or '廈' when prev == '大' => (byte)'s',
                    '朝' when next == '阳' || next == '向' => (byte)'c',
                    '地' when next is '下' or '上' or '面' or '基' or '板' or '块' or '库' => (byte)'d',
                    '单' when next is '体' or '位' or '元' or '层' or '线' => (byte)'d',
                    '调' or '調' when next is '整' or '试' or '节' or '平' or '配' => (byte)'t',
                    '调' or '調' when prev == '空' || next is '查' or '研' or '度' => (byte)'d',
                    '给' or '給' when next is '排' or '水' or '气' => (byte)'j',
                    '柏' when next == '油' => (byte)'b',
                    '侧' when next is '面' or '向' => (byte)'c',
                    '曾' when next is '用' or '经' => (byte)'c',
                    '薄' when next is '板' or '膜' or '壁' => (byte)'b',
                    '藏' when next is '书' or '品' => (byte)'c',
                    '藏' when prev == '西' => (byte)'z',
                    '处' or '處' when next is '理' or '置' => (byte)'c',
                    _ => Map[c]
                };
            }
            return 1;
        }
        catch { return 0; }
    }
}
