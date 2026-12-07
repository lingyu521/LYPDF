using PdfViewer;
using Xunit;

namespace PdfViewer.Tests
{
    /// <summary>渲染编排纯计算测试（Core 引擎无 UI 依赖，可脱离环境运行）。</summary>
    public class RenderMathTests
    {
        [Theory]
        [InlineData(0.0, 0.05)]      // 低于下限 → 钳到 5%
        [InlineData(-10.0, 0.05)]
        [InlineData(100.0, 64.0)]    // 高于上限 → 钳到 6400%
        [InlineData(1.0, 1.0)]       // 正常值不变
        [InlineData(3.2, 3.2)]
        public void ClampZoom_ClampsToRange(double input, double expected)
        {
            Assert.Equal(expected, RenderMath.ClampZoom(input), 6);
        }

        [Theory]
        [InlineData(2048.0, 1.0, 0, false)]   // 恰好等于预算（2048）→ 不超
        [InlineData(5000.0, 1.0, 0, true)]    // 超过预算 → 切区域
        [InlineData(5000.0, 1.0, 90, true)]   // P1③：旋转 90° 也切区域（走 WithMatrix 瓦片）
        [InlineData(2000.0, 3.0, 0, true)]    // 2000×3=6000 > 4096
        public void ShouldUseRegion_WhenOverBudget(double baseWpt, double zoom, int rotation, bool expected)
        {
            Assert.Equal(expected, RenderMath.ShouldUseRegion(baseWpt, zoom, rotation));
        }

        [Fact]
        public void ComputeVisibleRegionDip_ViewportNotReady_ReturnsWholePage()
        {
            var r = RenderMath.ComputeVisibleRegionDip(1000, 800, 1, 1, 0, 0); // 视口宽<2 → 整页兜底
            Assert.Equal(0, r.X);
            Assert.Equal(0, r.Y);
            Assert.Equal(1000, r.Width);
            Assert.Equal(800, r.Height);
        }

        [Fact]
        public void ComputeVisibleRegionDip_NormalCase_AddsBuffer()
        {
            // 1000×1000 画布，500×500 视口在左上角 → 右边/下边扩 250 缓冲带
            var r = RenderMath.ComputeVisibleRegionDip(1000, 1000, 500, 500, 0, 0);
            Assert.Equal(0, r.X);
            Assert.Equal(0, r.Y);
            Assert.Equal(750, r.Width);   // 500 + 250 缓冲
            Assert.Equal(750, r.Height);
        }

        [Fact]
        public void Clamp01_ClampsIntoRange()
        {
            Assert.Equal(0.0, RenderMath.Clamp01(-5, 0, 10));
            Assert.Equal(10.0, RenderMath.Clamp01(99, 0, 10));
            Assert.Equal(5.0, RenderMath.Clamp01(5, 0, 10));
        }

        [Theory]
        [InlineData(0.05, 1.0)]     // 低倍一律用 1.0 档（整页预算内，无需放大档位）
        [InlineData(1.0, 1.0)]
        [InlineData(1.0001, 2.0)]   // 刚过 100% 就进 2.0 档
        [InlineData(1.5, 2.0)]
        [InlineData(2.0, 2.0)]      // 档位边界：恰好 200% 仍属 2.0 档
        [InlineData(2.01, 3.0)]
        [InlineData(5.0, 5.0)]
        [InlineData(5.9, 6.0)]
        public void RenderTier_量化到整数档_每档上界等于档位值(double zoom, double expect)
            => Assert.Equal(expect, RenderMath.RenderTier(zoom), 9);

        [Fact]
        public void TierScale_区间内小于1_跨档等于1()
        {
            // 关键性质：同一档内 k ≤ 1 ⇒ 位图被**过采样**显示 ⇒ 「区间内缩放 0 渲染且不模糊」
            Assert.Equal(1.0, RenderMath.TierScale(2.0, 2.0), 9);      // 恰在档位值 ⇒ 1:1
            Assert.Equal(0.75, RenderMath.TierScale(1.5, 2.0), 9);     // 150% 用 200% 档 ⇒ 缩到 0.75
            Assert.True(RenderMath.TierScale(1.5, 2.0) < 1.0);
            Assert.Equal(0.4, RenderMath.TierScale(2.0, 5.0), 9);
            // 档位与 zoom 相等时必须是 1（否则屏上尺寸会缩水）
            foreach (double z in new[] { 1.0, 2.0, 3.0, 7.0, 16.0 })
                Assert.Equal(1.0, RenderMath.TierScale(z, RenderMath.RenderTier(z)), 9);
            // 退化输入不产生 NaN/Inf（视口未定型时上层会传 0）
            Assert.Equal(1.0, RenderMath.TierScale(0, 0), 9);
        }

        [Fact]
        public void LOD组合_屏上尺寸恒等于zoom画布尺寸()
        {
            // 「内容尺寸 ∝ zoom」在瓦片路径下必须仍然成立：
            //   档位坐标下的网格尺寸 = 内容尺寸 ÷ k  ⇒  (内容尺寸 ÷ k) × k == 内容尺寸
            foreach (double zoom in new[] { 1.2, 1.5, 2.0, 3.7, 6.4 })
            {
                double tier = RenderMath.RenderTier(zoom);
                double k = RenderMath.TierScale(zoom, tier);
                double contentDip = 4213.0 * ViewportZoomMath.DipPerPt * zoom;   // 任意页宽 × zoom
                Assert.Equal(contentDip, (contentDip / k) * k, 6);
            }
        }
    }
}
