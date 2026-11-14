# 战斗辅助编码计划

日期：2026-11-13

状态：核心功能已实现并通过离线回归，2026-11-14 已提交并合并至本地 `master`；真实联机与长期性能待验收，尚未推送或发布。

依据：[自动战斗设计](auto-combat-assist-design.md)、[地图导航设计](map-navigation-and-npc-directory-design.md)。实施基线为 Git `8d94e351665e22c8d415360475a997f17e0ebd3f`，分支 `feat/auto-combat-assist`。新增类型已经落地；代码、测试、回包契约和实现差异见[实施与验收记录](auto-combat-assist-implementation-record.md)。

## 1. 交付目标与实施边界

在现有“战斗辅助 → 挂机设置”中实现开始/停止，支持四职业在线完成“选怪 → 到达攻击位置 → 普攻/技能 → 换怪”，没有合格目标时返回启动中心等待。

首版使用已接收且可见的野怪数据，活动范围默认中心 ±8 格，允许配置 3～12 格；默认跳过首领，要求和平模式。主动移动/攻击/施法结束挂机；失焦与模态交互暂停；低血、死亡、安全区、切图、断线等终止。设置可保存，运行状态不保存。

首版不包含巡逻探图、全图怪物查询、离线挂机、自动复活、回城补给，不新增网络包或数据库字段。服务端继续校验原有移动、攻击、技能、消耗与冷却。

## 2. 以当前代码为基础，而不是重新建设导航

| 当前文件/入口 | 当前实现 | 编码时的处理 |
| --- | --- | --- |
| `Client/Navigation/NavigationSearch.cs` | 已有增量八方向 A*、多目标格、节点/累计耗时限制、四种搜索结果 | 直接复用，不另建 `GridPathfinder` |
| `Client/Navigation/NavigationMoveGate.cs` | 已有单个待确认移动、当前/退休路线区分、拒绝与 5 秒超时 | 保留其语义并迁入共享执行器管理，不能为战斗另建一套独立移动账本 |
| `Client/Navigation/MapNavigationController.cs` | 已有地图代次、路径、传送格排除、动态占位快照、NPC 导航 | 提取可复用的网格与移动执行部分；NPC 名单/到达交互留在原控制器 |
| `Client/Scenes/Views/MapControl.cs` | 已有导航优先分支、`TryNavigationMove`；`CanMove` 已检查 `y >= Height` | 扩展自动控制者调度并保留边界回归，不再列为待修复缺陷 |
| `Client/Models/UserObject.cs` | `AttemptAction` 返回 void；移动包入队后通知导航，普攻/施法尚无同类来源账本 | 增加真实提交结果和动作来源，扩展攻击/施法确认 |
| `Client/Scenes/GameScene.cs` | 已持有 Navigation，导航时抑制自动技能；`UseMagic` 入口会中断导航 | 抽取共同施法逻辑并区分来源，避免自动技能被误当作手动接管 |
| `Client/Envir/CConnection.cs` | 移动、位置纠正、强制位移、死亡、断线等已接入导航 | 保留原同步处理，统一向共享执行器与控制器发布事件 |
| `Client/Envir/CEnvir.cs` | `Enqueue` 在无连接/操作阻断时可能不发送；部分主动操作会取消导航 | 自动动作必须获得真实入队结果；扩展主动接管，不能把调用 `Enqueue` 当作已发送 |
| `Client/Scenes/Views/AutoPotionDialog.cs` | 挂机页为空，喝药和职业辅助技能页已有 | 原窗口内补齐，迁移绑定但保留现有使用习惯 |
| `tests/Run-NavigationSearchTests.ps1` 等 | 已有纯搜索、移动账本、控制器、真实导航 UI 回归入口 | 用现有测试约束共享重构，新增战斗用例 |

仓库使用 .NET Framework 4.8、x86 客户端及显式 `Compile Include`。新增文件及时登记 `Client/Client.csproj`，不引入新的寻路、JSON 或测试框架依赖。

## 3. 任务顺序与完成标准

