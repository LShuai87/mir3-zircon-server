# 客户端移动平滑编码计划

- 日期：2026-11-30
- 依据：[客户端角色移动与地图滚动平滑优化设计（第 2 版）](client-movement-smoothing-design.md)
- 状态：首版按可选功能交付；功能、专项修复及回归完成，完整 T8 仍是后续评估默认开启的条件。行号以符号名为准。

## 0. 实现取舍（已确认）

**D1：直接改 `MovingOffSet` 的计算方式，不新增 `DisplayOffSet` 字段。**

`MovingOffSet` 只在渲染路径使用，读取点有：
- `MapObject.Process` 中的 `DrawX/DrawY`；
- `MapObject.RenderY`；
- `MapControl` 的 `DrawObjects`、`Floor`、`Light`（两处）；
- `MirEffect.Process`；
- `MirProjectile`。

没有逻辑或网络代码读取它。让它在普通 Moving 时按时间计算，所有绘制点会同时切到新位移，Pushed 等动作继续走旧公式。这样不用逐处把 `User.MovingOffSet` 替换成新字段，改动面最小，也不会出现漏改一处、两个字段不一致的问题。

2026-11-30 已确认采用 D1，设计文档 §3.1、§3.2 已同步。

**D2：取整方式。** `MovingOffSet` 仍是整数 `Point`，每个对象每帧取整一次。镜头偏移就是 `User.MovingOffSet`，其他图层只用它做整数加减，满足设计 §3.2 的「镜头只取整一次」。取整采用向零截断，与旧代码 `(int)` 强转一致，保证段末收敛到 0。

## 1. 任务拆分

### T1 纯函数：按时间计算移动偏移

**新增** `Client/Models/MovementOffset.cs`，只依赖 `System` 和 `System.Drawing`，以便测试脚本单独编译：

```csharp
public static class MovementOffset
{
    // dx, dy：移动方向的格向量（-1/0/1）；返回值与旧 MovingOffSet 同号同含义
    public static Point Compute(int dx, int dy, int distance, int cellWidth, int cellHeight,
                                TimeSpan elapsed, TimeSpan duration, bool reversed)
    {
        double remaining = duration <= TimeSpan.Zero ? 0
            : 1 - Math.Min(Math.Max(elapsed.Ticks / (double)duration.Ticks, 0), 1);
        int x = (int)(-dx * cellWidth * distance * remaining);
        int y = (int)(-dy * cellHeight * distance * remaining);
        return reversed ? new Point(-x, -y) : new Point(x, y);
    }
}
```

方向向量和 `UpdateFrame` 中现有的 switch 一一对应：Up 对应 `(0, -1)`，所以 y 为正，与旧公式一致。

- `duration` 取 `Σ CurrentFrame.Delays`，由调用方传入。
- `elapsed` 为 `CEnvir.Now − FrameStart`，双倍速度时由调用方乘 2。
- `Client.csproj` 中加入 `<Compile Include="Models\MovementOffset.cs" />`。

### T2 `UpdateFrame` 接入时间位移

修改 `Client/Models/MapObject.cs` 中的 `UpdateFrame`（约 458 行）：

1. 函数开头的 `MoveFrame` 门控只对**换图**生效。普通 Moving 且新路径开启时，在 `return` 之前先算一次时间位移并赋给 `MovingOffSet`：
   ```text
   if (CurrentAction == Moving && Config.SmoothMovement)
       MovingOffSet = MovementOffset.Compute(方向向量, MoveDistance, CellWidth, CellHeight,
                                             elapsed, Σ Delays, CurrentFrame.Reversed)
   ```
   - `elapsed = CEnvir.Now − FrameStart`。
   - 双倍速度的条件与 `GetFrame` 完全一致：`(this != User || GameScene.Game.Observer) && ActionQueue.Count > 1 && !CurrentFrame.StaticSpeed`，满足时 `elapsed` 乘 2。
   - `Σ Delays` 建议在 `SetFrame` 里算好并缓存为字段 `MoveDuration`，避免每帧求和。
2. 在 `MoveFrame` 节拍上，旧代码末尾的 switch 和 `x -= x % 2` 对普通 Moving 改为复用上面的结果。Pushed 和开关关闭时保持旧代码不变。
3. 方向向量用一个小的 `static (int, int) DirectionVector(MirDirection)` 局部辅助函数，替代当前 8 个分支里重复的表达式。只用于新路径，旧分支不动，方便 A/B 对比。

`SetFrame` 和 `SetAction` 不需要改。切换到非 Moving 动作后，下一次 `UpdateFrame` 会让旧 switch 得到 `(0, 0)`。这依赖 `UpdateFrame` 在动作切换后的同一帧执行；当前 `Process` 每帧都调用它，T2 自测时需要确认。

### T3 开发开关

在 `Client/Envir/Config.cs` 的 `[ConfigSection("Graphics")]` 下新增：

