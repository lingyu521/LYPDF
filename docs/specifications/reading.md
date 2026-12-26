# 阅读与页面验收细则

用两种图幅、裁剪偏移和四个正交旋转角测试。同名文件放在不同目录，记录文档、页码、倍率和当前选区。

[策划主稿](../MASTER.md) · [需求状态](../STATUS.md) · [工作标准](../standards/README.md)

| 编号 | 实现入口 | 验证入口 | 决策 | 复现与判定 |
| --- | --- | --- | --- | --- |
| VIEW-01 | [CancelPageRenderWork](../../src/PdfViewer.WinUI/PdfViewer/WinUI/Rendering/MainWindow.Rendering.cs) | [test-tab-memory](../../scripts/test-tab-memory.ps1) | [ADR-0025](../adr/0025-save-outcomes-history-and-redraw.md) | 多轮切换四组副本并全关，等待空闲回收。对比首尾各三轮关闭后的私有内存及句柄中位数，按同一上限另查结束回收后的内存，并独立计数旧标签与待绘图块。 |
| PERF-01 | [OpenPdfAsync](../../src/PdfViewer.WinUI/PdfViewer/WinUI/Documents/MainWindow.SessionLifecycle.cs) | [test-zoom-latency](../../scripts/test-zoom-latency.ps1) | [ADR-0003](../adr/0003-serial-rendering-and-tiles.md) | 同机固定图纸、视口、倍率和构建类型。对照画面摘要；另记冷暖条件、缓存和启动入口。 |
| GEOM-01 | [PdfPageBox](../../src/PdfViewer.Core/PdfViewer/PdfPageGeometry.cs) | [PdfPageGeometryTests](../../src/PdfViewer.Tests/PdfPageGeometryTests.cs) | [ADR-0017](../adr/0017-page-geometry.md) | 将同一组四角和内部点从可见区换算到 PDF，再反算。比较裁剪偏移、横竖坐标与旋转后的选区。 |
| EDIT-01 | [PdfDocument](../../src/PdfViewer.Core/PdfViewer/PdfDocument.cs) | [test-page-commands](../../scripts/test-page-commands.ps1) | [ADR-0025](../adr/0025-save-outcomes-history-and-redraw.md) | 在多页副本中部删除、插入 PDF 页和空白页，分别记录命令返回、目标页显示和手动保存时间。用带书签和页标签的大图文档覆盖无滤镜图片、纯色图片、JPEG、Flate 及待保存批注。核对对应页的图像解码字节与画面，未重新编码的图片还应逐字节一致。检查表单拦截、未保存批注、撤销重做、首次保存后重开页序和保留页外观。另对拆分输出、矢量快照与局部擦除逐页抽检。换入后的同页数编辑、撤销重做和后续书签批注应在同一份恢复副本出现。立即提交的空白插页检查提交前历史。 |

## 签章显示与原件保护

VIEW-01 跨倍率对照需保持交叉线覆盖顺序、重合端点和裁剪结果。修改端点或样式后检查相邻线条，复核回落路径。见[复核方法](../development/beta10-cad-program.md)。

VIEW-01 密集线条对照使用同图同页和相同渲染参数，核对四个方向的整幅像素、局部视窗边界和重复几何改变样式后的绘制顺序。分别记录解析、绘制与局部裁剪耗时，保留普通图纸对照。

VIEW-01、EDIT-01 的[签章输出探针](../../scripts/test-signature-output.py)使用 Windows x64、.NET 10 SDK 和 Pillow。执行 `python -B scripts/test-signature-output.py <候选目录> <新证据目录>`，以合成件核对批量清单、原件保护、屏显、实际 PNG、打印预览和 Windows 内存 DC。检查裁剪偏移、四向旋转、灰度、半透明章面单次合成及显示标志。打印路径不提交作业。仅在旧引擎对照时可用 `--render-only` 跳过批量接口，不能作为新版清单通过依据。

VIEW-01、EDIT-01 使用[签章显示检查](../../scripts/test-signature-display.ps1)逐页核对未旋转图纸中带红色外观的控件。用同一副本核对整页、缩略图及放大区域，逐框检查并比较框外像素。缺少表单目录、仅部分登记、父字段继承和多位置共享签名值分别验证。隐藏控件不得显示。核对原件重写拦截和文件摘要，普通图章与空签名框不得计为已签名。此项不认定证书有效性。见 [ADR-0002](../adr/0002-lypdfium-native-engine.md) 和 [ADR-0004](../adr/0004-document-transactions-and-recovery.md)。

已签名文件仅允许按原始字节另存，核对“文件 → 另存为 PDF…”与 Ctrl+Shift+S。签名面板、页面右键与受限编辑命令均不提供移除签名操作。验证未更改原件，已有目标、取消和原件版本冲突均不得写入。

VIEW-01 大文件按[内存验收方法](../development/beta10-reader-memory.md)检查外部替换后未浏览页、原样另存、跨文档导入、最近页往返和连续翻页。核实原件版本、编辑后失效、源关闭与最后引用释放。

VIEW-01 通过[页面编辑与回翻](../development/beta10-edit-memory.md)核对重排、删除、插页、旋转、连续撤销重做及保存重开。历史截断不能释放活动文档仍在使用的输入。核实底图匹配、复杂页面跳过与旧库兼容。

## 结果记录

记录构建号与系统、输入特征、执行步骤、目标变化、未选范围和仍待核对的例外。失败保留原始输出和复现步骤，复测使用新的证据目录。按 [证据索引](../evidence/README.md) 登记脱敏结论。

### 重排和取消

按 [R022](../evidence/R022.md) 核对大图册重排、插删、撤销重做和保存重开，记录私有内存、工作集、临时文件峰值和结束回收。冷页取消不得输出残图，随后重新加载应与未取消结果相同。

### 重复重排与保存

按 [R023](../evidence/R023.md) 比对两次重排的写出次数、继承、标签和对象指纹。另记保存阶段耗时和临时文件峰值，验证已有书签删除、写失败回滚和撤销历史。
