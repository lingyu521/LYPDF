# LYPDF

<img align="right" src="Resources/IconLibrary/schemes/violet/app-preview.png" width="88" alt="LYPDF 图标">

**面向建筑、工程与施工（AEC）的 Windows PDF 审图工作台。** LYPDF 的目标是提供媲美 Bluebeam Revu 的专业审图体验，重点覆盖图纸审阅、校准测量和批注协作。可处理 CAD、BIM 导出的 PDF 和扫描图纸，协助整理送审包、复核修订和准备正式交付。

阅读、批注、测量和离线 OCR 在本机运行，无需登录或付费激活。

[English](README.en.md) · [内测下载](https://github.com/lingyu521/LYPDF/releases) · [问题反馈](https://github.com/lingyu521/LYPDF/issues)

[OCR 特训版](#paddleocr-ly-特训版) · [图框识别与页面导航](#图框识别与页面导航) · [批注管理](#批注管理) · [PDF 对比](#单张-pdf-对比) · [染色与扁平化](#染色与扁平化)

## PaddleOCR LY 特训版

LYPDF 随包提供 **PaddleOCR LY 特训版**（`ppocrv6-shx-small`，模型包 0.4.0）。模型针对 CAD 图纸常见的 SHX 字形训练，使用 ONNX Runtime 在本机离线推理。

可识别扫描 PDF 的整页或框选区域。读取图框时，LYPDF 优先提取 PDF 中可用的原生文字，必要时对字段区域运行 OCR。桌面应用和本地 MCP 共用这一模型。[模型与部署说明](docs/adr/0007-offline-ocr-and-model-packs.md)

## AEC 图纸交付流程

![CAD/BIM 出图后整理送审包并进行专业校审。校审通过后审定签发、分发与归档。有修改意见时修改源图、重出 PDF、比对修订，再返回校审。](docs/assets/lypdf-aec-workflow.zh.svg)

### 图框识别与页面导航

- **读取图框信息。** 在「图框样板定义」为各图幅设置图号、图名、版本和专业的读取区域。在「图纸 → 导出图纸集目录」选定自己的图框方案，再批量读取。支持多线程、图纸预览、旋转和逐行校对，核对后的目录可导出 CSV。
- **快速创建书签和页面标签。** 在目录中勾选要处理的页面，点击「生成书签」或「生成页面标签」，选择字段、排列顺序和分隔符，预览名称后确认。例如，书签可用「图号 · 图名」，点击即可跳到对应图纸。页面标签可用图号标识缩略图，也可用于拆分时命名单页 PDF。
- **批量命名单张图纸。** 在「单张图纸重命名」中按所选图框方案读取同一批字段，校对后可按默认的 `专业_图号_版本_图名` 组合命名。

### 专业校审

- **读大幅面、多专业图纸。** 用标签页在建筑、结构和机电图之间切换，结合连续阅读、缩略图和书签定位，再用图层显隐和线宽显示查看所需信息。LYpdfium 基于 Google PDFium 维护，缩放时分块绘制可见区域，缓存已绘制区域以减少重复绘制。
- **在图上留审查意见。** 用修订云线圈出范围，用引线文本说明问题，用填充区分专业或修改范围。
- **按图纸比例复核尺寸与工程量。** 用已知尺寸校准，按文档统一设置比例或逐页设置。可吸附图面几何和批注控制点，测量斜向长度、水平与垂直投影、折线长度、周长、面积和角度。长度与面积分别设置公制或英制单位和显示精度。

#### 批注管理

底部「批注清单」支持搜索、筛选和按列排序。选中记录可定位图面上的批注。表格显示类型、作者、创建时间和页码，测量批注的分类与单位可在表内修改。

可添加或删除批注回复，对支持的批注执行分组、锁定和调整叠放顺序。新建批注和回复默认使用 Windows 用户名，可在设置中修改作者名称。

### 修订比对与复审

退修后，从 CAD/BIM 重新出图，将本轮修订版与上轮送审版叠加，逐项核对审查意见，再提交复审。

#### 单张 PDF 对比

打开「文档 → 单张 PDF 对比」，将旧版设为 **A · 基准文档**，新版设为 **B · 对比文档**。两侧可分别选择已打开的文档（含当前编辑内容）或外部 PDF，并按图号找到各自的页码。选好对齐方式和配色后，点击「开始对比」。对比中可从右上角切换显示模式或重新打开设置。

| 页面对齐 | 适用情况 |
| --- | --- |
| **居中 · 物理 1:1** | 两页按实际纸张尺寸居中叠加。适合比例相同、以页面中心对齐的图纸。 |
| **等比适配 · B 适合 A** | 将 B 等比缩放至 A 的幅面内。适合同一图面输出成不同大小纸张的情况。 |
| **左上 · 物理 1:1** | 保持两页的物理尺寸，将页面左上角对齐。适合以相同左上角为出图基准的图纸。 |

先检查图框或轴线等固定参照是否重合，再看线条颜色。**A 色表示仅旧版有，B 色表示仅新版有，混合色表示两版重合。** 可选预设，也可分别自定义 A、B 的颜色。

| 显示模式 | 重合处 | 配色预设（A / B） |
| --- | --- | --- |
| **正片叠底** | 叠加后变深 | 浅蓝 / 浅橙、浅红 / 浅绿、浅紫 / 黄绿 |
| **滤色** | 叠加后变亮 | 深蓝 / 棕黄、酒红 / 深绿、深紫 / 橄榄绿 |

![自制建筑平面局部。左栏 A 为原门洞，中栏 B 为门洞移位后的版本，右栏叠加图以浅紫显示原门扇和开启线、黄绿显示移位后的门扇和开启线，重合墙线显示为灰色。](docs/assets/lypdf-pdf-comparison.png)

*同一段建筑隔墙的门洞向右移位，门宽和开启方向保持一致。右栏为 LYPDF 用「浅紫 / 黄绿」预设实际导出的正片叠底结果，差异阈值为 0 mm。*

**差异阈值。** `0 mm` 保留全部差异。遇到重合边缘因出图精度产生轻微双影，可适当调高阈值，使邻近边缘在显示中更容易重合。复核细小改动时，可以切回 `0 mm` 查看。

**导出对比成果。** 在「文档」菜单可将当前对比页另存为 PDF，供复审或归档。

- **位图 PDF**按所选 DPI 生成，保留当前配色和差异阈值的显示效果，适合分发查看。
- **矢量 PDF**尽量保留矢量图元，适合放大检查细线。矢量成果沿用所选页面对齐设置，像素级差异阈值只用于预览和位图。高密度图纸的矢量成果可能较大，收件人以查看为主时可选位图。

### 签发准备与归档

校审通过后，先复核待签发图纸的版次、页序和目录，再由项目授权人员签发。分发时登记发图日期、版次和接收方，分别留存签发件和校审记录。

#### 染色与扁平化

- **按页或图层染色。** 在「高级编辑 → 染色」选择要处理的页面，预览统一颜色或替换指定源色的效果。在「图层」面板选择未锁定的图层，也可只对所选图层染色。
- **区域染色。** 「框内对象染色」处理完整落在框内的对象。「触及对象染色」处理与框相交的整个对象，跨出框外的部分也随之改色。
- **扁平化批注。** 可在「批注」菜单扁平化当前文档，或右键扁平化选中的批注。支持的批注外观写入 `LY-Marks` 图层并保存到当前 PDF。发图时可在交付副本中扁平化，校审文件保留可编辑批注。整份扁平化也可清理符合条件的 AutoCAD SHX 辅助批注，保留页面上的字形。

#### 组织交付文件

- **组织成套 PDF。** 插入、替换、旋转、合并和拆分页。需要在说明页引用局部详图时，可将矢量快照作为批注粘贴到 PDF。
- **在不同阅读器之间审阅。** 已与 Bluebeam Revu 20 双向复测的工况包括 11 种标准填充、圆弧和部分曲线控制点。新版还验证了 GAS、HW 和「给水」文字线型在 Revu 中拖端点、保存和重开。实际可编辑性及重绘效果取决于批注类型、接收方版本和字体环境。[文字线型测试记录](docs/development/sarasa-text-line-compatibility.md) · [版本记录](docs/releases/1.0.0-beta.2.md)
- **把适用的 PDF 内容带回 CAD。** DWG／DXF 导出尽可能保留矢量图元、图层及可提取文字，并以页面边框组织多页排版。已转曲的字形按可提取路径导出为矢量图形。图像仍按图像处理，复杂对象的转换结果以实际导出为准。[CAD 导出说明](docs/adr/0006-cad-export-worker.md)

## 本地批量处理与 MCP

可让智能体通过本地 MCP 调用授权的 PDF 工具。例如，指定图纸目录和自己的图框方案，先生成拟用文件名，人工核对图号和版本后，将重命名副本写入授权输出目录。外部智能体如何处理工具返回的数据，取决于该智能体和其服务的设置。[MCP 使用说明](docs/mcp/LYPDF-MCP使用说明书.md) · [隐私说明](licenses/PRIVACY-NOTICE.md)

## 界面主题与图标

在「文件 → 设置 → 外观与字体」选择主题。标题栏的「主题」也可直接切换。「跟随系统」随 Windows 的明暗模式切换。

| 界面主题 | 配色 |
| --- | --- |
| **浅色** | 浅色背景配深色文字，适合明亮的使用环境。 |
| **深色** | 深色背景配浅色文字，适合在较暗的环境中看图。 |
| **冷灰色** | 窗口与面板使用蓝灰色（`#323B41`、`#3F4951`），选中与焦点用浅蓝色（`#8AB4F8`）。窗口采用纯色背景。 |

### 界面实机截图

下方为 LYPDF 1.0.0-beta.2 在 Windows 11 的启动页实机截图。三个主题使用相同的窗口尺寸。点击图片查看原尺寸。

| 浅色 | 深色 | 冷灰色 |
| :---: | :---: | :---: |
| [<img src="docs/assets/screenshots/lypdf-theme-light.jpg" width="240" alt="LYPDF 浅色主题启动页">](docs/assets/screenshots/lypdf-theme-light.jpg) | [<img src="docs/assets/screenshots/lypdf-theme-dark.jpg" width="240" alt="LYPDF 深色主题启动页">](docs/assets/screenshots/lypdf-theme-dark.jpg) | [<img src="docs/assets/screenshots/lypdf-theme-cool-gray.jpg" width="240" alt="LYPDF 冷灰色主题启动页">](docs/assets/screenshots/lypdf-theme-cool-gray.jpg) |

### 图标方案

「图标方案」中可分别预览程序图标与 PDF 文件图标。**紫蓝为默认方案，另外三套为珊瑚红、冰蓝和青绿。** 保存后应用到 LYPDF 窗口及由 LYPDF 关联的 PDF 文件图标。

|  | 紫蓝（默认） | 珊瑚红 | 冰蓝 | 青绿 |
| --- | :---: | :---: | :---: | :---: |
| 程序图标 | <img src="Resources/IconLibrary/schemes/violet/app-preview.png" width="54" height="54" alt="紫蓝 程序图标"> | <img src="Resources/IconLibrary/schemes/coral/app-preview.png" width="54" height="54" alt="珊瑚红 程序图标"> | <img src="Resources/IconLibrary/schemes/ice-blue/app-preview.png" width="54" height="54" alt="冰蓝 程序图标"> | <img src="Resources/IconLibrary/schemes/green/app-preview.png" width="54" height="54" alt="青绿 程序图标"> |
| PDF 文件图标 | <img src="Resources/IconLibrary/schemes/violet/pdf-preview.png" width="54" height="54" alt="紫蓝 PDF 文件图标"> | <img src="Resources/IconLibrary/schemes/coral/pdf-preview.png" width="54" height="54" alt="珊瑚红 PDF 文件图标"> | <img src="Resources/IconLibrary/schemes/ice-blue/pdf-preview.png" width="54" height="54" alt="冰蓝 PDF 文件图标"> | <img src="Resources/IconLibrary/schemes/green/pdf-preview.png" width="54" height="54" alt="青绿 PDF 文件图标"> |

## 安装与更新

| 平台 | 当前内测范围 |
| --- | --- |
| **Windows 11 x64** | 已验收安装、升级、启动、打开 PDF 和卸载。 |
| **Windows 10 22H2 x64** | 用户兼容性测试平台，以当前安装包在实际电脑上的结果为准。 |

1. 登录有仓库访问权限的 GitHub 账号，在 [内测发布页](https://github.com/lingyu521/LYPDF/releases) 下载 Windows x64 安装包。同页提供对应的源码 ZIP 和 `SHA256SUMS.txt`。
2. 保存文档并关闭 LYPDF 后运行安装器，可选择安装目录。安装器检查 Microsoft Visual C++ x64 运行库与 Windows App Runtime 1.8。缺失时联网从微软下载，两项已安装时可离线安装。
3. 在「帮助 → 检查更新」手动检查，或启用启动提醒。私有仓库需要具有读取权限的 GitHub 令牌。下载按钮打开发布页，下载安装包后运行即可升级。

## 使用与交付注意事项

- 用图上已知尺寸校准后再复核读数。打印缩放、PDF 矢量精度和实际吸附位置都会影响测量。
- 图框读取结果请核对专业、图号、版本、图名及页序。对合并、重命名和扁平化等批量处理，先用副本确认产物。
- 带证书签名的原件应留存验签。签名限制编辑时，可另存未签名副本继续处理。
- 向外提交前，用接收方的软件打开成果，检查页数、图层、字体、比例和需要继续编辑的批注。

## 反馈与许可

在「帮助 → 关于 → 问题反馈」可打开反馈页。请附 LYPDF 版本与构建号、Windows 版本、复现步骤，以及可以分享的脱敏样例。[GitHub Issues](https://github.com/lingyu521/LYPDF/issues)

官方桌面版对个人、单位和组织免费，允许商用。LYPDF 有权授权的原创桌面代码采用 GPL-3.0-only。分发受 GPL 覆盖的二进制时，应按 GPLv3 提供对应源码或符合条款的获取方式。第三方材料及历史副本适用各自的许可。

[GPLv3 原文](LICENSE) · [对应源码与校验](docs/legal/SOURCE-AVAILABILITY.md) · [项目许可](docs/legal/PROJECT-LICENSING.md) · [第三方许可](docs/legal/THIRD-PARTY-NOTICES.md) · [源码构建](docs/development/publishing.md) · [架构决策](docs/adr/README.md)

作者　王凌宇Lucian · 270350257@qq.com