依赖主线：`P0 → P1 → P2 → P3 → P4 → P5 → P6 → P7 → P8`。每步完成后保持可编译；前一步的回归通过后再接入下一步。P5 仅达到近战内部试用，P8 才达到四职业首版交付。

### P0：锁定契约与建立基线

- [x] 记录实施起点、相关工作区改动、构建和现有导航回归结果，不覆盖其他工作。
- [x] 在 `Client/Models/Combat/AutoCombatSettings.cs` 定义范围、低血、首领、主/备用技能及不可变运行快照；辅助技能沿用现有配置源。
- [x] 在 `Client/Models/Combat/AutoCombatState.cs` 定义运行状态、暂停/停止原因、目标搜索结果和资源拒绝原因，避免界面靠字符串推断逻辑。
- [x] 确定 `ActionOrigin`、`ActionContext`、待确认动作、场景事件、对象快照与时钟契约；具体运行实现从 P1 起接入，不一次性添加空壳模块。
- [x] 将默认参数集中定义：100 ms 决策、300 ms 空闲扫描、1 秒空场确认、5 秒不可达跳过、1 秒预算超时退避、10 秒资源等待、5 秒回包超时。

完成标准：既有构建/测试结果有记录；参数与设计一致；纯逻辑对象不依赖 SlimDX、窗口或静态 `GameScene.Game`。1 秒空场确认属于本次计划收敛后的初值，联机验证后可调整。

### P1：统一控制权、动作来源和取消语义

修改：`GameScene.cs`、`MapControl.cs`、`UserObject.cs`、`CEnvir.cs`、`MapNavigationController.cs`。新增：`Client/Models/Automation/AutomaticActionCoordinator.cs`、`ActionContext.cs`。

- [x] 建立手动、导航、战斗、原辅助技能四种动作来源，自动来源显式传递到实际提交点，不通过鼠标对象或临时全局布尔量伪装。
- [x] 统一自动控制权：启动导航先停战斗，启动战斗先停导航；旧追怪和自动跑步在自动控制者持有控制权期间不输出动作。
- [x] 当前 `AttemptAction → Navigation.ActionIntent` 与 `UseMagic → Navigation.Interrupt` 改为按来源仲裁，避免自动操作取消自己。
- [x] 手动操作先使自动会话和未发意图失效，再按原输入链处理；即使当前忙碌也要结束挂机，不能等手动包成功发出才接管。
- [x] 统一 `MapEpoch` 权威来源；同地图传送也换代。导航 NPC 目录请求的代次继续与该值关联，不破坏旧响应失效规则。
- [x] 区分“业务取消”与“已发动作退休”：取消不清空整个 `ActionQueue`，不删除未确认包，也不清除后续新产生的手动意图。
- [x] 整合 Esc 与焦点分发。当前导航在子控件分发前处理 Esc，需要与聊天/模态优先消费规则一起调整并回归；A 仍只切换设置窗口。

完成标准：手动输入、导航和战斗切换只能留下一个自动拥有者；取消不会误删手动意图；现有导航开始、取消、重新开始与 NPC 到达行为通过回归。

### P2：复用搜索与共享移动执行

修改：现有三个 `Client/Navigation/` 文件及移动接入点。新增：`Client/Navigation/NavigationGrid.cs`、`Client/Models/Automation/AutomaticActionExecutor.cs`。

- [x] 从导航控制器提取边界、地形、传送区域与动态占位检查。只使用当前客户端掌握的地形和动态占位数据，不额外假定掌握不可见怪物位置。
- [x] 网格接受业务约束：导航沿用其目标；战斗增加中心 ±N 格限制与攻击位置集合。挂机追怪、拾取和返程沿原路线连续同向格优先两格跑步，逐格检查动态占位；沿用原跑步限制与共享回包确认。
- [x] 保留现有 `NavigationSearch` 类名与行为；战斗批次最多 3 个候选，共享每帧 2 ms、批次 4,096 节点/50 ms 累计预算，避免每个候选各拿一份总预算。
- [x] 将 `NavigationMoveGate` 的实例归属迁入共享执行器，导航通过适配委托读取/确认；任一时刻仅有一份实际移动账本，禁止新旧双写。
- [x] 统一实际入队通知与移动回包处理，原 `Navigation.MoveSent`/`MoveAcknowledged` 迁移后不得重复确认。不能只在 `AttemptAction` 返回处登记成功。
- [x] 继续区分当前动作、退休动作、拒绝、位置不匹配、强制位移、超时。停止后重开必须等待旧在途动作排空；未知反馈进入重新同步流程。
- [x] 圈外返程仅允许小幅位移后向中心收敛，超出半径额外 2 格停止；返程格被占用可选中心一格内等待点。

