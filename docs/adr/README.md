# LYPDF 架构决策记录

ADR 记录项目为什么采用某个方案、比较过什么，以及什么情况下需要重新评估。现有 [架构概览](../architecture.md) 描述系统结构，[发布说明](../development/publishing.md) 记录构建步骤。实际运行状态以目标分支和构建证据为准。

## 当前基线

beta.11 [R038](../evidence/R038.md) 补充[批注工具窗](0001-winui-host-and-layering.md)、[复审与批量修改](0024-page-annotation-identity-and-fill.md)、[恢复中心](0032-save-journal.md)和[草稿定位](0033-local-document-versions.md)。

beta.11 [R037](../evidence/R037.md) 补充[0033](0033-local-document-versions.md)、[0023](0023-editable-drawing-review.md)、[0024](0024-page-annotation-identity-and-fill.md) 的原文草稿、配对校正和问题身份约束。

beta.11 [R036](../evidence/R036.md) 补充[导航和原文能力](0001-winui-host-and-layering.md)、[草稿历史](0025-save-outcomes-history-and-redraw.md)和[跨页预检](0024-page-annotation-identity-and-fill.md)。

beta.11 [R035](../evidence/R035.md) 将[原文命中、能力与确认](0001-winui-host-and-layering.md)和[草稿及历史快照](0025-save-outcomes-history-and-redraw.md)纳入现有编辑事务。

beta.11 [R034](../evidence/R034.md) 调整[短标题两端对齐](0012-annotation-preview-and-assets.md)及[原文框边命中](0001-winui-host-and-layering.md)，沿用原有存储字段与引擎。

beta.11 [文本与键盘焦点](0001-winui-host-and-layering.md)与[批注两端对齐](0012-annotation-preview-and-assets.md)的验证范围见 [R033](../evidence/R033.md)。

beta.10 增加[完整文档异常恢复和按文件备份](0033-local-document-versions.md)，保留轻量记录和就地替换事务的既有入口。R016 补充恢复重试及[保存全部](0032-save-journal.md)的结果边界。

beta.10 增加[保存中断核对](0032-save-journal.md)，保留已有保存版本校验、签名保护和原恢复格式。

beta.10 [公开测试版](../evidence/R024.md)增加[双渠道更新](0031-update-channels.md)，保留 ADR-0016 的匿名请求和更新授权边界。

beta.9 本地样机补充[按字号设置批注最小框高](0012-annotation-preview-and-assets.md)。[保存与调整验证](../evidence/R010.md)

beta.9 本地样机修复[原位编辑框重影](0001-winui-host-and-layering.md)。[删改与滚动复核](../evidence/R009.md)

beta.9 本地样机补充[输入与工具交接](0001-winui-host-and-layering.md)和[批注可见性](0023-editable-drawing-review.md)。[验证范围](../evidence/R008.md)

beta.9 后续本机样机将[单选和多选](0001-winui-host-and-layering.md)用于点选关闭、隔离和染色。一次选择共用[图层显隐事务](0023-editable-drawing-review.md)。[验证范围](../evidence/R006.md)

beta.9 发布后本机样机沿用[一个按钮](0001-winui-host-and-layering.md)切换图层染色单选与多选，复用[原有图层范围与事务](0023-editable-drawing-review.md)。[本机验收](../evidence/R005.md)

