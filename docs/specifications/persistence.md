# 保存、撤销与恢复验收细则

单标签关闭须明确文件，默认取消。后台标签确认保存仅保存该标签，保存失败、另存取消或仍有未保存编辑时保留标签。显式放弃才可不保存关闭。

在隔离目录为每个场景新建副本。记录保存前后摘要、重开内容、剩余历史帧及恢复入口。只终止本轮启动的测试进程。

[策划主稿](../MASTER.md) · [需求状态](../STATUS.md) · [工作标准](../standards/README.md)

| 编号 | 实现入口 | 验证入口 | 决策 | 复现与判定 |
| --- | --- | --- | --- | --- |
| SAVE-01 | [SaveState](../../src/PdfViewer.WinUI/PdfViewer/WinUI/Documents/MainWindow.DocumentPersistence.cs) | [test-save-transactions](../../scripts/test-save-transactions.ps1) | [ADR-0032](../adr/0032-save-journal.md) | 保留候选写入失败、源被改和提交后界面刷新失败用例。替换前本机记录不可写须停止。分别在旧件移走、新件就位后强退。重启核对三条路径，区分未完成、完成、结果不明和外部冲突，核实共享失联与空间不足时的按钮。仅另存经核实的版本到新文件，外部改变后拒绝沿用上次结论。将历史另存副本与原件逐字节比较。验证默认值、按完整路径分组、自动轮换、拒写及清理互不影响。三文件中间只读，末份仍保存。解除后仅重试中间项。冲突和写后警告禁止重试。取消另存停止余项。 |
| UNDO-01 | [AnnotationHistoryValues](../../src/PdfViewer.Core/PdfViewer/Annotations/AnnotationHistoryValues.cs) | [test-style-refresh](../../scripts/test-style-refresh.ps1) | [ADR-0025](../adr/0025-save-outcomes-history-and-redraw.md) | 在含图片的图集上连续修改同一对象，以大图片跨文档复制和连续 64 步撤销重做补充验证。比较历史缓冲区大小、对象顺序和完整重绘像素。 |
| REC-01 | [DocumentRecoveryStore](../../src/PdfViewer.Services/PdfViewer/DocumentRecoveryStore.cs) | [test-document-recovery](../../scripts/test-document-recovery.ps1) | [ADR-0032](../adr/0032-save-journal.md) | 用 test-text-drafts.ps1 复核稳定输入合并、受阻写入与密文记录。检查强退、原件变化、排除路径、旧写回迟到、明确放弃及正文转交。在新增、删除、受阻、取消和跨标签保存时中断。用 -SaveSafety 覆盖立即保存跨过 400 毫秒、旧记录保护、核对后再从帮助另存和候选丢失回退。检查成功、放弃和活跃进程不重复提醒。连续旋转当前页并保存四轮，核对版本顺序、旋转按钮及格式刷状态。保留分段编码、跨段中文与容量上限验证。用 -FullDocuments 验证新建、页面换入、双标签、大图、原件不可用和加密快照写入受阻。重启另存到新路径，独立检查页序、方向、批注和嵌套书签。同会话轻量和完整记录并存时，分开清理，处理较早记录后新快照仍可另存。另测先建子书签再在目标前插页，确认书签随页面移动。用 -Protection 锁定轻量记录，后台重试，解锁后无新编辑也要补写。核对状态图标、原件不变及重启后的末笔。 |

## 结果记录

记录构建号与系统、输入特征、执行步骤、目标变化、未选范围和仍待核对的例外。失败保留原始输出和复现步骤，复测使用新的证据目录。按 [证据索引](../evidence/README.md) 登记脱敏结论。

## 本机快照与历史版本

[ADR-0033](../adr/0033-local-document-versions.md) 延续现有事务与恢复契约。用 [完整文档试验](../../scripts/test-document-recovery.ps1) 的 -FullDocuments 模式覆盖两个入口，与 [本机存储测试](../../src/PdfViewer.Tests/ProtectedPdfStoreTests.cs) 分开记录。历史锁定、容量或权限不足时应在第一次移动原件前停止，保留备份以外的另存路径。

## beta.11 分段验证

SAVE-01　核对超过两块且尾块不足一块的历史逐字节还原。日志中 historyEncodeMs、historyFlushMs、historyReadbackMs 均属于 backupMs，不能重复相加。创建和发布还包含在总项中。
REC-01　验证原版独立流摘要和零整份数组物化，修改后快照重开核验，关闭验证文档后仍可读取。复测损坏、删除、忽略和同长度不同内容的保护行为。

在隔离进程设置 LYPDF_HISTORY_CHECKPOINT_REUSE=1 运行 history 探针，在重做插页后发布完整恢复记录，旋转并撤销后再次强制核对代次。确认最后一次内容及历史原版能独立读回。recoveryWaitMs、recoveryBuildMs、recoveryStoreMs 是恢复阶段的子项。historyReadMs、historyEncryptMs、historyWriteMs 已计入 historyEncodeMs。

## REC-01 与 SAVE-01 文件恢复中心

分别从文件、帮助和历史版本进入[恢复中心](../../src/PdfViewer.WinUI/PdfViewer/WinUI/Documents/MainWindow.RecoveryCenter.cs)。验证启动时仅有历史版本不提醒，多类异常合并提示，空分类说明其他可用记录。选中记录只显示详情。逐类核实路径、保护时间、原件状态、预览及可用操作，另存副本后复核原件摘要。核对轻量记录原件缺失、重新指定、同名替换，中断保存结果不明不可覆盖。历史清理不能删除异常记录。

用 [test-text-drafts](../../scripts/test-text-drafts.ps1) 检查草稿保护和代次。实窗分别核对原件已打开、尚未打开、同名异路径、指纹不符、当前有编辑及权限受限。定位唯一原件后须二次确认才放回编辑框，取消或失败可重试。不得自动提交或覆盖。
