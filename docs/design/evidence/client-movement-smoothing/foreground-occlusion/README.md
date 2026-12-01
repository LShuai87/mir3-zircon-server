# 向上与斜上两格跑：段末前景遮挡复验

2026-11-30，Windows / D3D9 适配器 0，1024×768、VSync。基于 `feat/client-movement-smoothing` 的 `87ec705` 加已复验的掉落物和热关闭修复。两个测试构建之间只改 `MapObject.RenderY` 的位移选取。

## 实机结果

起点 `(165,233)`；三个方向的目标均在第 231 行，受控前景在第 232 行。倒数第二张动作图（`FrameIndex=4`）应先画前景、再画角色；最后一张（`FrameIndex=5`）应先画角色、再画前景。全部四组、三个方向的倒数第二张均正确。下面是最后一张的结果：

| 对照 | 角色排序行 | 采样像素 RGB | 三个方向 |
| --- | ---: | --- | --- |
| [修复前，平滑关闭](before-off/BenchmarkAudit.log) | 231 | `0,255,0`（前景） | 3/3 通过 |
| [修复前，平滑开启](before-on/BenchmarkAudit.log) | 233 | `248,0,0`（角色标记） | 3/3 错误 |
| [修复后，平滑开启](after-on/BenchmarkAudit.log) | 231 | `0,255,0`（前景） | 3/3 通过 |
| [修复后，平滑关闭](after-off/BenchmarkAudit.log) | 231 | `0,255,0`（前景） | 3/3 通过 |

修复后开平滑的最后一张采样在段内 **540.4 / 543.0 / 558.3 ms**（正上 / 左上 / 右上），纵向视觉偏移分别仍有 **6 / 6 / 4 px**。遮挡已切换，像素位移仍在插值。修复复用最近一个动画节拍的阶梯偏移判定排序行，不改 `MovingOffSet`、动作帧或发包。

| 最后一张动作图（截取画面，不缩放） | 修复前，平滑开启 | 修复后，平滑开启 |
| --- | --- | --- |
| 正上 | [仍在前景前](before-on/Up-final.png) | [被前景遮挡](after-on/Up-final.png) |
| 左上 | [仍在前景前](before-on/UpLeft-final.png) | [被前景遮挡](after-on/UpLeft-final.png) |
| 右上 | [仍在前景前](before-on/UpRight-final.png) | [被前景遮挡](after-on/UpRight-final.png) |

同目录下的 `*-previous.png` 是对应的倒数第二张动作图。裁剪区域为原画面 `(432,290)` 起的 144×120 像素，取样点是裁剪内 `(72,72)`。

## 方法与边界

- 使用隔离 loopback 服务端和 Map 0，调用客户端真实 `MapControl.Run`，经过真实移动确认。在第 232 行注入一条不透明的绿色 48×96 前景瓦片，走原有 `DrawObjects` 画法。角色绘制后在同一排序行画红色 8×8 标记，采样时只跳过最后的半透明角色叠影，以免它干扰颜色判定。名称、血条不是本次的遮挡判据。
- D3D9 在 `EndScene` 后、`Present` 前复制实际后台缓冲区，两张采完才写 PNG；检查角色排序行和像素颜色。自然节拍未落入采样窗口时重跑该方向，不把漏采算成成功。
- 测试入口、完整截图及隔离运行目录：`E:\workspace\build-evidence\ZirconOcclusionRetest-e7e950b2461d4341add1ddc4d12ed166`。测试客户端 SHA-256：修复前 `278195AECAB72A7368A0B68FAA7B34641E58E3CA51DAA4DF5EEA477727ED2289`；修复后 `621FE62C6358F98033F05BADD9E8D29C201B0EB568F1E17D0C055A3C1F533DB5`。
- 这是受控前景的真实渲染复验，不是自然地图的人工巡检或完整 T8。原图叠影效果、其他角色遮挡、地图边缘及特殊动作仍未在本次实机中验证；不开启默认值。

自动化：不带测试插桩的 Client Debug 构建通过；`Run-SmoothMovementTests.ps1 -Case occlusion` 修复前失败，修复后 18 项通过（含末帧滞后、动画节拍延后而位移先截断至零）；全套移动集成 89 项通过。另通过偏移 93 项、计量 11 项、导航门控 102 项、导航控制器 29 个用例 / 159 个断言、Legacy 与 OfficialV1 自动战斗场景 723 项。
