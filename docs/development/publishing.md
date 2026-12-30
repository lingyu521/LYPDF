# LYPDF 开发目录与本机发布

日常打开 `LYPDF.slnx`，在仓库根目录使用 PowerShell 7 和 .NET 10 SDK。以下路径均以项目根目录为起点。

| 路径 | 存放内容 |
| --- | --- |
| `src/` | 九个产品与支持工程及一个测试工程，共十个工程 |
| `Resources/` | 可编辑 SVG、UI 资源和原图标图库 |
| `docs/`、`licenses/` | 开发文档、产品文档和第三方许可 |
| `scripts/` | 项目发布入口 |
| `artifacts/source-inputs/` | 独立准备和校验的字体、OCR 包和 Microsoft Visual C++ 运行库 |
| `archive/recovery/` | 恢复证据、原始参考源码及 XAML、历史 Git bundle 和两个已验证的历史样机 |
| `artifacts/build/` | MSBuild 的编译产物和中间文件 |
| `artifacts/debug/<版本>/<构建号>/` | 可运行的 Debug 样机，含重建程序集的调试符号 |
| `artifacts/release/<版本>/<构建号>/` | 可运行的 Release 载荷 |
| `artifacts/release/<版本>/<构建号>/installer/` | 对应版本和构建的已验收 Windows x64 内部测试安装包 |
| `artifacts/logs/<渠道>/` | 每次编译日志 |
| `artifacts/staging/` | 待校验的临时载荷，发布失败时可用于排查 |
| `../PDFium/pdfium/` | 独立的 PDFium 源码与构建目录 |
| `native/LYpdfium/` | LYpdfium 1.0.0 源码、独立版本资源、维护分支和上游补丁清单 |
| `native/dist/LYpdfium-1.0.0-p2/windows-x64/` | 已验证的 LYpdfium.dll 与完整配套原生依赖 |
| `native/dist/LYpdfium-1.0.0-annotation-persistence/windows-x64/` | 支持批注差量保存及素材压缩的内测原生运行包 |
| `native/dist/LYpdfium-1.0.0-2026-12-backports.1/windows-x64/` | beta.3 内测维护版，配套依赖与文字线型版相同，详见 [ADR-0002](../adr/0002-lypdfium-native-engine.md) |
| `native/dist/LYpdfium-1.0.0-2026-12-backports.1-groups.1/windows-x64/` | beta.4 内测增加标注组写入，沿用其余七个原生依赖，详见 [ADR-0002](../adr/0002-lypdfium-native-engine.md) |
| `native/active-runtime.json` | 默认发布内核的目录、独立版本及 SHA-256；发布前核对哈希 |

## 本机搜索构建

beta.12 桌面宿主引用 [PdfViewer.Search](../../src/PdfViewer.Search/README.md)。Windows x64 离线构建需要 Visual Studio MSVC C17 工具与 Windows SDK。构建输入锁的 search 节点单列原生源、脚本、首字母表和 Unicode 许可。发布前对照 searchSha256 检查根目录 LYPDF.Search.Native.dll 及 licenses/Unicode-LICENSE.txt，managedSha256 另核 PdfViewer.Search.dll。R041 使用检索 ABI 7，须同步托管库、原生库及输入锁。与 R040 共用 v2 目录和索引格式，更早版本的目录保留。原生搜索库不进入阅读引擎清单。不得携带索引、查询或本机偏好。详见 [ADR-0034](../adr/0034-local-pdf-search.md)。

## 主线验证

### 第九阶段研发记录

查阅 [主稿](../MASTER.md)、[状态](../STATUS.md)、[验收标准](../standards/README.md) 和 [证据索引](../evidence/README.md)。在主线根目录用以下命令生成本机图文阅读版并复核。使用 Python 3.11 以上的标准库。

~~~powershell
python -B scripts/handbook.py --write-html
python -B scripts/handbook.py --require-html
python -B scripts/check-project.py
python -B scripts/test_handbook.py
~~~

`docs/MASTER.html` 可离线打开，内容由 Markdown 生成。该文件不加入 Git 和源码包。常规检查允许干净源码缺少生成物，已有页面则严格比较。原始报告和用户配置不进入仓库。[合成场景](../../examples/README.md) 可定位各条专项验证入口。

### 常规回归

[2026-12-13 主线核查和整改报告](review-beta3-main.md) 记录了本地候选构建号、实测结果和未验收事项。

仓库已公开。以实际工作树为准，用 `git status -sb`、`git rev-parse --show-toplevel` 和 `git log -1 --oneline` 区分主线和旧副本。当前使用 `main` 开发。保留已有标签、发布附件和本地独立验收记录。

用 PowerShell 7.4+、Python 3.11+ 和锁定的 SDK 执行以下命令。首条是常规回归，第二条是已有本地包源和缓存时的替代命令。