```csharp
public static bool SmoothMovement { get; set; } = false;
```

- 默认值为 `false`；T8 全部通过后再评估开启默认值，不能只依据性能对比。
- 首版不加 UI 复选框。退出客户端、修改 `Zircon.ini` 的 `[Graphics]` 后重启；运行中回退的自动化测试直接切换内存配置，不要求 INI 热加载。

### T4 统一镜头：两阶段计算绘制位置

当前 `GameScene.Process` 中的 `foreach (MapObject ob in MapControl.Objects) ob.Process();` 在同一循环里依次执行 `UpdateFrame` 和 `DrawX/DrawY` 计算。`User` 之前处理的对象会读到上一帧的 `User.MovingOffSet`。旧代码只在 100 ms 节拍变化，问题不明显；平滑后每帧都会出现 1 帧错位。

修改：

1. 在 `Client/Models/MapObject.cs` 中，把 `Process` 里 `DrawX/DrawY` 的计算（约 324–335 行）提取为 `public void UpdateDrawLocation()`，并从 `Process` 中删除这段。`DrawX/DrawY` 只在绘制和 `MouseOver` 中读取，`Process` 后续代码不依赖它们（已核对）。
2. 在 `Client/Scenes/GameScene.cs`（约 1113 行）的对象循环之后、`Effects` 循环之前，加入：
   ```csharp
   foreach (MapObject ob in MapControl.Objects)
       ob.UpdateDrawLocation();
   ```
   `MirEffect.Process` 对有 `Target` 的特效读取 `Target.DrawX`，所以第二遍循环必须放在特效循环之前。
3. 检查 `MapObject` 子类是否重写了 `Process` 并读取 `DrawX`（目前只发现绘制方法和 `MouseOver` 读取），以及是否有其他地方直接调用 `ob.Process()`（`grep "\.Process()"`）。

`MapControl.CheckCursor` 在对象循环之前执行，读到的是上一帧的 `DrawX`，正好对应屏幕上实际画出来的位置，不需要改。

### T5 绘制点统一取镜头偏移

D1 下各绘制点的公式不变。需要处理：

- 去掉新路径下的偶数像素量化（T2 已覆盖）。其他绘制点没有额外量化，不用改。
- 引入局部变量：`DrawObjects`、`Floor.OnClearTexture`、`Light.OnClearTexture` 在函数开头取一次 `Point camera = User.MovingOffSet;`，循环内使用 `camera`。行为不变，只是避免同一函数里多次读取属性，也方便以后替换。
- 不改 `MirEffect`、`MirProjectile`、`Light` 中按 `ob.MovingOffSet − User.MovingOffSet` 计算的公式，T4 之后它们在同一帧内读到的值一致。

### T6 地面缓存失效与计量

1. `UserObject.MovingOffSetChanged` 已经在 `User` 偏移变化时使 `FLayer` 失效。新路径下它会变成每帧失效，这正是设计 §3.3 第 1 步，不用改代码。镜头静止时 `MovingOffSet` 不变，属性 setter 有相等判断，所以不会重建。
2. **新增计量**（`Config.DebugLabel` 或单独的 `Config.MovementTrace` 开启时生效，默认关闭）：
   - 在 `Floor.CheckTexture` 中用 `Stopwatch` 统计 `CreateTexture()` 的次数和累计耗时。
   - 在 `CEnvir.RenderGame` 中，在 `Present()` 前后记录帧间隔。
   - 每 30 秒或退出时，把 P50/P95/P99、`FLayer` 每秒重建次数和平均耗时写入日志（沿用 `CEnvir.SaveError` 或现有日志方式，实施时确认）。
   - 可选：每帧记录 `User.MovingOffSet` 和 `CEnvir.Now`，用于验收「每帧 2–3 像素」。
3. 计量代码只做计数，关闭时不分配内存。验收结束后保留开关、默认关闭，或整体删除，在 T8 时决定。

### T7 测试

**单元测试**：新增 `tests/MovementOffsetTests.cs` 和 `tests/Run-MovementOffsetTests.ps1`，参照 `Run-NavigationMoveGateTests.ps1`，用 csc 单独编译 `Client/Models/MovementOffset.cs`，不依赖 SlimDX。覆盖：

| 用例 | 期望 |
| --- | --- |
| elapsed = 0 | 完整偏移，如 Right 跑步为 (−96, 0) |
| elapsed = 300 ms / 600 ms | 偏移减半 |
| elapsed ≥ duration | (0, 0) |
| elapsed < 0（时钟边界） | 完整偏移，不越界 |
| duration = 0 | (0, 0)，不除零 |
| 8 个方向 × 走/跑 | 符号与旧 `UpdateFrame` switch 在 frame = −1 时一致 |
| reversed | 结果取反 |
| 向零截断 | 负值不会多出 1 像素，如 −0.5 截断为 0 |
| 单调性 | elapsed 从 0 到 600 ms 每 1 ms 采样，\|offset\| 单调不增 |

