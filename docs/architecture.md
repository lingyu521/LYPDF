# LYPDF 主线架构

本机文件检索由 WinUI 按需调用 PdfViewer.Search 和独立的 C17 模块，文档阅读仍经原有宿主。见 [ADR-0034](adr/0034-local-pdf-search.md)。

适用于 Windows x64 的 1.0.0-beta.13 本地内测主线。按 [ADR 索引](adr/README.md) 查询决策，按 [开发与发布](development/publishing.md) 构建。已发布版本由标签和构建号定位。Git 工作树可能包含尚未交付的改动。

## 工程边界

更新检查由 Services 校验版本、筛选发布并持久化渠道偏好，WinUI 管理提示及用户确认打开的发布页。安装版本与更新偏好分开记录，详见 [ADR-0031](adr/0031-update-channels.md) 和 [ADR-0035](adr/0035-single-release.md)。

就地保存由 WinUI 持有目标与候选文件句柄，Services 以当前 Windows 用户保护本机事务记录。重启按磁盘证据核对，批注与书签继续使用独立的恢复记录。详见 [ADR-0032](adr/0032-save-journal.md)。

[ADR-0033](adr/0033-local-document-versions.md) 由 WinUI 在 PDFium 串行门内构造完整快照，Services 校验并保存本机受保护文件。历史备份使用已核实的原件句柄，候选确认就位才轮换。

水印审阅由 Core 解析不可变页面快照、匹配实例并核验删除结果。Services 逐文件预检和写入新副本。WinUI 管理选择、原图和结果预览以及会话历史。[ADR-0030](adr/0030-watermark-review.md) 说明保护条件和执行边界。

从 [产品主稿](MASTER.md) 查看需求和验收条件，从 [进度表](STATUS.md) 查找适用版本和未覆盖范围。编号关联规则见 [ADR-0028](adr/0028-engineering-handbook.md)。

[解决方案](../LYPDF.slnx) 包含十个工程。文件夹名沿用 `PdfViewer`，可执行文件使用 `LYPDF` 前缀。

| 工程 | 负责内容 | 直接工程依赖 |
| --- | --- | --- |
| Core | PDF 对象、几何、编辑事务、原生调用与串行门 | 无 |
| Automation | MCP 与桌面的共享契约、路径授权、实例和管道 | 无 |
| Localization | 中英文资源与格式化 | 无 |
| Cursors | 光标资源 | 无 |
| Services | 文件工作流、绘图转换、离线 OCR、恢复、诊断、公开版本查询 | Core、Automation |
| WinUI | 独立窗口、会话、输入、视图、绘制与命令调度 | Services、Core、Automation、Localization、Cursors |
| Mcp | 通过 stdio 暴露工具，调用指定窗口或后台进程 | Automation |
| Automation.Worker | 在独立进程中执行文件操作 | Services、Core、Automation |
| Cad.Worker | 在独立进程中写 DWG、DXF 并隔离失败 | Services、Core |
| Tests | 纯逻辑回归，链接少量不依赖 UI 的生产源码 | Core、Automation |

默认构建的四个可执行宿主共享固定的 .NET 补丁版本，分别交付运行时。beta.8 仅在显式启用[本地首启对照](adr/0014-framework-dependent-setup.md)时，桌面端可复用系统已安装的同系列 x64 .NET。Windows App Runtime 按共享框架检测。原生输入由 `build-inputs.lock.json` 确认，重建和复用是两种不同的验收范围。

## 批注样式与历史

[ADR-0024](adr/0024-page-annotation-identity-and-fill.md) 规定按帧页码和页内标识恢复批注。填充高亮由 Core 计算可改成员和差量，WinUI 绑定会话、编辑侧与页码并登记一条历史命令。其余样式继续使用现有入口。

[ADR-0025](adr/0025-save-outcomes-history-and-redraw.md) 区分未提交、仅在内存应用、文件已发布及后续警告。文档撤销以 UTF-8 保存批注元数据，每个标签单独管理不可变图片和矢量副本。普通形状的样式请求可在同一页面合并，按原层次替换视觉元素。文档换入、复杂对象或场景不确定时沿用完整刷新。

[ADR-0026](adr/0026-flatten-selection.md) 将扁平化范围和保护规则放入 Core。桌面四个入口复用同一份预检决定，私有候选在绘制前按页核对组和回复。批量输出逐份提交，重试时只重新预检失败文件。启动专项的试验边界见[暂停记录](development/beta8-startup-review.md)。

## 必须保持的契约

1. PDFium 加载、编辑、渲染、保存和释放使用同一个 PdfiumGate.Instance；等待后检查生命周期与捕获的文档/会话身份。底层不嵌套获取不可重入门。
2. 后台只输出托管像素；UI Dispatcher 创建/更新 XAML 位图。派生缓存不持有跨文档有效的 native 句柄。
3. 纸张点使用未旋转 MediaBox。视图矩阵处理 DIP、缩放和旋转。框选、吸附与内容编辑使用未旋转可见区域的左上角。原生图元、OCR 纸张点与物理单位按 [ADR-0017](adr/0017-page-geometry.md) 转换。PDF 数字输出为 invariant culture。
4. flatten、页增删、页标签、书签在文档副本执行，生成并验证新文档，写入同目录临时文件并原子替换，最后交换同一会话。失败丢弃副本。
5. 常规另存批注也写副本，成功才标记保存点；保留批注继续编辑。PV_Spec 可恢复中性模型，NM 定义 Id upsert，未知外部批注不由读入器接管。
6. 每会话独立撤销历史；dirty 使用修订身份及非空页批注指纹。颜色处理的撤销只恢复内存，不能隐式写盘。
7. 关闭窗口先停调度、使代际过期、异步等待 native 门并释放，再关闭 Dispatcher。

