# LYPDF SVG 图标库

本批按最终候选接入19项，默认线宽1.5。未点名命令和选择/抓手/鼠标指针保持原样。

- `../../Icons/`：软件直接加载的完整SVG资源，不用位图替代源文件。
- `variants/`：本批19项的五档线宽，共95个SVG。切换其他线宽时按manifest逐个key替换，不整目录覆盖。
- `upstream/`：实际采用的16个Lucide上游原图；固定提交为 `20aef31db93fe4d9f398dbb15b120d99c48eef95`。
- `source/provided/`：用户提供的5个SVG几何；组合方式记录在manifest。
- `source/current/`、`source/measurement-bodies/`：测量图标的原始图形及拆出的主图案。
- `previous/`：本批接入前完整的51个SVG，保留供维护和回退。不要覆盖这个历史目录。
- `manifest.json`：19个命令与运行时资源key、选择线宽、修改说明、来源位置、各文件SHA-256；198项保持和2项指针资源锁定记录。
- `licenses/`：Lucide ISC及其中Feather派生项MIT完整原文，以及项目Apache-2.0原文。各资源保留各自许可。

上游：https://github.com/lucide-icons/lucide

源档案通过Git属性保留原始字节；运行时SVG统一LF，指针与未选资源比较时仅统一行尾，避免Windows签出换行被误判为图形变更。原档案的逐文件SHA-256仍为原始字节哈希。

修改包括组合、镜像、等比缩放、透明避让及将标尺移至底部。原图和五档SVG均随程序离线保留；关于内“第三方许可与版权”可查看完整许可。库清单记录的是开发时来源，运行时图标读取仍以 `Resources/Icons/{Key}.svg` 为准。修改源后重新生成对应资源并核对清单，不手工修改SVG哈希。

审阅页和完整设计备选保留在源码 `docs/design/`；接入脚本为 `tools/icon_system/install_final_candidate.py`。程序图标、PDF文件关联图标与实际鼠标光标不属于本次替换范围。
