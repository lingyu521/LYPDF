# ADR-0014 Windows 共享运行库与联网安装引导

- 状态　已采纳，适用于 GPLv3 本地内测候选
- 日期　2026-12-06
- 相关记录　[ADR-0008](0008-source-build-and-offline-installer.md) · [ADR-0013](0013-gpl-desktop-release.md)

## 决策

桌面端由系统的 Windows App Runtime 提供 WinUI 框架，应用保留 SDK 启动引导、托管投影、本次编译生成的 XBF 与 PRI 及 .NET 自包含载荷。安装程序依次检查 Visual C++ x64 的系统文件和注册版本、Windows App Runtime 1.8 的 x64 框架包版本。需要时从微软固定 HTTPS 地址下载，验证文件 SHA-256 和微软签名，成功复查后开始写入 LYPDF 安装目录。已有依赖时安装可以离线完成。

外层启动器在缺少 VC++ 运行库的电脑上只使用 Windows API。阅读器启动器动态使用已安装的 VC++ 运行库，通过桌面会话打开阅读器。原临时目录拒绝访问时，继续尝试当前用户的本地应用数据和个人文件夹。原位升级前识别旧版本中已知的应用本地 SDK 文件，迁移时按确认的文件哈希清除。

## 取舍与验收

作为 [ADR-0008](0008-source-build-and-offline-installer.md) 中离线前置组件与应用本地 WinUI 的新内测方案，首次补齐依赖需要联网。两项下载锁进入对应源码和构建凭据。安装前置组件遇到下载失败、校验失败或等待重启时，由安装器提示并停止写入应用目录。公开分发条件仍按 [ADR-0013](0013-gpl-desktop-release.md) 管理。

用同一个安装件在隔离 Win10 和 Win11 环境记录两项依赖的初始及安装后状态，核对真实下载、启动并打开 PDF、自定义目录、卸载和二次安装。测试记录与安装件 SHA-256 一并归档。

## beta.3 四宿主运行库核对

2026 年 12 月 12 日。四个自包含宿主从 Directory.Build.props 的 LYPdfRuntimePatch 取值。WinUI 仅对 Microsoft.NETCore.App 设版本，向整个项目设置 RuntimeFrameworkVersion 会误将 .NET 补丁号套到 Windows SDK 引用包，锁定还原会失败。冻结与打包时，核对四个 EXE 的 x64 文件头、运行配置及依赖表，对照还原包逐一检查核心运行库文件。安装前置和 WinUI 锁文件要属于匹配的 SDK 系列。只查系统 dotnet 版本不能代表包中实际副本。

