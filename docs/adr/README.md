# LYPDF 架构决策记录

ADR 记录项目为什么采用某个方案、比较过什么，以及什么情况下需要重新评估。现有 [架构概览](../architecture.md) 描述系统结构，[发布说明](../development/publishing.md) 记录构建步骤。实际运行状态以目标分支和构建证据为准。

## 索引

| 编号 | 决策 | 当前适用范围 |
| --- | --- | --- |
| [0001](0001-winui-host-and-layering.md) | WinUI 3、模块职责、独立窗口与输入法兼容 | 主线与内测，内测覆盖批注原位编辑和资源管理器用标签页打开 PDF |
| [0002](0002-lypdfium-native-engine.md) | LYpdfium 原生引擎维护与加载 | 主线与内测，含冷页路径解析、批注及填充互通、矢量对比导出和未签名副本原生接口 |
| [0003](0003-serial-rendering-and-tiles.md) | 原生串行、瓦片缓存、渲染取消与连续阅读 | 主线与内测，覆盖混合图幅定位、相邻页预览、缩略图调度和按页读取矢量 DPI |
| [0004](0004-document-transactions-and-recovery.md) | 文档事务、批注几何持久化、原子保存与崩溃恢复 | 主线与内测，含页面标签事务及另存未签名副本 |
| [0005](0005-mcp-service-boundary.md) | MCP 协议、授权和业务边界 | 主线与内测，内测覆盖单张图纸复制重命名 |
| [0006](0006-cad-export-worker.md) | CAD 中立场景、ACadSharp 与独立进程 | 主线与内测，纸面边框、排版及可编辑粗体文字在内测 |
| [0007](0007-offline-ocr-and-model-packs.md) | 原生文本优先、离线 OCR、共享模型资产与图框批量推理 | 主线与内测，共享 SHX 资产与可选 1／2／4／8 工作器的图框批读在内测 |
| [0008](0008-source-build-and-offline-installer.md) | 源码构建、固定载荷、离线安装与 Windows 图标 | 1.0 测试发布与历史内测构建链路 |
| [0009](0009-consent-based-diagnostics.md) | 本地诊断与用户确认上报 | 内测验收 |
| [0010](0010-shared-drawing-frame-contract.md) | 阅读器与草签工具共享图框契约 | 图框字段支持跨图幅复制读取区域，书签与目录共用图框读取 |
| [0011](0011-apache-desktop-release.md) | Apache 桌面版和可核对的本地发行 | 历史候选，已由 ADR-0013 替代 |
| [0012](0012-annotation-preview-and-assets.md) | 批注预览、差量保存、资源复用与互通 | 测试发布分支，含套索、引注和三种形状的标准及自定义填充互通 |
| [0013](0013-gpl-desktop-release.md) | GPLv3 桌面候选与对应源码交付 | gpl-desktop 本地首发候选 |
| [0014](0014-framework-dependent-setup.md) | Windows 共享运行库与联网安装引导 | GPLv3 桌面内测候选 |
| [0015](0015-github-private-update-check.md) | 私有 GitHub 更新检查与同版本构建号 | Windows 内测版 |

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
