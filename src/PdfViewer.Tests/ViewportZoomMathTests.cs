using PdfViewer;
using Xunit;

namespace PdfViewer.Tests
{
    /// <summary>
    /// 视口滚动的纯数学测试（Core 无 UI 依赖 ⇒ 可脱离界面运行）。
    ///
    /// <para><b>为什么必须有：</b>「滚轮缩放时以光标为锚点」是 <c>docs/sop/25</c> 判定为
    /// 「交互等价性真实工作量」的那一项 —— 此前两宿主都只能靠**肉眼看画面有没有跳**，
    /// 无法在无头回归里断言。把数学抽到 <see cref="ViewportZoomMath"/> 后，
    /// 「锚点下的内容点是否真的没动」变成了可精确计算的性质：
    /// 内容坐标分数 <c>x = (O + p) / C</c>，缩放前后 <c>x</c> 必须相等。</para>
    /// </summary>
    public class ViewportZoomMathTests
    {
        /// <summary>把「偏移 + 锚点 + 内容尺寸」还原成锚点处的内容坐标分数。</summary>
        private static double Fraction(double offset, double anchor, double contentSize)
            => (offset + anchor) / contentSize;

        [Fact]
        public void 缩放比为1时偏移不变()
        {
            double o = ViewportZoomMath.AnchorPreservingOffset(
                offsetBefore: 300, anchorInViewport: 120, zoomRatio: 1.0,
                contentSizeNew: 2000, viewportSize: 800);
            Assert.Equal(300, o, 9);
        }

        [Theory]
        [InlineData(1.25)]
        [InlineData(2.0)]
        [InlineData(0.5)]
        public void 锚点下的内容点缩放前后不动(double ratio)
        {
            const double C = 2000, V = 800, O = 300, P = 120;
            double cNew = C * ratio;
            double oNew = ViewportZoomMath.AnchorPreservingOffset(O, P, ratio, cNew, V);

            // 若未被钳制（本例的取值不会撞边界），内容坐标分数必须严格相等
            Assert.Equal(Fraction(O, P, C), Fraction(oNew, P, cNew), 9);
        }

        [Fact]
        public void 放大再缩小回同一锚点可回到原偏移()
        {
            const double C = 2000, V = 800, O = 300, P = 120;
            double c2 = C * 2, c1 = c2 * 0.5;
            double o2 = ViewportZoomMath.AnchorPreservingOffset(O, P, 2.0, c2, V);
            double o1 = ViewportZoomMath.AnchorPreservingOffset(o2, P, 0.5, c1, V);
            Assert.Equal(O, o1, 6);   // 往返一致（浮点容差放宽到 1e-6）
        }

        [Fact]
        public void 偏移被钳制在上下界之间()
        {
            // 向左越界 → 0
            Assert.Equal(0, ViewportZoomMath.AnchorPreservingOffset(
                offsetBefore: 0, anchorInViewport: 0, zoomRatio: 0.1,
                contentSizeNew: 1000, viewportSize: 800));
            // 向右越界 → max = content − viewport
            Assert.Equal(200, ViewportZoomMath.AnchorPreservingOffset(
                offsetBefore: 900, anchorInViewport: 700, zoomRatio: 4.0,
                contentSizeNew: 1000, viewportSize: 800));
        }

        [Fact]
        public void 内容比视口小时偏移恒为0()
        {
            double o = ViewportZoomMath.AnchorPreservingOffset(
                offsetBefore: 500, anchorInViewport: 100, zoomRatio: 0.25,
                contentSizeNew: 300, viewportSize: 800);
            Assert.Equal(0, o, 9);
        }

        [Fact]
        public void 两方向重载与单方向结果一致()
        {
            var (ox, oy) = ViewportZoomMath.AnchorPreservingOffsets(
                offsetXBefore: 300, offsetYBefore: 500,
                anchorXInViewport: 120, anchorYInViewport: 240,
                zoomRatio: 1.5,
                contentWidthNew: 3000, contentHeightNew: 4500,
                viewportWidth: 800, viewportHeight: 900);
            Assert.Equal(ViewportZoomMath.AnchorPreservingOffset(300, 120, 1.5, 3000, 800), ox, 9);
            Assert.Equal(ViewportZoomMath.AnchorPreservingOffset(500, 240, 1.5, 4500, 900), oy, 9);
        }

