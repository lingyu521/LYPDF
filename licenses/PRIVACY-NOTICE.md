# LYPDF 本地处理与反馈隐私说明 / Local processing and feedback privacy notice

适用版本 / Release　LYPDF GPLv3 Desktop 1.0.0-beta.3　日期 / Date　2026-12-12
维护者 / Contact: 王凌宇 (Lingyu Wang), 270350257@qq.com, China.

## 中文

桌面核心功能无需登录。软件默认在本地处理 PDF 和 OCR，不自动上传文档或识别结果，不自动发送遥测或崩溃报告给维护者，也不自动联网更新 OCR 引擎或模型。主动访问外部链接、邮件和操作系统本身的联网行为不属于这些本地功能。

在「帮助 → 日志和诊断」中，可预览并逐次确认向 LYPDF 维护者发送所选的 CAD 工作进程异常退出报告。报告正文仅包含预览中的结构化字段，供排查故障。确认后，随机生成的删除凭证随请求头发送，接收方也能看到网络地址。请勿分享凭证。撤回时可在此窗口复制报告编号和删除凭证，打开 https://www.ruiyuzhishu.cn/diagnostics/#delete 后手动提交。若显示「送达状态未知」，服务可能已收到报告，仍请保留编号和凭证。

服务按故障发生时间接收最近 7 天的报告，以服务端时间为准。晚于当前时间超过 5 分钟的报告也无法接收。配套日志服务的保留设置为自接收起 30 天后清理报告，撤回后将报告编号和凭证摘要保留 30 天以阻止重复提交，操作审计保留 180 天。审计可包含报告编号、时间、操作类型与结果。以上基于本版配套服务代码，未核实线上配置和备份留存。如需确认，请在发送前联系维护者。

启用 MCP 并明确授权外部智能体后，工具返回的文字、路径、预览和其他结果可能由智能体或其模型服务商上传、传输或留存。LYPDF 本地处理不等于外部智能体离线；请先核对智能体权限、服务设置及保密要求。可选在线证书验证可能按明确设置访问证书状态服务；外部链接和第三方服务不因此获得自动上传 PDF 的权限。

本机会产生设置、最近文件路径、缩略图、日志、缓存及临时文档副本；对于可恢复的 PDF，LYPDF 还会在本机用户目录记录未保存的批注和书签、源文件路径及校验值，供另存恢复副本使用。恢复记录不会随诊断包导出；操作系统还可能产生转储、交换文件和系统错误报告。日志可能包含文件名、路径或错误上下文，临时副本可能包含文档内容。请根据保密需要管理本地存储；卸载不保证删除全部历史数据，更不提供安全擦除。

「帮助 → 检查更新」使用你的 GitHub 仓库读取令牌请求私有仓库 lingyu521/LYPDF 的发布列表。启动自动检查默认关闭。开启并保存令牌后，各窗口共享检查时间，24 小时内最多自动检查一次。手动检查可单独发起。请求发送至 api.github.com，包含读取令牌、分页参数和更新客户端标识，GitHub 也能收到网络地址。版本比较在本机完成，检查时不附带 PDF、批注、文件路径或日志。令牌受当前 Windows 用户的 DPAPI 保护，可在检查更新窗口关闭自动检查并移除令牌。若需撤销授权，请在 GitHub 账户设置中撤销令牌。点击下载会在浏览器打开发布页。

