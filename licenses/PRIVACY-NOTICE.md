# LYPDF 本地处理与反馈隐私说明 / Local processing and feedback privacy notice

适用版本 / Release　GPLv3 Desktop 0.3.0-alpha.56（`gpl-desktop`）及选用本说明的后续版本。日期 / Date　2026-12-02.
维护者 / Contact: 王凌宇 (Lingyu Wang), 270350257@qq.com, China.

## 中文

桌面核心功能无需登录。软件默认在本地处理 PDF 和 OCR，不自动上传文档或识别结果，不自动发送遥测或崩溃报告给维护者，也不自动联网更新 OCR 引擎或模型。主动访问外部链接、邮件和操作系统本身的联网行为不属于这些本地功能。

在「帮助 → 日志和诊断」中，可预览并逐次确认向 LYPDF 维护者发送所选的 CAD 工作进程异常退出报告。报告仅包含预览中显示的结构化字段，供排查故障。报告编号和独立删除凭证用于撤回报告，凭证与待发正文保存在当前 Windows 用户保护的本地记录中。可从 https://www.ruiyuzhishu.cn/diagnostics/#delete 使用该凭证删除报告。请勿分享删除凭证。

启用 MCP 并明确授权外部智能体后，工具返回的文字、路径、预览和其他结果可能由智能体或其模型服务商上传、传输或留存。LYPDF 本地处理不等于外部智能体离线；请先核对智能体权限、服务设置及保密要求。可选在线证书验证可能按明确设置访问证书状态服务；外部链接和第三方服务不因此获得自动上传 PDF 的权限。

本机会产生设置、最近文件路径、缩略图、日志、缓存及临时文档副本；对于可恢复的 PDF，LYPDF 还会在本机用户目录记录未保存的批注和书签、源文件路径及校验值，供另存恢复副本使用。恢复记录不会随诊断包导出；操作系统还可能产生转储、交换文件和系统错误报告。日志可能包含文件名、路径或错误上下文，临时副本可能包含文档内容。请根据保密需要管理本地存储；卸载不保证删除全部历史数据，更不提供安全擦除。

反馈自愿，不要求提交原始 PDF。请优先提供去标识的复现步骤、版本、系统信息及必要错误片段。您主动发送邮件时，维护者及邮件服务商会处理邮箱、邮件内容和附件；处理目的限于响应请求、排查问题、必要的安全与法律事务，不将其作为出售资料或无关广告的授权。不得未经权利人许可提交他人敏感数据。

维护者位于中国，邮箱服务可能在中国处理数据。**请勿把安装同意视为跨境传输同意；不要提交需要另行法定传输依据、组织批准或保密安排而尚未完成这些手续的数据。** 如未来增加服务、遥测、账号或云端处理，须在上线前另行说明并依法确定相应处理依据与保护措施。

反馈资料仅在解决请求、履行明确约定或法律义务所需的合理期间内保留；需要长期保存复现材料时，应先去标识或取得适当依据。您可通过上述邮箱请求查询、更正、删除已提交资料或停止可停止的处理；维护者将按适用法律核实身份并处理，法定保留、第三方邮件备份等限制会予以说明。适用地区法律可能赋予投诉或监管救济权利，本说明不予排除。

## English

Core desktop functions do not require an account. Default PDF/OCR operations are local. This build does not automatically upload documents or OCR results, send telemetry/crash reports to the maintainer, or download engine/model updates. External links, email and Windows' own reporting operate separately.

In Help → Logs and diagnostics, you can preview and individually confirm sending a selected CAD worker exit report to the LYPDF maintainer for troubleshooting. The report contains only the structured fields shown in the preview. Its ID and separate deletion key let you remove the report. The key and pending body are protected in the current Windows account. Use https://www.ruiyuzhishu.cn/diagnostics/#delete to delete a report. Keep the deletion key private.

When you enable MCP and authorize an external agent, returned text, paths, previews and tool results may be transmitted or retained by that agent or its model/service provider. Local LYPDF processing does not guarantee the external agent is offline; review its permissions, service settings and confidentiality requirements. Optional online certificate verification may contact certificate-status services according to explicit settings. This does not authorize automatic PDF uploads to those services.

Local preferences, recent paths, thumbnails, logs, caches and temporary document copies may contain paths or content. For eligible PDFs, LYPDF keeps unsaved annotations and bookmarks, the source path and a checksum in the local user profile so a new recovered copy can be saved. Recovery records are excluded from diagnostic exports. Windows may create paging files, dumps and system reports. Manage device storage according to your confidentiality requirements. Uninstallation is not secure erasure and need not remove every historical copy.

Feedback is voluntary; original PDFs are not required. Prefer de-identified steps, version/system details and minimal error excerpts. If you send email, the maintainer and email provider process your address, message and attachments for responding, diagnosis and necessary security/legal purposes. This is not authorization to sell data or send unrelated advertising. Do not submit sensitive third-party material without authority.

The maintainer is in China; the email provider may process feedback there. **Installing this software is not consent to an international data transfer. Do not send data requiring uncompleted legal transfer safeguards, organizational approval or confidentiality arrangements.** New cloud/account/telemetry features would require an appropriate separate notice and lawful processing arrangements before launch.

Feedback is retained only as reasonably needed for the request, express commitments or legal obligations. Long-term reproduction material should be de-identified or have another appropriate basis. Contact the above email to request access, correction, deletion or cessation of processing where applicable. Requests are handled under applicable law with appropriate identity checks; legal-retention and third-party backup limitations will be explained. Mandatory privacy, complaint and regulatory rights are preserved.
