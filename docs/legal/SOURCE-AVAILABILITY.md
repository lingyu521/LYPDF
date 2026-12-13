# 对应源码 / Corresponding source

## 中文

请在取得本安装包的发行位置同时取得与之配对的源码 ZIP 和校验清单。本地候选将这些材料放在同一交付目录。安装后的 licenses/SOURCE-BUILD.json 记录对应源码包的文件名、SHA-256 和 LYPDF 源码修订。先比对该记录再解压源码。

源码 ZIP 包含本批桌面应用与随版宿主的可编辑源码、锁文件、构建及安装脚本、LYpdfium 基线与补丁、第三方来源清单。解压后阅读 LYPDF/docs/development/publishing.md 与随附的 SOURCE-REVISION.json。独立组件的适用许可证见 licenses/THIRD-PARTY-NOTICES.md。

本版的 `third-party/OcrPacks/` 含与安装包一致的脱敏推理模型、许可原文和微调说明，`LYPDF/Resources/Fonts/` 含打包字体。原生引擎采用 `native/` 的基线源码和 GN 参数、`LYPDF/native/` 的补丁与构建脚本。原生依赖和编译工具需另按基线 DEPS 准备。已持有旧版原生模块时，可按 `LYPDF/docs/development/source-companion.md` 中的命令核验并复用与本次锁定值完全一致的文件。

NuGet 归档来源见 `third-party/nuget-source-origins.json`。该文件记录包与可查的仓库信息，未包含所有依赖源码。Windows 平台组件、需另取的上游源码及模型授权边界见同一核查说明。

使用下载方式对外提供本版目标代码时，在同一发行位置提供等效的对应源码下载，无需另行付费。正式发布清单应列出实际存在且已核验的全部获取路径。发现交付位置缺少对应件时，请联系维护者 270350257@qq.com 核对构建号。

## English

Obtain the matching source ZIP and checksums from the same release location as the installer. The local candidate places these artifacts in the same delivery directory. The installed licenses/SOURCE-BUILD.json records the source archive filename, SHA-256 and LYPDF revision. Compare these before extracting the source.

The archive contains editable sources for the desktop app and shipped hosts, lock files, build and installer scripts, the LYpdfium baseline and patches, and third-party source references. After extraction, see LYPDF/docs/development/publishing.md and SOURCE-REVISION.json. See licenses/THIRD-PARTY-NOTICES.md for independent component terms.

The release model with its notices and change history is under `third-party/OcrPacks/`. The font is under `LYPDF/Resources/Fonts/`. Obtain native dependencies and tools according to the engine's DEPS. The NuGet origin list is metadata and does not include all dependency sources. See `LYPDF/docs/development/source-companion.md` for verification, reuse of matching native modules and outstanding source and rights checks.

When conveying this edition by download, provide equivalent access to the Corresponding Source from the same release location at no further charge. The public release manifest should list the actual verified locations. If the matching artifact is missing, contact the maintainer at 270350257@qq.com with the build ID.

[GNU GPLv3](https://www.gnu.org/licenses/gpl-3.0.en.html)
