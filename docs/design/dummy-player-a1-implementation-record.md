# 假人 A1 内部会话实施与验收记录

日期：2026-11-16  
范围：T00 隔离基线收尾、S04 真实角色联验、T02/T03/S05/T04。承接 [A0 记录](dummy-player-a0-implementation-record.md)。

## 1. 交付结果

独立 BotService 现可注册游戏服、领取已有 SystemBot 角色的租约，再请求 Spawn/Despawn。游戏服用无 TCP 的内部 SConnection 承载普通 PlayerObject，所有出生、观察、退出和租约失效清理均在游戏线程执行。注册和 Acquire 本身不创建账号或出生；只接受当前用户集合中的已有、未删除、无外部绑定的 SystemBot 角色。

BotService 仍只引用 BotContracts 与系统库，不访问游戏数据库，不引用 Server、Client、Library 或 MirDB。游戏服先开、服务后开，以及服务独立退出、强杀、重新启动均已用实际独立进程联验。生产控制口仍默认关闭，仅支持回环 HTTP；跨机器部署与 HTTPS 未在本阶段开放。

本阶段交付单角色生命周期。创建/模板/持久化绑定归 A2；自动移动、选怪、打怪、拾取和经济行为归后续阶段。现有控制台不是 Windows 服务安装器，也不是批量管理后台。

## 2. 实现入口

| 文件 | 实现 |
| --- | --- |
| Library/Network/BaseConnection.cs | 显式内部构造；无 TCP、无收发队列；跳过网络 Process/Enqueue；安全重复关闭 |
| Server/Envir/SConnection.cs | 仅允许未绑定 SystemBot 构造内部会话；保留账号、语言、Stage；不进入公网连接/IP 记账；先完成退出再关闭 |
| Server/Bots/BotWorld.cs | 游戏线程适配器；普通角色出生、实际绑定核验、失败回滚、Closing、清理重试、最终关服清理 |
| Server/Models/PlayerObject.cs | StartGame 返回执行结果；内部失败保留引用供回滚；跳过本人 StartGame 大型投影；取消主动意图与未完成交互；补齐半退出重试 |
| Server/Bots/BotCoordinator.cs | Spawn/Despawn、非终态结果与完成游标；服务/角色双重期限、代次及去重继续生效 |
| Server/Bots/BotHost.cs | 使用实际世界适配器；关闭控制口后持续清理；最终保存前清理角色 |
| BotContracts/Protocol.cs | 观察补充对象/地图/位置/HP/死亡信息 |
| BotService/Program.cs | spawn/despawn 控制台命令；角色独立自动续租；失效后不自动重新领取或上线 |
| tests/dummy-player/InternalSessionTests.cs、Run-InternalSessionTests.ps1 | 以真实 Server 源码编译隔离入口；实际 MirDB、地形加载、Socket 真人连接、HTTP 与 BotService 子进程 |
| build/Build-BotService.ps1 | 独立 Release 输出，中间文件同样隔离到指定输出根目录 |

## 3. 生命周期与失败语义

Acquire 只保留控制权。Spawn 保存账号、角色、内部会话及玩家的局部引用，再调用普通 PlayerObject.StartGame。除了返回值，还检查世界 Node、Character.Player、Connection.Player 和 Game Stage；不能以返回 true 代替实际进入世界。原 MapObject.Spawn(MapRegion) 在多次失败后的返回值有历史问题，本阶段通过适配器检查封堵，没有改动共享出生算法。

出生失败立即尝试普通退出回滚；若回滚依赖也发生异常，角色保持 Closing、控制权不释放，命令保持 Running。后续游戏 tick 继续清理，清理完成后该出生命令才变为 Rejected。同 ID 重试只返回已记录结果。重复 Spawn 不产生第二个实体。

Despawn、租约到期、服务失效和本地撤销会取消尚未执行的转向/移动/采集/攻击/施法/采矿/骑乘意图，并取消交易、NPC 页面和邀请引用。已发出的延迟伤害保留，随后复用普通战斗下线宽限规则；等待期间角色仍占据世界、受击并可死亡，不获得隐身或无敌。最终退出再次清理等待期间新收到的邀请。

清理未完成时保留旧控制权的隔离，不向新控制器开放。Despawn 的命令结果在实际解除账号、会话、角色及世界绑定后才成为 Succeeded/Offline；期间为 Running/Closing。部分 Despawn 已移除 Node、但还残留玩家集合/绑定时，重试继续完成剩余清理。

内部角色不构造本人 StartGame 大型登录快照，无本人发送队列。其他正常初始化仍执行，普通附近玩家通过世界广播看到角色；内部会话不支持附着观察，普通真人的观察与转发保留原路径。其他无人消费的小包仍可能被构造后丢弃，本阶段不承诺零投影分配成本。

本地关闭 Gateway 会关闭监听并进入 Draining，持续游戏 tick 清理。即使随后把配置开关改回开启，已关闭监听也不会自动恢复，需要正常重启游戏服。最终停止在没有后续 tick 的情况下调用普通 StopGame 完成清理；无法清理时抛出错误，不把残留实体当作成功清理后继续最终保存。SEnvir 的调用顺序已核对为等待在途保存后、最终快照前；完整线上停服/磁盘故障演练归 A2 和部署验收。