完成标准：搜索结果继续区分 `Searching/Found/NoPath/BudgetExceeded`；旧回包不能推进新会话；边界、U 形障碍、传送格、动态占位、退休路线和原导航四组回归通过。

### P3：显式攻击/施法入口与统一动作确认

修改：`GameScene.cs`、`UserObject.cs`、`CEnvir.cs`、`CConnection.cs`、共享执行器。新增：`Client/Models/Combat/CombatActionService.cs`。

- [x] 从 `UseMagic` 抽取共同校验与动作构造。手动入口保留鼠标选择习惯；自动入口必须给定技能、目标 ID、目标位置和上下文。
  - 已完成：手动 UseMagic 与自动施法共享 CheckSpellState / BuildSpell，手动入口保留鼠标目标选择和各技能专属规则。
- [x] 自动火符等位置法术不读取 `MapControl.MapLocation`；鼠标移到其他怪物、玩家或地面时，自动目标不变。
- [x] 自动近战提交显式技能选择/允许集合，在 `UserObject` 技能覆盖链中生效；手动链保持原有行为。服务器仍决定真实攻击结果及被动效果。
- [x] 区分本地准备 `PreparedLocal`、排队 `Queued`、真实包入队 `Sent`，以及 `Busy/Cooldown/OutOfRange/InvalidTarget/NoResource/InvalidState`。四花本地准备不等待不存在的准备回包。
  - 已完成：所有自动提交返回 PreparedLocal / Busy / Sent / Rejected，并通过 LastRejection 区分上下文、状态、目标、距离、冷却、控制、蓝量和材料。Queued 保留为契约值；自动控制器忙碌时重新决策，不将本地意图计为发送。
- [x] 为自动动作增加可确认入队入口，共用 `CEnvir.Enqueue` 的阻断校验；无连接或被阻断不能标记 `Sent`。`Sent` 只表示交给当前连接队列，仍需服务端反馈。
- [x] 攻击/施法/网络准备也登记到共享执行器；移动、攻击、施法、准备包合计最多一个自动在途动作。
- [x] 对照服务端每个支持动作的成功/拒绝分支，列出反馈完成条件：`S.ObjectMove`、`S.UserLocation`、`S.ObjectAttack`、`S.ObjectMagic`、`S.MagicToggle`、`S.MagicCooldown`。对明确的拒绝立即释放/失败；无可靠反馈则超时停止，不能自行推定成功。
- [x] 同连接无动作序号，匹配使用单在途、来源、类型、目标/位置、技能、发送顺序及代次；冷却包只更新技能状态，单独一个冷却变化不能证明整个动作成功。重连或换图销毁旧账本。
- [x] 网络回调保留原位置、动画、冷却同步，只发布事件；在下一场景帧消费，不在回调内递归施法。
  - 已完成：回调同步基础状态与在途账本，业务反馈和四花消费进入场景队列；帧边界消费时重新检查会话代次，不在回调中继续攻击/施法。

完成标准：鼠标不能改自动施法目标；Busy 不被当成发送；无连接不产生虚假在途；移动/施法迟到反馈不推进新会话；同一帧没有双重自动发送。

### P4：选怪、无目标判断和挂机主状态机

新增：`AutoCombatTargetSelector.cs`、`AutoCombatController.cs`（均位于 `Client/Models/Combat/`）。修改：场景帧驱动、对象变化通知与共享搜索调用。