~~~powershell
.\scripts\test-main.ps1
.\scripts\test-main.ps1 -NuGetSource $feed -PackagesDirectory $packages
~~~

命令按顺序核对工程引用、文档与资源、分发范围、脚本语法、锁定还原、十个工程的 Release 编译、离线单元测试和安装器文件映射。在 `MAIN_CHECK_DIR` 下看 `structure.json`、`build.log` 和 `unit/result.json`。单元测试的临时目录位于独立证据目录下，结束后恢复调用进程的环境。实际原生 DLL、界面和安装升级必须按对应步骤另外验收。

仅做本机候选验证时，用 `publish.ps1 -StageOnly`，从 `CANDIDATE_DIR` 取载荷。复用独立的已核对输入时指定 `-PdfiumBuildDirectory "$inputs\native" -DependencyDirectory $inputs`。这一步保留已有渠道的 `latest.json`，不发布 GitHub Release。外置试验内核在未配对源码的暂存包中允许与主线不同。绑定源码、写入 Release 渠道或制作安装包时，必须与 `build-inputs.lock.json` 的八个原生文件哈希一致。

## 从源码构建

准备 Windows x64、PowerShell 7.4 或更高版本，以及 `global.json` 固定的 .NET SDK 10.0.300。Windows App SDK、WinUI.TableView、SkiaSharp 和其他托管依赖按各项目的 `packages.lock.json` 还原。`build-inputs.lock.json` 锁定活动 LYpdfium 运行包中的 8 个原生 DLL，发布前按 SHA-256 检查。

WinUI 编译器直接编译 `src/PdfViewer.WinUI/` 中的 12 份 XAML，包含应用资源、主窗口、7 个界面和 3 个资源字典。发布脚本同时发布阅读器、MCP、自动化 Worker 和 CAD Worker 四个自包含 Windows x64 宿主。每个宿主各自生成 EXE、依赖描述和运行时配置。发布时校验新编译的 12 个 XBF、应用 PRI 以及 12 个宿主文件的 SHA-256，供安装器再次核对。

### 准备独立依赖

- **原生引擎**。按 `native/active-runtime.json` 的目录和 `build-inputs.lock.json` 的逐文件哈希准备活动 LYpdfium 运行包。主线配套源码使用 `b2eb88f162ce84107652afee1b565c4f5ea2a7aa`，与 beta.8 发布基线 `df80e0ff77a6` 仅注释不同。可运行 `native/build.ps1 -SourceDirectory <已准备的原生源码>` 应用同仓两份补丁并重建。测试其他引擎时可显式传入 `-PdfiumBuildDirectory`，目录内应有对应的一整套 DLL。
- **NuGet 离线包源**。在可信包源或已核验的本地缓存中收齐应用和测试项目的锁文件列出的精确版本及运行时包。把原始 `.nupkg` 放进同一目录，并以 `-NuGetSource` 指定。用 `-PackagesDirectory` 指向另一个空目录，可以检查离线包源是否齐备。第一阶段的应用包源包含 63 个 `.nupkg`。第二阶段包源另含测试 SDK、xUnit、运行器及其传递依赖。
- **字体**。把 `Resources/Fonts/font-package.json` 的 `SourceUrl` 指向的 Sarasa 归档放在依赖目录的 `fonts/SarasaFixedSC-TTF-1.0.42.7z`。字体清单固定源字体与最终 TTC 的哈希。
- **OCR 模型**。当前发行仅打包 PaddleOCR LY 特训版 0.4.0。把经过校验的发行文件放在依赖目录的 `OcrPacks/ppocrv6-shx-small.lyocr`。`licenses/ocr-model-lock.json` 记录模型来源、发行包与逐文件哈希。从同路径的固定历史训练导出复现时，先用 `--repack-trained-ocr` 离线生成本版发布包；该入口也可只核验本版发行包。标准 Small／Tiny 仅见于历史发行与来源记录。
- **Microsoft Visual C++ 运行库**。按 `installer/redist/vcredist-manifest.json` 固定的下载链接和 SHA-256 获取 `VC_redist.x64.exe`，放进依赖目录中的 `redist/`。Windows App SDK 由项目生成应用本地运行时。

以下命令在项目根目录执行。已有校验通过的 Sarasa TTC、特训版 OCR 包和运行库时，可从校验步骤开始。

~~~powershell
$inputs = Join-Path $PWD 'artifacts\source-inputs'
# 可选：从固定历史训练导出复现本版 OCR 包。
# python .\scripts\prepare-source-inputs.py --inputs $inputs --repack-trained-ocr
# 准备字体依赖的机器需要 fonttools 4.60.1 和 Windows tar.exe。
python .\scripts\prepare-source-inputs.py --inputs $inputs
.\scripts\verify-source-assets.ps1 -DependencyDirectory $inputs
.\scripts\verify-build-inputs.ps1
~~~

