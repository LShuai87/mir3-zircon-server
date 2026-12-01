# 旧移动路径：1024×768 实机基线

- 采样时间：2026-11-30 14:45:37–14:46:07（UTC+08:00）。
- 代码：`0e49111bd8b933cb3db74e74c6ab65daeec32e1c`，Client / Server Debug；仅接入基线计量，未实现按时间计算位移。
- 条件：本机 Windows 控制台会话，Direct3D 9 硬件设备（适配器序号 0），1024×768 窗口，VSync 与 LimitFPS 开启，OfficialV1 UI。
- 方法：隔离的 loopback 服务端和临时测试角色，Map 0，战士在出生点附近的纵向路段往返。测试入口驱动现有 `MapControl.Run`，保留真实客户端主循环、旧移动路径、网络门控与 D3D 绘制。先跑动预热 14 秒，再启用计量。位移观察由 30 ms 定时器采样，单段间隔受该采样粒度影响。
- 位移对账：30.022 秒内观察到 49 次两格位移，零次单格位移、零次其他位移；未切图。该窗口用于确认持续跑动，帧时间统计以 `MovementTrace.log` 的 30.001 秒窗口为准。

| 指标 | 结果 |
| --- | ---: |
| 成功 Present 的相邻间隔数 | 1,800 |
| Present 间隔 P50 | 16.664 ms |
| Present 间隔 P95 | 18.191 ms |
| Present 间隔 P99 | 19.421 ms |
| 地面重建次数 / 频率 | 306 / 10.20 次/秒 |
| 地面重建平均 CPU 耗时 | 0.480 ms |
| 光照重建次数 / 平均 CPU 耗时 | 1,800 / 0.170 ms |

本记录只代表预热后、默认窗口大小的一次旧路径采样。帧间隔不是 GPU 专项计时；纹理重建耗时是客户端调用的 CPU 侧耗时。后续用相同地图、路段、窗口和 VSync 配置对比，按 10% 预算，本次基线对应新路径 P95 上限约 20.01 ms。最大窗口、冷加载与新路径均未测试。

- [原始帧时间汇总](MovementTrace.log)
- [跑动与位移记录](BenchmarkAudit.log)
- 隔离运行目录（含测试入口源码）：E:\workspace\build-evidence\ZirconMovementBaseline-0e8d889f0cf34072a0f17f6a2173e582
- 测试客户端 SHA-256：FB3DF6C78502536F2508D1486B98F17A208C2BF7C0776DE978411677A6B9BFF0
- 客户端 System.db SHA-256：C71D5E308C463DA6FA9BFA325CA7DF0E9460B08BA8129471DCE919FBF0A88919
