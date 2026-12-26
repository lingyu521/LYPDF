# 运行时 SVG 来源与复验

2026-12-26，适用于 Windows 测试版 1.0.0-beta.10 本地样机。运行时目录为 `Resources/Icons`。WinUI 用键名读取 SVG，并将 `currentColor` 替换为主题前景色。

[逐项清单](icon-evidence.json)记录运行文件及其 SHA-256、采用或修改方式、来源键、文字许可位置及原件 SHA-256。上游 URL 固定到提交。现用 52 份上游原件均按固定提交向对应 GitHub 仓库核对 Git blob 身份并记录。核查范围限于运行时 SVG，不覆盖应用、文件关联和预览用的 ICO、PNG、字体或其他 UI 资源。清单不能替代权利人授权或整体许可评估。四套应用和 PDF 文件关联 ICO 及 PNG 的项目方分发权已由权利人于 2026-12-12 确认，详见[产品图标声明](../legal/THIRD-PARTY-NOTICES.md)。

## beta.10 旋转及 SHX 图标

109 份运行时 SVG 中，47 份为项目图形。本次六枚均为项目原绘，按 GPL-3.0-only 分发。24 × 24 画布沿用主题前景色。ViewRotateLeft、ViewRotateRight 用屏幕表示视图旋转，DocRotateCcw、DocRotateCw 用折角纸张表示当前页旋转，缩略图菜单复用后两枚。ShxToText 使用转换箭头和文字，ShxClean 使用橡皮擦。

Search 继续使用 Ant Design Icons（MIT）。两枚旧旋转原件保留在版本库中，退出当前源码归档清单。