### 发布样机

~~~powershell
$env:LYPDF_TEST_DRAWINGS = '<四份工程图副本所在目录>'
.\scripts\publish.ps1 -Configuration Debug -DependencyDirectory $inputs
.\scripts\publish.ps1 -Configuration Release -DependencyDirectory $inputs -VerifyRenderLifecycle

# 使用本地平面 NuGet 包源，从空包缓存还原并发布。
$feed = Join-Path $PWD 'artifacts/phase2-nuget-feed'
$cache = Join-Path $PWD 'artifacts\source-nuget-cache'
.\scripts\publish.ps1 -Configuration Release -DependencyDirectory $inputs `
    -NuGetSource $feed -PackagesDirectory $cache -VerifyRenderLifecycle
~~~

每个发布渠道的 `latest.json` 指向最近通过发布校验的载荷。验收与打包应使用带版本和构建号的具体目录。`artifact.json` 记录 SDK、构建输入锁、原生引擎、宿主、WinUI 编译资源、发布资产及二进制哈希。启动样机用 `PUBLISH_DIR` 下的 `LYPDF.WinUI.exe`。构建失败可查 `artifacts/logs/`，上一份成功发布仍可使用。

第一阶段在 Windows 11 上验证了候选 `20261127-231816-938-2275c1ac` 的源码发布、四个宿主的文件身份、三个辅助宿主的版本探针，以及四份工程图的渲染生命周期。该阶段的验收范围以本段所列项目为准。后续系统验收分工见 [Windows 验收分工](#windows-验收分工)。`test-reproducible-build.ps1` 用于已提交快照的双目录托管输出比较，报告写入 `artifacts/verification/`。

该候选的界面补测记录位于 `artifacts/verification/20261127-231816-938-2275c1ac/source-ui-smoke/`。实际 WinUI 窗口通过浅色、深色和冷灰色切换，以及设置、染色、打印、图纸集目录和单页对比对话框的打开与关闭。随包更纱已在 WinUI 启动时加载，三种字体选项均可见，两套字体集合及 Maple 正粗体通过应用实际使用的 DirectWrite 文件兼容检查。本次补测覆盖窗口和控件加载。独立 RGB 调色、对比导出设置，以及 Maple 和系统字体选择后重启的显示仍待实测。

## Core 回归

在完成锁定还原后运行 `dotnet test .\src\PdfViewer.Tests\PdfViewer.Tests.csproj -c Release --no-restore`。第二阶段固定候选、应用级验证及剩余范围见源码恢复第二阶段验收（本地开发记录）。
## 渲染生命周期验收

~~~powershell
.\scripts\publish.ps1 -Configuration Release -VerifyRenderLifecycle -TestDrawingsDirectory '<四份工程图副本所在目录>'
~~~

验收使用同一组四份匿名工程图副本。使用 -TestDrawingsDirectory 或环境变量 LYPDF_TEST_DRAWINGS 指定验收集。实际 WinUI 进程验证旧任务等待原生串行门时切换标签、关闭非活动标签、原生绘制期间关闭当前文档、最后释放全部文档及清空画面。成功证据写入 artifacts/verification/<构建号>。只有通过验收后，脚本才会将临时载荷移入 Release 目录并更新 latest.json。构建记录关联 SDK、锁文件 SHA-256 和定点验收证据。

### 大图纸首屏和滚轮清晰时间

beta.8 第十一阶段将默认四宿主自包含 .NET 调整为 10.0.16，保留 Windows App SDK 1.8 和 Windows 10 22H2 x64 兼容目标。仅升级补丁时先运行 [test-runtime-patch.ps1](../../scripts/test-runtime-patch.ps1)，传入同一业务源码的旧目录、新目录和已核对的离线包目录。复核前后的程序集、原生文件、资源、依赖树及最低系统要求。继续保留严格维护检查，详见[内测记录](beta8-phase11.md)。回退使用整套旧构建，不覆盖混装。

在已安装 x64 Microsoft.NETCore.App 10.0.16 或相同主次版本更高补丁的开发机上，可用 `publish.ps1 -Configuration Release -StageOnly -SharedDesktopRuntime` 做共享 .NET 桌面端的本地对照。其余参数与普通暂存相同。检查 `artifact.json` 的 `localOnly` 和 `runtimeBaseline.desktopSharedFramework`。此选项与渠道发布、源码归档和发布证明互斥。三个后台宿主保留原独立运行库。安装包和默认构建仍要求四宿主自包含。

~~~powershell
.\scripts\test-reading-speed.ps1 -CandidateDirectory '<本机候选目录>' -Drawing '<工程图副本.pdf>' -EvidenceDirectory '<新建的证据目录>' -FreshDirectory -AllPages
~~~

传入 `-FreshDirectory` 会在新证据目录下复制整套候选文件，排除旧自检目录。证据目录必须位于候选之外。复制结束后才开始计时，包含创建新进程的时间。原始图纸使用副本。复测同一目录的后续启动时，传入上轮证据下的 `reader` 目录，另选新证据目录并去掉 `-FreshDirectory`。已启动窗口内重开文件的 `readerOpenMs` 单列。全新目录不代表系统刚开机或已清空系统缓存。

单独诊断时可加 `-TraceStartup`，在 `modules.csv` 记录本次进程累计 CPU 时间和首次观察到的本地组件文件名。轮询会产生开销，正式取样时关闭。模块出现时间只供定位等待区段，不能据此判定哪个系统服务参与。实际运行的 .NET 补丁见 `reading-speed.json` 的 `opening.runtime`。

单文件自检的 opening.steps 采用同一起点的累计毫秒数。fontHash 与 firstTypeface 分别记录随包字体摘要完成、首页文字批注字体准备结束的时刻，选用系统字体或没有相应文字时可缺省。constructor、xaml、constructed、activated 记录窗口创建各阶段。文件准备和窗口创建有重叠，不能将各自耗时直接相加。opening.uiFont 和 editorFontListLoaded 分别用于核对实际界面字体和页面文字编辑器是否提前枚举字体。

在隔离的 WinUI 进程里打开副本。记录进程启动、首页准备、可见高清图块齐备及框架合成回调的时间。每页测整页放大、100% 放大、缩回、连续放大和缩小、返回与再次放大。未传 -AllPages 时仅测首页。关闭文档后在原窗口重新打开，分开记录重开和空闲后放大。证据目录保留私有图纸副本和结果，禁止随包分发。

对照时使用相同输入摘要、系统缩放、窗口大小和操作顺序。单独列出新目录首次运行、后续新进程和已运行窗口。逐项核对页码、倍率、可见区域和高清图块摘要。计时从末次输入进入阅读器处理函数开始，不包含物理设备延迟或显示器扫描。原有外部滚轮与渲染生命周期脚本继续保留。

### beta.8 本地单库与桌面投影试验

只在现有共享桌面端的本地暂存上验证。试验开关不允许搭配发行证明、对应源码归档、其它自定义原生包或正式发布。原有活动引擎仍须通过校验。正式发行、安装器和更新配置不变。

1. 在含活动维护补丁的独立 LYpdfium 源码副本上，核对活动锁中的补丁与组保存实现。应用 [GN 补丁](../../scripts/startup-trial/static-engine.patch)。复制原 Release 参数至新输出目录，仅将 `is_component_build` 设为 `false`。继续使用 Skia、无 V8/XFA 的原设置。用原工具链运行 `gn gen out/Mono` 与 `ninja -C out/Mono lypdfium`。以现有原生验证脚本、工程图旋转像素和导出列表核对单库结果。
2. 先按原有共享桌面流程取得完整的对照目录。使用本机 x64 .NET 10.0.9 的 Core / WindowsDesktop 参考文件和离线 Microsoft.NET.ILLink.Tasks 10.0.8 包的 `tools/net`。本地构建工具目录与输入摘要由[试验清单](../../scripts/startup-trial/inputs.json)限定。以下命令的输出目录必须是新路径。

~~~powershell
.\scripts\startup-trial\prepare.ps1 -Desktop $sharedBaseline -StaticEngine $staticDll -LinkerTools $linkerNet -OutputDirectory $experiment
.\scripts\publish.ps1 -Configuration Release -StageOnly -SharedDesktopRuntime -StartupTrialDirectory (Join-Path $experiment 'paired') -DependencyDirectory $inputs -NuGetSource $feed -PackagesDirectory $packages
~~~

3. 保留 `analysis.log`。ILLink 仅对 Windows SDK 投影做裁剪，使用 [保留列表](../../scripts/startup-trial/preserve.xml)。其余组件仍取原输入。分析存在反射、泛型编组和可选依赖告警，程序能打开图纸只代表相应路径已经验证。摘要不符时停止复用旧试验件，先核对来源并重新跑完整对照。详见 [ADR-0014](../adr/0014-framework-dependent-setup.md)。
4. 使用上节脚本交替启动两组全新目录。计时后在 `identity.json` 核对引擎、外置 Skia（如有）、Windows SDK、WinUI、主程序及图纸摘要。另做首次启动、已启动目录再启与进程内重开对照。保留全部样本与波动说明。试验结论不能直接推广到新安装系统或其它配置。

## Windows 验收分工

- 开发侧使用本机 Windows 11 进行充分验证，覆盖改动涉及的正常流程、异常分支和相关回归。交付安装包时，在 Windows 11 实测实际交付的同一安装包，并记录系统版本、构建号和结果。
- Windows 10 兼容性由用户验收。开发侧发布前的验收范围为 Windows 11，本机验收流程无需启动虚拟机。交付记录将 Windows 10 标为「待用户验证」，收到用户结果后再据实更新。
- 开发环境中的现有自动化验证完整保留，包括脚本、用例、测试数据、测试入口和 CI 配置。Windows 11 验收继续运行适用的自动化验证，既有 Windows 10 和虚拟机验证入口仍可按需使用。

## Windows x64 测试安装包

1.0 系列测试包使用带 beta 后缀的桌面产品版本。产品和 Windows 文件版本由 `build/LYPDF.AssemblyVersion.cs` 为各宿主统一提供，打包时与许可记录核对。冻结的载荷和安装收据记录版本、渠道、构建号、Git 标签及对应源码身份。最终验收记录随交付件归档。[1.0.0-beta.3 版本记录](../releases/1.0.0-beta.3.md)

0.3.0-alpha.56 的 GPLv3 候选使用发行版 `gpl-desktop` 和许可标识 `LYPDF-GPL-3.0-only-2026-12-06`。安装器由同批源码构建的冻结 Release 制作，使用 Inno Setup 7 x64。中英文安装说明、未改动的 GPLv3 原文、COPYRIGHT、NOTICE、第三方许可和源码校验信息随载荷安装。[项目许可](../legal/PROJECT-LICENSING.md)

### 创建并核对对应源码

在本地候选工作树提交发布内容后，使用 Python 3.11 或更新版本运行 `scripts/package-source.py`。向它提供 `--output`、`--native-archive`、`--native-build-args`、`--nuget-origins` 和 `--ocr-pack`。最后一项指向锁定的 ppocrv6-shx-small.lyocr，默认从 artifacts/source-inputs/OcrPacks 读取。接收方按[源码核验与备料](source-companion.md)准备输入。原生归档使用 Git 从锁定的 LYpdfium 提交导出为 ZIP，保留 Git 写入的完整提交注释。NuGet 来源清单按实际还原的包记录版本、包 SHA-256 和上游出处。需要在公开发行位置明确尚未附入的适用源码如何取得。

解压源码 ZIP 后，`SOURCE-REVISION.json` 记录 LYPDF、LYpdfium、补丁和源文件哈希。进入解压后的 `LYPDF/`，按上文准备锁定资产和离线包源。原生基线在 ZIP 的 `native/` 下，项目补丁及重建脚本位于 `LYPDF/native/`。原生依赖需要按该基线的 `DEPS` 准备。把随附 `args.gn` 放入原生工作区的 `out/Release/`，再运行 `native/build.ps1`。本地交付也可使用已按锁文件校验的原生 DLL。参见[对应源码](../legal/SOURCE-AVAILABILITY.md)。

~~~powershell
.\scripts\publish.ps1 -Configuration Release -SourceArchive $sourceZip -DependencyDirectory $inputs `
    -NuGetSource $feed -PackagesDirectory $cache -VerifyRenderLifecycle