- [x] 将当前对象转换为轻量快照；先处理当前目标有效性，再扫描新候选。存活可见野怪、地图代次、活动范围、首领与宠物规则统一复用，提交前再校验。
- [x] 有效目标保持锁定；新选怪按格距/ObjectID 排序，批次内比较可达路径成本。维护候选游标，前三个隔墙怪不能长期挡住第四个可达目标。
- [x] 分开记录已知合格数、尚未评估数、临时跳过数、可达数与搜索结果；不能用“这帧没选到目标”直接认定无怪。
- [x] 实现第 4 节中的空场确认、定时扫描、对象事件唤醒、返回中心与等待流程。返程中发现合格目标时，退休未完成移动后转战斗。
- [x] 实现停止/暂停原因优先级、临时控制对具体动作的限制、自动意图归属和终止后的不自启。
- [x] 卡住处理：下一格暂占先等约 300 ms；约 3 秒/最多两次重规划仍无进展则跳过当前目标 5 秒；返程无法完成则停止。没有掉血不单独作为卡住依据。
  - 已完成：占位等待 300 ms；已记录受阻后每次可决策帧检查 3 秒期限，或两次重规划后继续失败时退出。已发动作仍遵循独立 5 秒网络回包超时。
- [x] 决策时钟、资源计时、卡住计时可注入；暂停冻结业务计时，已发包回包处理与 5 秒网络超时仍运行。
  - 已完成：AutoCombatController 构造函数接受 Func<DateTime>，控制决策、空场、资源与受阻计时；场景测试验证注入时钟和 3 秒边界。新增无窗口控制器测试直接编译实际控制器、搜索和执行器，使用场景/传输适配替身，覆盖全部八种状态；真实客户端接入由 D3D 场景测试另行覆盖。

完成标准：不把不可达/暂时跳过/预算不足显示成无怪；空场不逐帧重建路径；新怪可唤醒；无需窗口或 D3D 就能验证完整状态转换。

### P5：近战闭环与原自动技能调度迁移

新增：`AutoCombatSkillPolicy.cs`、`AutoSkillScheduler.cs`。修改：旧 `GameScene` 自动技能循环、现有辅助勾选绑定及近战提交。

- [x] 将原辅助调度迁入单一调度器，分挂机/非挂机运行模式；删除原循环的重复执行入口，导航时继续抑制。
- [x] 战士：普通攻击、已勾选莲月/烈火准备与破血狂杀；准备技能避免重复开关，已合法准备技能优先消耗，默认莲月优先于烈火。
- [x] 刺客：普通攻击、四花及原防护辅助；只按对应攻击处理反馈与服务端消费/冷却证据推进，保留现有循环顺序，不凭本地 `AttackMagic` 改变推进。
- [x] 辅助技能独立退避；增益失败不能长期饿死普攻。未勾选的主动近战技能不被客户端旧选择链强行加入；被动和服务端次级效果仍服从原规则。
- [x] 打通相邻攻击、移动追击、目标死亡立即重新选择、目标离圈放弃、缺蓝可用普攻等近战链路。

完成标准：战士和刺客连续击杀多个目标无需手动点怪；准备失败、空挥、延迟不盲切连招；非挂机的辅助和手动近战行为有回归记录。此阶段可内部验证，不能宣称四职业首版完成。

### P6：法师、道士与资源等待

修改：职业策略、施法服务、资源预判、技能调度器。

- [x] 法师支持表：`FireBall/IceBolt/LightningBall/GustBlast/AdamantineFireBall/ThunderBolt`；道士支持 `ExplosiveTalisman/ImprovedExplosiveTalisman`。名称取 `MagicInfo.Name`。
- [x] 校验已学/等级/职业；主备用不能相同。法师默认优先雷电再火球；道士默认优先强化火符，再普通火符；法师无已学会且达到使用等级的主/备用攻击法术时允许开始，按相邻一格寻路并普攻；道士没有合法远程攻击方式不得开始。
- [x] 当前格可施法时不移动；需接近时优先规划到 4～6 格合法位置，按技能实际最大距离约束。目标靠近不额外风筝。
- [x] 主技能不可用时尝试备用；短冷却、沉默/控制、忙碌与缺蓝/材料分别处理，不能统一进入缺资源停止计时。
- [x] 所有合法攻击选择均因真实资源不足无法执行时等待 10 秒；现有喝药或库存更新后重新评估。已经学会攻击法术的法师/道士不因缺蓝或冷却改用贴脸普攻；法师无已学攻击法术的普攻行为独立判断。
- [x] 道士材料预判对齐现有装备/背包与 `UseAmulet` 规则，只预判不扣除；无法解释的拒绝显示“技能未能执行”，不得虚构缺材料原因。
- [x] 合并魔法盾、凝血离魄、阴阳法环等现有辅助；保留服务端强化/范围次级效果，不新增施毒、召唤或治疗循环。

