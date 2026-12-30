# 验收证据索引

| 修订 | 范围 | 复核入口 |
| --- | --- | --- |
| [R042](R042.md) | beta.13 更新过渡与单条目发布计划 | [更新规则](../adr/0035-single-release.md) |
| [R041](R041.md) | 秒搜筛选、排序与开图、首页清空记录、批注与水印复核 | [水印审阅](../adr/0030-watermark-review.md) · [阅读](../specifications/reading.md) · [检索边界](../adr/0034-local-pdf-search.md) |
| [R040](R040.md) | 搜索结果与开图核对 | [阅读](../specifications/reading.md) · [检索边界](../adr/0034-local-pdf-search.md) |
| [R039](R039.md) | 本机 PDF 快速搜索 | [阅读](../specifications/reading.md) · [检索边界](../adr/0034-local-pdf-search.md) |
| [R038](R038.md) | 双屏批注与文件恢复中心 | [批注](../specifications/annotations.md) · [恢复与保存](../specifications/persistence.md) · [工具窗](../adr/0001-winui-host-and-layering.md) |
| [R037](R037.md) | 原文草稿、整册换版与问题跟踪 | [阅读](../specifications/reading.md) · [恢复](../specifications/persistence.md) · [核对](../specifications/comparison.md) · [批注](../specifications/annotations.md) |
| [R036](R036.md) | 快速找图、原文保真、批量应用与迁移 | [阅读](../specifications/reading.md) · [批注](../specifications/annotations.md) · [迁移](../specifications/comparison.md) |
| [R035](R035.md) | 原文能力、分组、重排与快照 | [阅读](../specifications/reading.md) · [历史](../adr/0025-save-outcomes-history-and-redraw.md) |
| [R034](R034.md) | 短文字两端对齐与原文框边移动 | [批注](../adr/0012-annotation-preview-and-assets.md) · [宿主](../adr/0001-winui-host-and-layering.md) |
| [R033](R033.md) | 阅读按钮、文本框属性与 PDF 原文编辑 | [批注](../specifications/annotations.md) · [阅读](../specifications/reading.md) |
| [R032](R032.md) | 外部批注删除、跨页应用和提取后移除 | [批注](../adr/0024-page-annotation-identity-and-fill.md) · [事务](../adr/0004-document-transactions-and-recovery.md) |
| [R031](R031.md) | 提取页面与来源保护 | [页面细则](../specifications/reading.md) · [文件事务](../adr/0004-document-transactions-and-recovery.md) |
| [R030](R030.md) | 大图册打开与资源回收 | [引擎](../adr/0002-lypdfium-native-engine.md) · [宿主](../adr/0003-serial-rendering-and-tiles.md) |
| [R029](R029.md) | 只读映射 JPEG 绘制 | [解码输入所有权](../adr/0002-lypdfium-native-engine.md) |
| [R028](R028.md) | 特殊页面、矢量绘制与连续缩放 | [内核](../adr/0002-lypdfium-native-engine.md) · [调度](../adr/0003-serial-rendering-and-tiles.md) |
| [R027](R027.md) | 自适应文档输入与后台绘制让行 | [串行调度](../adr/0003-serial-rendering-and-tiles.md) |
| [R026](R026.md) | 连续编辑、恢复复核与中心优先绘制 | [保护范围](../adr/0033-local-document-versions.md) |
| [R025](R025.md) | beta.11 保存、恢复与页面解压绘制 | [宿主保护](../adr/0033-local-document-versions.md) |
| [R024](R024.md) | beta.10 公开发行与安装升级 | [双语说明](../releases/1.0.0-beta.10.md) |
| [R023](R023.md) | 重复重排、保存与密集绘制 | [操作与边界](../development/beta10-save-stages.md) |
| [R022](R022.md) | 重排内存与冷页取消 | [验收方法](../development/beta10-reorder.md) |
| [R021](R021.md) | 页面编辑、回翻和密集图形 | [验收方法](../development/beta10-edit-memory.md) |
| [R020](R020.md) | 大文件快照、原生流与近期只读页 | [内存管理](../development/beta10-reader-memory.md) |
| [R019](R019.md) | 短线解析、分批绘制与跨倍率路径复用 | [绘制约束](../adr/0003-serial-rendering-and-tiles.md) |
| [R018](R018.md) | 密集实线、可视区域和绘制状态复用 | [绘制约束](../adr/0003-serial-rendering-and-tiles.md) |
| [R017](R017.md) | 签章批量读取与输出、矢量页解析 | [原生边界](../adr/0002-lypdfium-native-engine.md) |
| [R016](R016.md) | 恢复重试、保护状态和分项保存 | [恢复](../adr/0033-local-document-versions.md) · [保存](../adr/0032-save-journal.md) |
| [R015](R015.md) | beta.10 完整文档恢复及本机历史版本 | [存储决策](../adr/0033-local-document-versions.md) · [试用说明](../releases/1.0.0-beta.10.md) |
| [R014](R014.md) | beta.10 立即保存和强退恢复、文件冲突、磁盘与共享故障边界 | [保存事务](../adr/0032-save-journal.md) · [试用说明](../releases/1.0.0-beta.10.md) |
| [R013](R013.md) | beta.10 本地双渠道更新，偏好迁移与启动检查 | [渠道规则](../adr/0031-update-channels.md) · [试用说明](../releases/1.0.0-beta.10.md) |
| [R012](R012.md) | beta.9 批注更新，安装、公开下载及更新检查 | [发布验收](../development/beta9-release.md) · [升级说明](../releases/1.0.0-beta.9.md) |
| [R011](R011.md) | beta.9 本地样机，文本框及引注默认垂直居中 | [批注验收](../specifications/annotations.md) · [批注外观](../adr/0012-annotation-preview-and-assets.md) |
| [R010](R010.md) | beta.9 本地样机，最小框高随字号变化、手动调整与重开 | [批注验收](../specifications/annotations.md) · [批注外观](../adr/0012-annotation-preview-and-assets.md) |
| [R009](R009.md) | beta.9 本地样机，批注文字局部删改、换行和滚动重绘 | [批注验收](../specifications/annotations.md) · [输入](../adr/0001-winui-host-and-layering.md) |
| [R008](R008.md) | beta.9 本地样机，批注绘制、输入、格式刷、显示开关与拍图 | [批注验收](../specifications/annotations.md) · [输入](../adr/0001-winui-host-and-layering.md) · [拍图](../adr/0023-editable-drawing-review.md) |
| [R007](R007.md) | beta.9 更新构建，图层交互、水印实测、同版本升级与公开下载 | [发布验收](../development/beta9-release.md) · [升级说明](../releases/1.0.0-beta.9.md) |
| [R006](R006.md) | beta.9 本地样机，点选关闭、隔离与染色统一交互 | [图层交互](../adr/0001-winui-host-and-layering.md) · [显隐与验证](../adr/0023-editable-drawing-review.md) |
| [R005](R005.md) | beta.9 发布后本地样机，点选对象染色图层的单选和多选 | [图层交互](../adr/0001-winui-host-and-layering.md) · [范围和验证](../adr/0023-editable-drawing-review.md) |
| [R004](R004.md) | beta.9 水印识别、全文匹配、批处理、大图片文档单页编辑、签章显示及发布 | [发布验收](../development/beta9-release.md) · [签章验证](../development/beta9-signature-display.md) · [页面验证](../development/beta9-page-edits.md) · [水印验证](../development/beta9-watermark.md) · [状态](../STATUS.md) |
| [R003](R003.md) | beta.8 第十一阶段，.NET 补丁、连续阅读、大图恢复、共享保存、12 标签两小时复测、事件创建栈、原生堆快照、位图和批注清单释放时序及优化后 83 轮长测 | [本轮记录](../development/beta8-phase11.md) · [进度表](../STATUS.md) · [P2 暂停记录](../development/beta8-resource-review.md) |
| [R002](R002.md) | beta.8 第十阶段，运行库隔离试验、多标签压力及 PDF 显示和编辑兼容性 | [本轮记录](../development/beta8-phase10.md) · [进度表](../STATUS.md) |
| [R001](R001.md) | beta.8 第九阶段，汇总既有模块验证和本轮研发标准化检查 | [进度表](../STATUS.md) · [合成场景](../../examples/README.md) |

进度表每行以稳定编号和修订号定位证据，同一次验证可覆盖多个编号。历史记录不随最新进度改写。未做过的验收明确写待测、负责人和建议的下一步。

| 状态 | 证据要求 |
| --- | --- |
| 本机实测 | 实机。列出具体操作、版本或样本条件及结论，明确未覆盖范围 |
| 自动通过 | 自动化。能定位测试归属，不代表真实系统或外部产品通过 |
| 已暂停、待复核 | 历史实测。标明旧构建、实验条件或当前风险 |
| 待联验、待用户验收 | 待测。说明缺少的系统、材料或操作 |
| 待发行 | 材料核对。区分本机候选和已经对外提供的附件 |

本地完整记录保留构建与源码身份、输入摘要、命令、环境和证据目录。原始文件、日志和截图放在仓库外，只将脱敏结论与可携带的相对引用加入此处。失败和警告同样登记。每次复测新建证据目录。

研发记录可用 `python -B scripts/check-project.py` 快速检查。完整回归见 [主线发布说明](../development/publishing.md)。
