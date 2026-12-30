# beta.4 对应源码复核与备料

适用于附带 OCR 发行模型的 beta.3 与 beta.4 修订。旧候选缺少该项时，核验会停止。先从已确认的发行位置取得配对的安装包、源码 ZIP 和校验值。清单与文件一同被替换时，单靠文件摘要无法确认发布者。

## 核对发行件

在解压后的 `LYPDF/` 目录使用 Python 3.11 或更高版本执行。示例中的变量分别指向同批源码 ZIP、冻结版本目录、已完成锁定还原的 NuGet 全局缓存及一个新报告文件。文件路径由调用方指定。

~~~powershell
python .\scripts\verify-source-companion.py --source-archive $sourceZip --candidate $releaseDirectory --packages-directory $cache --output $newReport
if ($LASTEXITCODE -ne 0) { throw "Source verification failed" }
~~~

- 对照源码归档中的文件表、额外输入摘要和软件中的 `licenses/SOURCE-BUILD.json`，再核对 GPLv3 原文、适用版本及源码与安装许可副本。按路径和摘要比对每一份许可文本。只有内容相同但文件名不同也不能通过。
- 在原生 ZIP 内读取工程基线、上游版本、许可、DEPS 及 Skia 补丁。项目补丁逐一对照 `build-inputs.lock.json`。核对阅读器、PDF Worker、CAD Worker 三处的配套 DLL。
- 核对特训模型包、非兼容模式的可信清单、全部内部文件、上游来源和修改记录。核对 Sarasa 常规和粗体合并的 TTC 文件摘要和字体数量。
- 逐一核对四个宿主的包引用、项目锁和 NuGet 来源清单。指定缓存后，比较 nupkg 的 SHA-256、包文件的 SHA-512 及其缓存边车文件、nuspec 内的包和许可信息。项目锁的 contentHash 与还原元数据单独比对。再把冻结目录中的第三方 DLL 按文件名、大小和 SHA-256 映射到实际引用的 NuGet 包。报告中的 `dllOrigins` 保留每个副本的相对路径。
- 省略 `--packages-directory` 只检查来源记录和锁的覆盖情况，无法证明 NuGet 归档和 DLL 的对应关系。报告中 `cacheChecked` 与 `verifiedDllCopies` 将为零。

## 从旧版提取完全一致的原生模块

若已持有同一套原生模块，用下列方法将已核验的八个 DLL、归档里的字体和发行模型放入新目录。旧版其他文件不会复制。输入目录保持原状。输出目录和报告文件都须事先不存在，且父目录已存在。

~~~powershell
python .\scripts\verify-source-companion.py --source-archive $sourceZip --native-from $oldReaderDirectory --prepare-directory $inputs --output $newReport
if ($LASTEXITCODE -ne 0) { throw "Source input preparation failed" }
.\scripts\verify-source-assets.ps1 -DependencyDirectory $inputs
.\scripts\verify-build-inputs.ps1 -SkipActiveNative
.\scripts\publish.ps1 -Configuration Release -SourceArchive $sourceZip -DependencyDirectory $inputs -PdfiumBuildDirectory (Join-Path $inputs 'native') -NuGetSource $feed -PackagesDirectory $cache
~~~

此模式的 `checkedAgainstRelease` 为 false。它只核对可复用的原生模块，无需旧版程序的收据。没有相同 DLL 时，请按[构建说明](publishing.md)准备独立原生工作区与锁定依赖。在工作区中解包基线，准备 DEPS 指向的源码、GN、Ninja 和匹配的工具链。将所附 `native/args.gn` 放入原生工作区的 `out/Release/`，再运行本项目 `native/build.ps1`。归档不含完整外部 DEPS 检出目录，也没有打包 Visual Studio、Windows SDK 或全套 NuGet 归档。独立重编的原生输出须另行核对，不能沿用旧二进制的验收数据。

## 原生补丁的精确应用

请在独立的原生构建副本中运行 [native/build.ps1](../../native/build.ps1)。beta.8 原生基线 df80e0ff77a6 及后续注释修订 b2eb88f162ce 中，fpdfsdk/lypdf_overlay.inc 使用 CRLF，重合灰显补丁使用 LF。[补丁助手](../../native/apply-render-patches.ps1)先核对项目补丁摘要，仅对匹配已知 SHA-256 的这份原始文件转换换行，再验证转换后的 SHA-256。随后执行 Git 正向预检、应用和反向验证。已完整应用的补丁可再次验证。未改写原始 ZIP 和补丁，未放宽其他空白匹配。若解包位置嵌套在另一 Git 工作树，脚本显式指定引擎工作目录，避免 Git 跳过补丁。

## 2026-12-backports.1 回归

`maintenancePatchSha256` 与原来的批注、渲染补丁一起进入源码清单。旧版文字线型主库只供对照。使用相同依赖的前后两版分别启动新进程，`$source` 指向已补丁的引擎目录，`$old` 和 `$new` 指向八个原生 DLL 所在的目录，`$proof` 为本次输出目录。两次使用相同的工程图副本。

~~~powershell
$common = @('--source-directory', $source, '--baseline', (Join-Path $old 'LYpdfium.dll'), '--expect-upgrade')
foreach ($pdf in Get-ChildItem -LiteralPath $drawings -File -Filter '*.pdf') {
    $common += @('--sample', $pdf.FullName)
}
python -B native/tests/validate_runtime.py @common --runtime $old --output "$proof/before"
if ($LASTEXITCODE -ne 0) { throw 'Baseline failed' }
python -B native/tests/validate_runtime.py @common --runtime $new --output "$proof/after" --baseline-report "$proof/before/report.json" --expect-maintenance 2026-12-backports.1
if ($LASTEXITCODE -ne 0) { throw 'Runtime regression' }
~~~

