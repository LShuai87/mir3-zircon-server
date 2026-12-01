# 右键连续跑：段末停顿复测

2026-11-30，当前 `feat/client-movement-smoothing`（`87ec705` 加命中、热开关和遮挡修复），1024×768、VSync、D3D9、隔离 loopback Map 0。使用同一测试构建开关各跑 20 段：设置持续右键与鼠标位置，由真实 `MapControl.ProcessInput` 触发，沿五段直线上跑、五段下跑往返两次。保留服务器移动确认。之前 30 秒性能 A/B 直接调用 `MapControl.Run`，跳过了输入的 `MoveFrame` 限制，不能用于排除这类段末停顿。

| 平滑 | 成功 Present 的移动帧 | 段起点间隔 min/中位/max (ms) | 段末像素保持 min/中位/max (ms) | Present P95 (ms) |
| --- | ---: | --- | --- | ---: |
| 关 | 748 | 634.6 / 651.3 / 666.2 | 99.8 / 115.2 / 122.7 | 17.95 |
| 开 | 749 | 647.6 / 650.7 / 682.3 | 31.0 / 50.0 / 69.4 | 18.40 |

统计 19 次段交界：用 `worldY = CurrentLocation.Y × 32 + MovingOffSet.Y` 找到一段最后一次像素变化，以该次 Present 到下一段第一帧的间隔作为保持时长（平滑路径下一段第一帧自身仍可能在原处）。每个交界都至少有一帧满足本地动作、移动和服务端确认三个门控，但 `MoveFrame=False`；在本次样本内没有本地门控到期后仍因等待确认而阻止启动的帧。开启平滑时最长单帧间隔为 25.4 ms，本次约 50 ms 的周期性停住并不是一张画面卡了 50 ms，而是多张成功呈现的画面里镜头已到终点。

代码原因：`GameScene.Process` 用观测到的当前帧时间加 100 ms 安排下次 `MoveFrame`，右键 `MapControl.ProcessInput` 仍只在 `MoveFrame` 调用 `Run`。插值的 600 ms 和实际下一次输入节拍不是同一时间。本次仅定位，不改移动时序或发包，测试包也未替换。

- [关闭：逐帧](1024-off/Frames.csv) · [运行记录](1024-off/BenchmarkAudit.log)
- [开启：逐帧](1024-on/Frames.csv) · [运行记录](1024-on/BenchmarkAudit.log)
- 复验入口：`E:\workspace\build-evidence\ZirconCompanionMotion-76568c87c0d1411285ef63a0a175396e` 内的 `Run-RightClick.ps1`，本次不读取用户角色库。树木闪烁尚未定位，现有前景受控夹具验证的是角色与遮挡的画序，不是原生树瓦片。
