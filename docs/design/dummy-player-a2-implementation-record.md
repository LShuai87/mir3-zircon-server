# Zircon 假人 A2 实施与验收记录

日期：2026-11-16  
范围：T05～T09，承接 A0 独立接入与 A1 内部会话。阶段任务见 [实施计划](dummy-player-system-implementation-plan.md)。

## 1. 交付结果

A2 已完成持久化行为绑定、两端配置预检、本地许可内的显式建角、一次性有限资产、现有自动喝药链接、远程与本地管理，以及保存恢复验证。BotService 继续作为独立进程，仅引用 BotContracts 与系统程序集，不读取游戏数据库，不引用 Server、Client、Library 或 MirDB。游戏服先启动、服务后注册以及服务先启动等待游戏服均已覆盖。

当前能力为 Inspect/Spawn/Despawn 和配置、创建、管理请求；注册、配置激活、创建、恢复都不会自动出生。自动移动、选怪、打怪、拾取、穿装、补给、寄售和交易仍属 B 及后续阶段。A2 只种入背包槽，不直接写装备槽。

## 2. 代码入口

| 位置 | 内容 |
| --- | --- |
| BotContracts/Configuration.cs、Protocol.cs | 配置、绑定视图、管理请求与结构校验 |
| Server/DBModels/BotCharacterInfo.cs、CharacterInfo.cs | UserObject 持久绑定、角色关联、创建凭据和配置摘要 |
| Server/Bots/BotManagement.cs | 实际引用预检、本地政策、配置切换、创建、暂停恢复、完整性隔离 |
| Server/Bots/BotCoordinator.cs、BotWorld.cs；Server/Envir/SConnection.cs | 持久 Ready 绑定与租约/命令守卫，失效控制撤销 |
| Server/Envir/SEnvir.cs | 集合注册/重载检查、同步保存检查点、关服顺序 |
| Server/Bots/BotHost.cs；Server/Views/BotManagementView.cs | 游戏线程本地管理队列、复制状态快照、DevExpress 入口 |
| Server/Views/AccountView.cs、CharacterView.cs | 管理入口和系统身份普通属性编辑保护 |
| BotService/Configuration/ConfigurationFile.cs、Program.cs | 配置读取、预检/激活、列表、显式创建和管理命令 |
| BotService/bots.example.json；Server/Bots/BotProvisionPolicy.example.json | 两端示例，实际引用须按本服数据填写 |
| Library/MirDB/Session.cs、ADBCollection.cs、DBCollection.cs | 保存异常后废弃旧快照，下一次保存重建当前对象数据 |
| tests/dummy-player/ProvisioningTests.cs、Run-ProvisioningTests.ps1 | 真实隔离 MirDB、世界、HTTP 和独立进程验证 |

A0/A1 原有改动保留。本轮未提交 Git、未部署，也未运行正常游戏入口或访问当前 System.db/Users.db。

## 3. 持久化与失败边界

BotCharacterInfo 持久保存角色关联、服务/动作许可、实例/模板/计划、Enabled/Paused、创建状态、稳定 provisioningRequestId、种子和配置摘要。会话、租约、控制代次不会在重启后恢复为有效控制权。SystemBot 身份与有效行为绑定同时成立，才允许构造内部会话；只有身份而没有有效绑定的旧记录仍拒绝网络登录，并保持隔离。

创建分两次同步检查点：

1. 重新预检实际引用和本地政策，写 Provisioning 凭据并完成首次检查点；此时尚未分配账号、金币、道具或技能。
2. 创建独立非管理员系统账号和普通角色，设置有限背包物品、技能、金币及自动喝药链接，写 Ready 并完成第二次检查点。
3. 此后才能显式 Acquire、Spawn。相同创建请求只返回已有凭据。保留原始请求摘要匹配，支持配置尚未重新激活时重试；使用最新已接受的配置摘要对账时，必须同时匹配服务、稳定请求 ID、实例、模板、已有角色名及首次种子摘要。合法药品阈值/行为配置重载后仍返回原凭据，不重发资产；未知摘要或不同创建身份拒绝。

异常或重载发现 Provisioning、重复绑定、悬空引用、账号多角色、错误服务、异常技能/药品等记录，置 NeedsReview 或拒绝控制。已分配的半成品不会自动重试、补发或反向补偿。若请求返回 NeedsReview，须人工核查，不应换 ID 重建来绕过隔离。