「关于 → 问题反馈」用浏览器打开 [GitHub Issues](https://github.com/lingyu521/LYPDF/issues)。打开网页不会自动提交问题。主动提交的内容按该仓库的访问权限对有权访问者可见。提交前请隐去项目名、图号、业主信息、文件路径及截图和日志中的敏感内容。

本机恢复记录按最后写入时间保留 14 天。在启动检查、手动恢复或写入时，清理可核验且编辑进程已结束的过期记录。可从帮助菜单手动删除所选记录。清理仅在程序运行且存储可访问时执行。

诊断报告与删除凭证由当前 Windows 用户的 DPAPI 保护。新建且从未尝试发送的记录，自本机文件最后写入超过 30 天后，在启动检查或查看报告时清理。曾尝试发送、已有回执和状态未知的历史记录保留到手动删除，以便撤回。达到 256 份记录后暂停新增磁盘记录，已有记录不因容量不足而被覆盖。若无法写入，每个窗口最多暂存 16 份新报告，关闭窗口后可能丢失。无法保存凭证时不会发送。删除本机记录不会撤回服务端报告，请先保存编号和删除凭证或完成撤回。

反馈自愿，不要求提交原始 PDF。请优先提供去标识的复现步骤、版本、系统信息及必要错误片段。您主动发送邮件时，维护者及邮件服务商会处理邮箱、邮件内容和附件；处理目的限于响应请求、排查问题、必要的安全与法律事务，不将其作为出售资料或无关广告的授权。不得未经权利人许可提交他人敏感数据。

维护者位于中国，邮箱服务可能在中国处理数据。**请勿把安装同意视为跨境传输同意；不要提交需要另行法定传输依据、组织批准或保密安排而尚未完成这些手续的数据。** 如未来增加服务、遥测、账号或云端处理，须在上线前另行说明并依法确定相应处理依据与保护措施。

反馈资料仅在解决请求、履行明确约定或法律义务所需的合理期间内保留；需要长期保存复现材料时，应先去标识或取得适当依据。您可通过上述邮箱请求查询、更正、删除已提交资料或停止可停止的处理；维护者将按适用法律核实身份并处理，法定保留、第三方邮件备份等限制会予以说明。适用地区法律可能赋予投诉或监管救济权利，本说明不予排除。

## English

Help → Check for updates requests the release list of the private lingyu521/LYPDF repository from api.github.com. Automatic startup checks are off by default. When enabled with a saved token, independent windows share one automatic check per 24 hours. You can check manually. GitHub receives the read token, paging parameters, client identifier and network address. Comparison runs locally. This request omits documents, annotations, paths and logs. The token is protected by Windows DPAPI for the current user. Turn off startup checks and remove the token in the update dialog. Revoke it in GitHub settings to cancel the grant. Download opens the release page in your browser.

About → Report an issue opens [GitHub Issues](https://github.com/lingyu521/LYPDF/issues) in a browser. You choose whether to submit. People with repository access can see issues under its visibility rules. Redact project and client names, drawing identifiers, paths, screenshots and logs before posting.

At startup, recovery or checkpoint writes, inactive verified recovery records older than 14 days are pruned. You can also delete a selected recovery record from Help. Cleanup requires running the application and access to local storage.

Windows DPAPI protects local reports and deletion keys for the current Windows user. At startup or review, new reports with no submission attempt are pruned when their local files were last written over 30 days ago. Attempted, delivered and legacy reports with unknown status retain their deletion keys until manual removal. At 256 files, the reader stops creating new records on disk and preserves existing records. If writes fail, each window holds up to 16 new reports in memory. Closing the window may discard these reports. The reader cannot send a report without storing its key. Local removal does not withdraw a server report. Save the ID and key or withdraw the report first.

Core desktop functions do not require an account. Default PDF/OCR operations are local. This build does not automatically upload documents or OCR results, send telemetry/crash reports to the maintainer, or download engine/model updates. External links, email and Windows' own reporting operate separately.

In Help → Logs and diagnostics, you can preview and individually confirm sending a selected CAD worker exit report to the LYPDF maintainer for troubleshooting. The body contains only the structured fields shown in the preview. On confirmation, a random deletion key is sent in a request header. The recipient also sees the network address. Keep the key private. To withdraw a report, copy its ID and key in this window and submit them manually at https://www.ruiyuzhishu.cn/diagnostics/#delete. If delivery is unknown, keep both values because the report may have reached the service.

The service checks the time of the failure against its clock. It accepts reports up to 7 days old or at most 5 minutes ahead of that clock. The companion service code schedules cleanup of reports after 30 days from receipt. After withdrawal, the service retains the report ID and a key digest for 30 days to prevent duplicate submissions. Audit entries can include the report ID, time, action and outcome, and are retained for 180 days. Live settings and backup retention have not been verified. Contact the maintainer before sending if you need confirmation.

When you enable MCP and authorize an external agent, returned text, paths, previews and tool results may be transmitted or retained by that agent or its model/service provider. Local LYPDF processing does not guarantee the external agent is offline; review its permissions, service settings and confidentiality requirements. Optional online certificate verification may contact certificate-status services according to explicit settings. This does not authorize automatic PDF uploads to those services.

Local preferences, recent paths, thumbnails, logs, caches and temporary document copies may contain paths or content. For eligible PDFs, LYPDF keeps unsaved annotations and bookmarks, the source path and a checksum in the local user profile so a new recovered copy can be saved. Recovery records are excluded from diagnostic exports. Windows may create paging files, dumps and system reports. Manage device storage according to your confidentiality requirements. Uninstallation is not secure erasure and need not remove every historical copy.

Feedback is voluntary; original PDFs are not required. Prefer de-identified steps, version/system details and minimal error excerpts. If you send email, the maintainer and email provider process your address, message and attachments for responding, diagnosis and necessary security/legal purposes. This is not authorization to sell data or send unrelated advertising. Do not submit sensitive third-party material without authority.

The maintainer is in China; the email provider may process feedback there. **Installing this software is not consent to an international data transfer. Do not send data requiring uncompleted legal transfer safeguards, organizational approval or confidentiality arrangements.** New cloud/account/telemetry features would require an appropriate separate notice and lawful processing arrangements before launch.

Feedback is retained only as reasonably needed for the request, express commitments or legal obligations. Long-term reproduction material should be de-identified or have another appropriate basis. Contact the above email to request access, correction, deletion or cessation of processing where applicable. Requests are handled under applicable law with appropriate identity checks; legal-retention and third-party backup limitations will be explained. Mandatory privacy, complaint and regulatory rights are preserved.