完成标准：两远程职业可连续选怪、走位、施法和换怪；鼠标不干扰火符位置；资源恢复可继续，耗尽按预期停止，冷却不会误报无怪或缺材料。

### P7：设置、状态展示与生命周期接入

新增：`Client/Envir/AutoCombatSettingsStore.cs`。修改：`AutoPotionDialog.cs`、`MainPanel.GameUi.cs`、怪物 HUD 的实际目标选择入口、场景及连接生命周期。

- [x] 填充 280×418 挂机页，提供范围、首领、职业攻击设置、低血阈值、状态、中心、目标、开始/停止；按职业隐藏无关控件。
- [x] 运行中持有不可变配置并禁止编辑战斗设置，停止后解锁；辅助页勾选同步该规则，喝药继续独立可配置。
- [x] HUD 按钮显示运行/暂停；顶部怪物血条优先显示挂机目标，悬停其他怪物不改变实际目标，停止后恢复原规则。
- [x] 按服务器地址/端口与 CharacterIndex 哈希保存 `Data/AutoCombat/v1/<profile-key>.json`；保存 schemaVersion 与配置，不保存账号凭据、Enabled、中心、目标或路径。
- [x] 缺文件/损坏/旧版本/技能变化归一化回默认；原辅助勾选缺少持久化时不声称恢复旧值。原自动喝药数据不复制。
- [x] 进入游戏初始化模块、退出/Dispose 清理；死亡、换图、断线、安全区、观察模式、低血、骑乘或主动改攻击模式停止。
- [x] 聊天、模态框、失焦、设置窗口关闭等逐一绑定暂停/接管/继续行为；自行自动喝药不触发手动物品接管，需有明确来源区分。
- [x] 不凭窗口是否可见判断 NPC 交互是否暂停；识别实际交互状态，避免隐藏框已关闭却永久暂停。

完成标准：六分辨率正式 UI 可操作；Legacy 基本可用；关窗继续、失焦暂停、回前台重校验、重新登录不自启；两服同 ID 不串设置。

### P8：构建、回归、联机与交付记录

- [x] 执行第 6 节构建与相关回归；共享导航重构必须覆盖实际控制器与真实 UI，不只测战斗策略。
- [ ] 四职业分别在真实服务端验证连续战斗、消费、冷却、目标死亡切换；覆盖高延迟、拒绝、推移、切图、死亡、断线与手动接管。
  - 联机待验收：本轮未连接真实游戏服务器。
- [ ] 记录每帧搜索耗时、批次节点数、可见对象数与 x86 峰值内存；观察候选批次公平性和战斗决策是否阻塞画面。
  - 性能待验收：已有节点/累计耗时计数与公平性测试；尚未进行真实场景逐帧采样、可见对象规模和 x86 峰值内存测量。
- [x] 保存验收矩阵、构建/测试日志、关键截图和未解决项到 `docs/design/assets/auto-combat-assist/acceptance/`，写明源代码提交号与构建配置。
- [x] 更新设计和计划任务状态，只把实际通过的项目打勾；缺少联机环境时标记“联机待验收”，不得用隔离测试结果替代。

完成标准：首版验收无阻塞项；明确区分逻辑测试、真实客户端集成和真实联机结果。发布/替换正式客户端另按实际发布流程执行，本计划不包含直接发布动作。