## 大图纸打开与缩放

beta.8 在文件打开时并行计算托管批注的保存基线和准备首页。只有持有原生串行门的线程接触 PDFium，两个步骤均结束后才交付会话。属性面板首次需要颜色选项时再创建对应控件。图片、文字的后台索引让当前视口先绘制，主动选取仍可直接请求。

单页和连续阅读共用高清调度。已缓存的可见区在滚轮锚点生效后优先显示。未命中时合并连续输入，按最终倍率和实际视口绘制。适合窗口且原生绘制较慢的页面允许在空闲时预绘下一档，复用原有 96 MiB 缓存，详见 [ADR-0003](adr/0003-serial-rendering-and-tiles.md)。

## 拍图和图层

[拍图工作区](../src/PdfViewer.WinUI/PdfViewer/WinUI/Drawings/MainWindow.DrawingReviewWorkspace.cs) 在主阅读区内把原有编辑器接到当前侧，复用对应标签的批注、撤销与保存。两张图映射到同一纸面坐标，切换编辑侧保留对齐位置，详见 [ADR-0023](adr/0023-editable-drawing-review.md)。临时显隐只作用于各自的副本。两侧依次通过 [原生串行门](adr/0003-serial-rendering-and-tiles.md) 绘制。图层工具栏在活动文档上使用[对象命中](../src/PdfViewer.Core/PdfViewer/LayerObjectPicker.cs)和原有的可撤销编辑。选中对象的临时句柄禁止跨越门的作用域。工具栏位置沿用原有布局版本。

## 验证与演进

主线运行 `./scripts/test-main.ps1`，结果中的 `structure.json` 记录工程依赖、文档链接和源码规模。真实文件事务、进程通信和界面行为分别使用[定点验收](development/publishing.md)。诊断入口仍编入宿主，纯逻辑测试无法覆盖完整窗口生命周期。

大窗口类按业务操作逐步拆分。保留 UI 线程调度、文档身份、取消和提交顺序。适合先抽取可独立测试的范围计算、状态判断与格式转换。涉及用户文档写入的改动需同时验证中断、冲突、回读和原件保护。

## MCP 与智能体接入

```mermaid
flowchart LR
    Host[本机智能体宿主] -->|stdio MCP| Bridge[PdfViewer.Mcp]
    Bridge -->|鉴权命名管道| Worker[Automation.Worker]
    Bridge -->|明确实例 endpoint| GUI[WinUI 会话适配器]
    Worker --> Files[Services.FileAutomationBackend]
    GUI -->|含未保存内容的不可变快照| Files
    GUI -->|文档 ID / 修订 / Dispatcher| View[当前会话视图定位]
    Files --> Gate[进程内 PDFium 串行门]
    Gate --> Core[Core / PDFium]
    Files --> Output[授权目录中的新结果及任务证据]
```

worker 模式处理磁盘文件，app 模式绑定指定窗口、文档身份和修订。两种来源共用业务流程；不从工具参数扩展授权，不隐式选择当前活动标签。设置在主设置对话框的独立分类内，配置默认关闭并按安装目录隔离。

MCP 对外坐标为 `displayCropTopLeftPt`：按文档自身 Rotate 展示的 CropBox 左上角、单位 PDF point，不包含临时 UI 视图旋转。适配器负责映射到 Core 坐标；页码从 1 开始，区域同时绑定 pageFrameId 和 documentRevision。不要将该外部坐标直接当作 Core 的未旋转页点。

快照、任务和计划拥有显式生命周期及配额。原生门在后台任务持有与释放，进入后重查文档与修订；同进程批量导出仍可能占用门较长时间。独立 Worker 用于隔离 GUI 争用，不保证任意 PDF 的 OCR/渲染速度。

当前契约 1 提供 24 项工具，列表以 [工具清单](mcp/version.json) 和 [ToolCatalog](../src/PdfViewer.Mcp/PdfViewer/Mcp/ToolCatalog.cs) 一致为准。用法见 [MCP 说明书](mcp/LYPDF-MCP使用说明书.md)。保留命名管道的用户与会话限制，分开记录受限会话结果和正常用户会话验收。

## 更新与反馈

主线仅匿名读取公开 Release 列表。自动检查需要用户启用，浏览器下载由用户确认。GitHub Issues 公开可见，诊断上报走单独的知情确认流程。详见 [ADR-0016](adr/0016-public-updates.md) 和 [隐私说明](../licenses/PRIVACY-NOTICE.md)。

### beta.3 阅读器交互补充

[快捷键与设置](adr/0001-winui-host-and-layering.md) 按命令 ID 复用菜单动作，文本编辑器优先处理输入。[缩略图](adr/0003-serial-rendering-and-tiles.md) 根据当前列数和各行图幅计算显示范围。[整页 OCR](adr/0007-offline-ocr-and-model-packs.md) 在后台完成识别并将可选择文字作为可撤销的页面内容变更。删除仅匹配 LYPDF 的隐形 OCR 标记，常规保存使用现有文档事务。