        [Fact]
        public void 适合宽度按宽度算_适合整页取两方向的较小值()
        {
            // A0 页：3370 × 4768 pt → DIP 4493.3 × 6357.3
            const double pw = 3370, ph = 4768;
            double vw = 1200, vh = 900;

            double fitW = ViewportZoomMath.FitZoom(pw, ph, vw, vh, wholePage: false);
            Assert.Equal(vw / (pw * ViewportZoomMath.DipPerPt), fitW, 9);

            double fitPage = ViewportZoomMath.FitZoom(pw, ph, vw, vh, wholePage: true);
            double expectPage = Math.Min(vw / (pw * ViewportZoomMath.DipPerPt), vh / (ph * ViewportZoomMath.DipPerPt));
            Assert.Equal(expectPage, fitPage, 9);
            Assert.True(fitPage < fitW, "整页必须比适合宽度更小（高度成了瓶颈）");
        }

        [Fact]
        public void 适合窗口扣掉留白且受上下限约束()
        {
            double z = ViewportZoomMath.FitZoom(1000, 1000, 400, 400, wholePage: true, paddingDip: 20, min: 0.05, max: 16.0);
            Assert.Equal((400 - 40) / (1000 * ViewportZoomMath.DipPerPt), z, 9);

            Assert.Equal(2.0, ViewportZoomMath.FitZoom(10, 10, 400, 400, wholePage: true, max: 2.0), 9);
            Assert.Equal(0.05, ViewportZoomMath.FitZoom(1e9, 1e9, 400, 400, wholePage: true, min: 0.05), 9);
        }

        [Fact]
        public void 非法输入时FitZoom返回下限_这是必须用TryFitZoom的理由()
        {
            // 本用例**刻意固化旧行为**（不是「期望它这样」，而是「它就是会这样」）：
            // FitZoom 在参数无效时返回 min，返回值与「页面真的该缩到最小」无法区分。
            // WinUI 切片实测到的静默缺陷正源于此（首帧前视口为 0 ⇒ 打开即被缩成一小块且不自愈）。
            Assert.Equal(0.05, ViewportZoomMath.FitZoom(0, 100, 400, 400, wholePage: true));
            Assert.Equal(0.05, ViewportZoomMath.FitZoom(100, 100, 0, 400, wholePage: false));
            // 同一个 0.05：真的该缩到最小 / 视口未定型 —— 两者输出完全一样，故必须靠 TryFitZoom 区分
            Assert.Equal(0.05, ViewportZoomMath.FitZoom(1e9, 1e9, 400, 400, wholePage: true, min: 0.05), 9);
        }

        [Fact]
        public void TryFitZoom_把视口未定型与真的该缩到最小区分开()
        {
            // ① 视口未定型（首帧布局前 ViewportWidth/Height 为 0）⇒ false，调用方应挂起请求
            Assert.False(ViewportZoomMath.TryFitZoom(1000, 1000, 0, 900, wholePage: true, 0, 0.05, 16, out double z0));
            Assert.False(ViewportZoomMath.TryFitZoom(1000, 1000, 1200, 0, wholePage: true, 0, 0.05, 16, out double z1));
            // 留白把可用尺寸吃光，同样属于「算不出来」
            Assert.False(ViewportZoomMath.TryFitZoom(1000, 1000, 1200, 900, wholePage: true, 600, 0.05, 16, out double z2));
            // 页尺寸非法 ⇒ false
            Assert.False(ViewportZoomMath.TryFitZoom(0, 1000, 1200, 900, wholePage: true, 0, 0.05, 16, out double z3));
            Assert.Equal(0.05, z0, 9);
            Assert.Equal(0.05, z1, 9);
            Assert.Equal(0.05, z2, 9);
            Assert.Equal(0.05, z3, 9);

            // ② 能算 ⇒ true，且与 FitZoom 完全一致（含被 min/max 钳制的合法情形）
            Assert.True(ViewportZoomMath.TryFitZoom(1000, 1000, 1200, 900, wholePage: false, 0, 0.05, 16, out double zw));
            Assert.Equal(1200 / (1000 * ViewportZoomMath.DipPerPt), zw, 9);
            Assert.Equal(ViewportZoomMath.FitZoom(1000, 1000, 1200, 900, wholePage: false), zw, 9);

            Assert.True(ViewportZoomMath.TryFitZoom(1e9, 1e9, 400, 400, wholePage: true, 0, 0.05, 16, out double zc));
            Assert.Equal(0.05, zc, 9);        // true 且等于 min = 「真的该缩到最小」，与 ① 的 false 语义不同
        }

        [Fact]
        public void pt与DIP换算与渲染基准一致()
        {
            Assert.Equal(96.0 / 72.0, ViewportZoomMath.DipPerPt, 12);
            Assert.Equal(96.0, ViewportZoomMath.BaseDpi, 12);
            Assert.Equal(ViewportZoomMath.BaseDpi, OverlayExportMath.BaseDpi, 12);   // 单一来源
            Assert.Equal(100, ViewportZoomMath.PtToDip(75), 9);                      // 75pt = 100 DIP
            Assert.Equal(75, ViewportZoomMath.DipToPt(100), 9);
        }
    }
}
