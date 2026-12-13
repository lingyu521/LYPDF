# LYPDF MCP 使用说明书

适用 **LYPDF 1.0.0-beta.3 测试发布版（Windows x64）**。LYPDF MCP 提供本机 stdio 接入、自动化契约 1 和 24 项工具。让智能体先连接、再读取图纸，涉及写入时先核对目标文件。 [项目许可](../legal/PROJECT-LICENSING.md) · [隐私说明](../../licenses/PRIVACY-NOTICE.md)

[1. 选择模式](#choose-mode) · [2. 接入后台模式](#connect-worker) · [3. 接入当前窗口](#connect-window) · [4. 试用提示词](#first-task) · [5. 单张图纸重命名](#drawing-rename) · [6. 其他工作流](#workflows) · [7. 工具速查](#tool-list) · [8. 排查与授权](#troubleshoot)

<a name="choose-mode"></a>

## 1. 选择模式

| 使用场景 | 模式 | 数据来源 |
| --- | --- | --- |
| 读取或搜索 PDF、批量识别图框、复制重命名、导出文件 | 后台模式 `worker` | 授权目录中的磁盘文件。可直接运行，无需打开阅读器。 |
| 列出当前窗口的文档、切换页码、访问该窗口提供的文档快照 | 当前窗口模式 `app` | 用户选定的 LYPDF 窗口及其会话。窗口需要保持运行。 |

客户端需要在装有 LYPDF 的 Windows 电脑上启动安装目录下的 `Automation/LYPDF.Mcp.exe`。在客户端选择 **本地 stdio**。纯网页或云端客户端需要能够在这台电脑运行程序的本地连接能力。

<a name="connect-worker"></a>

## 2. 接入后台模式

**准备目录并授权。** 下方可直接在 PowerShell 运行。若自定义过安装目录，请替换 `$mcpExe`。将用于首次测试的 PDF 放入命令创建的 `input` 目录。

```powershell
$mcpExe = Join-Path $env:ProgramFiles 'LYPDF\Automation\LYPDF.Mcp.exe'
$mcpRoot = Join-Path $env:LOCALAPPDATA 'LYPDF-MCP-Sample'
$inputDir = Join-Path $mcpRoot 'input'
$outputDir = Join-Path $mcpRoot 'output'
$mcpConfig = Join-Path $mcpRoot 'worker.json'
New-Item -ItemType Directory -Force -Path $inputDir,$outputDir | Out-Null
& $mcpExe --version
& $mcpExe --configure --config $mcpConfig --workspace $inputDir --output $outputDir --allow-create --enable
```

保留 LYPDF 的完整安装目录。下次更换图纸目录时，可重复传入 `--workspace` 和 `--output`。每次 `--configure` 都会以本次参数替换所选配置的授权列表。只读配置使用 `--workspace` 和 `--enable` 即可。省略 `--enable` 会将这份配置写为停用，已连接的客户端随后需要重新连接。

### 2.1 Codex

接着在同一 PowerShell 窗口运行以下命令。随后新建会话，或让客户端重新加载 MCP。

```powershell
codex mcp add lypdf -- $mcpExe --mode worker --config $mcpConfig
codex mcp list
```

也可在支持本地 MCP 配置的客户端界面把程序设为 `$mcpExe` 的实际路径，参数分为 `--mode`、`worker`、`--config` 和配置文件的实际路径四项。可用 `$mcpExe; $mcpConfig` 查看上面的真实值。 [Codex MCP 配置](https://learn.chatgpt.com/docs/extend/mcp?surface=cli)

### 2.2 Claude Desktop 及其他本地 stdio 客户端

Claude Desktop 在 Windows 的配置文件为 `%APPDATA%\Claude\claude_desktop_config.json`。下方路径是示例，用上一步的实际路径替换。已有服务器时，仅将 `lypdf` 条目合并到 `mcpServers`，保存后重启客户端。

```json
{
  "mcpServers": {
    "lypdf": {
      "command": "C:/Program Files/LYPDF/Automation/LYPDF.Mcp.exe",
      "args": ["--mode", "worker", "--config", "C:/LYPDF-MCP/worker.json"]
    }
  }
}
```

Cursor、WorkBuddy 等客户端在提供本地 stdio 接入的环境中可使用相同的程序与参数，配置入口由客户端版本决定。 [MCP 本地客户端配置](https://modelcontextprotocol.io/docs/develop/connect-local-servers)

<a name="connect-window"></a>

## 3. 接入当前 LYPDF 窗口

1. 打开目标 LYPDF 窗口，进入「文件 → 设置 → 智能体接入（MCP）」。
2. 添加允许读取的工作文件夹。如需导出，再添加输出文件夹并允许创建文件。开启接入并保存。
3. 复制当前窗口生成的连接信息文件路径。在客户端新建 `lypdf-window`，程序仍是 `LYPDF.Mcp.exe`，参数改为 `--endpoint` 和该文件的实际路径。
4. 让智能体调用 `lypdf_get_app_status` 和 `lypdf_list_documents`，确认连接到指定窗口，再选取目标文档。多窗口时使用目标窗口自己的连接信息。

窗口关闭或重开后，重新复制连接信息并更新客户端配置。方案与文件授权在本机管理，连接信息与受保护凭据一起留在本机。后台模式使用它启动时指定的配置文件，两种模式的文档 ID 分别在各自的连接内使用。

<a name="first-task"></a>

## 4. 第一次给智能体的提示词

> 用已连接的 LYPDF MCP 检查连接状态和可用工具。打开我给出的授权目录内的 PDF，汇报页数并读取第 1 页的标题。优先用原生文字，读不到再试本机 OCR。此次只读。

首次排查时，先确认 `lypdf_get_app_status` 能返回模式、契约和实际能力。后台模式的状态字段 `mode` 为 `backgroundFiles`。用 `lypdf_open_document` 打开授权目录中的绝对路径，再用返回的 `documentId` 调用 `lypdf_get_document_info` 或 `lypdf_extract_text`。页码从 **1** 起算。

<a name="drawing-rename"></a>

## 5. 单张图纸复制重命名

**先选你自己的图框方案。** 在 LYPDF 的「图框样板定义」中定义或导入方案，校准需要的图幅和字段。调用 `lypdf_list_drawing_templates` 查找本机方案，请从中指定一个，传所选项的 `schemes[].id`。同一方案可以包含多个图幅。

**先预览，再提交。** 在 `worker` 模式下调用 `lypdf_prepare_drawing_rename`。以下为示例参数，目录和方案 ID 都要换成实际值。

```json
{
  "folder": "C:/LYPDF-MCP/input",
  "outputDirectory": "C:/LYPDF-MCP/output",
  "templateSchemeId": "<用户选定的本地图框方案 ID>",
  "recursive": false,
  "strategy": "preferNative",
  "operationId": "rename-preview-001"
}
```

- 仅处理单页 PDF。需要扫描子目录时设 `recursive: true`。LYPDF 在指定方案中匹配图幅，并尝试四个直角方向读取图框。默认优先读原生文字，必要时运行本机 OCR。读取方向体现在 `readingRotation`，复制出来的 PDF 保持原页方向。
- 默认采用 **专业_图号_版本_图名.pdf**，专业或版本为空时省略该可选字段。图号、图名缺失时查看跳过原因。未指定 `outputDirectory` 时，目标为源目录下的「重命名」，该目标也需要输出授权。
- 用返回的 `jobId` 调用 `lypdf_get_job`，查看拟用文件名、原始识别文字、图幅、读取方向和待复核项。确认后把同一结果的 `planId` 和 `planHash` 交给 `lypdf_commit_drawing_rename`，并为提交指定一个独立的 `operationId`。只有人工确认过标记项才传 `allowNeedsReview: true`。已有同名目标会阻止提交。
- 最后轮询提交任务，核对写入路径、成功和跳过项及 SHA-256。复制保留源 PDF 字节，原文件仍在原路径。

> 调用 LYPDF MCP，读取我指定目录内的单页 PDF。请先列出本机图框方案，让我选定后再匹配图幅和方向，提取专业、图号、版本与图名。先给我原文件名、拟用文件名及需要复核的行。等我确认后，复制到我指定的输出目录，并汇报成功、跳过和失败的文件。

<a name="workflows"></a>

## 6. 其他常用工作流

| 任务 | 建议调用顺序 |
| --- | --- |
| 查文字、OCR 或截图 | 打开文档 → 获取页面和坐标信息 → 按需调用 `lypdf_search_text`、`lypdf_extract_text` 或 `lypdf_render_page`。截图可回传 PNG，也可写入授权目录。 |
| 提取图框字段 | 列出图框样板 → 用精确的 `templateId` 和 `templateRevision` 调用 `lypdf_extract_drawing_info` → 核对原文、识别方向和待复核字段。 |
| 合并工程图并生成书签 | `lypdf_prepare_drawing_package` → 轮询任务 → `lypdf_get_drawing_package_preview`。需要改字段或排序时用原计划 ID 和哈希发起新的预检，核对新计划后用 `lypdf_commit_drawing_package` 输出新 PDF。 |
| 导出图片或纯图 PDF | 选好页码和 DPI 后调用 `lypdf_export_images` 或 `lypdf_export_raster_pdf`，完成后从任务结果获取实际路径。 |
| 导出 DWG 或 DXF | 核对文档修订和比例 → `lypdf_export_cad` → 查看任务报告。比例 `1` 对应纸面原尺寸，多页进入同一毫米模型空间。一起交付 CAD 文件、报告和相对路径下的图片资产。 |
| 内容编辑及验签 | 用 `lypdf_verify_signatures` 核对证书签名。要编辑可支持的页面对象时先用 `lypdf_list_page_objects` 检查当前快照，再按工具的操作结构用 `lypdf_export_edited_pdf` 生成新文件。 |

区域参数按页面显示的 CropBox 定位，左上为原点，单位为 pt。页面对象列表的原始几何使用未旋转 MediaBox 的左上坐标。传区域或对象参数前先核对页面框架。导出及编辑前用当前连接返回的 `documentId` 和修订号，切换实例或文档修订后重新读取。

<a name="tool-list"></a>

## 7. 24 项工具速查

| 功能 | 工具 |
| --- | --- |
| 连接、文档与当前窗口 | `lypdf_get_app_status`、`lypdf_list_documents`、`lypdf_open_document`、`lypdf_get_document_info`、`lypdf_navigate_view` |
| 验签、文字和渲染 | `lypdf_verify_signatures`、`lypdf_extract_text`、`lypdf_search_text`、`lypdf_render_page` |
| 导出和内容对象 | `lypdf_export_images`、`lypdf_export_raster_pdf`、`lypdf_list_page_objects`、`lypdf_export_edited_pdf`、`lypdf_export_cad` |
| 任务 | `lypdf_get_job`、`lypdf_cancel_job` |
| 图框和授权目录 | `lypdf_list_drawing_templates`、`lypdf_extract_drawing_info`、`lypdf_list_workspace_files` |
| 图纸集与书签 | `lypdf_prepare_drawing_package`、`lypdf_get_drawing_package_preview`、`lypdf_commit_drawing_package` |
| 单张图纸重命名 | `lypdf_prepare_drawing_rename`、`lypdf_commit_drawing_rename` |

客户端用 `tools/list` 获取当前参数定义。长任务以 `jobId` 查询，轮询应留出间隔。重试同一个异步请求沿用原 `operationId`。取消后检查任务实际状态；已提交的写入需按输出文件另行处理。

<a name="troubleshoot"></a>

## 8. 排查与授权

| 现象 | 怎么处理 |
| --- | --- |
| 客户端缺少 LYPDF 工具 | 从实际安装目录运行 `LYPDF.Mcp.exe --version`，核对客户端为本地 stdio、应用和配置路径有效，然后重新加载。查看客户端的 MCP 日志。 |
| 已列出工具，但调用失败 | 先查 `lypdf_get_app_status`。后台模式确认客户端指向已启用的那份配置，当前窗口模式确认目标窗口仍在并重新复制连接信息。 |
| 文件不可访问或输出被拒绝 | 核对输入文件是否位于授权目录。导出前会核验输出目录的最终位置。若系统拒绝核验或无法按文件身份清理，请改用有读写和清理权限的本地授权目录，并选择新文件名。 |
| 图框方案为空、图幅未匹配或识别不确定 | 在 LYPDF 中定义或导入方案，再指定合适的图幅和字段。查看预检原文与读取方向后复核。 |
| 后台模式无法跳页 | 改用当前窗口模式，重新取得该窗口的文档 ID 后调用 `lypdf_navigate_view`。 |

PDF 文字、文件名、图框字段和图像由智能体当作待审阅数据。根据接入客户端和模型服务的设置，工具返回的正文、路径或预览有可能进入对话记录。接入前按图纸权限选择可用目录，并确认客户端的数据处理方式。