beta.9 本机验证[大图片写入](0002-lypdfium-native-engine.md#beta9-大图片写入)，复核[单页编辑](0025-save-outcomes-history-and-redraw.md#beta9-单页编辑)，沿用[串行门](0003-serial-rendering-and-tiles.md)和[文件事务](0004-document-transactions-and-recovery.md)。

[beta.9 水印审阅](0030-watermark-review.md) 在现有引擎和受控快照上分离识别、预览与写入，保持单文档撤销和批量副本的不同语义。

2026-12-21　[原生源码注释](0002-lypdfium-native-engine.md#2026-12-21-原生源码注释与发布基线)及[批注兼容性说明](0012-annotation-preview-and-assets.md#pdf-批注的显示和编辑兼容性)按文件行为描述。[扁平化筛选](0026-flatten-selection.md#决策)显示“外部批注组”，保留原有分类键和保存格式。

beta.8 第十阶段在本地复核[运行库与回退](0014-framework-dependent-setup.md)、[连续阅读定位](0003-serial-rendering-and-tiles.md)、[批量关闭和图像历史](0025-save-outcomes-history-and-redraw.md)、[双图迁移](0023-editable-drawing-review.md)、[编号组往返](0024-page-annotation-identity-and-fill.md)与[扁平化](0026-flatten-selection.md)。[R002](../evidence/R002.md) 分开列出实际运行的构建和仍待验收的发行环节。

beta.8 第十一阶段单独采用[自包含 .NET 补丁](0014-framework-dependent-setup.md)，保持 Windows 10 22H2 x64 兼容目标。同步补充[共享保存和大图片恢复](0004-document-transactions-and-recovery.md)、[结果待核对和编辑压力](0025-save-outcomes-history-and-redraw.md)。[R003](../evidence/R003.md) 分项登记实测与未验收范围。

beta.8 第八阶段为本地内测。补充 [编号组在 Revu 中的反复编辑](0024-page-annotation-identity-and-fill.md)、[关闭标签后的资源释放和连续编辑](0025-save-outcomes-history-and-redraw.md)及[拍图、图层与跨页迁移联测](0023-editable-drawing-review.md)，迁移后按成员选组的结果见 [0026](0026-flatten-selection.md)。

[beta.8 本地内测](0024-page-annotation-identity-and-fill.md) 调整跨页同名批注恢复和填充高亮，沿用 beta.7 的 LYpdfium、保存格式和拍图工作区。[第二阶段](0025-save-outcomes-history-and-redraw.md) 优化保存结果、撤销内存和批注局部重绘。[第三阶段启动专项已暂停](../development/beta8-startup-review.md)。[第四、六阶段](0026-flatten-selection.md)统一扁平化预检和处理规则，并保护组内文字与下层图形的叠放顺序。

[beta.7 升级说明](../releases/1.0.0-beta.7.md) 延续 beta.6 的内核和发行链路，更新文档事务、图号读取及批注交互。新增主阅读区拍图、双侧批注和图层工具。

[beta.6 升级说明](../releases/1.0.0-beta.6.md) 和 beta.5 使用 LYpdfium 1.0.0.2 的 groups.1 修订，沿用 beta.3 的托管依赖与公开更新协议。[beta.5 升级说明](../releases/1.0.0-beta.5.md)保留该版构建与验收记录。

2026-12-13 的 [beta.3 构建 1797172189486](https://github.com/lingyu521/LYPDF/releases/tag/v1.0.0-beta.3-build.1797172189486) 采用 ADR-0016 的匿名更新。上一构建 `1797100977067` 仍执行 ADR-0015。发布标签保留各自源码。下表的历史分支名和验收结果仅标识当时的适用范围。每次交付以目标提交和构建清单核对实际内容。

## 索引

| 编号 | 决策 | 当前适用范围 |
| --- | --- | --- |
| [0001](0001-winui-host-and-layering.md) | WinUI 3、模块职责、独立窗口与输入法兼容 | 主线与内测，内测覆盖批注原位编辑和资源管理器用标签页打开 PDF。beta.3 补充窗口异步命令、快捷键调度与批注菜单剪贴板访问，可配置命令及快捷键冲突处理。beta.4 标注参数文字框沿用微信输入法独立输入线程。beta.7 新增独立图层工具栏、十字线开关、颜色和尺寸偏好，拍图交互见 0023。beta.8 本地内测补充随包字体并行校验与窗口控件按需初始化、左侧图层显隐及染色矩形连续取层。beta.8 第十一阶段限定同一会话内复用标签控件，绘制登记见 0025 |
| [0002](0002-lypdfium-native-engine.md) | LYpdfium 原生引擎维护与加载 | [R030 字体与资源表](../evidence/R030.md)本机接入。[R029 只读 JPEG](../evidence/R029.md)本机接入。[R028 内联图片与描边](../evidence/R028.md)本机接入。[R027 短路径存储](../evidence/R027.md)本机接入。[R026 流式解析](../evidence/R026.md)宿主验证。[R025 解压取消与密集绘制](../evidence/R025.md)本机接入。[R023 重排与保存](../evidence/R023.md)本机验证。[R022 重排和取消](../evidence/R022.md)本机验证。[R021 编辑和回翻](../evidence/R021.md)本机验证。[R020 大图册内存管理](../evidence/R020.md)本机验证。[R019 短线指令复用](../evidence/R019.md)本机候选。[R018 密集线条与局部裁剪](../evidence/R018.md)本机候选。beta.10 [批量签章和 CAD 解析](../evidence/R017.md)本机验证。 主线与内测，含冷页路径解析、批注及填充互通、矢量对比导出和未签名副本原生接口。beta.3 内测采用 2026-12-backports.1，含五项上游修复与归档补丁复验。beta.4 补充受控换行、参考代码页和边界测试，groups.1 新增标注组写入接口。beta.9 本地主线经体积复核保留 images.1 的大图无损编码策略。signatures.1 补查未登记的页面签名控件并保护原件。beta.8 本地验证单库 Skia 引擎与组件版接口及渲染一致性。见[启动专项暂停记录](../development/beta8-startup-review.md) |
| [0003](0003-serial-rendering-and-tiles.md) | 原生串行、瓦片缓存、渲染取消与连续阅读 | [R030 快照与批注](../evidence/R030.md)宿主验证。[R028 滚轮节奏](../evidence/R028.md)宿主验证。[R027 多页输入和后台让行](../evidence/R027.md)宿主定点验证。[R026 缩放调度](../evidence/R026.md)宿主验证。[R025 解压取消与密集绘制](../evidence/R025.md)本机接入。[R023 重排与保存](../evidence/R023.md)本机验证。[R022 重排和取消](../evidence/R022.md)本机验证。[R021 编辑和回翻](../evidence/R021.md)本机验证。[R020 大图册内存管理](../evidence/R020.md)本机验证。[R019 短线指令复用](../evidence/R019.md)本机候选。[R018 密集线条与局部裁剪](../evidence/R018.md)本机候选。主线与内测，覆盖混合图幅定位、相邻页预览、缩略图调度和按页读取矢量 DPI。beta.3 补充文件打开时避免重复分配及编辑快照、保存重载内存验证，单列与混排缩略图行高。beta.4 本机内测补充密集批注的显示副本、未编辑文档的连续预览、压缩页树读取、单文件启动、首屏调度与左栏缩略图补绘。beta.5 发布后内测补充可见请求合并、绘制失败回退及 Windows 10 虚拟机六页验证。beta.7 使用双副本进行独立图层渲染、临时叠图、分侧投影与取点局部重绘。beta.8 内测补充首页准备与批注基线并行、滚轮高清调度及空闲预绘，Windows 11 六页 84 组视口与像素对照通过。另记录全新目录首启、首条文字批注字体准备及进程内重开的分段测量，增加单库与精简投影的启动对照。见[启动专项暂停记录](../development/beta8-startup-review.md)。补充确认关闭全部后取消未完成绘制 |
| [0004](0004-document-transactions-and-recovery.md) | 文档事务、批注几何持久化、原子保存与崩溃恢复 | [R032 可选移除](../evidence/R032.md)在输出后独立提交。[R031 提取页面](../evidence/R031.md)仅创建新文件。 主线与内测，含页面标签事务及另存未签名副本。beta.3 补充文件版本、另存、提交边界与退出后内容验证。主线补充历史记录并发写入、拆分范围、恢复记录的图片复用和保存前文件身份检查。beta.4 补充启动预读和保存点交接。beta.6 增加按页提交、不覆盖原件的批量输出和 SHX 转换提交前的数量、字框位置回读。beta.7 新增跨文档批注迁移、统一问题描述与旧内容回读。beta.7 图层点选、隔离及染色沿用现有事务。beta.8 第十一阶段补充共享目录事务和恢复记录分段编码。beta.9 补查页面签名，已签名文档只读，普通另存保留原始字节 |
| [0005](0005-mcp-service-boundary.md) | MCP 协议、授权和业务边界 | 主线与内测，内测覆盖单张图纸复制重命名。beta.3 补充授权目录内的输出失败处理、卷路径核验、按句柄提交、监听就绪后登记与独立 stdio 验收。beta.8 统一搜索词的 UTF-16 长度声明与验证 |
| [0006](0006-cad-export-worker.md) | CAD 中立场景、ACadSharp 与独立进程 | 主线与内测，纸面边框、排版及可编辑粗体文字在内测 |
| [0007](0007-offline-ocr-and-model-packs.md) | 原生文本优先、离线 OCR、共享模型资产与图框批量推理 | 主线与内测，共享 SHX 资产与可选 1／2／4／8 工作器的图框批读在内测。beta.3 补充特训模型许可与训练材料隔离，整页识别、可检索文字层保存与删除。beta.6 增加原生 SHX 查找与位置去重。转换共用文字写入器，按页面方向排字，兼容旧标记的字位纠正 |
| [0008](0008-source-build-and-offline-installer.md) | 源码构建、固定载荷、离线安装与 Windows 图标 | 1.0 测试发布与历史内测构建链路。beta.3 补充可复建输入、安装说明范围、可选签名、旧版文件清理与离线验收。主线更新安装包命名与配图校验。beta.8 按路径和摘要清理四个旧版 .NET 诊断模块 |
| [0009](0009-consent-based-diagnostics.md) | 本地诊断与用户确认上报 | 内测验收。beta.3 补充本机待发报告、发送时间、容量、跨窗口凭证保护与隔离路由验收 |
| [0010](0010-shared-drawing-frame-contract.md) | 阅读器与草签工具共享图框契约 | 图框字段支持跨图幅复制读取区域，书签与目录共用图框读取。beta.3 补充图签版次原值。beta.6 统一三处名称组合的添加按钮和默认下划线。beta.7 迁移复用图框图号读取与唯一性检查 |
| [0011](0011-apache-desktop-release.md) | Apache 桌面版和可核对的本地发行 | 历史候选，已由 ADR-0013 替代 |
| [0012](0012-annotation-preview-and-assets.md) | 批注预览、差量保存、资源复用与互通 | 已合入主线。含实线与虚线、引注、弧与曲线段、填充、九种复杂线型的显示和编辑兼容性，以及使用随包字体、保留既有外观的自定义文字线型。beta.3 补充批注工具箱、直线两点绘制、直线与折线的文字线型入口、自由笔平滑及整笔选择、文字线型排版及旧点阵兼容。补充多边形顶点选择、文本框中心旋转与紧凑属性布局。beta.4 增加外部批注按需转换、多引线、默认线宽和图案线宽显示。补充外部批注组识别、画布直接选择与解组保存、固定宽度文本换行、核对原稿软换行、属性首行类型、外部图片批注统一编辑、添加引线时补齐图片轮廓、留白云线引注、高亮填充、缩放时图片可见性与位图复用，三类文字批注的字体与原位编辑，以及建筑标注工具箱的成组、调长和矢量外观。内测补充标注组写入、跨阅读器整组移动与默认线色，支持两种三角标高、直线及多段线端点、整毫米距离和独立于页面比例的标注大小。七种既有标高新建时以原尺寸的 1.2 倍为 100%，建筑、室外、板面标高共用多行排版，标高默认微软雅黑 10 磅单倍行距，内视索引支持按方向留空。追加场地与建筑出入口、轴网符号和无障碍标识，补充工具分类、组旋转及单双扇防火门。beta.5 将新门的门扇和开启弧默认线宽统一为 0.3 mm。发布后内测改用分隔线区分标注工具组。beta.6 按类型及作者扁平化，三个范围共用可调窗口、分区清单和预检明细，图纸菜单与工具栏分别提供 SHX 清理和转换，定位按批注范围缩放。完整标注组共用符号色与文字色属性，普通批注组和外部批注组沿用原面板。矩形两次点选绘制，默认填充同多边形，批注与符号图形默认使用 ACI 230。补充外部 PDF 填充高亮回读、取消、重绘和嵌入图案属性刷新。beta.7 增加迁移预检、统一问题描述与多条回复、清单列宽适配、独立的矩形云线及矩形云线引注，图案默认线宽统一为标准。beta.8 补充[导入引线的几何保留及组内文本框外观复用](0012-annotation-preview-and-assets.md) |
| [0013](0013-gpl-desktop-release.md) | GPLv3 桌面候选与对应源码交付 | GPLv3 桌面版，含公开测试版本。beta.3 补充 OCR 模型、许可及接收方备料核验 |
| [0014](0014-framework-dependent-setup.md) | Windows 共享运行库与联网安装引导 | GPLv3 桌面内测候选。beta.3 核验四个 x64 宿主和共享框架维护基线，内测保留现行版本。beta.8 增加仅供本地暂存的共享 .NET 桌面端对照，保留默认四宿主自包含验证，补充组件预编译对照，另设仅供暂存的单库与 Windows SDK 投影试验。见[启动专项暂停记录](../development/beta8-startup-review.md)。第十一阶段采用 .NET 10.0.16 补丁，暂缓 Windows App SDK 大版本迁移 |
| [0015](0015-github-private-update-check.md) | 私有 GitHub 更新检查与同版本构建号 | 已由 ADR-0016 替代。保留原 beta.3 安装包的私有访问说明 |
| [0016](0016-public-updates.md) | 公开仓库匿名更新与旧设置迁移 | 本机主线。新旧安装包名称、默认关闭的启动检查、移除旧凭据及公开反馈。单渠道筛选由 [0031](0031-update-channels.md) 替代 |
| [0017](0017-page-geometry.md) | 页面边界、选区与物理单位 | beta.3 主线。区分有效可见范围和继承纸张范围，统一选区、旋转和物理倍率换算。beta.7 增加独立取点视图、双图相似变换、圆窗定位和图层命中 |
| [0023](0023-editable-drawing-review.md) | 主阅读区双图核对与双侧批注 | beta.7 预发行版。主阅读区复用原编辑器，按 A/B 和页码路由批注与标注，同步十字线和现有格栅，三套主题的拍图工作区统一使用 #E5DCD1 底色，支持分侧独立取点、四点确认及恢复同步，按页区分图集内同名图层，左侧面板支持本页或全文图层搜索并随翻页刷新，记录临时与文档图层的显隐顺序，替代 0001 的拍图对话框部分。已在 Windows 11 验证独立单页文件、同一图集的不连续页、辅助线同步与尺寸、透明叠图关层及恢复。beta.8 本地内测补充图层染色范围和跨页同名匹配。第八阶段联测补充双侧连续编辑、跨文档迁移与单侧关层 |
| [0024](0024-page-annotation-identity-and-fill.md) | 按页恢复批注与填充高亮 | [R032](../evidence/R032.md) 外部删除与跨页应用。 beta.8 本地内测。按历史帧页键绑定，图层删除按页保护回复，Core 判断高亮并由当前会话提交一次，覆盖拍图两侧。第七阶段验证 Revu 双向编辑和保存后撤销。第八阶段核对编号组在 Revu 中的多轮保存 |
| [0025](0025-save-outcomes-history-and-redraw.md) | 保存结果、批注快照与局部重绘 | [R023 重排与保存](../evidence/R023.md)本机验证。[R022 重排和取消](../evidence/R022.md)本机验证。[R021 页面历史](../evidence/R021.md)本机验证。beta.8 第二、七、八阶段本地内测。区分发布后警告，按标签复用撤销资源，按变更范围刷新画布。补充三种强制退出恢复场景。第八阶段验证多标签释放与空闲回收。第十一阶段补充保存结果待核对、长历史、大图片验证、批注图形引用登记及关页时的位图和清单释放时序。beta.9 复用单页编辑校验结果并将空白页写入移至后台 |
| [0026](0026-flatten-selection.md) | 扁平化选择和输出 | beta.8 第四、六至八阶段本地内测。共用预检、组和回复核对及失败重试。原外观、填充、引线、尺寸线、图片和跨组遮挡保护、引注基线校正。六页图纸 70 条引注、112 支引线、326 个编号组、虚拟打印、Revu 导出、原始字体及三文件批处理复核。第八阶段验证迁移标高的遮挡与无遮挡对照 |
| [0028](0028-engineering-handbook.md) | 需求、源码和验收记录的一致性 | beta.8 第九阶段。主稿、状态、模块细则、证据和离线阅读版共用稳定编号，保留公开源码边界 |
| [0029](0029-viewer-segment-heap.md) | 桌面阅读进程的原生内存分配 | beta.8 沿用分段堆。缓存释放后两次两小时复测的句柄均超限，第二次最终回收后内存也超限。优化版另测两小时，句柄增长超限，两项私有内存增长达标。[句柄与原生内存增长专项](../development/beta8-resource-review.md)按 P2 暂停 |
| [0030](0030-watermark-review.md) | 水印识别、调用隔离与文件预检 | beta.12 增加单处预览、同页多块与平铺匹配、文字变体、关联热点逐项确认、输出复核与分步撤销。beta.9 本机内测。按实际属性和实例识别，独立文字水印按调用移除并保留图层。分别核验页尾矢量水印和底图覆盖的网址，兼容未补零的毫秒字段。复用 LYpdfium 的串行门、快照、撤销与输出事务。 |
| [0031](0031-update-channels.md) | 正式版和测试版更新 | 发布标志与首页展示由 [0035](0035-single-release.md) 接续。 beta.12 增补 GitHub 首页展示与客户端更新分离规则。beta.10 公开测试版，替代 0016 的单一测试版筛选，覆盖版本排序、渠道设置、启动及手动检查和安装收据标签。 |
| [0032](0032-save-journal.md) | 保存中断核对与末次编辑恢复 | beta.10 公开测试版。在 0004、0025 基础上增加就地替换前的本机记录、重启核对和安全另存。 |
| [0034](0034-local-pdf-search.md) | 本机 PDF 快速搜索、离线索引与宿主隔离 | beta.12 内测，[R039](../evidence/R039.md) 已定点验证，含标题栏与微信输入。[R040](../evidence/R040.md) 增加文件身份和修改时间。[R041](../evidence/R041.md) 绑定只读句柄，统一筛选与高亮。补充本机安装载荷与检索源码输入核对。 |
| [0035](0035-single-release.md) | beta.13 更新过渡与单条目发布 | [R042](../evidence/R042.md) beta.13 已公开并回读，beta.14 单条发布使用模拟响应。仅替代 0031 的发布标志与首页展示约定。 |
| [0033](0033-local-document-versions.md) | 完整文档快照与历史版本 | beta.11 [R026](../evidence/R026.md)核验映射历史复用，沿用分块缓冲及独立映射。沿用 beta.10 保护约束。扩展 0032，区分应急恢复、历史版本与替换事务，按会话和受保护文件分别管理。 |

首批补录核对了主工作树 `main` 的 `98fe521` 及已验收的 `recovery/source-release-20261127` 的 `764a174`。各 ADR 标明适用范围。对仅在内测分支存在的证据，使用提交号和仓库相对路径定位。文中的「补录对照」用于解释取舍，代表本次基于架构约束补充的比较。

## 维护方式

编号按四位数字递增，每个决策保存为独立的 `NNNN-主题.md`。状态使用「提议」「已采纳」「已替代」「已撤回」，并写明适用分支和验收范围。历史记录原编号保留。

新增记录时填写以下内容。

- 状态、日期和适用版本或分支
- 背景及需要解决的问题
- 所选方案和决策理由
- 被放弃或延后的方案、原因及已掌握的证据
- 对代码、兼容性、迁移和验证的影响
- 相关源码、提交、文档或可复核的验收结果
