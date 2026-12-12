using System;
using PdfViewer;
using Xunit;

namespace PdfViewer.Tests
{
    /// <summary>
    /// 位图导出的分辨率口径（纯计算，Core 无 UI 依赖）。
    ///
    /// <para><b>为什么要单独守：</b>2026-09-26 发现真实 bug —— 导出侧曾把渲染基准写成 72（实为
    /// <c>PdfDocument.BaseDpi = 96</c>），使有效 DPI 被放大 1.333 倍、请求像素可达 10667px，
    /// 撞上 <c>PdfDocument.MaxDim = 8192</c> 的静默降档 ⇒ 用户选 300 / 600 DPI 得到同一个模糊结果。
    /// 这类「口径差一个常数」的 bug 不会有任何报错，只能靠断言数字守住。</para>
    /// </summary>
    public class OverlayExportMathTests
    {
        private const double A0LongPt = 3370.0;   // A0 长边
        private const double A2LongPt = 1684.0;   // A2 长边
        private const double A4LongPt = 842.0;    // A4 长边

        [Fact]
        public void ZoomForDpi_以96为基准()
        {
            Assert.Equal(1.0, OverlayExportMath.ZoomForDpi(96), 6);                  // 96 DPI ⇔ zoom 1
            Assert.Equal(150.0 / 96.0, OverlayExportMath.ZoomForDpi(150), 6);
            Assert.Equal(300.0 / 96.0, OverlayExportMath.ZoomForDpi(300), 6);
        }

        [Fact]
        public void A0选150_不钳制_实测正好150DPI_输出7021px()
        {
            var (zoom, effDpi) = OverlayExportMath.Resolve(150, A0LongPt);
            Assert.Equal(150.0, effDpi, 2);
            Assert.InRange(OverlayExportMath.LongSidePx(A0LongPt, zoom), 7020.5, 7021.5);
        }

        /// <summary>用户实测场景：A0 选 300（或 600）都会被 8000px 上限钳到 ~171 DPI。</summary>
        [Fact]
        public void A0选300或600_被钳到171DPI_输出8000px()
        {
            var (_, eff300) = OverlayExportMath.Resolve(300, A0LongPt);
            var (z600, eff600) = OverlayExportMath.Resolve(600, A0LongPt);

            Assert.InRange(eff300, 170.5, 171.5);   // 8000 / 3370 × 72 = 170.92
            Assert.InRange(eff600, 170.5, 171.5);
            Assert.InRange(OverlayExportMath.LongSidePx(A0LongPt, z600), 7999.5, 8000.5);
        }

        [Fact]
        public void A2选300_不钳制_真正吃到300DPI()
        {
            var (zoom, effDpi) = OverlayExportMath.Resolve(300, A2LongPt);
            Assert.Equal(300.0, effDpi, 2);       // A2 上限约 342 DPI ⇒ 300 不被钳
            Assert.InRange(OverlayExportMath.LongSidePx(A2LongPt, zoom), 7016.5, 7017.5);
        }

        [Fact]
        public void 任意图幅任意档位_长边像素恒不超上限_且严格小于8192()
        {
            foreach (double pt in new[] { A4LongPt, A2LongPt, A0LongPt, 6000.0 })
            {
                foreach (int dpi in new[] { 150, 300, 600 })
                {
                    var (zoom, _) = OverlayExportMath.Resolve(dpi, pt);
                    double px = OverlayExportMath.LongSidePx(pt, zoom);
                    Assert.True(px <= OverlayExportMath.MaxLongSidePx + 1e-6,
                                $"{pt}pt @{dpi}DPI → {px:F0}px 超出上限");
                }
            }
            // 🔴 上限必须严格小于 PdfDocument.MaxDim(8192)：到了 8192 会被静默整体缩放降档（画面发糊）。
            Assert.True(OverlayExportMath.MaxLongSidePx < 8192,
                        "上限必须 < 8192，否则会触发 PdfDocument 的静默降档");
        }
    }
}
