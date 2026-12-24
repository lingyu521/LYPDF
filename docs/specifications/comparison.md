# 双图复核与交付验收细则

覆盖两个单页文件和同册不连续页。A、B 使用不同批注和图层，保存操作只落在当前编辑侧。

[策划主稿](../MASTER.md) · [需求状态](../STATUS.md) · [工作标准](../standards/README.md)

| 编号 | 实现入口 | 验证入口 | 决策 | 复现与判定 |
| --- | --- | --- | --- | --- |
| PAIR-01 | [ReviewView](../../src/PdfViewer.Core/PdfViewer/DrawingReview.cs) | [test-edit-workflow](../../scripts/test-edit-workflow.ps1) | [ADR-0023](../adr/0023-editable-drawing-review.md) | 在三种模式分别切换编辑侧，放云线、标高并修改填充，保存重开。另查点选对齐的取消和捕捉恢复。 |
| LAYER-01 | [QueueLayerPickAsync](../../src/PdfViewer.WinUI/PdfViewer/WinUI/Drawings/MainWindow.LayerTools.cs) | [test-drawing-review](../../scripts/test-drawing-review.ps1) | [ADR-0023](../adr/0023-editable-drawing-review.md) | 关闭、隔离、染色通过左键按钮或菜单启动单选，优先取 14 × 14 DIP 空心框中心的一层。右键按钮或 Ctrl 点选转多选，方框带加号，松开 Ctrl 后连续点选并去重。退格移除末项，Enter 或右键画布确认，Esc 取消。验证关闭仅影响所选层，隔离保留各命中对象的所属层和上级层，整批显隐一次撤销及重做。复查空白、锁定、下次单选、翻页清空选择、染色页范围及叠图单侧关层与复原。 |
| MOVE-01 | [AnnotationMigration](../../src/PdfViewer.Core/PdfViewer/Annotations/AnnotationMigration.cs) | [test-annotation-migration](../../scripts/test-annotation-migration.ps1) | [ADR-0023](../adr/0023-editable-drawing-review.md) | 将 A 第 1 页标高迁到 B 第 3 页，预览后提交、撤销、重做并重开。增加图号重复和无匹配页作为反例。 |
| FLAT-01 | [FlattenProtection](../../src/PdfViewer.Core/PdfViewer/Annotations/AnnotationFlattenPlan.cs) | [test-annotation-flatten](../../scripts/test-annotation-flatten.ps1) | [ADR-0026](../adr/0026-flatten-selection.md) | 将标高分别放在图片、填充矩形和文字上方，再放一组无遮挡对照。用独立阅读器对比区域和重开后的成员数。 |
| WM-01 | [WatermarkReview](../../src/PdfViewer.Core/PdfViewer/Watermarks/WatermarkReview.cs) | [test-watermarks](../../scripts/test-watermarks.ps1) | [ADR-0030](../adr/0030-watermark-review.md) | 多页图册带标准水印批注、明确标记和同址正文链接。另测图层上的独立文字水印，保留锁定层、普通调用和扫描底图。测试仅移除带标记的页尾路径、仅清理隐藏网址和两组同时处理。覆盖不带毫秒、一至三位毫秒及无效时间标记，验证不同裁剪范围和右上角路径。核对可见正文网址与图框不变。对照原图及独立参考，检查撤销重做与保存重开。 |
| WM-02 | [Match](../../src/PdfViewer.Core/PdfViewer/Watermarks/WatermarkScan.cs) | [test-watermark-core](../../scripts/test-watermark-core.ps1) | [ADR-0030](../adr/0030-watermark-review.md) | 对同页出现两次的共享 Form、无标记图片及路径组合逐项确认，只删除指定调用，检查旋转与裁剪。 |
| WM-03 | [WatermarkBatch](../../src/PdfViewer.Services/PdfViewer/Watermarks/WatermarkBatch.cs) | [test-watermark-core](../../scripts/test-watermark-core.ps1) | [ADR-0030](../adr/0030-watermark-review.md) | 同名文件与损坏样本混合，验证输出目录排除、外部变更、取消、保留已完成副本和重试。 |

## 结果记录

记录构建号与系统、输入特征、执行步骤、目标变化、未选范围和仍待核对的例外。失败保留原始输出和复现步骤，复测使用新的证据目录。按 [证据索引](../evidence/README.md) 登记脱敏结论。
