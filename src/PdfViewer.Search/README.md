# 本机 PDF 快速搜索

面向 Windows x64，独立于阅读引擎和桌面控件。宿主首次打开搜索窗才创建 SearchSession 并调用 Show。收起调用 Hide，退出时取消事件订阅并 DisposeAsync。查询按页返回，默认 128 行。按查询代次和 Revision 丢弃旧页，选中行按完整路径 LocateAsync，打开前把原 Hit 交给 CheckAsync。Cloud 需使用者明确确认，其他非 Ready 结果保留搜索现场。

## 排序与复核

- SearchAsync、LocateAsync 使用同一跨卷次序。order 为 -1 相关性、0 名称、1 大小、2 目录、3 修改时间，reverse 控制手动降序。同一时间按名称、目录确定次序。显示用 LastWriteTimeUtc 转本地时间，保留 100 ns UTC ticks 原值复核。
- 完整枚举和增量均从目录项获取修改时间与卷内 64 位文件标识。无法取得标识时 FileId 为 0。未取得时间时 LastWriteTimeUtc 为空，禁止直开。只有打开前主动复核选中项时才请求读取权限，不读正文。先验证卷、索引中的原行、父目录、同一文件句柄上的大小、时间、状态和已知标识。远端占位只核属性。
- CheckAsync 和 OpenReadAsync 对未取得可靠文件标识的项拒绝直开。宿主保留原 Hit、筛选及查询代次，读前和读后核对，过期即重选。OpenReadAsync 复核原行和当前卷，再按同一只读句柄核对卷 GUID、最终路径、文件标识、状态、时间及大小，只共享读。返回流由调用方在生成阅读快照期间持有并释放，不再重开路径。只有用户明确确认过的同一云端项才可请求读取。标识复用、取得句柄前原文件就地改写后恢复大小和时间等情况仍有局限。

## 会话筛选与高亮

- GetDrivesAsync 按需列举本机卷。SearchFilter 中的盘符、含子目录的本地文件夹、起止本地日期、仅文件名与仅本地可用条件取交集。SearchAsync、LocateAsync、CheckAsync 和 OpenReadAsync 使用同一份条件。路径比较按目录组件，日期从本地起日零点至止日次日零点前，独立换算 UTC。日期未知时不参与时间筛选。本地可用包含已同步项，打开时另核权限。
- 原生检索先按元数据筛选，统一计算总数、相关性、显式次序及定位，再返回当前页。模糊图号按完整边界优先，分隔符变化仍可命中，数字延长的名称靠后。SearchHighlighter 与查询共用语法、拼音和模糊投影，按可见项返回名称与目录的原文 UTF-16 范围，排除词不高亮。查询词与筛选条件不写入清单。沿用 R040 的 v2 索引。

## 构建与数据

从仓库根运行 `dotnet build src/PdfViewer.Search/PdfViewer.Search.csproj -c Release`。无需新增 NuGet 包。MSBuild 用 Windows PowerShell 调用 [原生构建](native/build.ps1)，从 Visual Studio 的 vswhere 选择 x64 MSVC 与已装 Windows SDK，以 C17 和静态运行库生成 LYPDF.Search.Native.dll。项目引用会把它与 licenses/Unicode-LICENSE.txt 传到宿主输出。原生入口见 [头文件](native/pdf_index.h)，ABI 7，pdf_highlight 为逐行定位命中范围的无状态入口，pdf_locate 是同一归并次序上的附加定位入口。禁止并发访问同一个原生索引。托管类库串行查询和替换，单卷构建可在锁外进行。

[首字母表](data/initials.bin) 来自 [Unicode 17.0.0 Unihan](https://www.unicode.org/Public/17.0.0/ucd/Unihan.zip) 中 Unihan_Readings.txt 的 kMandarin 字段，按码位索引。随附 [Unicode License v3](data/Unicode-LICENSE.txt)。离线复建使用 `python -B src/PdfViewer.Search/data/make_initials.py <本地的Unihan.zip>`，输入摘要由脚本检查。输出 SHA-256 为 `1CB49C3F2A7C18F345EC961E95580107D90BA529F70F9A116D51F5E5337336C3`。工程多音词见 [Initials.cs](Initials.cs)。运行和普通编译不需要 Python 或下载数据。

## 范围与持久化

- 仅本机已挂载的固定盘与可移动盘。读取目录项和必要的属性，不按正文或可打开性筛除文件。普通令牌下按设备限流。各枚举线程在同步作用域设置并恢复占位文件可见性，无法安全识别时停止该范围。已知云端条目只返回状态，不在后台下载。
- 默认缓存位于当前用户 LocalAppData 下的 LYPDF/PdfSearch/v2。每卷 PDF3 清单和 USN4 检查点均由当前用户 DPAPI 保护。检查点另绑定清单密文摘要和卷身份。文件分开原子替换，配对失败仅补扫相应卷。无可读变更日志的卷保留整卷校对。待核路径和约 24 小时降频的受限编号分列。F5 可立即复查。
- 旧目录及 PDF1、PDF2 快照保留原状。v2 首次重建，不导入旧记录。.lypdf-search-v1 是同名独占标记，内容为 PDF3，与空标记的旧目录隔离。多卷已有快照最多同时恢复两卷，任一待加载清单超过 12 MiB 时串行。仅在已申请的会话中运行。
- 当前用户专用目录内的独占标记句柄协调写入。等待窗口只读取已提交清单，接管先监听、再恢复及校对、最后重放通知。清除与更新互斥，清除标记阻止其他窗口立即自动重建。手动校对可恢复建库。闲置五分钟释放索引，不触发全进程强制垃圾回收。
- SearchSnapshots.Load 仅供本机读取已提交清单，结果含完整路径，不能写入公开日志。模块不保存查询和打开记录。回退时由宿主移除入口、引用与随包组件即可，索引与文档、恢复记录和阅读偏好互相独立。