- DocRotateCcw 旧稿的[上游原件](https://raw.githubusercontent.com/ant-design/ant-design-icons/7f2516ac91226d2b41f93b35cb5197c8d94f7189/packages/icons-svg/svg/outlined/rotate-left.svg)，SHA-256 为 `CFC00441751E1CBBB1F60D0100A283363407846ED2F49F4D00565A2E0A69456D`。
- DocRotateCw 旧稿的[上游原件](https://raw.githubusercontent.com/ant-design/ant-design-icons/7f2516ac91226d2b41f93b35cb5197c8d94f7189/packages/icons-svg/svg/outlined/rotate-right.svg)，SHA-256 为 `F9365BE0395958FF7DEE5D7816495CC0DE4CFFD25367FEABBCFD194F5EE35F3D`。

## beta.9 本地样机的批注显示开关

运行时共 109 份 SVG。新增项目原件 `AnnotationsShown.svg`、`AnnotationsHidden.svg` 在 24 单位画布上以气泡和开合的眼睛表示批注显示状态，两者均采用 GPL-3.0-only。

自由云线引注和矩形云线引注使用相同画布、折线和文字框，只改变上方云弧。两份 SVG 为项目原件。

## beta.7 拍图、矩形云线与矩形云线引注

本版共 107 份运行时 SVG，其中 43 份为项目图形。DrawingCrosshair 使用中心方框和四段细线表示十字线，由项目在 24 单位画布上绘制，采用 GPL-3.0-only。图层工具的 LayerOn、LayerOff、LayerHide、LayerIsolate、LayerTint 为项目自行绘制的矢量原件，采用 GPL-3.0-only。拍图工具的 ReviewSplit、ReviewLens、ReviewOverlay 独立绘制于 24 单位画布，分别以双窗、圆形透镜及三层图纸标识，均采用 GPL-3.0-only。

新绘制的 `RectCloud.svg` 以云弧围合矩形，内侧的两个角标指示对角点。`RectCloudCallout.svg` 用折线连接云弧和文字框。两份 SVG 均为项目原件，采用 GPL-3.0-only。

## beta.6 新增的 SHX 图标

本版共 96 份运行时 SVG。新增的三份均由项目自行绘制，SVG 是可编辑原件，随项目采用 GPL-3.0-only。初版清理图形 `CleanShx.svg` 使用封闭路径。后续的 `ShxClean.svg` 和 `ShxToText.svg` 共用线描的 SHX 字样，分别以橡皮擦和指向 T 的箭头区分清理与转换。三份文件均随程序分发，逐项摘要见清单。下文的 93 项渲染记录对应 beta.3。

## beta.3 变更

与 `5bb0bb2c9747` 的 95 份文件比较，63 份保留原字节，28 份重新绘制，2 份改用可追溯的同用途上游文件，2 份未被引用的旧草稿移出。原先 74 个待补证条目中，49 份保留并补证，23 份替换，2 份移出。原先有记录的条目也复核了证据是否充分。

| 运行键或组 | 本轮处理 |
| --- | --- |
| AnnotationLasso、Arc、EllipticalArc、Sector、CloudCallout、TextCallout | 六个未收入旧来源表的工具重新作图。圆弧及椭圆弧使用端点与中间控制点，引注显示文字框或云线与引线。 |
| DrawingGrid、DrawingGridSettings、DrawingGridSnap、DrawingTemplate | 以相同的网格间距绘制，设置用滑块，捕捉用红色节点，样板绘出定位角及图签。 |
| EraseContent、ErasePolygon、Flatten、AnnotationFlattenSelection | 重绘橡皮及矩形、多边形虚线围栏。压平以箭头、承压线和选区角标区分，不再采用历史 MDL2 图形。 |
| MeasureAngle、MeasureArea、MeasurePerimeter、MeasurePolylength | 统一底部标尺。角度用弧，面积用剖面线，周长闭合，折线保持开口。 |
| Pen、RevisionCloud、RegionOutlineArrow、RegionSolidArrow | 重绘自由笔、云线和成对区域指针。删除两份无运行时引用的 `*.original.svg`，路径和旧哈希见清单 `removed`。 |
| ViewContinuous、ViewFitPage、ViewFitWidth、ViewLineWeights、ViewRotateLeft、ViewRotateRight | 重绘连续页、适配边界、线宽与镜像旋转箭头。 |
| Reuse、Zoom | 分别使用固定提交中的 Lucide repeat 和 zoom-in。 |
| DrawingOrtho | 沿用 2026-10-28 项目绘图和对应原件。 |

本轮新绘制的 28 份 SVG 直接以 24 单位画布、路径、圆弧、矩形和变换定义。使用项目的 GPL-3.0-only 分发口径，SVG 本身为可编辑源文件。其余上游原图及改编图形保留各自的许可和归属。现有素材的原许可未作变更。

## beta.3 历史统计与现行许可

| 类别 | 运行 SVG | 上游原件 | 原文 |
| --- | ---: | ---: | --- |
| 项目图形 | 29 | — | [GPL-3.0-only](../../LICENSE) |
| Lucide，含历史 Feather 派生项 | 54 | 47 | [ISC 与 MIT](../../licenses/texts/Lucide.txt) |
| Ionicons | 4 | 1 | [MIT](../../licenses/texts/Ionicons-LICENSE.txt) |
| Ant Design Icons | 3 | 3 | [MIT](../../licenses/texts/Ant-Design-Icons-LICENSE.txt) |
| Iconoir | 1 | 1 | [MIT](../../licenses/texts/Iconoir-LICENSE.txt) |
| Google Material Symbols | 1 | 1 | [Apache-2.0](../../licenses/texts/Material-Design-Icons.txt) |
| Microsoft Fluent UI System Icons | 1 | 1 | [MIT](../../licenses/texts/FluentUI-System-Icons.txt) |

Lucide 原件来自提交 `20aef31db93fe4d9f398dbb15b120d99c48eef95` 和 `53fab88ff9d1b48f4704b5b5b560d6b4d560bf4c`。核对路径、控制点和基本图元后，分别记录镜像、旋转、调整线宽、改变颜色与图形组合。八个对齐键可通过将其原件的线宽从 2 改为 1.5 精确复现。命令图标另据 2026-10-27 原件及映射记录核对。颜色处理组保留分色与边框，单页、双页及搜索等保留等比适配及路径简化。上游文件与运行时改编稿分别计算哈希。

开发仓库保留旧设计记录和候选稿。旧清单和 README 描述各自当时的候选，不代表当前分发清单。[导出规则](../../Resources/IconLibrary/.gitattributes)仅允许已列出的上游 SVG 和 DrawingOrtho 原件进入对应源码 ZIP。历史 SVG、TSX 设计稿不随之导出。安装载荷排除整个设计图库。勿将开发目录直接压缩作分发包。

## 复验

在仓库或对应源码目录内执行。第二行中的两个路径按本次实际构建替换。

```powershell
python scripts/check_icon_sources.py
python scripts/check_icon_sources.py --candidate <冻结目录> --archive <对应源码.zip>
```

脚本校验键名唯一、原件锁定、运行时文件集合、来源关联、归属文本与 SHA-256。指定源码 ZIP 时同时核对实际导出的图形文件集合，指定冻结目录时核对运行时 SVG 及许可原文。发行核验 `scripts/check-release-inventory.py` 亦调用运行时检查。

beta.3 用离线 Chromium 在浅色、深色与冷灰底下替换主题色，按 48 像素栅格渲染 93 个键，合计 279 次。检查可见像素、边缘裁切及预览图。此项覆盖 SVG 呈现，不能代替 WinUI 的真实命令交互与系统高对比度验收。