## 4. “无怪”必须编码为明确的搜索结果

“无怪”仅表示当前客户端已知的活动范围内没有合格目标，不能推导整图清空，也不能推导不可见区域没有怪。

| 建议结果 | 判定条件 | 控制器动作/界面 |
| --- | --- | --- |
| `TargetFound` | 当前目标有效，或已找到可攻击/可达目标 | 保持或提交目标，进入准备/移动/战斗 |
| `NoEligibleKnownTarget` | 当前快照中的已知对象全部完成资格过滤，合格数为 0 | 开始/继续空场确认；确认满 1 秒才返程，中心附近等待；显示“附近暂无可攻击怪物” |
| `Searching` | 有合格候选，尚有待评估候选或搜索切片正在进行 | 下一帧/决策继续，不返程，不显示无怪 |
| `TemporarilyUnreachable` | 有合格候选，但本轮所有候选已经证实无路径，或仍处于不可达跳过期 | 显示“附近目标暂不可达”；退避后重试，可返回中心，但不计为空场 |
| `BudgetDeferred` | 当前批次节点/耗时限制耗尽，仍未证明可达性 | 显示“正在寻找目标”；该候选退避 1 秒，推进后续批次，不能标为不可达 |

实现规则：

1. 每 300 ms 在空闲时重扫资格；决策间隔 100 ms；对象加入、死亡、移除、可见性/归属变化使扫描提前到期，事件只置脏标志。
2. `NoEligibleKnownTarget` 的连续 1 秒按实际复核结果累计；合格候选出现立即清零，即使它暂时不可达。失焦/模态暂停清除空场确认，恢复后重查，不能把后台时间当作空场证据。
3. 一轮快照按候选游标推进，最多 3 个活跃查询；预算用尽不从首只重头再来。无关对象频繁变化不能让游标永久归零，提交时再校验候选。
4. 为每个候选分别记录不可达 TTL、预算退避 TTL 和失败原因。均在退避中的候选属于“等待重试”，不能由于没有可立即评估的候选就显示无怪。
5. 目标是可达的，但角色缺蓝、材料不足、技能冷却、沉默/忙碌，都交给动作/资源状态；这些情况不改变目标存在的事实。
6. 无合格目标时只返回中心并定时等待。没有巡逻、扩大范围或向服务端查询未知怪物的隐式行为。

## 5. 模块落点与主要接口

| 新增模块 | 写入范围与职责 |
| --- | --- |
| `Client/Models/Automation/ActionContext.cs` | 来源、共享 MapEpoch、会话/目标代次、提交结果与反馈归属 |
| `Client/Models/Automation/AutomaticActionCoordinator.cs` | 控制权、手动接管、导航/战斗互斥，自动辅助调度授权 |
| `Client/Models/Automation/AutomaticActionExecutor.cs` | 共享移动账本适配、准备/攻击/施法登记、退休记录、匹配/超时 |
| `Client/Navigation/NavigationGrid.cs` | 从现有导航提取的地形、传送格、动态占位与业务通行约束 |
| `Client/Models/Combat/AutoCombatState.cs` | 运行状态、搜索结果、停止/暂停原因及轻量快照 |
| `Client/Models/Combat/AutoCombatSettings.cs` | 配置、默认值、归一化、只读运行快照 |
| `Client/Models/Combat/AutoCombatTargetSelector.cs` | 资格过滤、候选游标、搜索预算与退避 |
| `Client/Models/Combat/AutoCombatController.cs` | 主状态机、中心、目标、计时、返回/等待、生命周期 |
| `Client/Models/Combat/CombatActionService.cs` | 复用共同验证的显式目标准备/近战/法术请求 |
| `Client/Models/Combat/AutoCombatSkillPolicy.cs` | 职业支持、攻击位置、主备用与近战选择 |
| `Client/Models/Combat/AutoSkillScheduler.cs` | 原辅助迁移、增益和连招反馈、独立退避 |
| `Client/Envir/AutoCombatSettingsStore.cs` | 按角色本地 JSON、迁移、错误恢复、原子保存 |

