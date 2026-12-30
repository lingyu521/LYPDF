# LYPDF 第三方软件与开源许可声明

适用：.NET 10 / WinUI 3 主宿主及随包组件。已收集的许可及声明文本保存在 licenses/texts/，与本声明一起复制到构建、试用样机和正式载荷；“关于”中支持离线阅读、选择和复制。1.0.0-beta.5 GPLv3 桌面内测候选的有权授权原创部分采用 GPL-3.0-only。各组件适用其原有许可，项目许可及历史版本边界见 PROJECT-LICENSING.md。

本机 PDF 搜索的拼音首字母数据来自 Unicode 17.0.0 Unihan kMandarin，适用 Unicode License v3，随附许可见 licenses/Unicode-LICENSE.txt。

第三方版权、许可及其已授予的权利独立于项目自身许可。对外发布前仍需结合实际二进制、图标和字体核对来源及再分发权。

## 随包原生组件

| DLL / 组件 | 许可及原文 |
| --- | --- |
| LYpdfium.dll / LYPDF 维护的 PDFium 修改版 | 保留 The PDFium Authors 的版权、BSD-3-Clause 及聚合原文中的附加条款。完整原文见 PDFium.txt。 |
| skia.dll / Skia | BSD-3-Clause 及聚合原文的附加条款；Skia.txt |
| third_party_harfbuzz.dll / HarfBuzz | MIT Modern Variant，原有多作者版权；HarfBuzz.txt |
| third_party_libpng.dll / libpng | PNG Reference Library License；libpng.txt |
| third_party_zlib.dll / zlib | zlib License；zlib.txt |
| third_party_abseil-cpp_absl.dll / Abseil | Apache-2.0；Abseil.txt |
| libc++.dll / LLVM | Apache-2.0 WITH LLVM-exception；libcxx.txt / libcxxabi.txt |
| icuuc.dll / ICU | Unicode License V3 及附加说明；ICU.txt |

嵌入依赖还包括 FreeType、Brotli、libjpeg-turbo、OpenJPEG、libtiff、LCMS、simdutf、fast_float，原文以同名 txt 保存。所有文本保留上游版权、许可和免责，不用拼接版权人的简化许可证替代。不能仅按 DLL 名推断全部静态组件；公开版本须结合实际 GN 链接配置核对完整静态依赖和字体。

PDFium 构建基线：1348385bb7c8dbc0d667d4b00f038a1d4684a196。原文来源与 SHA256 见 license-manifest.json。维护分支的基线、上游移植记录见对应源码中 native/LYpdfium-b2eb88f162ce.zip 内的 LYpdfium/lypdfium-manifest.json、LYpdfium/LYPDFIUM.md 与项目 LYPDF/native/patches/；覆盖擦除、矢量快照、图案外观、透明 Form、内容流生成及生命周期守护、页面元数据读取、标准 OCG 图层编辑、按图层筛选改色与共享资源隔离。修改属于 LYPDF，不代表上游官方功能保证。不得以 PDFium、Google、Microsoft 或其他作者的名称为项目背书。

## 托管、平台与资源

