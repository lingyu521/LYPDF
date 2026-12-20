# 保存、撤销与恢复验收细则

在隔离目录为每个场景新建副本。记录保存前后摘要、重开内容、剩余历史帧及恢复入口。只终止本轮启动的测试进程。

[策划主稿](../MASTER.md) · [需求状态](../STATUS.md) · [工作标准](../standards/README.md)

| 编号 | 实现入口 | 验证入口 | 决策 | 复现与判定 |
| --- | --- | --- | --- | --- |
| SAVE-01 | [SaveState](../../src/PdfViewer.WinUI/PdfViewer/WinUI/Documents/MainWindow.DocumentPersistence.cs) | [test-save-transactions](../../scripts/test-save-transactions.ps1) | [ADR-0025](../adr/0025-save-outcomes-history-and-redraw.md) | 制造候选写入失败、源文件被改和提交后界面刷新失败。在共享目录中区分暂时不可用、文件被替换和重命名回执丢失，核对两份内容、备份路径和可用按钮。 |
| UNDO-01 | [AnnotationHistoryValues](../../src/PdfViewer.Core/PdfViewer/Annotations/AnnotationHistoryValues.cs) | [test-style-refresh](../../scripts/test-style-refresh.ps1) | [ADR-0025](../adr/0025-save-outcomes-history-and-redraw.md) | 在含图片的图集上连续修改同一对象，以大图片跨文档复制和连续 64 步撤销重做补充验证。比较历史缓冲区大小、对象顺序和完整重绘像素。 |
| REC-01 | [DocumentRecoveryStore](../../src/PdfViewer.Services/PdfViewer/DocumentRecoveryStore.cs) | [test-document-recovery](../../scripts/test-document-recovery.ps1) | [ADR-0025](../adr/0025-save-outcomes-history-and-redraw.md) | 在新增、删除及文件被占用导致保存失败三个节点中断受控会话，重启后分别检查恢复与放弃。对比长字符串分段写出与原有编码的字节、跨段中文和容量上限。 |

## 结果记录

记录构建号与系统、输入特征、执行步骤、目标变化、未选范围和仍待核对的例外。失败保留原始输出和复现步骤，复测使用新的证据目录。按 [证据索引](../evidence/README.md) 登记脱敏结论。
