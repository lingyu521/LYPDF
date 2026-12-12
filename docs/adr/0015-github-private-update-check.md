# ADR-0015 私有 GitHub 内测更新检查

- 状态　内测实现
- 日期　2026-12-07
- 适用范围　LYPDF 1.0 系列 Windows 内测版
- 相关记录　[ADR-0008](0008-source-build-and-offline-installer.md) · [ADR-0013](0013-gpl-desktop-release.md)

## 决策

「帮助 → 检查更新」读取私有仓库 `lingyu521/LYPDF` 的 Releases。使用测试者提供的仓库读取凭据，令牌由当前 Windows 用户的 DPAPI 保护。GitHub 的细粒度令牌可用时，资源限于该仓库且 Contents 为只读。程序仅把凭据送往固定的 GitHub API，更新请求只读取发布元数据。[GitHub Releases 读取权限](https://docs.github.com/en/rest/releases/releases#list-releases)

启动检查默认关闭。用户启用后，窗口启动完成后后台检查，各窗口共享上次检查记录，24 小时最多自动检查一次。手动检查可直接重试。发现新版时使用可关闭的提示条。下载按钮在浏览器打开该版本的 GitHub 发布页，由用户确认安装并使用现有 Inno 安装器覆盖升级。

构建清单 `artifact.json` 记录 UTC 毫秒构建号 `updateBuildNumber`，安装包收据记录对应的 `updateTag`。私有内测发布标签用 `v{版本}-build.{构建号}`，并标为 Prerelease。检查只比较已发布、含 Windows x64 安装包的内测 Release，按产品版本及其 Beta 序号排序，同版本比较构建号。同一标签绑定一份安装包、对应源码与校验值。正式发布渠道由后续发布方案决定。

## 取舍

只用 GitHub 的订阅通知适合已有 GitHub 账号的测试者。应用内检查把下载入口带到正在使用的阅读器，也能识别产品版本相同的两个不同构建。自建更新服务和安装进程编排会增加账户、签名和故障恢复工作，本轮通过已有私有仓库和已验收的安装程序完成内测。

## 验证

Win11 检查帮助菜单、初始关闭、令牌保护、同版本构建号比较、手动与自动检查、24 小时间隔，以及浏览器下载目标。私有仓库用与实际安装包对应的 Release 验证。
