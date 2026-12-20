# 读图、整理与转换验收细则

使用已知文字、图框和控制点。对照可见轮廓、提取文字与输出坐标，人工核对疑似重复项和近似定位。

[策划主稿](../MASTER.md) · [需求状态](../STATUS.md) · [工作标准](../standards/README.md)

| 编号 | 实现入口 | 验证入口 | 决策 | 复现与判定 |
| --- | --- | --- | --- | --- |
| SHX-01 | [PdfShxTextLayer](../../src/PdfViewer.Core/PdfViewer/PdfShxTextLayer.cs) | [test-shx-search](../../scripts/test-shx-search.ps1) | [ADR-0007](../adr/0007-offline-ocr-and-model-packs.md) | 比较原件、辅助批注、已有隐藏层与混合副本。对旋转、裁剪及多行文字执行上一条、下一条、转换和重开。 |
| OCR-01 | [OcrService](../../src/PdfViewer.Services/PdfViewer/Services/Ocr/OcrService.cs) | [test-drawing-rename-ocr](../../scripts/test-drawing-rename-ocr.ps1) | [ADR-0007](../adr/0007-offline-ocr-and-model-packs.md) | 在混合图纸中分别指定有字、无字及模糊区域。与人工真值逐字段比较，重开输出并检查文字位置。 |
| FRAME-01 | [DrawingSetDirectoryService](../../src/PdfViewer.Services/PdfViewer/Services/Drawings/DrawingSetDirectoryService.cs) | [test-drawing-multiformat](../../scripts/test-drawing-multiformat.ps1) | [ADR-0010](../adr/0010-shared-drawing-frame-contract.md) | 同批放入不同图幅、相同图号和旋转页。对照两端读出的字段、页码基数和预览文件名。 |
| CAD-01 | [CadConversionWorkerClient](../../src/PdfViewer.Services/PdfViewer/Services/Cad/CadConversionWorkerClient.cs) | [test-cad-worker-isolation](../../scripts/test-cad-worker-isolation.ps1) | [ADR-0006](../adr/0006-cad-export-worker.md) | 输出独立页面块和模型空间两种形式，回读四角与间距，再独立模拟工作进程中断。 |

## 结果记录

记录构建号与系统、输入特征、执行步骤、目标变化、未选范围和仍待核对的例外。失败保留原始输出和复现步骤，复测使用新的证据目录。按 [证据索引](../evidence/README.md) 登记脱敏结论。