接口语义示意（正式签名在相应阶段结合原代码确定）：

```text
Coordinator.RequestControl(owner) / OnManualIntent(intent)
Controller.Start(settingsSnapshot) / Stop(reason) / Pause(reason) / Tick(now)
TargetSelector.Evaluate(snapshot, cursor, budget) -> TargetSearchResult
CombatActionService.TryPrepare(skill, context) -> PreparedLocal | Queued | 拒绝原因
CombatActionService.TryMelee(target, policy, context) -> Queued | Sent | 拒绝原因
CombatActionService.TryCast(skill, targetId, targetPosition, context) -> Queued | Sent | 拒绝原因
Executor.OnActuallyEnqueued(packet, context) / OnServerEvent(event) / Tick(now)
```

一次 Tick 的固定顺序：消费服务端事件与同步结果 → 检查终止条件和网络超时 → 检查临时暂停 → 验证现有目标/推进搜索 → 选择一个辅助/攻击/移动意图 → 在原动作时钟允许时提交。旧输入链通过仲裁授权才能继续，不能在后续同帧补发第二个自动动作。

## 6. 测试任务与执行入口

新增 `tests/auto-combat/` 下的策略/状态机测试，统一入口 `tests/Run-AutoCombatTests.ps1`；新增真实 Client 集成入口 `tests/Run-AutoCombatSceneTests.ps1`。两个入口均已实现并执行：纯逻辑测试 63 项、真实 Client 场景测试 439 项通过，涵盖 Legacy/OfficialV1。新增 `Run-AutoCombatControllerTests.ps1` 对实际主控制器进行无窗口验证：15 个场景、75 条断言通过；真实 GameScene 接入另由隔离 D3D 场景测试覆盖。

| 测试层 | 重点用例 | 首次必须通过阶段 |
| --- | --- | --- |
| 控制权/执行器 | 取消后迟到回包、导航切战斗、自动不取消自己、手动意图保留、无连接/阻断、排队≠发送、准备与攻击争用 | P1～P3 |
| 网格/搜索 | 边界 y==Height、传送格、U 形障碍、动态阻挡、所有候选共享预算、旧导航多格移动 | P2 |
| 选怪/空场 | 玩家/宠物/伙伴/守卫/首领、0 合格候选、全不可达、全部暂跳过、前三不可达第四可达、预算未完、1 秒确认、事件唤醒 | P4 |
| 主状态机 | 返程遇怪、目标离圈、控制与沉默、低血、暂停计时、网络超时、强制位移、停止重开 | P4 |
| 战士/刺客 | 准备已开启、烈火/莲月优先级、未勾选技能覆盖、四花空挥/失败/反馈、增益失败不饿死攻击 | P5 |
| 法师/道士 | 法师无攻击法术时开启/追怪/普攻、仅有备用法术、主备用、短 CD、缺蓝/无符及恢复、目标距离、鼠标改变、火符 ID/坐标、材料规则 | P6 |
| 配置/UI/场景 | 两服同角色 ID、损坏 JSON、不自启、关闭窗口、聊天 A/Esc、模态与失焦、HUD 目标、六分辨率 | P7 |
| 真实联机 | 四职业连续多怪、技能消耗/冷却、延迟/拒绝/纠正、死亡/切图/断线、手动接管 | P8 |

纯逻辑测试使用受控时钟、对象快照和实际策略/搜索源文件，不依赖启动 D3D；集成测试必须针对构建出的真实 Client，验证 `GameScene/UserObject/MapControl/CConnection` 的接入，不能只测试模拟实现。