## 4. 隔离验收

执行入口会生成带随机标记的临时根目录，实际 Server 夹具拒绝非临时目录或缺失/错误标记。所有数据库、备份、地形、进程工作目录、构建及中间文件位于该隔离目录。未启动正常生产游戏入口，未访问或修改当前运行 System.db/Users.db。

| 验证 | 结果与范围 |
| --- | --- |
| Run-InternalSessionTests.ps1 | 119 项断言；真实内部会话、世界生命周期、普通 Socket 真人、HTTP 和独立服务进程 |
| Run-BotGatewayTests.ps1 | 72 项通过；A0 注册/权限/队列/期限/去重/结果/未知状态回归，使用隔离世界夹具 |
| Run-AccountIsolationTests.ps1 | 23 项通过；实际账号入口、普通/主密码、权限及 MirDB 保存重载兼容 |
| Build-BotService.ps1 -IncludeServer | Server、BotContracts、BotService Release 构建通过，分别输出 |
| Client.csproj Release | 共享 BaseConnection 的另一使用方构建通过；未启动客户端界面 |
| Git whitespace | 使用 core.whitespace=cr-at-eol 检查，通过 |

本轮可复核输出均保留在本机临时目录：

- 内部会话夹具：C:\Users\shuai\AppData\Local\Temp\ZirconBotInternalTests-55ec6f7a981b4b2f8f401cdfefde9a4f。
- 接入回归：C:\Users\shuai\AppData\Local\Temp\ZirconBotTests-7c14088958274a6080201a6bdac1f10d。
- 账号回归：C:\Users\shuai\AppData\Local\Temp\ZirconBotAccountTests-895774c2aa3a46729e13ca1909f0bc41。
- 最终发布包：C:\Users\shuai\AppData\Local\Temp\ZirconBotPackage-be576ad546cf4a96a8513cd6a5ac42b6。
- 客户端构建：C:\Users\shuai\AppData\Local\Temp\ZirconBotClientBuild-ef70fd2a3cfb4d34ae1879a1707995ad。

生命周期断言包含：内部构造拒绝 Human；一万次本人发包/网络处理无队列与记账；真人登录/移动/占格/双方受击/广播/断线/观察；12 轮上下线；构造、绑定前及绑定后失败；回滚依赖恢复；半退出重试；跨线程访问拒绝；注册不出生；命令丢失结果后的相同 ID 对账；重复/改载荷/竞争退出；服务活跃但角色独立过期；迟到命令和旧 fence 拒绝；本地撤销；生产 BotHost 关闭、清理、重启和最终退出。

跨进程部分使用实际 HttpListener 和实际 BotService.exe 子进程。验证服务后启动、反复出生/退出、跨过默认 10 秒期限的自动续租、竞争进程拒绝、正常注销退出、强杀进程、战斗宽限期间禁止替代、清理后新进程重新领取。HTTP 请求未被游戏线程领取而超过截止后，验证返回 Busy 且不产生实体；相同 ID 可以重新提交该未接受请求。已接受请求的响应丢失以读取后丢弃响应、再同 ID 查询模拟，证明去重执行；实际物理网络分区未单独搭建，通过独立进程终止和受控期限推进验证失联后的服务端处理。

地形由夹具生成 24×24 字节地图，经真实 Map.Load 读取。真人使用实际接受的回环 TCP 会话进入正常 PlayerObject 生命周期，断言协议队列及世界集合；这证明服务端可见性、占格和广播路径，不等同于真实客户端渲染验收。死亡验证使用现有 Safe 战斗地图配置跳过资产掉落/结算分支，确认正常伤害与死亡流程；经济结算、死亡掉落资产和真实交易清理需随后续任务验证。

Server 构建有既存警告：MapViewer.CancelButton 隐藏成员、PlayerObject 三处不可达代码；Client 构建通过。未把这些警告计作新增失败。

## 5. 操作方式与后续边界

构建：powershell -File build/Build-BotService.ps1 -IncludeServer。沿用 A0 的 BotGateway 配置及环境令牌，默认关闭。正式用户库目前没有本阶段新增的创建/授权绑定管理入口；不要为了试运行手工修改真人账号或正式数据库。A1 的已有 SystemBot 来自显式隔离夹具，A2 再建设持久化绑定、授权名单、预检和受限创建。

操作顺序：启动配置好的游戏服 → 单独启动 BotService.exe → acquire 角色ID → spawn 角色ID → observe/inspect/results 角色ID → despawn 角色ID → release 角色ID → quit。Spawn 的 CommandId 在发送前输出；通信不确定时先观察/查询结果，不能把相同业务意图换新 ID 盲目重做。Despawn 处于 Running 时应轮询结果；服务心跳和角色续租分别发送，失效后不会自动重新出生。

T00、S04、T02、T03、S05、T04 的 A1 隔离技术验收完成。目标环境 HTTP ACL/权限、真实地图与客户端画面、批量负载、真实资产交互及完整部署停服尚未验收。A2 和 B 任务保持未完成，不将本阶段标为可以自动打怪/交易的产品交付。
