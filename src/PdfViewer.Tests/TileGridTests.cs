using System;
using System.Linq;
using PdfViewer;
using Xunit;

namespace PdfViewer.Tests
{
    /// <summary>瓦片网格纯计算测试（Core 引擎无 UI 依赖，可脱离环境运行）。</summary>
    public class TileGridTests
    {
        // 页面 1000×800pt，zoom=2.0 时画布 DIP = 1000/72*96*2 ≈ 2666.67 × 2133.33
        // cs = zoom*96/72 = 2*96/72 = 2.6667
        private const double PageW = 1000.0, PageH = 800.0;

        [Fact]
        public void ComputeNeeded_FullPageViewport_CoversAllTiles()
        {
            // 视口远大于画布 → region = 整页 → 覆盖全部瓦片
            double fullW = PageW / 72.0 * 96.0 * 2.0;   // ≈2666.67
            double fullH = PageH / 72.0 * 96.0 * 2.0;   // ≈2133.33
            var tiles = TileGrid.ComputeNeeded(fullW, fullH, 99999, 99999, 0, 0, PageW, PageH, 2.0, 0);

            // 预期列数 = ceil(2666.67/512) = 6 列(0..5)，行数 = ceil(2133.33/512) = 5 行(0..4)
            int expCols = (int)Math.Ceiling(fullW / TileGrid.Tile);
            int expRows = (int)Math.Ceiling(fullH / TileGrid.Tile);
            Assert.Equal(expCols * expRows, tiles.Count);
            Assert.Equal(expCols, tiles.Select(t => t.Col).Distinct().Count());
            Assert.Equal(expRows, tiles.Select(t => t.Row).Distinct().Count());
        }

        [Fact]
        public void ComputeNeeded_TilesAlignTo512Grid()
        {
            double fullW = PageW / 72.0 * 96.0 * 2.0;
            double fullH = PageH / 72.0 * 96.0 * 2.0;
            var tiles = TileGrid.ComputeNeeded(fullW, fullH, 500, 500, 0, 0, PageW, PageH, 2.0, 0);

            foreach (var t in tiles)
            {
                // 每个瓦片 DipX/DipY 必须是 512 的整数倍
                Assert.Equal(0.0, t.DipX % TileGrid.Tile, 6);
                Assert.Equal(0.0, t.DipY % TileGrid.Tile, 6);
                // 边界瓦片宽高不超过 512
                Assert.True(t.DipW <= TileGrid.Tile + 1e-9);
                Assert.True(t.DipH <= TileGrid.Tile + 1e-9);
                Assert.True(t.DipW > 0 && t.DipH > 0);
            }
        }

        [Fact]
        public void ComputeNeeded_PdfYIsBottomUpFlipped()
        {
            // cs = 2*96/72 = 8/3 ≈ 2.6667
            // 瓦片(0,0) 在 DIP 原点左上，PDF 源矩形应位于页面顶部(y 接近 pageH)
            double fullW = PageW / 72.0 * 96.0 * 2.0;
            double fullH = PageH / 72.0 * 96.0 * 2.0;
            var tiles = TileGrid.ComputeNeeded(fullW, fullH, 500, 500, 0, 0, PageW, PageH, 2.0, 0);

            var t00 = tiles.First(t => t.Col == 0 && t.Row == 0);
            double cs = 2.0 * 96.0 / 72.0;
            // PDF 源矩形 y 范围 = [PdfY, PdfY+PdfH]，应 = 页面顶部区域 [pageH - DipH/cs, pageH]
            Assert.Equal(PageH, t00.PdfY + t00.PdfH, 6);   // 顶边 == pageH
            Assert.Equal(PageH - t00.DipH / cs, t00.PdfY, 6);
            // PDF x 与 DIP x 同向
            Assert.Equal(0.0, t00.PdfX, 6);
            Assert.Equal(t00.DipW / cs, t00.PdfW, 6);
        }

        [Fact]
        public void ComputeNeeded_TilePdfRectMatchesRenderRegionSemantics()
        {
            // 验证每个瓦片的 PDF 源矩形与 RenderRegion 的「子矩形渲染」语义一致：
            // 位图像素 = PdfW/72 * dpi，DIP 尺寸 = DipW = PdfW * cs。
            double fullW = PageW / 72.0 * 96.0 * 2.0;
            double fullH = PageH / 72.0 * 96.0 * 2.0;
            var tiles = TileGrid.ComputeNeeded(fullW, fullH, 500, 500, 0, 0, PageW, PageH, 2.0, 0);
            double cs = 2.0 * 96.0 / 72.0;

            foreach (var t in tiles)
            {
                Assert.Equal(t.DipW, t.PdfW * cs, 6);
                Assert.Equal(t.DipH, t.PdfH * cs, 6);
            }
        }

