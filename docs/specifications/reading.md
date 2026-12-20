# 阅读与页面验收细则

用两种图幅、裁剪偏移和四个正交旋转角测试。同名文件放在不同目录，记录文档、页码、倍率和当前选区。

[策划主稿](../MASTER.md) · [需求状态](../STATUS.md) · [工作标准](../standards/README.md)

| 编号 | 实现入口 | 验证入口 | 决策 | 复现与判定 |
| --- | --- | --- | --- | --- |
| VIEW-01 | [CancelPageRenderWork](../../src/PdfViewer.WinUI/PdfViewer/WinUI/Rendering/MainWindow.Rendering.cs) | [test-tab-memory](../../scripts/test-tab-memory.ps1) | [ADR-0025](../adr/0025-save-outcomes-history-and-redraw.md) | 多轮切换四组副本并全关，等待空闲回收。对比首尾各三轮关闭后的私有内存及句柄中位数，按同一上限另查结束回收后的内存，并独立计数旧标签与待绘图块。 |
| PERF-01 | [OpenPdfAsync](../../src/PdfViewer.WinUI/PdfViewer/WinUI/Documents/MainWindow.SessionLifecycle.cs) | [test-zoom-latency](../../scripts/test-zoom-latency.ps1) | [ADR-0003](../adr/0003-serial-rendering-and-tiles.md) | 同机固定图纸、视口、倍率和构建类型。对照画面摘要；另记冷暖条件、缓存和启动入口。 |
| GEOM-01 | [PdfPageBox](../../src/PdfViewer.Core/PdfViewer/PdfPageGeometry.cs) | [PdfPageGeometryTests](../../src/PdfViewer.Tests/PdfPageGeometryTests.cs) | [ADR-0017](../adr/0017-page-geometry.md) | 将同一组四角和内部点从可见区换算到 PDF，再反算。比较裁剪偏移、横竖坐标与旋转后的选区。 |
| EDIT-01 | [PdfDocument](../../src/PdfViewer.Core/PdfViewer/PdfDocument.cs) | [test-save-transactions](../../scripts/test-save-transactions.ps1) | [ADR-0025](../adr/0025-save-outcomes-history-and-redraw.md) | 在副本插页后首次保存，检查当前页数和重开页序。另对拆分输出、矢量快照与局部擦除逐页抽检。 |

## 结果记录

记录构建号与系统、输入特征、执行步骤、目标变化、未选范围和仍待核对的例外。失败保留原始输出和复现步骤，复测使用新的证据目录。按 [证据索引](../evidence/README.md) 登记脱敏结论。