SEnvir.BotCheckpoint 在游戏线程串行使用 Saving 标志，调用 Session.Save(false) 和 Session.Commit()，包括已配置的备份流程。已有普通保存时返回 Busy；关服先等待在途保存，再完成 BotHost 清理与最终保存。创建、已有绑定配置切换、远程暂停/恢复可能同步保存整库，耗时随数据规模和备份成本增长。

这沿用 MirDB 快照及文件替换语义，没有新增事务日志、逐笔事务或 fsync 保证。强制退出测试覆盖“首次检查点已完整提交后立即退出”，不能证明文件删除、替换、备份每条指令间断电都可恢复。普通游戏资产仍存在上次成功保存之后的回滚窗口。

### 3.1 审查修复与恢复验证

修复保存失败后复用旧快照的问题。运行时使用 Library/MirDB 中的实现：SaveObjects 已序列化并清除对象修改标记，而后续临时文件创建、备份或提交可能失败。Session 在快照生成或 Commit 抛异常时废弃所有集合的 SaveList，并使已缓存序列化数据失效；下次 Save 按当前对象和集合成员重新生成。失败配置回滚或创建隔离状态因此不会被先前的待提交数据覆盖，普通玩家在恢复保存前新增、删除和修改的数据也会进入新快照。

新增回归先在修复前复现了被拒绝配置错误落盘。修复后用真实文件故障验证临时文件创建失败、快照已消费后的备份失败，以及第二次创建提交失败；恢复保存并真实重载后，分别保留旧配置/暂停状态、最新普通玩家数据和 NeedsReview 隔离状态。另覆盖最新配置、原始载荷、重启后和独立 BotService 经 HTTP 重载后的凭据对账，确认角色、资产及原始创建摘要不变。

## 4. 配置、许可与管理语义

- 服务端本地 BotProvisionPolicy.json 默认禁止创建。服务标识须匹配，地图、绑定点、物品、技能须在本地白名单内；人数、等级、金币、总种子量及药品阈值均有上限。远程配置不能开启本地创建权限。缺失政策不开放创建。
- 两端使用相同结构校验与版本/摘要。服务端进一步检查实际地图位置、物品、技能等级和药品类型。只接受 Inspect/Spawn/Despawn，拒绝未实现动作、路线、市场价格/数量配置。
- 仅在无租约、无内部实体、无在途保存时切换配置。无效重载保留旧版本与已有链接；种子、创建身份不可借重载修改。运行内版本摘要历史有界，最多 128 个版本，达到上限拒绝继续激活新版本；不宣称跨重启保存永久版本账本。
- 配置规模上限为 32 个模板、32 个计划、64 个实例，实际还受本地 MaxBots 限制。HTTP JSON 继续受 65536 字符限制；本地最多 64 个绑定的 UI 快照使用独立 262144 字符上限，不扩大 HTTP 入口。
- 名称为 3～20 位字母/数字（char.IsLetterOrDigit），创建时按不区分大小写检查已存在角色。尚未创建的配置名单不预占真人名字。
- 自动喝药复用普通 AutoPotionLink/ProcessAutoPotion，HP/MP 分开、槽位唯一、绝对阈值；药品须为实际允许自动使用的 Shape 0 消耗品，HP/MP 属性须匹配。重载只改原链接阈值，保留记录 ID、槽位、物品和 HP/MP 类型。上线、复活和重载均不补药。
- 暂停、撤销立即隔离旧租约；战斗退出仍遵守 Closing/普通下线宽限。恢复不自动出生，不绕过 Closing，远程 Resume 不能解除本地 Enabled=false。
- 本地管理由账号视图“Bot 服务与角色管理”进入，支持 Pause/Resume/Revoke/Enable/Emergency。UI 只读复制快照；变更通过有界队列并校验 serverRunId。快照不含凭据，也不允许属性格改身份/授权。UI 显示提交反馈和当前状态；入队不等于已完成下线。
- 本地管理变更按普通保存周期持久化；远程暂停/恢复使用同步检查点。异常退出可能丢失尚未保存的本地开关，但旧会话和租约始终不能跨重启生效。

## 5. 使用与独立出包

默认开关保持关闭；示例中的 ID、坐标和阈值只说明格式，没有绑定当前运行游戏数据。

