# 双图复核与交付验收细则

覆盖两个单页文件和同册不连续页。A、B 使用不同批注和图层，保存操作只落在当前编辑侧。

[策划主稿](../MASTER.md) · [需求状态](../STATUS.md) · [工作标准](../standards/README.md)

| 编号 | 实现入口 | 验证入口 | 决策 | 复现与判定 |
| --- | --- | --- | --- | --- |
| PAIR-01 | [ReviewView](../../src/PdfViewer.Core/PdfViewer/DrawingReview.cs) | [test-edit-workflow](../../scripts/test-edit-workflow.ps1) | [ADR-0023](../adr/0023-editable-drawing-review.md) | 在三种模式分别切换编辑侧，放云线、标高并修改填充，保存重开。另查点选对齐的取消和捕捉恢复。 |
| LAYER-01 | [LayerPageOnly_Toggled](../../src/PdfViewer.WinUI/PdfViewer/WinUI/Drawings/MainWindow.LayerTools.cs) | [test-drawing-review](../../scripts/test-drawing-review.ps1) | [ADR-0023](../adr/0023-editable-drawing-review.md) | 14 × 14 DIP 空心框触及多个可见对象，退格移除末项。比较当前页、指定页和整册；再查叠图单侧关层和复原。 |
| MOVE-01 | [AnnotationMigration](../../src/PdfViewer.Core/PdfViewer/Annotations/AnnotationMigration.cs) | [test-annotation-migration](../../scripts/test-annotation-migration.ps1) | [ADR-0023](../adr/0023-editable-drawing-review.md) | 将 A 第 1 页标高迁到 B 第 3 页，预览后提交、撤销、重做并重开。增加图号重复和无匹配页作为反例。 |
| FLAT-01 | [FlattenProtection](../../src/PdfViewer.Core/PdfViewer/Annotations/AnnotationFlattenPlan.cs) | [test-annotation-flatten](../../scripts/test-annotation-flatten.ps1) | [ADR-0026](../adr/0026-flatten-selection.md) | 将标高分别放在图片、填充矩形和文字上方，再放一组无遮挡对照。用独立阅读器对比区域和重开后的成员数。 |

## 结果记录

记录构建号与系统、输入特征、执行步骤、目标变化、未选范围和仍待核对的例外。失败保留原始输出和复现步骤，复测使用新的证据目录。按 [证据索引](../evidence/README.md) 登记脱敏结论。
