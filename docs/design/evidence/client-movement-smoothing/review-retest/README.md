# PR 评审修复：掉落物命中与热关闭复验

- 时间：2026-11-30（UTC+08:00）。基于 `feat/client-movement-smoothing` 的 `87ec705` 加本次修复；客户端 Debug，Windows / D3D9 适配器 0，1024×768、VSync、OfficialV1。
- 实机方法：隔离 loopback 服务端，Map 0，沿已对账的两格跑路线驱动真实 `MapControl.Run`。通过客户端真实 `S.ObjectItem` 处理器注入两个相邻的金币掉落用于测试（没有拾取或物品同步测试），使用真实 16×10 地面金币贴图。在成功 Present 后检查命中、动作帧与计量对象；没有使用截图或人工目测作为证据。

| 复验项 | 修复前证据 | 修复后实机 |
| --- | --- | --- |
| 掉落物跨格命中 | 针对原客户端的集成用例：精灵中心跨格时返回了鼠标逻辑格的相邻掉落。 | 光标 `(442,331)` 命中从 `(165,221)` 绘制的金币 `500000`，当前 `MovingOffSet.X=-39`，鼠标用于发移动指令的逻辑格仍是 `(166,221)`。 |
| 热关闭 `SmoothMovement` | 原客户端集成用例：上一节拍处于动作帧 4，550 ms 非节拍关闭，位移提前归零。 | 实际跑步段 508.3 ms 发出关闭请求；523.8 ms 显示帧不是 `MoveFrame`，位移恢复 `-16 px` 且 `FrameIndex` 与 `DrawFrame` 不变。 |
| 热关闭／重开 `MovementTrace` | 真实渲染中仅替换为修复前计量代码：禁用后 trace 仍活跃，重开还是同一窗口，两个应独立的窗口均未生成。该日志的重建计数受旧缺陷污染，不可用于性能分析。 | 关闭后的首帧不再持有 trace；重开同场景得到新窗口。两次分别记录 9 个成功 Present 间隔、9 次地面和 9 次光照重建，关闭期间未混入。 |

自动化：Client Debug 构建；移动集成 71 checks（含掉落跨格、透明像素、同格堆叠、角色精灵优先、热关、动作换段和复位）；偏移 93；计量 11；导航门控 102；导航控制器 29 测试 / 159 断言；Legacy 与 OfficialV1 自动战斗场景 723 checks。

- [修复后 D3D 复验](after/BenchmarkAudit.log) · [独立计量窗口](after/MovementTrace.log)
- [计量修复前对照](before-trace-fix/BenchmarkAudit.log) · [受污染旧计量窗口](before-trace-fix/MovementTrace.log)
- 实机测试客户端 SHA-256：`C9BC3CACB8639E10BF94802E9A8E8964DD7D4EE46576C429E6DBEEDA2AA5237E`；隔离构建和测试入口：`E:\workspace\build-evidence\ZirconMovementRetest-a234bb872b3e40d8a9dc14fd144d008f`。

本记录只覆盖针对性修复，不是新的 30 秒性能 A/B，也不替代完整 T8。段末 `RenderY` 前景遮挡、实际 Ctrl 详情交互、宠物和同向对象、跨图及观战等仍待单项验收；两开关保持默认关闭。