| 组件 | 许可及部署说明 |
| --- | --- |
| ACadSharp 3.8.0 | MIT；用于离线 DWG/DXF 写入。保留 ACadSharp.txt。实际 NuGet 包指向修订 3a1c66b9932f9e2dbfbbf3f03660c97d52e49b02，包含 CSMath/CSUtilities 来源代码，其原许可另行保留；不自动打包或再分发用户系统字体。 |
| .NET 10.0.16 / System.Drawing.Common 9.0.0 | 开源源码采用 MIT；桌面应用、MCP 与子进程随包提供自包含 .NET 运行时；dotnet.txt、dotnet-10.0.16-NOTICES.txt、System.Drawing.Common.txt 和 System.Drawing.Common-NOTICES.txt |
| Microsoft.Win32.SystemEvents / System.Numerics.Tensors 9.0.0 | MIT。两包内的 LICENSE.TXT 与 dotnet.txt 文本一致，THIRD-PARTY-NOTICES.TXT 按原字节保留于 dotnet-9-NOTICES.txt。 |
| Microsoft.Windows.SDK.NET.Ref 10.0.26100.57 | 桌面应用使用 Windows SDK 的 .NET 投影组件。包元数据列出 [Windows SDK 条款](https://aka.ms/WinSDKLicenseURL)。请结合具体平台版本和分发方式核实。 |
| System.Security.Cryptography.Pkcs 10.0.13 | © Microsoft Corporation；MIT。用于 CMS 和 RFC 3161 验证，随包保留 System.Security.Cryptography.Pkcs.txt 及 System.Security.Cryptography.Pkcs-NOTICES.txt。许可取自 NuGet 指向的 dotnet/dotnet 修订 4099f83977f4d29604a9aeb971fb0a7bc1d5f699；第三方声明取自该实际 NuGet 包。没有新增私钥、签署服务或信任根。 |
| Microsoft.WindowsAppSDK 1.8.250907003 / Windows App Runtime 1.8 | NuGet 二进制及签名运行库组件使用微软条款；原文与声明见 WindowsAppSDK.txt / WindowsAppSDK-NOTICE.txt。桌面程序使用共享的 Windows App Runtime 1.8 x64。缺失时安装引导程序按固定清单从微软获取运行库。应用目录只含 SDK 引导和投影等随程序组件。 |
| Microsoft.Web.WebView2 SDK 1.0.3179.45 | BSD-3-Clause；完整许可及第三方声明见 WebView2-SDK-LICENSE.txt / WebView2-SDK-NOTICE.txt。载荷包括 Microsoft.Web.WebView2.Core.dll、Microsoft.Web.WebView2.Core.Projection.dll 和 WebView2Loader.dll。安装器未附带或安装 Edge WebView2 Runtime。 |
| WinUI 依赖包 1.8.250906003 | 按包的原始分发条款，不以源码仓库许可替代二进制许可；WinUI.txt |
| Lucide SVG 图标 | ISC，涉及 Feather 派生的部分同时保留其 MIT 条款。运行所需的图标随应用分发，原文见 Lucide.txt。 |
| Sarasa Fixed SC 更纱等宽简体中文字体 | 1.0.42，SIL OFL 1.1；Sarasa-Gothic.txt。常规、粗体合并为 TTC，字形和名称未改动，未删减字库；用于软件界面和新建文字线型的矢量字形。PDF 按标签保存绘制轮廓。字体按 SIL OFL 1.1 分发，随包保留版权声明及许可全文。来源、原始及打包哈希见随包 font-package.json |

本项目许可证不对 Windows、Microsoft 平台运行时或系统字体作重新授权。第三方软件按其原文免责条款提供；保留要求的版权、许可、免责及 NOTICE。

历史 legacy/wpf 使用 SharpVectors.Reloaded 1.8.5（BSD-3-Clause），不在当前 WinUI 载荷中分发；公开历史代码或恢复 WPF 发行时须保留对应原文。xUnit、Microsoft.NET.Test.Sdk 和测试 runner 属开发依赖，应按实际锁定包核对许可证，不能混列为阅读器运行依赖。

用户导入 PDF、图片、字体、图章和样本保留原有权利，不会因应用自身的授权方式自动改变授权。不得将测试样本或机器私有文件随产品分发。

权利人为王凌宇。当前发行许可和历史版本边界见 PROJECT-LICENSING.md。正式分发仍须核对完整静态依赖、字体、原生补丁和实际二进制。

The reader, MCP server and two workers carry the .NET 10.0.16 runtime. The matching notices are in `licenses/texts/dotnet-10.0.16-NOTICES.txt`. Windows App Runtime 1.8 x64 and the Visual C++ x64 runtime are shared prerequisites. Setup checks for them and downloads the pinned Microsoft installers when needed. The Windows App SDK bootstrap and projection files remain in the application directory. The .NET SDK and test runners are build tools.

## 本地 OCR 组件与模型

| 组件 | 锁定版本与原文 |
|---|---|
| RapidOcrNet | 4.2.0，Apache-2.0；ocr/RapidOcrNet-LICENSE.txt、NOTICE.txt |
| PaddleOCR 上游 ONNX 模型与匹配字典 | [PP-OCRv6 Small 检测模型](https://huggingface.co/PaddlePaddle/PP-OCRv6_small_det_onnx/tree/28fe5895c24fd108c19eb3e8479f4ab385fbfc62) 与 [识别模型](https://huggingface.co/PaddlePaddle/PP-OCRv6_small_rec_onnx/tree/b8f84f0b80c529de40b4fbb3544b84fa7233a513) 的对应版本标注 Apache-2.0，原文见 ocr/PaddleOCR-LICENSE.txt。训练版来源、修改记录、哈希及参数见随包模型清单和 ocr-model-lock.json。 |
| PP-LCNet_x0_25 方向分类模型 | 由 RapidOcrNet 4.2.0 随包提供；Apache-2.0；与检测/识别模型整体校验 |
| Microsoft.ML.OnnxRuntime / Managed | 1.29.0，MIT；ocr/ONNX-Runtime-LICENSE.txt、ONNX-Runtime-NOTICE.txt |
| SkiaSharp / NativeAssets.Win32 | 3.119.1，MIT 与附带组件许可；ocr/SkiaSharp-LICENSE.txt、SkiaSharp-Native-NOTICE.txt |
| Clipper2 | 2.0.0，BSL-1.0；ocr/Clipper2-LICENSE.txt |

LYPDF 自编 OCR 适配层指定匹配字典和归一化参数。当前候选只随包提供 PaddleOCR LY 特训版（PaddleOCR LY Fine-Tuned Edition，v0.4.0）。LYPDF 在 PP-OCRv6 Small 基础上微调了工程图 SHX 文字识别，替换 rec.onnx 和 dict.txt，保留上游检测及方向分类权重。详见 .lyocr 内的 training-provenance.json。本版项目方可授权的识别权重和推理字典修改沿用 Apache-2.0。见随附 licenses/OCR-MODEL-NOTICE.md。训练图纸、切片、标签和中间检查点不随软件分发。历史标准 Small／Tiny 独立模型包用于旧发行和来源追溯。模型包保留上游 Apache-2.0 许可、NOTICE 和训练修改记录；包和清单的哈希见 ocr-model-lock.json 与 trusted-models.json。模型仅本地离线推理，无 Python 运行依赖。引擎、运行库与默认模型随 LYPDF 整体升级，无自动联网更新或定期检查。开发用 Python/PaddleOCR 参考环境不随软件分发。

## 本批版权与依赖核对（2026-10-18）

应用原创部分 Copyright © 2026 王凌宇，邮箱 270350257@qq.com。保留第三方版权；本次项目授权状态以 PROJECT-LICENSING.md 为准。图层、区域书签、页面编辑、查找等自编适配层不替代 PDFium 及其他组件的原许可证。

本次依照实际 NuGet 解析结果整理 package-inventory.json，并核对随包许可原文哈希；该清单同时包含构建工具包，不将所有 NuGet 包都宣称为实际运行载荷。当前原生 DLL 与项目补丁的身份以 build-inputs.lock.json 为准。未因本轮界面和编辑功能新增第三方运行库，未更改内置字体字形或重新授权用户 PDF。

## 安装程序

Inno Setup 7：安装器采用 Inno Setup License，原文见 Inno-Setup.txt；编译后的安装引擎保留其版权与网址。产品作者不声称编写了 Inno Setup，继续随安装器采用 Inno Setup 原许可。

2026-10-19 曾新增重合灰显的 PDFium 软蒙版合成扩展及 1200 DPI 分块导出。当前版本已停用重合灰显，保留历史修改记录。


## 图标与 AGG 补充声明

beta.10 的 109 份运行时 SVG 中，47 份为项目图形，54 份基于 Lucide 或 Feather，4 份基于 Ionicons，1 份基于 Ant Design Icons（Search），另有 Iconoir、Google Material Symbols、Microsoft Fluent UI System Icons 各 1 份。运行时图标位于 `Resources/Icons/`。对应源码内的 `docs/development/icon-evidence.json` 和 `docs/development/icon-provenance.md` 按文件记录来源、变动和摘要。图形处理包含线宽调整、镜像、缩放、局部组合与重绘。第三方图形各自保留上游许可，LYPDF 自行绘制的图标随本版原创代码采用 GPL-3.0-only。

| 上游图源 | 随附文件，均位于 licenses/texts/ |
| --- | --- |
| Lucide 和源自 Feather 的部分 | Lucide.txt，包含 ISC 和 Feather MIT 文本 |
| Microsoft Fluent UI System Icons | FluentUI-System-Icons.txt，MIT |
| Google Material Symbols | Material-Design-Icons.txt，Apache-2.0 |
| Ionicons、Iconoir 与 Ant Design Icons | Ionicons-LICENSE.txt、Iconoir-LICENSE.txt、Ant-Design-Icons-LICENSE.txt，MIT |

历史稿、未选方案和旧版命令图案在完整开发仓库中留档。历史许可文本随包保留，其存在并不表示相关素材仍在使用。

### 产品及 PDF 文件关联图标

2026-12-12，项目权利人就紫色、珊瑚色、冰蓝色和绿色四套应用及 PDF 文件关联图标（含 ICO 与 PNG）确认「是，均由我制作或我有分发权」。这批素材允许随本版由项目方分发。对应源码内的 `Resources/IconLibrary/schemes/assets.json` 记录 8 份预览图和 6 份备选 ICO 的摘要。默认应用与 PDF 图标分别来自 `src/PdfViewer.WinUI/app.ico` 和 `Resources/IconLibrary/pdf-document/LYPDF-PDF.ico`。产品图标不计入上表 SVG 数量。

上述确认记录项目方的分发依据。它没有逐件说明作品归属，也没有另行授予下游对图标进行独立再许可或使用商标的权利。下游使用应依据各文件实际适用的授权，已经取得的许可权利继续有效。

PDFium 实际链接的 AGG 2.3（third_party/agg23）保留其宽松许可，原文见 AGG-2.3.txt；不得与后续不同许可证版本混淆。


原生依赖图复核：根据实际 GN target 的传递依赖补充 skcms（其源码 Copyright 2023 Google Inc.，BSD 许可沿用 Skia 根 LICENSE，见 skcms.txt）与 LLVM libc（许可及各部分归属见 LLVM-libc.txt，不以项目名称推断许可证）。部分链接依赖为编译工具，并不作为独立运行库分发；依赖图证据与内部验收一起保存。

历史 Fluent UI / MDL2 相关条款另见 FluentUI.txt。

## 本地 MCP 智能体接入组件（2026-10-19）

本批增加可选的 `LYPDF.Mcp` 标准输入输出桥接程序及 `LYPDF.Automation.Worker` 后台文件处理程序。接入默认关闭，由用户在本机明确授权目录；不代表安装或授权任何模型服务。桥接程序不加载 PDFium，Worker 复用前述 PDFium、OCR、图像编码依赖与相应许可。组件随 LYPDF 整体升级，没有自行下载或更新 SDK 的流程。

以下版本按 `src/PdfViewer.Mcp/packages.lock.json` 与实际还原包的 `.nuspec` 核对，不把开发工具或其他目标框架的全部依赖声明为当前运行载荷。下列原文在源码与发行根目录的 `licenses/texts/mcp/` 保留。

| 组件及版本 | 上游版权、许可与原文 |
|---|---|
| ModelContextProtocol / ModelContextProtocol.Core 2.2.0 | © Model Context Protocol a Series of LF Projects, LLC；Apache-2.0。`ModelContextProtocol-LICENSE.txt`、`ModelContextProtocol-THIRD-PARTY-NOTICES.txt`。上游 NOTICE 另保留 mcpdotnet、Polyfills、dotnet/runtime 等派生内容的 MIT 版权与许可，不将 SDK 简称为 MIT。 |
| Microsoft.Extensions.AI.Abstractions 10.8.3 | © Microsoft Corporation；MIT。`Microsoft-Extensions-AI-LICENSE.txt`、`Microsoft-Extensions-AI-THIRD-PARTY-NOTICES.txt`。 |
| Microsoft.Extensions.Hosting、配置、依赖注入、诊断、文件提供器、日志、选项等 10.0.10；System.Diagnostics.EventLog 10.0.10 | © Microsoft Corporation 及原文所列贡献者；MIT 及随包第三方条款。`Microsoft-dotnet-LICENSE.txt`、`Microsoft-dotnet-THIRD-PARTY-NOTICES.txt`。MCP 宿主使用随包自包含的 .NET 10 x64 运行时。 |

上表 10.0.10 分组的实际 NuGet 包清单如下，避免只列 Hosting 而遗漏传递依赖：

```text
Microsoft.Extensions.Caching.Abstractions
Microsoft.Extensions.Configuration
Microsoft.Extensions.Configuration.Abstractions
Microsoft.Extensions.Configuration.Binder
Microsoft.Extensions.Configuration.CommandLine
Microsoft.Extensions.Configuration.EnvironmentVariables
Microsoft.Extensions.Configuration.FileExtensions
Microsoft.Extensions.Configuration.Json
Microsoft.Extensions.Configuration.UserSecrets
Microsoft.Extensions.DependencyInjection
Microsoft.Extensions.DependencyInjection.Abstractions
Microsoft.Extensions.Diagnostics
Microsoft.Extensions.Diagnostics.Abstractions
Microsoft.Extensions.FileProviders.Abstractions
Microsoft.Extensions.FileProviders.Physical
Microsoft.Extensions.FileSystemGlobbing
Microsoft.Extensions.Hosting
Microsoft.Extensions.Hosting.Abstractions
Microsoft.Extensions.Logging
Microsoft.Extensions.Logging.Abstractions
Microsoft.Extensions.Logging.Configuration
Microsoft.Extensions.Logging.Console
Microsoft.Extensions.Logging.Debug
Microsoft.Extensions.Logging.EventLog
Microsoft.Extensions.Logging.EventSource
Microsoft.Extensions.Options
Microsoft.Extensions.Options.ConfigurationExtensions
Microsoft.Extensions.Primitives
System.Diagnostics.EventLog
```

来源与原文完整性：MCP 两包的 NuGet 元数据指向 [csharp-sdk 修订 6fa3825](https://github.com/modelcontextprotocol/csharp-sdk/tree/6fa3825973949a9c4f0cd8af344e15a8db09dc35)，本批保留该修订的 LICENSE 及 THIRD-PARTY-NOTICES 原文件；10.0.10 Microsoft 包元数据指向 [dotnet 修订 f7d9079](https://github.com/dotnet/dotnet/tree/f7d90799ce4ef09a0bb257852a57248d2a8fb8dd)，保留其根 LICENSE.TXT，并从实际 Hosting NuGet 包提取 THIRD-PARTY-NOTICES.TXT（上述 29 个包的该文件 SHA256 一致）；AI.Abstractions 元数据指向 [extensions 修订 ccb356f](https://github.com/dotnet/extensions/tree/ccb356f31db9d894807c4fd0c97c2f41553d1524)，保留其 LICENSE 与 THIRD-PARTY-NOTICES.TXT。原文未改写或拼接。

| 保留文件 | SHA256 |
|---|---|
| ModelContextProtocol-LICENSE.txt | `7C6A686D2B34B86AD8C726E0AC4D76903B525F251D73E617F8DB3879FA8F11FC` |
| ModelContextProtocol-THIRD-PARTY-NOTICES.txt | `B9C35F6AB075077D5C2B644FDC58EB5696B8B70F539947F9E1E57331599FC5CE` |
| Microsoft-dotnet-LICENSE.txt | `AE48DF11A335DC1A615F4F938B69CBA73BCF4485C4F97AF49B38EFB0F216353B` |
| Microsoft-dotnet-THIRD-PARTY-NOTICES.txt | `6D15E10A101C6BFFF2AB4429ED061BF76C456FC4B23AD6B03E0D0F8377148A21` |
| Microsoft-Extensions-AI-LICENSE.txt | `47F0AD8BA753EAE5DE6178291CD8F38BBB42D2368B177F8E11714AD17C701275` |
| Microsoft-Extensions-AI-THIRD-PARTY-NOTICES.txt | `07F3E74329ED32AC9229A75AE994B98B30AADB1D9947EEE926EED3D3FC4CF0C6` |

本节记录本批依赖身份和已保留文本；不代替后续对实际发布载荷、依赖升级及分发条件的持续核对，不构成法律保证。安装程序在用户确认前展示所需 Microsoft 组件的安装条件和完整原文。


## Microsoft Visual C++ v14 x64离线运行库（2026-10-22）

历史安装包曾携带 Microsoft Visual C++ v14 Redistributable x64。当前框架依赖内测安装程序在需要时从微软官方取得原始签名安装件，用于 PDFium、OCR、CAD 原生组件和阅读器启动器。固定来源、版本和文件身份见 `redist/vcredist-manifest.json`。

Windows App Runtime 1.8 x64 同样由微软官方安装件提供。LYPDF 载荷仍包含构建输出中的 Windows App SDK 引导和投影文件，其适用条款见 `licenses/texts/WindowsAppSDK.txt` 和 `licenses/texts/WinUI.txt`。Windows App Runtime 的固定下载身份见 `redist/windows-app-runtime-manifest.json`。Microsoft Visual C++ 运行库的独立条款见 `licenses/texts/Microsoft-Visual-Cpp-V14-2026-REDIST-LICENSE.txt`。

开发者再分发权与终端使用条款分别核对：本批开发环境为Visual Studio 2026 Community，原始Community条款的DISTRIBUTABLE CODE部分及官方2026 REDIST清单，允许有效许可用户按条件随自己的应用分发列明的未修改对象代码，包括官方渠道的Visual C++ Runtime Redistributable。完整Community条款与REDIST清单在 `Microsoft-Visual-Studio-Community-2026-LICENSE.txt`、`Microsoft-Visual-Studio-2026-REDIST-LIST.txt` 离线保留，作为再分发依据；IDE本身不随LYPDF分发。后续维护者须按其自身实际Visual Studio许可核对资格与分发要求，不能仅因下载页公开就推定有再分发权，也不能把终端运行库条款当成开发者分发授权。

本次源码 ZIP 不含微软 DOCX 及网页快照。分发件附带可读文本，来源、原文哈希、提取文本哈希和包SHA256见 `license-manifest.json`。官方来源：[运行库条款](https://visualstudio.microsoft.com/license-terms/vs2026-ga-visualcpp-v14-redist-runtime/)、[Community条款](https://visualstudio.microsoft.com/license-terms/vs2026-ga-community/)、[2026再分发清单](https://learn.microsoft.com/en-us/visualstudio/releases/2026/redistribution)。微软组件原版权、使用限制、保证及责任条款独立于LYPDF自身许可；本声明不扩大微软授予的权利。

## WinUI.TableView 1.4.1

- Source: https://github.com/w-ahmad/WinUI.TableView/tree/v1.4.1
- Copyright (c) [2024] [w-ahmad https://github.com/w-ahmad].
- License: MIT; unmodified license text: `licenses/texts/WinUI.TableView-MIT.txt`.
- Used by the drawing rename, template-to-bookmark, and drawing-set directory tables. The control binary is unmodified; LYPDF supplies its own theme, columns, and draft-edit adapter through public APIs.
- Pinned NuGet package SHA-256: `6061eba3539bed9daf8728e13a8a625af1e26b3114dcb619cef384fa4c63c39f`.
