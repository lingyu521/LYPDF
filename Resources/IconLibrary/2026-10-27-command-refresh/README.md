# 2026-10-27 命令图标更新 / Command icon refresh

本目录完整保留用户提供的 14 份原始 SVG、应用实际采用的 18 份 SVG、被替换的历史版本、逐文件 SHA256，以及从 7 个官方上游仓库取得并固定修订的素材和完整许可。`manifest.json` 记录运行时键及原稿对应关系；`upstream-sources.json` 记录已经核实的官方来源、修订、下载地址和哈希。SVG 保留可编辑矢量路径，没有替换成位图。图标的第三方许可独立于 LYPDF 自有代码的专有许可。

## 运行时映射

| 功能 | Resources/Icons 键 | 用户原稿 / 上游身份 | 许可 |
| --- | --- | --- | --- |
| 自由笔 | Pen | 2026-10-28 用户提供的自由绘制 SVG，具体上游未核实 | 用户此前声明提供的图标素材为 MIT；未推定为 Google、Apache 或其他特定来源 |
| 图框样板定义 | DrawingTemplate | 2026-10-28 用户提供的图框 SVG，具体上游未核实 | 同上；保留用户原稿和声明，不改写既有第三方声明 |
| 清除当前页全部标注 | Clear | Lucide trash | ISC；保留 Feather MIT |
| 格式刷：获取格式光标素材 | Pipette | Lucide pipette | ISC；保留 Feather MIT |
| 两点校准 | MeasureCalibrate | Lucide drafting-compass | ISC；保留 Feather MIT |
| 设置页面比例 | MeasureScale | Lucide image-upscale | ISC；保留 Feather MIT |
| 颜色处理 | ColorProcess | Ionicons color-filter | MIT，Ionic |
| 框内对象改色 | RegionColorWithin | color-filter + 虚线外框 | 原图 MIT；外框为 LYPDF 组合 |
| 触及对象改色 | RegionColorTouching | color-filter + 实线外框 | 原图 MIT；外框为 LYPDF 组合 |
| 旧区域改色键 | RegionColor | RegionColorTouching 的逐字相同兼容副本 | 同上 |
| 矩形内容擦除 | EraseContent | Fluent UI MDL2 EraseTool + 虚线矩形 | MIT，Microsoft |
| 多边形内容擦除 | ErasePolygon | EraseTool + 虚线多边形 | MIT，Microsoft |
| 快照 | Snapshot | Iconoir screenshot | MIT，Luca Burgio |
| 单页显示 | ViewSinglePage | Fluent UI System Icons document-one-page-20-regular | MIT，Microsoft |
| 双页显示 | ViewFacingPages | Google Material Symbols two_pager，weight 200、FILL 0 | Apache-2.0，Google |
| 逆时针旋转 PDF 页面 | DocRotateCcw | Ant Design Icons rotate-left | MIT，Ant UED |
| 顺时针旋转 PDF 页面 | DocRotateCw | Ant Design Icons rotate-right | MIT，Ant UED |
| 查找 | Search | Ant Design Icons search | MIT，Ant UED |

用户给出的旋转 SVG 第一张为上方箭头向左的 `rotate-left`，第二张为箭头向右的 `rotate-right`，按实际旋转方向绑定。它们用于修改 PDF 页面旋转的命令；既有“旋转视图”命令及其 SVG 保留独立身份。

## 修改范围

- 原稿放在 `original/user-*.svg`，保留用户给定的路径、填充及线宽。运行时仅把 `1em` 宽高改为明确的 24px，并移除网站 CSS class。单页原稿的 20×20 viewBox 保留，用等比显示。
- 2026-10-28 追加自由笔 `Pen` 和图框样板定义 `DrawingTemplate`，原始 SVG 分别为 `original/user-freehand-draw.svg`、`original/user-drawing-template.svg`；运行稿仅将宽高从 `1em` 明确为 24，不重绘路径。原有历史图标和第三方许可保留。
- 颜色处理原图的路径保持完整；两种区域改色只增加等比缩放、居中变换及虚线/实线框。框内模式为虚线框，触及模式为实线框。
- 擦除原图的路径保持完整；2026-10-28 调整为橡皮居中、完整虚线矩形/多边形围绕，去除旧版右上叠放与局部裁剪。橡皮和外围轮廓之间保留透明间距，没有添加不透明背景，三种主题均使用 `currentColor`。
- `geometryModified: false` 指用户原始路径数值未重画；组合、变换和裁剪会在 `compositionAdded: true` 明示。
- 本批不修改既有 brush-cleaning 的 `FormatPainter.svg`、普通鼠标指针或其他未指定图标。吸管仅供格式刷取样阶段的专用光标构建使用。
- 菜单仍为纯文字；此处完整 SVG 的保留与按钮显示分离。

## 许可与重建

`licenses/` 保存 Lucide ISC/Feather MIT、Ionicons MIT、Iconoir MIT、Fluent System Icons MIT、Fluent MDL2 MIT、Google Apache-2.0 和 Ant Design Icons MIT 原文。每份官方资产及许可证的实际修订与哈希见 `upstream-sources.json`。新增的 Ionicons、Iconoir、Ant Design 许可另保存在应用离线声明入口 `licenses/texts/` 对应文本中；Microsoft、Google、Lucide 的既有原文继续保留。本批不得整体标为 Lucide 或宣称全部原创。

维护者可离线运行 `python tools/icon_system/install_command_refresh.py`，从本次保留的用户原稿数据重建 runtime 与 approved SVG。显式的维护工具 `fetch_command_refresh_sources.py` 只在维护者运行时访问官方源，并复用锁定修订；软件启动、发布脚本和用户使用过程中均不自动下载图标或许可。渲染检查工具为 `tools/icon_system/verify_command_refresh.mjs`，预览与报告放入任务临时目录，不替代 WinUI 实际主题与命令检查。