        [Fact]
        public void ComputeNeeded_DegenerateInput_ReturnsEmpty()
        {
            Assert.Empty(TileGrid.ComputeNeeded(0, 0, 500, 500, 0, 0, PageW, PageH, 2.0, 0));
            Assert.Empty(TileGrid.ComputeNeeded(100, 100, 500, 500, 0, 0, PageW, PageH, 0.0, 0));
        }

        [Fact]
        public void ComputeNeeded_PrefetchRing_IsSupersetOfNoPrefetch()
        {
            // P2：prefetchRings=1 应在「可视区+缓冲带」之外再扩一圈，覆盖更多瓦片且为超集。
            double fullW = PageW / 72.0 * 96.0 * 2.0;   // ≈2666.67
            double fullH = PageH / 72.0 * 96.0 * 2.0;   // ≈2133.33
            // 视口 500×500 置于 (500,500)，未预热覆盖 3×3=9，预热 1 圈覆盖 4×4=16（四面均能扩）。
            var noPrefetch = TileGrid.ComputeNeeded(fullW, fullH, 500, 500, 500, 500, PageW, PageH, 2.0, 0, 0);
            var prefetch = TileGrid.ComputeNeeded(fullW, fullH, 500, 500, 500, 500, PageW, PageH, 2.0, 0, 1);

            Assert.True(prefetch.Count > noPrefetch.Count,
                $"预热环应覆盖更多瓦片（prefetch={prefetch.Count} vs noPrefetch={noPrefetch.Count}）");
            // 超集关系：未预热的每一张瓦片都必须在预热集合中
            foreach (var t in noPrefetch)
                Assert.Contains(prefetch, p => p.Col == t.Col && p.Row == t.Row);
        }

        [Fact]
        public void ComputeNeeded_PrefetchRing_AtPageCorner_ClampsToBounds()
        {
            // 视口在页面左上角(0,0)：region 已贴边，扩边只会向右下增长，且不得越界产生负坐标瓦片。
            double fullW = PageW / 72.0 * 96.0 * 2.0;
            double fullH = PageH / 72.0 * 96.0 * 2.0;
            var prefetch = TileGrid.ComputeNeeded(fullW, fullH, 500, 500, 0, 0, PageW, PageH, 2.0, 0, 3);
            foreach (var t in prefetch)
            {
                Assert.True(t.Col >= 0 && t.Row >= 0, "预热环不得产生负列/行索引");
                Assert.True(t.DipX >= -1e-9 && t.DipY >= -1e-9, "预热环不得越出页面左上边界");
                Assert.True(t.DipX + t.DipW <= fullW + 1e-9, "预热环不得越出页面右边界");
                Assert.True(t.DipY + t.DipH <= fullH + 1e-9, "预热环不得越出页面下边界");
            }
        }

        [Fact]
        public void ComputeNeeded_Rotated_PdfRectZeroedButDipValid()
        {
            // P1③：旋转视图下 PDF 源矩形字段填 0（改走 WithMatrix），但 Dip 放置字段必须仍有效（用于 PlaceTile + WithMatrix）。
            double fullW = PageW / 72.0 * 96.0 * 2.0;
            double fullH = PageH / 72.0 * 96.0 * 2.0;
            var tiles = TileGrid.ComputeNeeded(fullW, fullH, 99999, 99999, 0, 0, PageW, PageH, 2.0, 90);

            Assert.NotEmpty(tiles);
            foreach (var t in tiles)
            {
                // 旋转时 PDF 源矩形全 0（不消费）
                Assert.Equal(0.0, t.PdfX, 6);
                Assert.Equal(0.0, t.PdfY, 6);
                Assert.Equal(0.0, t.PdfW, 6);
                Assert.Equal(0.0, t.PdfH, 6);
                // Dip 放置字段仍有效（对齐 512 网格、宽高为正且不超 512）
                Assert.Equal(0.0, t.DipX % TileGrid.Tile, 6);
                Assert.Equal(0.0, t.DipY % TileGrid.Tile, 6);
                Assert.True(t.DipW > 0 && t.DipW <= TileGrid.Tile + 1e-9);
                Assert.True(t.DipH > 0 && t.DipH <= TileGrid.Tile + 1e-9);
            }
        }
    }
}
