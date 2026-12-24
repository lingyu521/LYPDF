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

## ANN-01　批注绘制与编辑

1. 运行 [WinUI 输入与显隐检查](../../scripts/test-annotation-input.ps1)，使用独立证据目录。单步工具完成后回到指针，多步工具保留未完成的节点。主动改选另一工具时以新选择为准。
2. 新建文本框、引线文本框、自由及矩形云线引注。空白时能看到插入光标，输入中英文并换行，Ctrl+A 仅选中本框，选区内没有第二个光标。双击已有批注再验证。使用[真实输入检查](../../scripts/wetype-input/Test-WeTypeInput.ps1)的 RectCloud 场景复核首次输入的候选窗与保存重开。
3. 单选可取样的批注后点击格式刷，应直接刷目标。未选、多选或来源不支持取样时先显示吸管。核对连续刷、Esc 退出、撤销及各对象的问题描述。
4. 右下角显示批注默认开启。切换后复核图面拾取、原生外观、缩略图、连续页和拍图两侧。隐藏后保存副本，重开并显示，核对原批注仍在。图纸正文和已经扁平化的内容始终可见。
5. 在带有图纸细线的背景上用微信输入法编辑上述四种批注。分两行输入，在第二行中间删除若干字并原位选词补写，复查第一行、保留的后缀和底图。再覆盖自动折行、Delete、回退、滚动与全选清空。每步显示应与同一文字完整重绘一致，保存重开后没有残留字或重复对象。
6. 四种文字批注新建时检查最小框高。14 点对应 21 点，15 点对应 23 点。混排取实际最大字号，换行自动增高。先调整字号再输入，选中整段调整字号，退出编辑后再次改字号，分别核对属性值与外框。手动框高和 0 都应保持，水平拖动保留联动，上下拖动改用手动高度。核对撤销、保存重开及旧批注。
7. 在未指定自定义对齐的情况下，分别新建普通文本框、引线文本框、自由云线引注和矩形云线引注。四种工具默认垂直居中，水平方向保持左对齐。将框高调大，检查单行与多行文字的上下留白。改为底部对齐后撤销，保存重开再核对。旧文件中未记录垂直对齐的文字仍按原位置显示。
