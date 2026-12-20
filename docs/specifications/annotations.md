# 批注与标注验收细则

准备有组、回复、填充图形和图片的副本。每轮记录页码、组与成员标识、目标属性和未选对象摘要。

[策划主稿](../MASTER.md) · [需求状态](../STATUS.md) · [工作标准](../standards/README.md)

| 编号 | 实现入口 | 验证入口 | 决策 | 复现与判定 |
| --- | --- | --- | --- | --- |
| ANN-01 | [ChangeHistoryAsync](../../src/PdfViewer.WinUI/PdfViewer/WinUI/Annotations/MainWindow.History.cs) | [test-page-history](../../scripts/test-page-history.ps1) | [ADR-0024](../adr/0024-page-annotation-identity-and-fill.md) | 在两页建立重复组标识，交错编辑、撤销、重做和重开。按页核对文字、关系与作者，区分批注组和单个成员。 |
| ANN-02 | [FillDecision](../../src/PdfViewer.Core/PdfViewer/Annotations/AnnotationStylePolicy.cs) | [test-revu-fill](../../scripts/test-revu-fill.ps1) | [ADR-0024](../adr/0024-page-annotation-identity-and-fill.md) | 同一编号组轮流保存两轮，把线宽设为 3、4、5、6 磅。逐版核对透明混合、组标识和旁观样本。 |
| MARK-01 | [DraftKind](../../src/PdfViewer.Core/PdfViewer/Annotations/DraftingSymbols.cs) | [DraftingSymbolTests](../../src/PdfViewer.Tests/DraftingSymbolTests.cs) | [ADR-0012](../adr/0012-annotation-preview-and-assets.md) | 分别验证实心、空心与多行标高，等边场地入口和顶角 120° 建筑入口。改变符号比例后复核文字与两点距离。 |
| MEAS-01 | [UnitMillimetres](../../src/PdfViewer.Core/PdfViewer/Annotations/MeasurementGeometry.cs) | [MeasurementGeometryTests](../../src/PdfViewer.Tests/MeasurementGeometryTests.cs) | [ADR-0017](../adr/0017-page-geometry.md) | 用已知长度和闭合图形校准，切换毫米与米、视图倍率及旋转。核对显示值和换算前的原始值。 |

## 结果记录

记录构建号与系统、输入特征、执行步骤、目标变化、未选范围和仍待核对的例外。失败保留原始输出和复现步骤，复测使用新的证据目录。按 [证据索引](../evidence/README.md) 登记脱敏结论。
