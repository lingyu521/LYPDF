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