本机能复建的版本仍为 .NET 10.0.8、Windows App SDK 1.8.250907003 和共享框架安装件 1.8.12。[.NET 维护表](https://dotnet.microsoft.com/platform/support/policy)和[Windows App SDK 渠道表](https://learn.microsoft.com/windows/apps/windows-app-sdk/release-channels)分别以 10.0.16、2.7.0 为本次核对参考。核验脚本会记录两项差距，可用 -RequireServiced 单独执行严格检查。这些下限不自动随未来补丁变化。

迁移仍待可信包源与独立复验。更换 SDK 系列时同步调整共享框架身份、安装检测、下载锁、投影、TableView、许可清单和验收环境。不能把变更版本字符串或替换零散 DLL 当作升级。

### beta.3 内测版本决定

项目方决定本轮维持 .NET 10.0.8、Windows App SDK 1.8.250907003 以及共享运行库安装件 1.8.12，不更换依赖和锁文件。继续核对四个宿主及随包文件，保留严格维护检查和如实记录的版本差距。本次内测不以严格维护检查通过为结论。公开发行或出现需处置的运行库兼容性问题时重新评估。

## beta.8 桌面端共享 .NET 的本地对照

2026 年 12 月 19 日，Windows 11 内测。原有安装包、四宿主自包含要求及维护版本告警均保留。全新目录第一次运行时，多份本地运行库依次映射，进入阅读器前已消耗数秒。开发机有匹配的 x64 .NET，故提供显式选择的共享桌面端，评估可省下的等待。未修改系统安全或缓存设置，也未另行安装前置组件。

- [暂存脚本](../../scripts/publish.ps1)的 `-SharedDesktopRuntime` 只允许配合 `-StageOnly`，不接受发行证明或源码包。使用独立的中间目录和锁定还原，保留 WinUI 资源、原生引擎、许可、图标与后台宿主。清单标明 `localOnly` 和所需框架。
- [运行库核对](../../scripts/test-runtime-baseline.ps1)默认仍逐个校验四个 x64 宿主及其 20 个运行库文件。试验配置要求桌面端声明锁定的框架版本，且无自带运行库包和五个私有核心文件。其余三个宿主照常核查 15 个文件。运行时可使用系统上同系列更新的补丁，保留最低要求和实际选用值两份记录。
- 共享方案在缺少兼容 .NET 的电脑上无法直接运行。未调整安装器、更新渠道或发布基线。考虑正式采用前，需要验收缺失依赖、补丁兼容、离线安装与升级回退。与[渲染记录](0003-serial-rendering-and-tiles.md)一起复核实际节省的时间。

同源自包含构建 1797658321238 全新目录单次 8.51 秒。对共享构建仅在测试子进程限定使用系统 .NET 10.0.8，连续三个全新目录分别为 8.37、5.23、5.23 秒。系统自动选择 10.0.9 时，三个新目录的中位数为 5.31 秒。可复用的运行库状态影响结果，不能将差异全部归于补丁号或入口拆分，也不能把 5.31 秒作为刚装好依赖后的首启保证。没有改变交付物的框架选择规则。

### beta.8 运行库加载对照

2026 年 12 月 19 日，Windows 11 本地试验。把主动读入程序及依赖文件的时间计入启动后，首屏仍需 5.31 秒。用离线 Crossgen2 在独立试验副本预编译应用、WinUI 和 Windows SDK 三个程序集，增加约 51 MB，实测新目录 5.32 秒，原目录再启 1.50 秒。只处理应用和 WinUI 时新目录两次为 4.87 和 4.94 秒，只处理应用两次为 4.89 和 4.88 秒。各试验样本量小，部分开启诊断采样。相对调整后的常规构建，没有足够的首启收益支撑新增发布依赖或修改组件。上述预编译件均未交付，继续使用原锁定输入、框架选择和打包规则。

### beta.8 单库及 Windows SDK 投影组合试验

2026 年 12 月 19 日，使用共享 .NET 桌面端做 Windows 11 本地对照。仅显式指定 `-SharedDesktopRuntime -StageOnly -StartupTrialDirectory` 时，暂存脚本在核对原有输入后使用[单库引擎](0002-lypdfium-native-engine.md)和缩减后的 Microsoft.Windows.SDK.NET.dll。两者及测试过的桌面输入均由[试验清单](../../scripts/startup-trial/inputs.json)单独约束，不能与源码包、发行验证或其它自定义引擎混用。默认构建、安装器和原生输入锁保持原样。

- 使用离线 ILLink 10.0.8 处理 Windows SDK 投影。完整 WinUI、应用及其它依赖仍用原件。保留 Windows.Foundation 异步及集合、XAML 绑定和 ABI 辅助类型。选定的投影从 26,341,408 字节降至 913,920 字节。只将摘要与本轮实测相同的输出用于本地暂存。反射、动态调用和未解析的可选桌面引用仍有分析告警。摘要只能确认试验件身份，不能证明未测功能兼容。
- 同时裁剪 WinUI 的试验版在窗口加载阶段退出，已排除。按所有引用的命名空间保留类型时，文件仍有约 13.8 MB。采用范围较小的[保留列表](../../scripts/startup-trial/preserve.xml)作为本地对照。正式采纳前须解决链接器告警，验证动态投影、外设、输入法、打印、辅助功能及不同系统，补齐许可和可复建性审查。使用[默认桌面构建](../development/publishing.md)可回退。
- [分段计时](0003-serial-rendering-and-tiles.md)将首启与原目录再启分别统计。试验不使用常驻进程、预热目录或改动系统防护。

## 2026-12-19 暂停启动专项

[历史对照、风险和回退说明](../development/beta8-startup-review.md)记录了常规调整与本地试验的边界。暂停继续压缩新目录启动时间。后续使用默认自包含构建、常规引擎和完整投影，保留原有试验与验证入口。

## 2026-12-20 第十阶段隔离维护试验

在两份独立的源码及包目录检查升级。第一份只更新自包含 .NET 到 10.0.16。第二份另用 Windows App SDK 2.7.2，保留旧 WebView2 时还原因 NU1605 中止。调整到 1.0.3719.77 后编译通过。第二份仅使用应用私有的 Windows App Runtime 和同次生成的 XAML 资源，禁用共享框架引导。在同机用原配置候选再次回读对照文件。未替换主线的包、锁文件、共享运行库、安装器或更新源。

继续分开判断构建可重复性和维护状态。将[维护检查](../../scripts/test-runtime-baseline.ps1)核对版本更新到 10.0.16 和 2.7.2。现行发布依赖仍有两项提示，严格检查应失败。共享运行库检测、安装升级和回退、打印、OCR 等端到端验收完成前，应用本地试验不作为发行方案。见[试验和复核边界](../development/beta8-phase10.md)。

## beta.8 第十一阶段 · 自包含补丁与 Windows 10 目标

2026-12-20，仅采纳本地开发主线的自包含 .NET 10.0.16 补丁。四个 x64 宿主共用 [LYPdfRuntimePatch](../../Directory.Build.props)。保留 Windows 10 22H2 x64 兼容目标、Windows App SDK 1.8.250907003、共享 Windows App Runtime 1.8.12 引导、WebView2 和 LYpdfium。维持原安装器与应用最低版本。暂缓第十阶段的 2.x 试验，避免同时改变两套运行库、投影及引导。共享 .NET 桌面端仍仅供对照。

[隔离检查](../../scripts/test-runtime-patch.ps1)比较改动业务代码前的两套完整构建。核对四份依赖清单、实际文件、补丁包和安装器门槛。旧构建可独立重启、修改、保存相同输入。回退须恢复对应源码版本和完整载荷，禁止向安装目录混拷组件。实测和限制见[第十一阶段](../development/beta8-phase11.md)。

Windows App SDK 1.8 的维护风险保留在严格检查中。按 [Microsoft Windows App SDK 维护表](https://learn.microsoft.com/en-us/windows/apps/windows-app-sdk/release-channels) 和 [.NET 的 Windows 支持范围](https://learn.microsoft.com/en-us/dotnet/core/install/windows) 单独评估供应商支持。静态目标检查不能证明所有 Windows 10 版本仍获维护。Windows 11 本地试验不替代 Windows 10 实机验收。恢复大版本升级前，分别复核目标系统、WebView2、安装和覆盖回退。
