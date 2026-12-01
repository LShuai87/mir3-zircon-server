# 连续两格跑段末停顿：修复后实机复验

2026-11-30，`feat/client-movement-smoothing`（`87ec705` 加工作区修复），Windows 实际 D3D9 客户端、1024×768、VSync、隔离 loopback 服务端 Map 0。使用真实 `MapControl.ProcessInput`，夹具只模拟持续右键或开启内置自动跑和指定鼠标方向，在成功 `Present` 后采样。每组跑 20 段：先上跑五段、再下跑五段，往返两次。四组均完成 20 段预期的两格位移。没有替换用户测试包，也没有用用户角色库。

| 输入 / 平滑 | 成功 Present 的移动帧 | 段起点间隔 min / 中位 / max (ms) | 段末像素保持 min / 中位 / max (ms) | 非节拍起步 |
| --- | ---: | --- | --- | ---: |
| [右键 / 开，修复前](../right-click-cadence/README.md) | 749 | 647.6 / 650.7 / 682.3 | 31.0 / 50.0 / 69.4 | 0/20 |
| 右键 / 开，修复后 | 692 | 599.5 / 600.3 / 617.2 | 15.4 / 16.7 / 18.7 | 16/20 |
| [右键 / 关，修复前](../right-click-cadence/README.md) | 748 | 634.6 / 651.3 / 666.2 | 99.8 / 115.2 / 122.7 | 0/20 |
| 右键 / 关，修复后 | 747 | 648.0 / 650.8 / 668.0 | 99.4 / 115.9 / 118.1 | 0/20 |
| 内置自动跑 / 开，修复后 | 691 | 599.1 / 600.2 / 618.2 | 16.2 / 16.7 / 19.2 | 17/20 |
| 内置自动跑 / 关，修复后 | 755 | 648.9 / 664.2 / 709.5 | 97.0 / 113.8 / 124.2 | 0/20 |

口径与修复前一致：以 `worldY = CurrentLocation.Y × 32 + MovingOffSet.Y` 计算每段最后一次像素变化，到下一段首帧 `Present` 的间隔为「段末像素保持」。这不是单帧耗时，也不要求下一段首帧已经离开上一段终点。计时用实际 Present 时间，非游戏逻辑时间；个别略低于 600 ms 的读数不代表提前发包。

开启平滑的两组中，所有非节拍首帧的动作图均为第 0 帧；右键段末指标降到约一帧，关闭开关仍只在节拍起步。loopback 样本未出现本地冷却到期而确认未到的帧，不能用本次实机结果推断高延迟体验。新增回归分别验证确认未到、动作或移动冷却未到、跑步冷却、超重、动作排队及两格中的任一格阻挡时，不启用非节拍接续；继续使用 `TryAttemptAction`，未修改 `UserObject` 提交门控或服务端代码。

- 右键修复后：[开逐帧](cadence-after-1024-on/Frames.csv) · [开日志](cadence-after-1024-on/BenchmarkAudit.log) · [关逐帧](cadence-after-1024-off/Frames.csv) · [关日志](cadence-after-1024-off/BenchmarkAudit.log)
- 内置自动跑：[开逐帧](cadence-autorun-1024-on/Frames.csv) · [开日志](cadence-autorun-1024-on/BenchmarkAudit.log) · [关逐帧](cadence-autorun-1024-off/Frames.csv) · [关日志](cadence-autorun-1024-off/BenchmarkAudit.log)
- 本机复验夹具：`E:\workspace\build-evidence\ZirconCompanionMotion-76568c87c0d1411285ef63a0a175396e` 内 `Run-CadenceAfter.ps1`、`Run-CadenceAutoRun.ps1` 与对应 `Harness.targets`、`CadenceAutoRun.targets`。

这是连续跑专项复验，不是完整 T8。用户补充：闪烁的是地图中树的影子，不是树身；同一棵树关闭 `SmoothMovement` 后不闪。本次只验收连续跑，该阴影问题尚未定位，`SmoothMovement` 保持默认关闭。