.\scripts\package-installer.ps1 -CandidateDirectory $frozenRelease -SourceArchive $sourceZip `
    -ReleaseLabel GPLv3 -NuGetSource $feed -PackagesDirectory $cache
~~~

安装器校验源码 ZIP 与候选载荷中的文件名、哈希和修订，在安装包目录保留同一份源码 ZIP。二进制与源码的具体校验值写入 installer-build.json，安装后的 licenses/SOURCE-BUILD.json 可与之对照。

入口核对 Release 验收记录和载荷身份，包括四个宿主、WinUI 编译资源、独立依赖与托管及原生二进制的 SHA-256，复制发行文件，在 `artifacts/staging/installer-…/delivery/` 生成待验收安装件与 SHA-256 记录。用同一安装件验证自选目录、PDF 打开方式、所装载荷、启动和卸载。验收后将交付目录移到该 Release 的 `installer/`，保留开发、样机和安装包各自的记录。对外发布前，将源码快照与安装件、版别、许可记录和校验值核对为同一批次。当前候选在本地准备和验收。

打包时按 SHA-256、UTC 最后修改时间和文件属性合并相同压缩源，保留每份文件的目标路径。无法无歧义表示路径时回退到原通配安装规则。构建收据随对应安装件保存，查看 `installer-build.json` 的 `payloadStorage` 可区分同源模式与通配模式。验收以实际安装的载荷清单和安装件校验值为据。[安装包去重决策](../adr/0008-source-build-and-offline-installer.md#inno-同源文件合并)

桌面端与内置 PDF Worker 从安装根目录读取 `OcrPacks/ppocrv6-shx-small.lyocr` 和 `Resources/Ocr/trusted-models.json`。脱离桌面目录部署时，把这两项按相同相对路径放到独立 Worker 的 EXE 旁。同目录升级应检查旧 Worker 副本及已知 Maple 文件已清理，验证旧字体选择回退到更纱并保留原有 OCR 模型缓存。[离线 OCR 决策](../adr/0007-offline-ocr-and-model-packs.md)

内测批次 `20261202-220635-553-c72c2b94` 的 `Shared-SHX` 安装包为 129.78 MiB，较同版本 `Apache-Dedup` 小 10.85 MiB。安装载荷减少 101.25 MiB，其中 Worker 重复模型及信任清单占 30.67 MiB。上版 Inno 已复用两份模型的同一压缩源。Win11 25H2 中文全新安装与英文原位升级核对了 1,514 个已安装文件的路径和 SHA-256。升级分步复测覆盖旧文件清理、已有安装与关联、用户设置和卸载。

安装器沿用已有 AppId 和默认的机器安装范围。可通过 `/CURRENTUSER` 在当前用户范围验收，同一范围升级使用原安装路径。PDF 注册为「打开方式」候选，Windows 默认应用由用户选择。

自 `Annotation-TempFallback` 批次起，打包另需 Visual Studio C++ x64 Build Tools 和 Windows SDK。发布命令直接生成单个 EXE，启动层先检查临时目录，遇到访问拒绝时自动使用本地用户目录中的专用子目录。安装范围、诊断日志和其他 Inno 参数沿用原用法。构建收据 `bootstrap` 字段记录原生工具、嵌入包及启动组件身份。[安装启动层决策](../adr/0008-source-build-and-offline-installer.md#安装前的临时目录回退)

定点测试用 `scripts/test-installer-temp-fallback.ps1 -Setup <安装件> -EvidenceDirectory <新的隔离目录>` 在测试目录制造错误 5，核对向导日志中的实际回退路径、安装和卸载退出码及专用目录清理。该测试只影响传入的隔离目录和当前用户测试安装范围。

安装器在 Visual C++ 运行库就绪后，用与发行版哈希一致的 .NET 核心组件做启动检查，最长等待探针 15 秒。若运行时确认当前 Windows 的 CET 支持不完整，安装会在复制应用文件前停止，并提示完成 Windows 更新、重启后重试。已安装的程序和 PDF 关联在这一检查阶段保持原状。

## beta.10 更新渠道

[双渠道约定](../adr/0031-update-channels.md)从 beta.10 起生效。[beta.10 的公开测试发布](../evidence/R024.md)已提供支持双渠道的安装包，保留该预发布供旧客户端升级。只将现有测试版的 GitHub 标志改为正式版会导致版本和标志不匹配。

| 目标 | releaseChannel | stage | 版本示例 | GitHub 状态 |
| --- | --- | --- | --- | --- |
| 测试 | internal-beta | internal-test | 1.0.0-beta.10 | 预发布 |
| 正式 | stable | release | 1.0.0 | 正式发布 |

以 installer-build.json 的 updateTag 作为实际标签，保留版本和 13 位构建号，提供同版本 LYPDF-版本号-setup.exe。先运行 [标签检查](../../scripts/test-update-tags.ps1)，再按实际安装包独立核对覆盖升级、安装文件版本、匿名更新、附件和源码。本地样机使用 -StageOnly，不写入现有公开发布。

### beta.13 过渡与后续发布

依 [ADR-0035](../adr/0035-single-release.md)，安装收据的 updateTag 为应用更新标签，gitTag 仅是产品版本标识。在主线根目录运行 ./scripts/get-release-plan.ps1 -Receipt ./installer-build.json，换用实际收据路径。[离线检查](../../scripts/get-release-plan.ps1)核对收据，另须逐项核对实际发布列表，不能从 gitTag 额外生成条目。

- beta.13 最后一次双条目。永久保留首个 v1.0.0-beta.13-build.N 预发布，另建 v1.0.0-beta.13 非预发布供首页展示。两条指向同一源码，三个附件逐字节一致。展示标签已存在则停止新发布，不得移动或重用，后续修订使用下一测试版。
- beta.14 及后续测试版每个公开构建仅 vX.Y.Z-beta.B-build.N 一条，prerelease=false，不另建首页标签。N 是 13 位构建号。标题和正文标明公开测试版。无正式版时可作 Latest，已有正式版则保留其 Latest。正式版只发 vX.Y.Z-build.N 一条非预发布。
- 发布前用合成列表核对旧客户端先检出 beta.13、安装后再检出 beta.14，仅正式版忽略两者。发布后匿名回读列表、安装包和源码摘要，检查旧预发布仍可下载、同构建不重复提示。不得移动旧标签。旧版按需手动安装过渡版本。

### GitHub 首页展示

以下为 beta.12 的历史操作，后续执行上节规则。

按 [ADR-0031](../adr/0031-update-channels.md)，首次正式版前可采用以下流程。

1. 完整保留更新用预发布 `v1.0.0-beta.12-build.1798645696067`、三个附件和所有原地址。另用同一提交 `6ce588a18543` 建立展示标签 `v1.0.0-beta.12`。展示条目设为非预发布并指定为 Latest，标题与正文均明确写「公开测试版」，沿用原安装包、源码包和 SHA256SUMS.txt。
2. 匿名回读首页、Latest 和发布列表。核对两个标签的提交、各自标志及原下载地址，下载两组同名附件逐件比对字节并核验校验清单。用发布列表验证 beta.9 与允许测试版的旧客户端仍选中原构建，当前同构建不重复提示，仅正式版渠道跳过两条。
3. 同版本重发须另建更高构建号的预发布。如需更新首页，再建独立展示标签（如 `v1.0.0-beta.12-home.2`），确认不匹配新旧客户端的更新正则。禁止移动或复用已发布标签。正式版发布后由正式版占用 Latest。
4. 展示核验失败时停止推广，撤下有误的展示条目，有此前合格的 Latest 时恢复其展示。保留标签及原预发布、附件和链接，复查旧客户端。若原构建本身有问题，另行处理发行故障，撤下展示条目不会阻止客户端发现原构建。

## 本机测试图纸

本地 PDF 样图库由开发者通过环境变量 LYPDF_TEST_DRAWINGS 或测试脚本的样本目录参数提供。渲染、平移和缩放验证选用四份矢量工程图。图框识别和文件重命名验证选用含多种图幅的单页工程图副本。

涉及保存、改名、删除或覆盖输出的测试先复制样图，在副本上操作。该目录供本机验收使用，发布脚本的输入仍按上表管理。

## 清理

可重建内容包括 `artifacts/build/` 和空闲期间确认失效的 `artifacts/staging/` 构建。清理前核对路径和构建进程。清理旧样机时检查 Debug、Release 的 `latest.json`，保留当前指向的目录以及仍用于验收、复现或回退的历史样机。应用源文件、独立依赖、样图、原生引擎和恢复证据按用途归档。备份时保留锁文件、可获取的离线包源和独立依赖。旧恢复底包只作历史对照。

### beta.5 测试发布

阅读器为 1.0.0-beta.5，Windows 文件版本 1.0.0.5。使用带标注组写入接口的 groups.1 原生引擎和配套文件，执行[归档与回归步骤](source-companion.md)。打包使用本次 publish.ps1 输出的具体 Release 目录、对应源码和安装收据。公开下载链接只在公开发布后变更。参考[内测说明](../releases/1.0.0-beta.5.md)。

### beta.3 交付复核

固定本机 SDK 和锁定依赖后，运行原有 Release 构建、渲染和崩溃恢复验证。新增脚本使用独立的验收目录，样本应为专用测试文件。

- test-save-transactions.ps1 接收 CandidateDirectory、EvidenceDirectory、OriginalPdf 和 RevisedPdf 两个版本的测试样本，可通过 SignedFixtures 追加签名样本。默认三轮冲突与无冲突对照。
- test-document-recovery.ps1 保留原强退回归。对同一候选追加 -SaveSafety 并使用独立的 EvidenceDirectory 与合成 FixtureDirectory，覆盖立即保存、跨标签、记录受阻、两次改名间退出、外部冲突和重新另存。仅结束本次测试启动并已发出就绪信号的进程。
- 完整文档与历史回归使用同一脚本的 -FullDocuments 和独立新目录。合成源为无书签、无批注的可编辑三页 PDF，页面分别包含可辨识的字母，页宽各不相同。每种模式使用单独副本。重启后再以独立读取器核对页序、旋转、二级书签、图片与批注。配合 -SaveSafety 复核原版暂存、受阻写入和旧格式。
- 对实际启动的 WinUI 验收，在新外层进程建立空白用户目录，同时设置 USERPROFILE、LOCALAPPDATA、APPDATA、TEMP、TMP，先核验 GetFolderPath 的本地和漫游目录，确认测试进程日志也在隔离区。不得移动、删除用户已有设置或日志。
- test-save-faults.ps1 用隔离 PDF 检查文件占用、外部更改及故障分支。可控的目录移走、空间不足或丢失回执注入须与真实共享、受限卷联验分开登记。
- test-local-records.ps1 接收 CandidateDirectory、EvidenceDirectory 和日志项目的 PlatformDiagnosticsSource。它在进程内模拟传输，并使用真实校验代码。HTTPS 联调继续使用 test-online-diagnostics.ps1。
- check-release-inventory.py <候选目录> --output <报告文件> 按发布清单复核哈希、四个宿主框架、声明和图标证据。待补证项单列在报告内。
- 安装文档采用明确清单，开发说明与架构记录保留在源码中。重新构建后分别核对 DLL、PDB、安装程序和对应源码，不能将内测构建通过视为已对外发布。

### beta.3 后续构建的独立核验

1. 先按锁定版本构建整个解决方案并保留标准 dotnet test 记录。若回环套接字受限，另外运行 scripts/run-offline-tests.ps1 -EvidenceDirectory <新目录>。它从 Release 目录加载未过滤的原测试 DLL 并输出哈希、每个通过用例、错误和计数。保留原入口的失败记录。
2. 发布与打包会分别检查四个 x64 宿主。随包运行库使用同一个 LYPdfRuntimePatch。用 scripts/test-runtime-baseline.ps1 -CandidateDirectory <冻结目录> -PackagesDirectory <实际还原缓存> -RequireServiced 核对 2026-12-12 的维护下限。若有差距，按 [ADR-0014](../adr/0014-framework-dependent-setup.md) 继续完成依赖迁移、测试与许可复核。
3. 打包默认不签名。发布者确有代码签名证书时，给 scripts/package-installer.ps1 同时传入 -SigningThumbprint 和 -TimestampServer。前者为当前用户证书库指纹，后者是发布者选定的 HTTPS 时间戳服务。不要提交私钥或口令。签名范围及复核见 [ADR-0008](../adr/0008-source-build-and-offline-installer.md)。检查 installer-build.json 的 installerSigning、authenticode 和最终哈希，未签名内测件单独标注。
4. 在验证目录之外保留全新源码 ZIP，再运行 scripts/verify-source-companion.py、scripts/check_icon_sources.py、scripts/check-release-inventory.py。分别保存核对报告。上述步骤无法替代同一安装包在隔离系统中的安装与升级试验。上线诊断前与日志平台核对已登记的版本和构建号。

### 本机训练素材与模型归档

模型按 [OCR 模型声明](../../licenses/OCR-MODEL-NOTICE.md) 交付。禁止上传用户提供的训练材料。不要将训练数据目录设为项目目录、发布输入或测试交付目录。使用 scripts/package-source.py 打包固定推理模型，不将整个训练目录或额外图片放入归档。脚本逐项核对已审查的图标、预览及 README 图片、允许的源码类型和推理包的九个成员。脚本匹配模型版本对应的单字符字典，不输出字符表。运行 python scripts/test_distribution_scope.py 检查拒绝用例。

模型、图标或源码类型确需调整时，先审核具体内容与出处，再修改 build/reviewed-graphics.json 或 scripts/distribution_scope.py。自动检查不识别藏在普通源码或文档内的样本，维护者仍需核对实际变更范围。不得因缺少许可依据而将训练样本打包作证明。

### 公开仓库和同版本复核

新包使用 `LYPDF-<版本>-setup.exe`，构建号和渠道由 Git 标签、清单和收据区分。Windows x64、是否签名、运行库和验证范围写入发布说明。每个公开测试标签都配套提供安装包、对应源码 ZIP 和 `SHA256SUMS.txt`。保留旧版长文件名及其下载链接。仓库公开可见，推送代码和发布附件分别按用户授权执行。

[更新决策](../adr/0016-public-updates.md) 适用于当前主线。旧私有版用户可直接访问 [Releases](https://github.com/lingyu521/LYPDF/releases) 获取安装包。不要把个人访问令牌放入项目文件、发布脚本或反馈。

本轮按项目方决定保留现有 .NET、Windows App SDK 及共享运行库版本，保留严格维护检查及其未通过记录。此前的 beta.3 维护构建只递增构建号。beta.5 使用 1.0.0-beta.5 和 Windows 文件版本 1.0.0.5，继续递增构建号。公开测试使用与收据匹配的 Prerelease 标签，不覆盖旧 Release，不上传任何训练原始材料。

- 用 scripts/test-update-check.ps1 -CandidateDirectory <候选目录> -EvidenceDirectory <新目录> 单独执行离线模拟更新测试，不需要其他自检标志。
- 用 scripts/test-diagnostic-routes.ps1 运行配套 ASP.NET Core 路由和隔离 SQLite，用 scripts/test-mcp-stdio.py 检查实际进程通信。不得将未接入网络的测试标注为真实 HTTPS 已通过。
- 用 scripts/test-retired-beta2-assets.py --previous <旧载荷清单> --current <新载荷清单> 验证覆盖升级的清理范围。模拟测试不能代替隔离系统安装、覆盖和卸载。
