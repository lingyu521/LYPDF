# 双图复核与交付验收细则

覆盖两个单页文件和同册不连续页。A、B 使用不同批注和图层，保存操作只落在当前编辑侧。

[策划主稿](../MASTER.md) · [需求状态](../STATUS.md) · [工作标准](../standards/README.md)

| 编号 | 实现入口 | 验证入口 | 决策 | 复现与判定 |
| --- | --- | --- | --- | --- |
| PAIR-01 | [ReviewView](../../src/PdfViewer.Core/PdfViewer/DrawingReview.cs) | [test-edit-workflow](../../scripts/test-edit-workflow.ps1) | [ADR-0023](../adr/0023-editable-drawing-review.md) | 用空号、同号、多余页与修订页混排，检查取消后未查页和失败页。在三种模式分别切换编辑侧，放云线、标高并修改填充，保存重开。另查点选对齐的取消和捕捉恢复。 |
| LAYER-01 | [QueueLayerPickAsync](../../src/PdfViewer.WinUI/PdfViewer/WinUI/Drawings/MainWindow.LayerTools.cs) | [test-drawing-review](../../scripts/test-drawing-review.ps1) | [ADR-0023](../adr/0023-editable-drawing-review.md) | 关闭、隔离、染色通过左键按钮或菜单启动单选，优先取 14 × 14 DIP 空心框中心的一层。右键按钮或 Ctrl 点选转多选，方框带加号，松开 Ctrl 后连续点选并去重。退格移除末项，Enter 或右键画布确认，Esc 取消。验证关闭仅影响所选层，隔离保留各命中对象的所属层和上级层，整批显隐一次撤销及重做。复查空白、锁定、下次单选、翻页清空选择、染色页范围及叠图单侧关层与复原。 |
| MOVE-01 | [AnnotationMigration](../../src/PdfViewer.Core/PdfViewer/Annotations/AnnotationMigration.cs) | [test-annotation-migration](../../scripts/test-annotation-migration.ps1) | [ADR-0023](../adr/0023-editable-drawing-review.md) | 检查偏移后的重复、越界与源变更，核对组、回复和整体撤销。将 A 第 1 页标高迁到 B 第 3 页，预览后提交、撤销、重做并重开。增加图号重复和无匹配页作为反例。 |
| FLAT-01 | [FlattenProtection](../../src/PdfViewer.Core/PdfViewer/Annotations/AnnotationFlattenPlan.cs) | [test-annotation-flatten](../../scripts/test-annotation-flatten.ps1) | [ADR-0026](../adr/0026-flatten-selection.md) | 将标高分别放在图片、填充矩形和文字上方，再放一组无遮挡对照。用独立阅读器对比区域和重开后的成员数。 |
| WM-01 | [WatermarkReview](../../src/PdfViewer.Core/PdfViewer/Watermarks/WatermarkReview.cs) | [test-watermarks](../../scripts/test-watermarks.ps1) | [ADR-0030](../adr/0030-watermark-review.md) | 验证同页多段与混绘保护、平铺样本按页或全文匹配、组内跨段排除、过密拒绝、复核六类结果和从新快照继续。检查逐步撤销、拒绝已变化的副本及同资源图例保留。补测全页图后独立的有色边栏文字、无网址样本字样、工程编号和正文反例。小框覆盖至少四分之三且含中心，拒绝整页框和擦边框。自动、框选匹配和批处理均不预选该类，可编辑单件可一次撤销或另存。关联超链接默认关闭，覆盖范围排除、单项取消、同址异位、同页无关跳转、重叠歧义与共享引用。多页图册带标准水印批注、明确标记和同址正文链接。另测图层上的独立文字水印，保留锁定层、普通调用和扫描底图。测试仅移除带标记的页尾路径、仅清理隐藏网址和两组同时处理。覆盖不带毫秒、一至三位毫秒及无效时间标记，验证不同裁剪范围和右上角路径。核对可见正文网址与图框不变。对照原图及独立参考，检查撤销重做与保存重开。 |
| WM-02 | [Match](../../src/PdfViewer.Core/PdfViewer/Watermarks/WatermarkScan.cs) | [test-watermark-core](../../scripts/test-watermark-core.ps1) | [ADR-0030](../adr/0030-watermark-review.md) | 选样清单不能提交，单处计划再预览。核对灰色、半透明、斜向、多行、日期编号与奇偶页变体，混绘与工程文字保留。每个新文字块最多 8 次绘字、4 行、128 字符，每页至多一处，未知或超限跳过。核验疑似外链逐项确认、处理后重新扫描及只读定位，关闭后释放预览与快照。对同页出现两次的共享 Form、无标记图片及路径组合逐项确认，只删除指定调用，检查旋转与裁剪。 |
| WM-03 | [WatermarkBatch](../../src/PdfViewer.Services/PdfViewer/Watermarks/WatermarkBatch.cs) | [test-watermark-core](../../scripts/test-watermark-core.ps1) | [ADR-0030](../adr/0030-watermark-review.md) | 同名文件与损坏样本混合，验证输出目录排除、外部变更、取消、保留已完成副本和重试。 |

## 结果记录

记录构建号与系统、输入特征、执行步骤、目标变化、未选范围和仍待核对的例外。失败保留原始输出和复现步骤，复测使用新的证据目录。按 [证据索引](../evidence/README.md) 登记脱敏结论。

## MOVE-01 迁移预检

先筛来源页，再按页面对应关系检查目标页。核对预览落点、同外观不同内容或回复、重复迁移和取消。目标文档或选择变化后不得提交旧预检。提交后核对新组身份、撤销和重开。[验证范围](../evidence/R036.md)