1. 在实际部署环境配置游戏服 BotGatewayEnabled、BotGatewayPrefix、BotServiceId、BotTokenEnvironment，并在本地政策里明确许可及上限。政策默认路径是游戏服工作目录下的 BotProvisionPolicy.json，示例会复制到 Server 出包根目录。
2. 两端通过指定环境变量读取相同凭据，启动游戏服与 BotService。BotService.exe.config 默认读取工作目录下 bots.json；从示例复制后按实际定义填写，并为每个实例固定独立 ProvisioningRequestId。
3. 服务注册后先 list、preflight 路径，再 reload 路径；只有预检通过的摘要才激活。重连后重新核对列表并激活配置，不自动重放创建或上线。
4. provision bot-001 显式建角，检查 Binding/ProvisionState/CharacterId；不确定响应时沿用原实例与请求 ID。Ready 后依次 acquire 角色ID、spawn 角色ID；用 inspect/observe/results 核对实际状态。
5. pause/resume 角色ID 管理暂停状态；正常退出用 despawn/release 或 quit。quit 主动注销，游戏服继续运行。

控制台命令示例：

~~~text
list
preflight bots.json
reload bots.json
provision bot-001
acquire <CharacterId>
spawn <CharacterId>
inspect <CharacterId>
pause <CharacterId>
resume <CharacterId>
quit
~~~

独立 Release 构建：

~~~powershell
./build/Build-BotService.ps1 -IncludeServer -OutputRoot <独立输出目录>
~~~

本轮输出：

~~~text
C:\Users\shuai\AppData\Local\Temp\ZirconBotA2FixRelease-5bb720fc2546493fac8ee1ca257a56ff
~~~

BotService 子目录实际包含 BotService.exe/.config/.pdb、BotContracts.dll/.pdb、bots.example.json，没有 Server/Client/Library/MirDB 程序集或游戏数据库。Server 子目录已确认包含 BotProvisionPolicy.example.json。临时输出是验证产物，不是已完成部署。

## 6. 验证结果

在 .NET Framework 4.8 / VS 2022 MSBuild 环境中执行：

| 命令 | 本轮结果 |
| --- | --- |
| ./tests/dummy-player/Run-ProvisioningTests.ps1 | 130 项 A2 断言通过 |
| ./tests/dummy-player/Run-InternalSessionTests.ps1 | 119 项真实内部会话/生命周期断言通过 |
| ./tests/dummy-player/Run-BotGatewayTests.ps1 | 72 项网关断言通过 |
| ./tests/dummy-player/Run-AccountIsolationTests.ps1 | 23 项账号/持久化断言通过 |
| ./build/Build-BotService.ps1 -IncludeServer -OutputRoot … | Server/BotService Release 构建通过 |

合计 344 项断言；相较审查前新增 26 项 A2 断言。Server 仍有原有 MapViewer.CancelButton 隐藏成员和 PlayerObject 三处不可达代码警告，构建无错误。Client 本轮未重建，A1 的构建结果保留在历史记录中。

A2 专项使用真实 MirDB 保存/重载、生成地形和真实 PlayerObject；独立 BotService 通过 HTTP 预检、激活、创建、领取、出生和管理。另起子进程在 Provisioning 检查点提交后 Environment.Exit(73)，父进程重载确认 NeedsReview 且无账号/资产，稳定重试不会重新发种子。还覆盖最终提交失败、响应丢失重试、普通保存占用、药品实际消费与不补发、链接阈值重载、失效旧租约、本地队列、跨 run 请求、关服前等待真实后台保存，以及损坏绑定/药品的实际重载隔离。

小型 A2 夹具记录的快照耗时为 0～6 ms，提交加备份为 6～13 ms；备份文件实际生成并验证为 gzip。该数据只说明夹具路径执行成功，不外推生产停顿或容量。

隔离夹具均保留在临时目录，可用相应脚本重新生成：

| 类型 | 临时目录后缀 |
| --- | --- |
| A2 | ZirconBotProvisionTests-766768dd6b604b08b18f5c7f16fc5add |
| A1 | ZirconBotInternalTests-a64fdb4432014960b921fcf53e5aac8b |
| 网关 | ZirconBotTests-6342dca4dcaf4b66a16b289f45b4d9eb |
| 账号 | ZirconBotAccountTests-1d624b0c71794d3abc2acaeebccc0ae9 |

以上均位于 C:\Users\shuai\AppData\Local\Temp 下。测试没有运行正常服务器入口，也未使用现有用户库/系统库。

## 7. 未验收与下一阶段

DevExpress 视图已编译，生产 BotHost 的队列和复制快照已测试，但没有启动窗口进行视觉/点击验收。未启动真实客户端检查画面，也未验证实际地图内容、生产数据规模、目标部署权限/HTTPS/异机接入及容量。不能以隔离夹具通过替代这些验收。

下一阶段从 B/T10 的行为调度与游戏线程单意图执行开始，按依赖接入选怪、导航、战斗、拾取与城镇经济。A2 完成不表示打宝经营功能已经交付。
