---
name: lypdf-project-workflow
description: Build, validate, package and troubleshoot LYPDF on Windows. Use for a local sample, release verification, source companion, setup handoff, or workspace cleanup.
---

# LYPDF 本机开发与交付

在目标工作树运行 `git status -sb` 和 `git rev-parse --show-toplevel`。核对根路径和最新提交。同名分支可能来自不同工作树。

- **回归**　用 PowerShell 7.4+ 运行 `./scripts/test-main.ps1`。离线还原时传入 `-NuGetSource` 和 `-PackagesDirectory`。在输出的目录中查看结构检查、编译日志和测试结果。
- **本机试用**　按 `docs/development/publishing.md` 准备已锁定的原生包、字体和 OCR 推理包。在 `./scripts/publish.ps1` 上指定 `-Configuration Debug` 或 `Release`。仅验证时加 `-StageOnly`，从输出读取 `CANDIDATE_DIR`，保留原渠道指针。外置内核用 `-PdfiumBuildDirectory` 指向完整 DLL 目录。独立试验包若未配对源码，应另核对八项原生哈希。正式更新本机渠道才使用 `PUBLISH_DIR`。
- **定点验证**　用候选目录运行相应脚本，证据放新目录。保存与恢复使用副本。更新检查用 `./scripts/test-update-check.ps1 -CandidateDirectory $candidate -EvidenceDirectory $freshDir`。区分离线模拟、真实 API 和 Windows 会话权限。
- **打包**　在干净的候选提交上按发布说明生成源码 ZIP，构建时传入同一份 `-SourceArchive`。核对构建号、内核、安装包、源码和 SHA-256。保留已发布附件名。对外发布按用户指定的仓库、标签和范围执行。
- **清理**　先核对正在使用的进程、最新渠道、回退版本与可复建输入。保留用户文件、独立依赖、证据和恢复资料。
