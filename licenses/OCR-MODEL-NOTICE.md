# LYPDF 工程图 OCR 模型声明

**适用对象**　PaddleOCR LY 特训版 v0.4.0，模型标识 ppocrv6-shx-small。

**模型许可**　Apache License, Version 2.0（Apache-2.0）。LYPDF 项目方对本版识别权重与推理字典所作的可授权修改，采用同一许可。桌面程序自身的 GPL-3.0-only 许可见项目 LICENSE。

## 上游与更改

| 推理文件 | 来源与修改 |
| --- | --- |
| det.onnx | [PaddlePaddle PP-OCRv6 Small 检测模型](https://huggingface.co/PaddlePaddle/PP-OCRv6_small_det_onnx/tree/28fe5895c24fd108c19eb3e8479f4ab385fbfc62)，沿用上游权重 |
| rec.onnx | **已修改**。LYPDF 项目方在 [PaddlePaddle PP-OCRv6 Small 识别模型](https://huggingface.co/PaddlePaddle/PP-OCRv6_small_rec_onnx/tree/b8f84f0b80c529de40b4fbb3544b84fa7233a513) 基础上针对工程图 SHX 文字微调并替换识别权重 |
| dict.txt | **已修改**。采用与上述识别权重匹配的推理字符表，每行一个字符 |
| cls.onnx | 随 RapidOcrNet 4.2.0 提供的 PP-LCNet_x0_25 方向分类器，沿用原权重 |

软件附带 [PaddleOCR 许可原文](texts/ocr/PaddleOCR-LICENSE.txt)、[RapidOcrNet 许可原文](texts/ocr/RapidOcrNet-LICENSE.txt)及其[声明](texts/ocr/RapidOcrNet-NOTICE.txt)。模型包内部另附这些文件、manifest.json 与 training-provenance.json。再次分发时请随附适用的许可、保留相关归属与修改声明，继续修改文件时应明确标注变更。项目及模型名称仅用于说明来源，未获上游商标授权或背书。

交付范围为离线推理文件及其说明。原始训练图纸、标注、切片、训练目录、样本集及中间训练检查点不随包提供，亦未通过上述模型许可授予访问或传播这些材料的权利。

## English notice

The LYPDF fine-tuned engineering OCR model ppocrv6-shx-small v0.4.0 is distributed under the Apache License, Version 2.0. The LYPDF project licenses its licensable modifications on the same terms. The desktop application has its own GPL-3.0-only license.

**Modified files** — LYPDF fine-tuned and replaced rec.onnx for SHX engineering text and replaced dict.txt with the matching inference character set. The detector det.onnx and RapidOcrNet classifier cls.onnx retain their upstream weights. The table above links the exact upstream revisions. Keep the accompanying licenses, applicable notices and modification records with any redistribution. The training dataset, drawings, annotations and intermediate checkpoints are excluded. No rights to those private materials or to upstream trademarks are granted here.
