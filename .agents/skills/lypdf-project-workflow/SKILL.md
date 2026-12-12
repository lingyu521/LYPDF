---
name: lypdf-project-workflow
description: Maintain the recovered LYPDF Windows development workspace and publish local Debug samples or Release payloads. Use for repository layout, cleanup, build output locations, sample delivery, and installer handoff.
---

# LYPDF 开发与发布

1. 从项目根目录读取 `docs/development/publishing.md`。核对 `LYPDF.slnx` 和 `Directory.Build.props`，确认当前工程和构建目录。
2. 将功能修改放入现有职责层。SVG 在 `Resources/` 维护。WinUI 采用源码 XAML 和锁定的 NuGet 版本，发布另外需要经校验的字体、OCR 模型包和微软运行库。恢复现场和历史证据位于 `archive/recovery/`。LYpdfium 的维护源码和运行包位于 `native/`，当前版本由 `native/active-runtime.json` 指定。相邻 `../PDFium/pdfium/` 为保留的 PDFium 基线。
3. 用 PowerShell 7 运行 `.\scripts\publish.ps1 -Configuration Debug` 或 `.\scripts\publish.ps1 -Configuration Release`。常规发布由 `native/active-runtime.json` 选择完整 LYpdfium 运行包。显式验证其他内核构建时使用 `-PdfiumBuildDirectory`。交付时核对产物清单中的内核版本与 DLL 名称。构建基线和复现步骤见发布说明。渲染生命周期修复使用 Release 的 -VerifyRenderLifecycle 开关，验证通过后更新最新发布。
4. 核对 `PUBLISH_DIR` 和该渠道的 `latest.json`，使用具体构建目录的 `LYPDF.WinUI.exe`，并从发布说明的「本机测试图纸」选取与本次改动相关的样图。涉及写入的验证使用副本。交付时给出该构建的路径、配置和实际测试范围。需要安装包时从经验证的 Release 载荷打包并验收。
5. 清理前根据文档判断目录是否可以从源码与已锁定依赖重建，检查活跃进程、各渠道最新记录和回退需求。保留源文件、独立运行依赖、恢复证据、样图及仍有效的构建。