编码开始时、P2/P3 共享基础完成时和最终验收时运行相关导航回归；其他阶段只重跑受影响项。必须保留以下现有入口的覆盖：

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\tests\Run-NavigationSearchTests.ps1
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\tests\Run-NavigationMoveGateTests.ps1
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\tests\Run-MapNavigationControllerTests.ps1
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\tests\Run-MapNavigationUiTests.ps1
```

P7/P8 增加 `Run-MonsterHudTests.ps1`、`Run-GameUiLayoutContractTests.ps1`、`Run-GameUiWindowSetTests.ps1`、`Run-GameUiFullSceneTests.ps1`、`Run-ClientConnectionAttemptTests.ps1`，并根据具体修改补充对应 UI/连接回归。

构建沿用 [编译与调试](../build-and-debug.md) 的 VS MSBuild，解决方案配置为 Any CPU，Client 实际仍为 x86：

```powershell
$combatMsbuild = 'D:\Program Files\Microsoft Visual Studio\2022\Enterprise\MSBuild\Current\Bin\MSBuild.exe'
& $combatMsbuild '.\Zircon Server.sln' /t:Build /p:Configuration=Debug '/p:Platform=Any CPU' /m /nologo /v:minimal
& $combatMsbuild '.\Zircon Server.sln' /t:Build /p:Configuration=Release '/p:Platform=Any CPU' /m /nologo /v:minimal
```

实际执行前确认安装路径；隔离 UI 测试需先构建 Debug Client 并具备 x86 运行依赖。测试在临时目录和数据副本中运行，不修改仓库 System.db 或运行服务器用户数据。

## 7. 交付检查表

- [x] 实施任务与状态逐项可追踪，每项有实际代码及必要的行为验证。
- [ ] 四职业都有完整连续打怪链路，现有自动喝药和非挂机辅助行为正常。
  - 待联机验收：四职业策略与真实客户端动作入口已有离线证据，完整四职业连续在线战斗和服务端自动喝药尚未实测。
- [x] “暂无可攻击怪物”“目标暂不可达”“正在搜索”“等待资源/技能”可区分。
- [x] 没有两套寻路算法、两份移动在途账本或两条自动辅助循环竞争。
- [x] 操作接管、暂停、终止和登录不自启有自动化/联机证据。
- [ ] Debug/Release 构建、相关旧回归、新增测试与联机结果均有记录。
  - 部分完成：Debug/Release、旧回归及新增自动化日志已保存；真实联机结果待补。
- [x] 源文件已登记工程；未新增协议、数据库结构或对未知怪物数据的依赖。

本轮已在独立 worktree 实施核心功能，完成 Debug/Release 构建、新增测试与导航/UI/连接回归。未达成的原始条目保留未勾选并逐条说明；真实四职业联机与性能仍待验收，不能将当前代码标为已发布。完整结果与重现命令见[实施与验收记录](auto-combat-assist-implementation-record.md)。

## 补充交付：画面悬浮开关（2026-11-13）

- [x] 新增独立圆形双剑按钮，左键快捷启停，与设置页复用当前角色配置和控制器。
- [x] 拖动阈值、输入捕获、边界限制、分辨率适配和失焦取消；拖动不启动/停止，不触发地图操作。
- [x] 关闭、运行、暂停及异常终止的状态同步；随场景清理事件和绘图资源。
- [x] 两套皮肤实际场景 571 项、完整离线场景 5893 项、WindowSet 562069 项和 Debug / Release 构建验证；截图和结果进入验收证据。

- [x] 2026-11-14：按用户两张参考图嵌入 40×40 默认/悬停 PNG，开启后每 450 毫秒交替闪烁，停止恢复静态；实际画面像素回归通过。

## 补充交付：跑步与自动拾取（2026-11-14）

- [x] 追怪、拾取、返程优先两格跑步，保留转角/最后一格行走，沿用跑步冷却、背包和装备负重限制，途经格全部检查。
- [x] 挂机设置新增默认开启的自动拾取选项，按服务器与角色保存；旧配置缺字段时默认开启，运行期间禁止修改。
- [x] 打完当前目标后拾取范围内可见掉落，复用增量寻路、拾取半径、现有拾取包与限流。
- [x] 等待服务端物品移除；不在本地发放物品。最多两次尝试后跳过 10 秒，不可达/动态阻挡同样退避，不影响继续选怪。
- [x] 补充控制器、设置兼容性与 Legacy/OfficialV1 真实客户端离线发包回归；实际结果见实施记录。
- [ ] 真实账号联机验收归属限制、满包/超重、多人争抢和叠堆掉落。
