# 客户端角色移动与地图滚动平滑优化设计

- 日期：2026-11-30（第 2 版，按评审意见修订）
- 状态：首版按可选功能交付。专项实机记录与默认值策略见[编码计划 T8](client-movement-smoothing-implementation-plan.md#t8-实机验收)；未覆盖场景不作为默认开启依据。
- 现象：屏幕上的地面和路边物体一起顿挫，普通跑步比走路更明显。首版目标是平滑本地角色移动引起的镜头滚动，并避免由此让同向移动的周边对象出现新的相对抖动；不是提高动作图的播放帧数。

## 1. 问题定位

| 源码 | 当前行为 | 对画面的影响 |
| --- | --- | --- |
| [`FrameSet.Players`](../../Library/FrameSet.cs#L48)、[`PlayerObject.SetAnimation`](../../Client/Models/PlayerObject.cs#L444) | 普通走路、跑步均为 6 张动作图，每张 100 ms；普通移动按距离选走、跑。 | 动作图约每 100 ms 换一次，6 帧合计 600 ms；它和显示器刷新率不是一回事。 |
| [`GameScene.Process`](../../Client/Scenes/GameScene.cs#L1036)、[`MapObject.UpdateFrame`](../../Client/Models/MapObject.cs#L458) | `MoveFrame` 约每 100 ms 触发一次；Moving/Pushed 在其余循环提前返回。`MovingOffSet = D × (6 − (frame + 1)) / 6`，用动作帧号而不是实际经过时间计算，最后对齐到偶数像素。 | 渲染可以更频繁，但屏幕位移仍按 100 ms 分段。按此公式，第 0 帧已走 1/6，第 5 帧已到终点，即 500 ms 走完、终点停 100 ms。 |
| [`MapControl` 格子尺寸](../../Client/Scenes/Views/MapControl.cs#L147)、[`MapControl.Run`](../../Client/Scenes/Views/MapControl.cs#L874) | 格子为 48×32 像素，普通步行一格、空路普通跑步两格。 | 横向每次跳 8 像素（走）或 16 像素（跑），跑步更明显。 |
| [`MapObject.Process`](../../Client/Models/MapObject.cs#L322)、[`MapControl.DrawObjects`](../../Client/Scenes/Views/MapControl.cs#L287)、[`MapControl.Floor`](../../Client/Scenes/Views/MapControl.cs#L1203) | 非本地对象按 `MovingOffSet − User.MovingOffSet` 绘制；地图物件和地面按 `格差 × 格尺寸 − User.MovingOffSet` 绘制。 | 地面和路边物体随本地角色一起跳。同向移动的宠物、怪物和本地角色同相位跳，相减后在屏幕上看起来是平的。 |
| [`UserObject.TryAttemptAction`](../../Client/Models/UserObject.cs#L418) | 本地移动通过门控后直接 `SetAction`（不进 `ActionQueue`），`SetFrame` 记录 `FrameStart = CEnvir.Now`，`NextActionTime = FrameStart + Σ Delays`。远端移动经 `ActionQueue`，在 `MoveFrame` 时才 `DoNextAction`；队列积压时 `GetFrame` 按双倍速度推进。 | 本地移动段的真实起点就是 `FrameStart`，下一段最早在 `FrameStart + 600 ms` 被接受；旧版右键等实际输入仍受 `MoveFrame` 限制。 |

渲染管线现状（影响 §3.3 的方案选择）：

| 源码 | 现状 |
| --- | --- |
| [`MapControl.Draw`](../../Client/Scenes/Views/MapControl.cs#L271) | `CreateTexture()` 已被注释掉，每帧直接 `DrawControl()`。因此 [`MapObject.MovingOffSetChanged`](../../Client/Models/MapObject.cs#L3935) 中的 `MapControl.TextureValid = false` 实际无代价，不存在需要缓存的「场景合成纹理」。 |
| [`Light.CheckTexture`](../../Client/Scenes/Views/MapControl.cs#L1309) | 无条件 `CreateTexture()`，光照本来就每帧重建，镜头逐帧变化不增加这部分开销。 |
| [`Floor`](../../Client/Scenes/Views/MapControl.cs#L1203)（`FLayer`） | 唯一真正的缓存。[`UserObject.LocationChanged`](../../Client/Models/UserObject.cs#L383) 和 [`UserObject.MovingOffSetChanged`](../../Client/Models/UserObject.cs#L698) 使其失效；移动中已经每 100 ms 重建一次可见范围（约 `(2·OffSetX+9) × (2·OffSetY+9)` 格，两轮循环）。 |
| [`CEnvir.UpdateGame`](../../Client/Envir/CEnvir.cs#L154) | 每帧开头采样一次 `Now = Time.Now`（单调 `Stopwatch`），同一帧内所有对象读到相同时间。 |

**结论：** 优先解除「位移跟着动作帧走」的耦合，本地和远端普通移动都改为按时间计算。补动作图能改善腿部姿势，但不应是修复滚动顿挫的前置条件。地面缓存先按「每帧重建」实现并测量，不预设需要更复杂的缓存。运行时的 GPU、贴图加载和网络等待仍可能造成额外卡顿，需用帧时间与移动事件分开验证。

## 2. 首版范围和约束

- **做：**
  - 本地角色的普通步行、跑步和相机跟随。
  - 远端对象（其他玩家、怪物、宠物、NPC）普通 Moving 的屏幕位移改为按时间计算，避免它们相对平滑镜头出现 100 ms 一跳的新抖动。
  - 地面、地图前景、其他对象、光照、名称与世界特效在同一帧使用相同的整数镜头坐标。本地角色继续以现有位置居中显示。
- **保留：** 原动作图、换图节奏、脚步声、格坐标和碰撞判定、`ActionQueue` 行为（含远端积压时的双倍速度追赶）、`C.Move` 原提交入口和服务端校验、行走距离、600 ms 常规移动间隔和 `ServerTime` 确认门控。除开启平滑的本地普通两格跑接续外，输入和动作仍等原 `MoveFrame` 节拍；不缩短移动或动作冷却。
- **暂不做：** 不补画帧；不改骑乘、潜行、击退（Pushed）或技能冲刺的专用动作算法。它们沿用旧的按帧位移，但进出普通移动时要正确切换，不能残留上一段镜头偏移；异常位移也不能跨格补动。
- **观战模式：** `GameScene.Observer` 下被跟随的 `User` 由服务端驱动，走远端路径（经 `ActionQueue`，可能双倍速度）。镜头仍取 `User` 的显示位置，按远端公式计算即可，需在验收中覆盖。

移动逻辑边界见 [`UserObject.TryAttemptAction`](../../Client/Models/UserObject.cs#L418)、[`C.Move` 发送点](../../Client/Models/UserObject.cs#L597) 与 [`Globals.MoveTime`](../../Library/Globals.cs#L393)。

## 3. 实现方案

### 3.1 按时间计算移动位移

不改变 `CurrentLocation` 和格坐标。普通 Moving 时，`MovingOffSet` 直接改为按时间计算，不新增字段。`MovingOffSet` 只在渲染路径读取（绘制位置、`RenderY`、`MapControl` 各图层、特效和投射物），没有逻辑或网络代码依赖它，所有绘制点因此同时切到新位移：

```text
起点      = SetFrame 记录的 FrameStart（本地：TryAttemptAction 内的 SetAction；远端：DoNextAction 内的 SetAction）
时长      = Σ CurrentFrame.Delays        // 不写死 Globals.MoveTime，帧数或帧间隔变化时自动对齐
elapsed   = CEnvir.Now − FrameStart；远端在 GetFrame 判定为双倍速度时 elapsed ×= 2（与 GetFrame 同一条件）
progress  = clamp(elapsed / 时长, 0, 1)
offset    = −方向单位向量 × (CellWidth, CellHeight) × MoveDistance × (1 − progress)
Reversed  = 与现有 UpdateFrame 相同，结果取反
```

- `CurrentLocation` 在 `SetAction` 时已经是目标格，`offset` 从「回到起点格」线性收敛到 0，和旧公式同号同含义，只是不再按帧量化。
- 这段计算每帧都执行，不受 `MoveFrame` 门控。`DoNextAction` 和后续换图仍等 `MoveFrame`；本地普通跑在非节拍帧开始时，立即显示新方向的第 0 帧。
- 首版使用线性插值，不做缓入缓出。旧路径实际是 500 ms 走完再停 100 ms，新路径在 600 ms 内匀速，每段前半程略慢，实测比较时不要误判为变慢。
- 不再做偶数像素对齐。每个对象每帧向零截断取整一次（与旧代码的 `(int)` 强转一致，保证段末收敛到 0），结果仍是整数 `Point`。
- **本地连续跑：** 旧的输入分支在动作、移动和确认门控都放行时，仍可能多等一次 `MoveFrame`（[修复前实测](evidence/client-movement-smoothing/right-click-cadence/README.md)）。开启平滑后，持续右键和内置自动跑已在普通两格跑中、所有原门控满足、下一段两格均可达时通过原 `TryAttemptAction` 提交，不再多等节拍。首段、走路、转身、障碍降级、骑乘、潜行、寻路和自动战斗不启用该例外。若确认晚到或冷却未结束，仍等待，不外推。[修复后 D3D 复验](evidence/client-movement-smoothing/run-cadence-fix/README.md)中，右键段起点间隔中位从 650.7 ms 降到 600.3 ms。
- **远端双倍速度：** 队列积压时 `doubleSpeed` 可能在段中途翻转，`progress` 会出现一次跳变，与现有动作图追赶行为一致，首版接受。
- **重置：** 正常一致的自移动确认不得重启插值。服务端拒绝或坐标/方向纠正、换图、传送、重建场景时，当前动作切换（`SetAction`/`SetFrame`）会让非 Moving 动作的显示偏移归零；需确认这些路径都经过 `SetFrame` 或显式清零。击退、技能冲刺、死亡等交回原行为，不用普通插值覆盖强制位移。参考 [`CConnection.UserLocation`](../../Client/Envir/CConnection.cs#L817)、[`CConnection.ObjectMove/ObjectPushed`](../../Client/Envir/CConnection.cs#L992) 和 [`GameScene.Displacement`](../../Client/Scenes/GameScene.cs#L3507)。
- **非普通 Moving 的动作**（Pushed、骑乘、潜行、冲刺等）：`MovingOffSet` 沿用旧的按帧计算。开发开关关闭时，普通 Moving 也走旧计算。

### 3.2 全部世界图层共用一份整数镜头坐标

每帧在对象 `Process`（含 `UpdateFrame`）之后、`MapControl` 绘制之前确定一次镜头：

```text
CameraOffSet = User.MovingOffSet              // 已在 §3.1 取整，整数 Point
对象屏幕偏移 = ob.MovingOffSet − CameraOffSet  // 本地角色恒为 0
```

- 当前 `MapObject.Process` 在对象循环内交错执行 `UpdateFrame` 与 `DrawX/DrawY` 计算，`User` 不一定最先处理，循环里先算的对象会读到上一帧的 `User` 偏移。实施时把 `DrawX/DrawY` 的镜头减项挪到统一阶段（如 `GameScene.Process` 对象循环之后），或先单独处理 `User` 再处理其他对象；不移动网络或动作处理的调用顺序。
- `DrawObjects`、`Floor.OnClearTexture`、`Light` 及其他按 `格差 × 格尺寸 − User.MovingOffSet` 计算的地方，公式不变，在函数开头取一次 `User.MovingOffSet` 作为镜头偏移；各图层只做整数加减，不再各自取整，避免同帧 1 像素错位。
- 名称、血条、飘字、挂身特效跟随对象的显示位置；地面特效、投射物、地图光源用同一镜头坐标；本地角色自身的光源保持和角色锚点一致。保留前后景遮挡和对象绘制顺序，不把 HUD 跟着地图移走。重点检查 [`DrawObjects`](../../Client/Scenes/Views/MapControl.cs#L287)、[`Light`](../../Client/Scenes/Views/MapControl.cs#L1362)、[`MirEffect`](../../Client/Models/MirEffect.cs#L146)、[`MirProjectile`](../../Client/Models/MirProjectile.cs#L31)。
- `RenderY` 的遮挡排序仍在原动画节拍切换：平滑移动用最近节拍的阶梯偏移判定排序行，屏幕坐标继续用逐帧插值的 `MovingOffSet`。这样不会因为像素尚未归零而延迟切层，也不会因截断提前归零而提前切层。见[向上与斜上两格跑的 D3D 复验](evidence/client-movement-smoothing/foreground-occlusion/README.md)。
- 绘制范围：镜头最多落后逻辑格两格（跑步），`DrawObjects` 和 `Floor` 的范围按 `CurrentLocation ± (OffSet + 4)` 计算，余量足够，不需要调整。
- 区分地图指令坐标和视觉命中。格子选取、导航、碰撞保持原规则；对准可见角色、NPC、掉落物时，屏幕命中和高亮应跟随实际绘制位置。`CheckCursor` 用 `MapLocation` 查找候选格再调用 `MouseOver`；改用平滑镜头后如发现漏选，单独处理视觉候选范围，不直接全局替换 [`UpdateMapLocation`](../../Client/Scenes/Views/MapControl.cs#L1082)。参考 [`CheckCursor`](../../Client/Scenes/Views/MapControl.cs#L616)。

### 3.3 地面缓存：先每帧重建并测量

1. **首版方案。** `FLayer` 改为在 `CameraOffSet` 或 `User.CurrentLocation` 变化时失效（替代 `UserObject.MovingOffSetChanged` 中的无条件失效），镜头静止时仍复用。移动中重建频率从约 10 次/秒变为每显示帧一次，重建范围和内容不变。
2. **测量。** 记录 `Floor.OnClearTexture` 耗时、每秒重建次数和 `Present` 间隔；在默认分辨率和最大窗口下分别测。
3. **超预算时再优化。** 若 §4 的性能门槛不达标，再改为「带余量的可平移地面缓存」：`Floor` 的 render target 需比视口大至少 96×64 像素（跑步两格），按整数世界像素锚点生成，绘制时用 source rect 裁剪采样；仅在镜头超出余量、切图、窗口尺寸变化或设备重置时重建，并验证瓦片跨边缘、地图边界不露黑、不重复绘制。这一步作为独立改动评审，不和 §3.1、§3.2 绑定发布。

`MapControl.TextureValid` 的失效和 `Light` 的每帧重建保持现状，它们不受本次改动影响。建议保留开发期开关（新/旧位移路径），用于同场景 A/B 和回退。

## 4. 验收与实施顺序

| 验收项 | 方法 | 通过标准 |
| --- | --- | --- |
| 直线走、跑 | 同一条路、同一视角设置、贴图预热后，沿水平、垂直、斜向各走跑一遍；观察墙角或路边树木，并记录每帧 `CameraOffSet`。 | 画面不再随动作图 100 ms 一跳；连续两段普通跑步交界不倒滑、不额外停一拍。60 FPS 下水平跑步约每帧 2–3 像素（96 ÷ 36），而非每 100 ms 跳 16 像素。低帧率按实际帧间隔判断。 |
| 周边对象 | 宠物跟随、与怪物或其他玩家同向并排走跑；远端对象队列积压（网络抖动）时观察。 | 同向移动的对象相对屏幕不出现 100 ms 一跳的抖动；积压追赶时只允许与动作图同步的一次加速。 |
| 位置与例外 | 覆盖转弯、松键、撞墙、跨图、服务端纠正、击退、进出骑乘或潜行；再检查手动、寻路、自动战斗移动和观战模式。 | 格坐标、距离、动作冷却与确认规则一致；只有合格的连续两格跑可在非节拍帧提交。纠正或切场景后一帧起不显示旧段，原有专用移动和寻路中断规则不变。 |
| 图层与命中 | 经过前景遮挡、灯光、NPC、掉落及投射物；检查不同窗口尺寸和地图边缘。 | 不露黑、不撕裂，不出现底图和路边物体错一帧或错 1 像素、光源漂移、名称脱离、悬停点不中等现象。 |
| 性能 | 同设备、同地图、同分辨率/垂直同步配置，开关新路径各采集 30 秒，记录 `Present` 间隔的 P50/P95/P99、`FLayer` 重建次数及耗时、光照耗时；按资源预热后和首次经过分别比较。 | 首版建议以预热场景的 P95 不比基线恶化超过 10% 为门槛，并检查 P99 是否出现周期性尖峰；该门槛是拟定目标，不是实测结果。不达标时进入 §3.3 第 3 步。 |

实施顺序：

1. **先采基线。** 记录每次移动段的起止和确认事件、每帧镜头像素与 `FLayer` 重建次数及耗时；用帧时间区分滚动跳步和实际掉帧。当前 [`CEnvir` FPS 计数](../../Client/Envir/CEnvir.cs#L260) 只能作为粗略参考，不能代替帧时间。
2. **实现按时间位移和统一镜头。** 在开发开关下完成 §3.1、§3.2 和 §3.3 第 1 步。单元覆盖起点、中点、终点、连续段交界、零时长或大时间间隔、远端双倍速度、Reversed、稳定确认和强制复位。
3. **测性能并决定是否做平移缓存。** 按 §4 性能项测量；达标则不做 §3.3 第 3 步。
4. **跑回归和实机 A/B。** 执行现有 [`NavigationMoveGate`](../../tests/Run-NavigationMoveGateTests.ps1)、[`MapNavigationController`](../../tests/Run-MapNavigationControllerTests.ps1)、[`AutoCombatScene`](../../tests/Run-AutoCombatSceneTests.ps1) 回归，补做实机验收。脚本通过不能代替实机滚动与 Direct3D 帧时间验证。

如果滚动已经平滑，剩余的顿挫只出现在腿部姿势，再单独评估增加动作帧；如果看到的是每段移动结束后真的在等下一次动作，再结合本地门控与服务端确认记录定位，不能用画面插值掩盖网络或逻辑停顿。

## 5. 修订记录

- 2026-12-01 交付补记：
  - 连续普通两格跑不再额外等待 `MoveFrame`；不改变服务端确认或冷却门控，动作图仍走原节拍（节拍间开始的本地跑步初始化首帧）。
  - 掉落物命中使用实际绘制位置，不改输入使用的地图格；前景遮挡切层仍按原动画节拍。
  - 平滑开启时，已核对的地图和 NPC 点阵阴影使用稳定的透明度；比奇县 `(231,233)` 另处理不透明贴图内的点阵。全局地图图块检测也默认开启，但仍只处理满足严格点阵判定的普通中层和前景图块，不扩大至 NPC。
- 第 2 版：
  - 移动段起点改为 `FrameStart`，时长取 `Σ Delays`。
  - 远端普通移动纳入首版，按时间计算。
  - 镜头每帧取整一次，所有图层共用。
  - 地面缓存改为先每帧重建再测量，并更正 `MapControl` 合成纹理和光照的现状描述。
  - 补充观战模式、绘制范围余量和旧路径实际时序（500 ms 走完）的说明。
  - 确认直接改用时间计算 `MovingOffSet`，不新增 `DisplayOffSet` 字段（见[编码计划](client-movement-smoothing-implementation-plan.md) D1）。
