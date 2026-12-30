# 平台、隐私与发行验收细则

离线回归、实机操作、外部系统联合验证和发行分别登记。原始证据留在隔离目录，仓库只记录可复核的脱敏结论。

[策划主稿](../MASTER.md) · [需求状态](../STATUS.md) · [工作标准](../standards/README.md)

| 编号 | 实现入口 | 验证入口 | 决策 | 复现与判定 |
| --- | --- | --- | --- | --- |
| AUTO-01 | [ToolCatalog](../../src/PdfViewer.Mcp/PdfViewer/Mcp/ToolCatalog.cs) | [test-mcp-stdio.py](../../scripts/test-mcp-stdio.py) | [ADR-0005](../adr/0005-mcp-service-boundary.md) | 对照本机工具清单，用边界长度的汉字和补充平面字符测试搜索，再核对未授权目录拒绝行为。 |
| DIAG-01 | [OnlineDiagnosticReports](../../src/PdfViewer.Services/PdfViewer/Services/Diagnostics/OnlineDiagnosticReports.cs) | [test-diagnostic-routes](../../scripts/test-diagnostic-routes.ps1) | [ADR-0009](../adr/0009-consent-based-diagnostics.md) | 用合成异常检查预览、确认、回执、归组和撤回。分别记录隔离路由、真实网络和平台端范围。 |
| UPD-01 | [UpdateBuild](../../src/PdfViewer.Services/PdfViewer/Services/Updates/GitHubReleaseUpdates.cs) | [ReleaseUpdateTests](../../src/PdfViewer.Tests/ReleaseUpdateTests.cs) | [ADR-0035](../adr/0035-single-release.md) | 回放 beta.13 双条目、beta.14 单条目和更高核心版本。用正式版与测试版混合清单回放旧、新、重发、跨页、标志不一致及缺失安装包。验证启动和手动检查、旧偏好、快速切换、跨窗口改动、无正式版和不降级。离线模拟与真实服务分别核对。 |
| WIN-01 | [ThumbnailRendering](../../src/PdfViewer.WinUI/PdfViewer/WinUI/ThumbnailRendering.cs) | [ThumbnailRenderingTests](../../src/PdfViewer.Tests/ThumbnailRenderingTests.cs) | [ADR-0008](../adr/0008-source-build-and-offline-installer.md) | 在 Windows 11 和 Windows 10 22H2 x64 上分别验收。安装后的首次打开、快速滚动及切回标签时检查缩略图与页码一一对应，修改副本后保存重开。 |
| SHIP-01 | [StageOnly](../../scripts/publish.ps1) | [test-runtime-baseline](../../scripts/test-runtime-baseline.ps1) | [ADR-0008](../adr/0008-source-build-and-offline-installer.md) | 用合成收据验证发布计划的条数、标签和标志。核对八项原生摘要、四个宿主和锁。单独升级 .NET 时检查前后依赖及实际文件，保持 Windows App SDK 引导和目标系统不变。审查许可、个人资料及源码可复建性，分开记录暂存和实际安装。 |
| DOC-01 | [validate](../../scripts/handbook.py) | [test_handbook.py](../../scripts/test_handbook.py) | [ADR-0028](../adr/0028-engineering-handbook.md) | 在独立副本修改一个编号、证据状态、源码符号或 HTML，检查返回失败并定位原因。对无 Git 源码重复正向检查。 |

## 结果记录

记录构建号与系统、输入特征、执行步骤、目标变化、未选范围和仍待核对的例外。失败保留原始输出和复现步骤，复测使用新的证据目录。按 [证据索引](../evidence/README.md) 登记脱敏结论。
