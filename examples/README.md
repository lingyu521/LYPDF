# 合成场景与验收入口

脚本可以现场生成下列样例。每次给出新的证据目录，使用隔离环境中的已核对候选。默认场景无须随源码提供真实工程图。实际图纸覆盖、外部阅读器和用户操作另行记录。

| 编号 | 入口 | 观察点 |
| --- | --- | --- |
| ANN-01 | [页内历史](../scripts/test-page-history.ps1) | 同名组、撤销、重做、重开后页码 |
| MOVE-01 | [跨页迁移](../scripts/test-annotation-migration.ps1) | 按页码、图号和自定义关系匹配 |
| WM-01 | [对话框和保存](../scripts/test-watermarks.ps1) | 检查明确标记、独立外链及干净对照。 |
| WM-02 | [合成匹配](../scripts/test-watermark-core.ps1) | 图片外观、共享 Form、路径组合与单次调用。 |
| WM-03 | [批次与重试](../scripts/test-watermark-core.ps1) | 输出隔离、源文件变更和同名文件。 |
| FLAT-01 | [扁平化](../scripts/test-annotation-flatten.ps1) | 组、回复、已保护对象和取消 |
| LAYER-01 | [双图与图层](../scripts/test-drawing-review.ps1) | 两个单页与同册多页，重复图层另加 DuplicateLayers |
| SHX-01 | [文字定位](../scripts/test-shx-search.ps1) | 无文字层、裁剪、旋转与辅助批注 |
| DOC-01 | [研发记录故障样例](../scripts/test_handbook.py) | 只改临时副本，正确样例通过，错误样例必须失败 |

在主线根目录用 PowerShell 7.4 执行。界面测试先将 `$candidate` 设为本次要验收的实际目录，再选择需要的脚本。不要使用现有用户文档作为输出。

~~~powershell
python -B scripts/test_handbook.py
$run = Join-Path $PWD ("artifacts/verification/example-" + [guid]::NewGuid().ToString("N"))
./scripts/test-annotation-migration.ps1 -CandidateDirectory $candidate -EvidenceDirectory $run
~~~

检查 [验收规则](../docs/standards/README.md) 和 [证据索引](../docs/evidence/README.md)。
