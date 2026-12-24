using System.Collections.Generic;
using PdfViewer;
using Xunit;

namespace PdfViewer.Tests
{
    /// <summary>页面标签纯逻辑测试（Core 引擎不依赖 PDFium 原生库的部分，可脱离环境运行）。</summary>
    public class PdfPageLabelsTests
    {
        [Fact]
        public void InMemoryLabelRevision_PreservesOriginalAndLinksBothXrefs()
        {
            const string root = "%PDF-1.7\n1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n";
            var pdf = System.Text.Encoding.ASCII.GetBytes(root +
                "xref\n0 2\n0000000000 65535 f \n0000000009 00000 n \ntrailer\n<< /Root 1 0 R /Size 2 >>\n" +
                $"startxref\n{root.Length}\n%%EOF\n");
            var before = pdf.ToArray();
            var output = PdfPageLabels.WithPageLabels(pdf, [new PageLabelRule { PageIndex = 0, Prefix = "A-1" }], 1);
            Assert.NotNull(output);
            Assert.Equal(before, pdf);
            Assert.Equal(before, output[..before.Length]);
            string text = System.Text.Encoding.ASCII.GetString(output);
            Assert.Contains($"/Prev {root.Length}", text);
            Assert.Contains("/PageLabels 2 0 R", text);
            int start = int.Parse(text.Split("startxref\n")[^1].Split('\n')[0]);
            Assert.StartsWith("xref\n", text[start..]);
            Assert.Equal(text.IndexOf("2 0 obj", StringComparison.Ordinal), int.Parse(text[start..].Split('\n')[3][..10]));
        }

        [Fact]
        public void InMemoryLabelRevision_UnsupportedInputDoesNotMutateUndoData()
        {
            byte[] bytes = "%PDF-1.7\nstartxref\n9\n%%EOF"u8.ToArray();
            var before = bytes.ToArray();
            Assert.Null(PdfPageLabels.WithPageLabels(bytes, null, 3));
            Assert.Equal(before, bytes);
        }

        [Fact]
        public void GetLabelForPage_NoRules_ReturnsDefaultNumber()
        {
            Assert.Equal("1", PdfPageLabels.GetLabelForPage(null, 0));
            Assert.Equal("5", PdfPageLabels.GetLabelForPage(new List<PageLabelRule>(), 4));
        }

        [Fact]
        public void GetLabelForPage_DecimalStyle_CountsFromStart()
        {
            var rules = new List<PageLabelRule>
            {
                new PageLabelRule { PageIndex = 0, Style = "D", Start = 1 },
            };
            Assert.Equal("1", PdfPageLabels.GetLabelForPage(rules, 0));
            Assert.Equal("3", PdfPageLabels.GetLabelForPage(rules, 2));
        }

        [Fact]
        public void GetLabelForPage_PrefixOnly_ReturnsPrefixVerbatim()
        {
            var rules = new List<PageLabelRule>
            {
                new PageLabelRule { PageIndex = 0, Prefix = "封面", Style = null },
            };
            Assert.Equal("封面", PdfPageLabels.GetLabelForPage(rules, 0));
        }

        [Fact]
        public void GetLabelForPage_RuleContinues_OffsetsFromRulePage()
        {
            var rules = new List<PageLabelRule>
            {
                new PageLabelRule { PageIndex = 5, Prefix = "A", Style = "D", Start = 1 },
            };
            // 规则在页 5 生效：第 5 页 = A1，第 7 页 = A3
            Assert.Equal("A1", PdfPageLabels.GetLabelForPage(rules, 5));
            Assert.Equal("A3", PdfPageLabels.GetLabelForPage(rules, 7));
        }

        [Fact]
        public void Normalize_EmptyRules_AddsDefaultDecimal()
        {
            var result = PdfPageLabels.Normalize(null, 10);
            Assert.Single(result);
            Assert.Equal(0, result[0].PageIndex);
            Assert.Equal("D", result[0].Style);
            Assert.Equal(1, result[0].Start);
        }

        [Fact]
        public void ParseFromLabels_SkipsDefaultPageNumbers()
        {
            // 第 0 页 "1"、第 1 页 "2" 是默认页码 → 跳过；第 2 页 "A" 是自定义 → 保留前缀规则
            var result = PdfPageLabels.ParseFromLabels(new[] { "1", "2", "A" });
            Assert.Single(result);
            Assert.Equal(2, result[0].PageIndex);
            Assert.Equal("A", result[0].Prefix);
        }
    }
}
