# LYPDF 当前架构（2026-10-20）

Windows 主宿主是 WinUI 3，.NET 10 / Windows App SDK。旧 WPF 在 legacy/wpf，作为历史功能参考；不是当前发布入口。

## 目录与依赖

- src/PdfViewer.WinUI：窗口、对话框、主题、Sessions；Rendering/MainWindow.Rendering.cs 承载渲染编排；MainWindow.Lifecycle.cs 承载退出收尾；MainWindow.Persistence.cs 与 Panels 中提交方法负责编辑事务。
- src/PdfViewer.Core：PdfDocument、PDFium 边界、PDF 内容编辑、批注读写、UndoRedo、原子文件替换；不依赖 UI。
- src/PdfViewer.Services：批注、OCR、导出等服务和遗留测试钩子；Automation 目录提供无 UI 的文件工作流，依赖 Core 与中立 Automation 契约。
- src/PdfViewer.Automation：版本契约、DTO、授权路径、DPAPI 凭据及命名管道；不依赖 UI、MCP SDK 或 PDFium。
- src/PdfViewer.Mcp：独立 stdio Console 桥接，官方 MCP SDK 只在此层；通过管道调用应用或 Worker，不加载原生 PDF 引擎。
- src/PdfViewer.Automation.Worker：独立 Console 文件执行端，初始化原生引擎并托管 Services 后台业务，无 WinUI 依赖。
- src/PdfViewer.Localization：纯 .NET 的中英文界面资源与格式化；WinUI 显式引用，PDF、Services 和 MCP 不依赖它。
- src/PdfViewer.Tests：纯逻辑 xUnit。
- libs：8 个配套原生 DLL；native：commit、构建参数、补丁、新增源码与 hash。
- src/PdfViewer.WinUI/Diagnostics：批注和 flatten 的真实窗口探针，保留 partial class 以避免重复实现产品逻辑。
- tools：显式验收、独立进程 native 探针、符号化与历史工具。工具注册见 handoff/测试入口与功能矩阵.md。

依赖方向：WinUI → Services/Core → PDFium。窗口状态依旧由 partial MainWindow 管理，本轮没有宣称完成 MVVM 或 RenderOrchestrator 独立服务化。

## 必须保持的契约

1. PDFium 加载、编辑、渲染、保存和释放使用同一个 PdfiumGate.Instance；等待后检查生命周期与捕获的文档/会话身份。底层不嵌套获取不可重入门。
2. 后台只输出托管像素；UI Dispatcher 创建/更新 XAML 位图。派生缓存不持有跨文档有效的 native 句柄。
3. 页点使用未旋转 MediaBox；视图矩阵处理 DIP、缩放和旋转。PDF 数字输出为 invariant culture。
4. flatten、页增删、页标签、书签在文档副本执行，生成并验证新文档，写入同目录临时文件并原子替换，最后交换同一会话。失败丢弃副本。
5. 常规另存批注也写副本，成功才标记保存点；保留批注继续编辑。PV_Spec 可恢复中性模型，NM 定义 Id upsert，未知外部批注不由读入器接管。
6. 每会话独立撤销历史；dirty 使用修订身份及非空页批注指纹。颜色处理的撤销只恢复内存，不能隐式写盘。
7. 关闭窗口先停调度、使代际过期、异步等待 native 门并释放，再关闭 Dispatcher。

## 构建与交付

`dotnet build src/PdfViewer.WinUI/PdfViewer.WinUI.csproj -c Debug`

`dotnet test src/PdfViewer.Tests/PdfViewer.Tests.csproj -c Release`

内部样机：Git Bash 运行 `bash publish_poc.sh winui`。正式包：publish_release.sh。样机发布与测试是两个独立动作；日常迭代按本批改动定点验证。2026-10-13 授权的全功能验收使用 acceptance_matrix.py，不把它当作每次迭代门禁。

后续维护边界：按文档事务和渲染协作对象小步提取；Diagnostics 已物理分离但仍编入宿主，不代表生产/测试程序集完全隔离。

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

alpha.3 提供 16 项读取、定位、导出和单模板图纸整编工具。实时批注编辑、远程服务、开发探针 MCP 化及跨进程任务恢复仍为后续范围。完整参数与升级规则见 [使用说明](mcp/使用说明.md)，实施范围和验证见 [验收报告](handoff/MCP首批实施与验收报告.md)。
