# beta.10 签章输出与原生解析复核

沿用[签章显示基线](beta9-signature-display.md)的权限与位置检查，补充 [ADR-0002](../adr/0002-lypdfium-native-engine.md) 的批量接口和输出验证。实测范围见 [R017](../evidence/R017.md)。

1. 对比活动路径、构建锁及八份 DLL 摘要。用 `python -B native/tests/validate_engine_paths.py --baseline <旧库目录> --runtime <新库目录>` 对照旧库和新库。
2. 用 `python -B scripts/test-signature-output.py <候选目录> <新证据目录>` 运行输出检查。保留 result.json 中的实际文件摘要，比较两种线宽的 PNG、打印前后的屏显与打印意图。半透明章面取色和面积同时检查漏画与重复叠加。内存设备不验证驱动和纸面色差。
3. 用签署图纸副本核对位置、原件保护和预览，避免仅按整页红色总量判断。屏幕和打印可能因显示标志不同而各有取舍。
