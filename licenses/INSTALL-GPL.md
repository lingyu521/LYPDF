# LYPDF GPLv3 桌面内测版安装说明

许可标识　LYPDF-GPL-3.0-only-2026-12-06

## 安装前请阅读

LYPDF 原创桌面代码采用 GNU 通用公共许可证第 3 版（GPL-3.0-only）。个人、单位及组织均可免费使用，包括商业用途。桌面核心功能无需账号或激活。修改与再分发依适用的 GPLv3 条款。向他人分发受 GPL 覆盖的目标代码时，应按该许可提供对应源码。

可选择「保存许可证副本」导出未修改的 GPLv3 原文。与安装包配对的源码 ZIP 和校验清单在同一交付位置。安装后的 licenses/SOURCE-BUILD.json 可核对源码修订、文件名和 SHA-256。

## Microsoft 运行库安装告知

双击安装包后，安装程序会检查 Microsoft Visual C++ v14 Redistributable (x64) 和 Windows App Runtime 1.8 (x64)。需要补齐时，安装程序从微软下载并校验相应的官方安装件，安装完成后继续安装 LYPDF。已有适用版本时可直接继续，无需联网。安装共享运行库可能需要管理员权限或重新启动。卸载 LYPDF 会保留已经安装的共享运行库。

各 Microsoft 组件适用独立条款，原文安装在 licenses/texts/。本包附所用 WebView2 SDK 组件及其声明。Microsoft Edge WebView2 Runtime 按 Windows 或微软的独立安装方式提供。

本版为内测软件。请使用 PDF 副本并复核输出。GPLv3 第 15 至 17 节及依法适用的强制性规定处理保证和责任。