`UpdateFrame` 与 `GameScene` 的接入由 `tests/Run-SmoothMovementTests.ps1` 补充覆盖；实机画面仍需 T8 验证。

**回归**：运行 `tests/Run-NavigationMoveGateTests.ps1`、`tests/Run-MapNavigationControllerTests.ps1` 和 `tests/Run-AutoCombatSceneTests.ps1`。如果 `Client.csproj` 有完整构建脚本（见 `docs/build-and-debug.md`），客户端也要构建通过。

### T8 实机验收

2026-11-30：已完成 [同构建双窗口实机 A/B](evidence/client-movement-smoothing/ab-87ec705/README.md)。原 A/B 验证性能与镜头像素；[PR 评审后的专项复验](evidence/client-movement-smoothing/review-retest/README.md) 验证掉落物跨格命中及运行中关闭开关。[段末前景遮挡复验](evidence/client-movement-smoothing/foreground-occlusion/README.md)覆盖正上、左上和右上两格跑；[同向并排跑 A/B](evidence/client-movement-smoothing/parallel-movement/README.md)验证同速度、同相位的远端玩家无额外投影抖动。真实宠物/怪物、远端队列积压、完整画面及其余例外场景未完成。

2026-12-01：D3D9 [连续跑段末专项](evidence/client-movement-smoothing/run-cadence-fix/README.md)覆盖右键和内置自动跑路径，消除由客户端节拍造成的额外等待。[地图阴影专项](evidence/client-movement-smoothing/tree-shadow/README.md)及[比奇县 `(231,233)` 与 13 组 NPC 阴影复验](evidence/client-movement-smoothing/tree-shadow/map0-east231-npc-fix/README.md)记录了跑动路线、贴图级 D3D9 对照及仍未覆盖的范围。

**交付与回退：** 默认开启 `SmoothMovement` 和 `GlobalMapShadowTrial`，同时处理已核对资源的阴影以及通过严格点阵判定的普通地图图块；`MovementTrace` 仍默认关闭。已有 `Zircon.ini` 的 `[Graphics]` 若显式设置了 `SmoothMovement=False` 或 `GlobalMapShadowTrial=False`，仍遵循配置；改为 `True` 或删除对应行后重启客户端即可开启。只需关闭全局检测时，设置 `GlobalMapShadowTrial=False`，已核对资源的阴影修复仍保留。将 `SmoothMovement` 改回 `False` 并重启，即恢复阶梯位移并禁用两种阴影转换；同帧坐标和掉落物命中修复独立保留。计量开关只用于诊断，不影响功能。

按设计 §4 的表格执行，每项都要做开关开、关两次对比：

1. **基线**：`SmoothMovement=false`，开启计量，采集 30 秒。
2. **新路径**：`SmoothMovement=true`，同场景采集 30 秒。
3. 逐项检查：直线走跑、周边对象（宠物跟随、同向怪物）、各种例外（转弯、撞墙、纠正、跨图、击退、骑乘、潜行、观战），以及图层与命中。
4. **性能结论**：P95 恶化不超过 10%，且 P99 没有周期性尖峰，就结束；不达标时另开任务做设计 §3.3 第 3 步（带余量的平移缓存）。

## 2. 提交顺序

| 提交 | 内容 | 可独立回退 |
| --- | --- | --- |
| 1 | T6 计量（默认关闭） | 是。先合入，用来采集基线 |
| 2 | T1 + T7 单元测试 | 是。纯新增，不接入 |
| 3 | T3 开关（默认 false）+ T2 接入 | 是。开关关闭时行为与旧版一致 |
| 4 | T4 两阶段绘制位置 + T5 局部变量整理 | 是。对旧路径只消除 1 帧错位，无其他行为变化 |
| 5 | 合入评审回归、实机发现的停顿和阴影修复，以及验收记录；按可选功能交付 | 是 |

默认开启不是本次合并的一部分，需要完整 T8 支持后另行评估。

## 3. 风险与检查点

- **段末停顿**：`MoveFrame` 造成的客户端额外等待已修复，仅对门控放行且下段两格畅通的本地连续跑生效。确认晚到、动作或移动冷却未到、障碍降级仍按原规则等待；不要用外推掩盖真实停顿（设计 §3.1）。
- **远端双倍速度翻转**：段中途 `ActionQueue.Count` 变化会导致进度跳变，设计已接受。验收时如果发现明显问题，再考虑在段开始时锁定倍速。
- **`RenderY` 排序**：已确认若直接以平滑像素偏移是否为零来切换排序行，上跑末帧会晚切层。已改为使用最近动画节拍的阶梯偏移判定遮挡，像素位置仍平滑。受控 D3D 场景的三个方向均通过，开关关闭的排序不变。
- **地面重建开销**：T6 计量结果决定是否需要平移缓存，不要提前实现。
