# 图纸工具栏 SVG 来源与维护

2026-10-22，按用户确认稿接入生产工具栏。菜单为纯文字，SVG 只用于工具栏按钮；鼠标指针不变。

- `original/user-files.svg`、`original/user-file.svg`：用户提供的 Lucide 原始几何，逐字保留。
- `approved/drawing-directory-ex.svg`：files 双文件加右下角小写路径字母 ex。
- `approved/drawing-rename-rm.svg`：file 单文件加右下角大写路径字母 RM。
- 上述 approved SVG 与 `docs/design/drawing-workspace-2026-10-22/icons` 确认稿字节一致。文件主图形视觉线宽 1.5，字母 1.25；24 DIP 展示，不依赖系统字体。
- 图框样板定义沿用主图标库已有 `DrawingTemplate.svg`（PanelRight），本批不重写该资源。

Lucide 采用 ISC，保留所列 Feather 衍生图标的 Cole Bemis MIT 许可；完整原文见 `licenses/Lucide-LICENSE.txt`。组合、缩放与路径字母为 LYPDF 按用户要求制作的衍生设计，不改变上游许可，不声称上游图形为原创。

修改时保留 original，编辑 approved，然后运行 `python tools/icon_system/install_drawing_icons.py` 更新运行时副本和哈希清单。构建及复核无需联网或依赖设计预览目录。
