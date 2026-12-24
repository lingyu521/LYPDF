# 验收证据索引

| 修订 | 范围 | 复核入口 |
| --- | --- | --- |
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