`native/build.ps1 -RunTests` 增加流和图像相关测试，继续执行原有集成测试。当前仍会因已有集成测试失败返回非零，失败范围及未测项见 [ADR-0002](../adr/0002-lypdfium-native-engine.md)。

## 核查范围和仍需的材料

| 对象 | 现有证据 | 仍需核实 |
| --- | --- | --- |
| 桌面代码与原生扩展 | GPLv3 原文、可编辑源码、LYpdfium 基线、补丁与编译参数 | 在独立环境取得外部依赖并完成原生复建。按实际链接关系核对静态组件和对应源码范围。 |
| NuGet 与 Windows 平台 | 版本、包摘要、可用的仓库修订和官方许可链接。报告列出未声明源码提交的包 | 区分运行时依赖与开发工具。核对 Windows App SDK 第 3 条、Windows SDK 许可和实际投影文件的分发条件，明确相应源码及平台组件的边界。 |
| OCR | 模型中的 `training-provenance.json` 列明更换的权重与字典，保留原文和上游模型修订 | 2026-12-12 项目方明确训练材料不上传，特训模型遵循上游 Apache-2.0。按[模型声明](../../licenses/OCR-MODEL-NOTICE.md)随附修改说明，仅交付推理资产。项目方提供训练样本，相关合同及保密范围需单独保管和核实。 |
| 字体与图标 | Sarasa 的 OFL、TTC 及输入摘要，SVG 的[逐项证据](icon-evidence.json) | 四套产品及 PDF 图标的项目方分发权已由权利人确认，独立再许可与商标使用另按实际授权核对。 |

2026-12-12，权利人就四套应用与 PDF 文件关联 ICO 和 PNG 确认「是，均由我制作或我有分发权」。对应 [14 份备选图标及预览文件摘要](../../Resources/IconLibrary/schemes/assets.json)、[默认应用图标](../../src/PdfViewer.WinUI/app.ico) 和 [默认 PDF 图标](../../Resources/IconLibrary/pdf-document/LYPDF-PDF.ico)。确认的范围为项目方分发本版，不能从中推定全部素材均为独创或授予下游额外的独立再许可、商标使用权。参见[第三方声明](../legal/THIRD-PARTY-NOTICES.md)。

核查仅验证本批文件及记录之间的一致性。外部依赖的取得、授权主体、许可组合、签名、安装及完整复建仍需分别记录。用下载方式分发时，需按选择的许可交付方式持续提供适用的对应源码，并验证接收者能从发行位置实际取得各项材料。

### beta.4 原生复建与回归

在独立的 LYpdfium 源码树中备齐依赖和 args.gn 后，从阅读器根目录运行以下命令。使用 Windows 11、PowerShell 7.4 或更新版、含 x64 mt.exe 的 Windows SDK 和可用的 Python 路径。

```powershell
./native/build.ps1 -SourceDirectory 'D:\build\LYpdfium' -Python 'D:\tools\python.exe' -RunTests
```

[归档输入准备](../../native/prepare-fixed-inputs.ps1)校验 Skia 细线补丁和三个测试用 PDF 的原始及 LF 摘要。未识别的变更会终止构建。测试用 PDF 仅在指定 -RunTests 时处理。原始归档保持不变。

[参考环境测试](../../native/run-reference-tests.ps1)仅对临时测试程序副本合并 en-US 活动代码页，测试结束清理副本。在引擎 validation 目录查看 all-unit-tests.json、embedder-tests.json 和两个专项报告。直接运行原始测试程序可对照本机默认代码页。字体测试临时使用约 512 MiB 内存。对外分发时须核对实际载荷与构建锁及配对源码。

### 原始资料

- [GPLv3 第 1、6、7、10 条](https://spdx.org/licenses/GPL-3.0-only.html)和项目附带的 [LICENSE](../../LICENSE)
- [Windows App SDK 随包条款](../../licenses/texts/WindowsAppSDK.txt)和 [Windows SDK for .NET 目标包](https://www.nuget.org/packages/Microsoft.Windows.SDK.NET.Ref/10.0.26100.57)
- [Apache 2.0 第 4 条](https://www.apache.org/licenses/LICENSE-2.0)、[PaddleOCR 检测基线](https://huggingface.co/PaddlePaddle/PP-OCRv6_small_det_onnx/tree/28fe5895c24fd108c19eb3e8479f4ab385fbfc62)和[识别基线](https://huggingface.co/PaddlePaddle/PP-OCRv6_small_rec_onnx/tree/b8f84f0b80c529de40b4fbb3544b84fa7233a513)
- [SIL Open Font License 1.1](https://openfontlicense.org/open-font-license-official-text/)和[更纱字体随附声明](../../licenses/texts/Sarasa-Gothic.txt)

beta.11 的页面补丁依赖固定细线实现。运行补丁脚本先调用固定输入准备，构建后续的再次校验保留测试资源检查。对已打齐源码，固定补丁反查因上下文重叠失败时，仅在核实页面补丁摘要并于副本依次完整反向剥离已应用的图册资源、内联图片与描边、短路径、窗口、页面补丁后再反查。参见 [ADR-0002](../adr/0002-lypdfium-native-engine.md)。
