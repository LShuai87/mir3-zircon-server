# 假人 A0 独立服务接入实施记录

日期：2026-11-16  
范围：T00、S01～S04，以及 S04 所需的最小 T01 身份隔离。仅交付独立服务接入和控制基础；真实角色生命周期仍属于 A1。

> 本文保留 A0 完成时的历史状态；PendingWorld 占位等限制已由后续 A1 更新，当前进度见 [A1 实施与验收记录](dummy-player-a1-implementation-record.md)。

## 1. 交付结果与边界

已新增独立 net48 可执行工程 BotService、纯协议类库 BotContracts，并接入现有 Server 游戏循环。Server 与 BotService 分别引用 BotContracts，没有彼此项目引用；BotService 不引用 Client、Server、Library、MirDB，不读取 System.db/Users.db。

BotService 可单独构建、部署、启动。游戏服先启动专用 Gateway，服务再注册、维持心跳，退出时注销。游戏服不负责启动 BotService。当前交付是控制台进程，不包含 Windows 服务安装器、常驻进程管理器或管理网页。

生产适配器 `PendingWorld` 的 CanControl 始终返回 false，角色申请明确返回 RoleNotReady。租约、代次、指令结果、清理安全点已用隔离世界夹具验收；没有通过测试夹具伪造生产角色已上线。尚不能生成可见角色、移动、打怪、拾取、购买或出售物品。

## 2. 变更入口

| 入口 | 作用 |
| --- | --- |
| BotContracts/Protocol.cs | 版本化请求/响应、服务和角色标识、ItemRef、结果与错误码 |
| BotService/Program.cs、App.config | 独立进程、注册重试、心跳、有限退避、手动控制命令 |
| Server/Bots/BotCoordinator.cs | 游戏线程会话、租约、控制代次、清理与指令去重 |
| Server/Bots/BotGateway.cs | 专用 HTTP 监听、鉴权、限流、有界队列和发布状态查询 |
| Server/Bots/BotHost.cs | 游戏循环接入和生产适配器占位 |
| Server/Envir/SEnvir.cs | 启动/Pump/Draining/停止顺序与账号入口隔离 |
| Server/DBModels/AccountInfo.cs | Human/SystemBot 持久身份及权限约束 |
| Server/Envir/SConnection.cs、Server/Views/AccountView.cs | 观察入口与普通账号网格编辑限制 |
| build/Build-BotService.ps1 | 独立 Release 出包，可同时构建 Server |
| tests/dummy-player/ | 控制通道测试、真实账号入口与 MirDB 隔离夹具 |

所有网络处理只访问协议和已发布状态。修改会话、租约或世界适配器前必须进入游戏主线程；协调器校验调用线程。当前游戏动作白名单只有只读 Inspect，其他动作返回 Rejected/Unsupported。

## 3. 构建与独立部署

在仓库根目录执行：

```powershell
.\build\Build-BotService.ps1 -IncludeServer
# 单独构建 BotService：
.\build\Build-BotService.ps1
```

脚本使用 Visual Studio MSBuild，要求 .NET Framework 4.8 targeting pack；可用 -MSBuildPath 显式指定。默认 Release，输出到新的临时目录，避免使用原 Server 项目指向现有运行目录的默认 OutDir。可传 -OutputRoot 指定发布目录。

产物分别位于 <OutputRoot>/Server/ 和 <OutputRoot>/BotService/。BotService 运行最小文件为 BotService.exe、BotService.exe.config、BotContracts.dll；PDB 为可选调试文件。目标机器需要 .NET Framework 4.8。Server 继续使用其现有运行依赖和受控数据目录；新构建的 Server 文件夹本身不包含可运行世界所需的地图、游戏数据或配置，不能直接当作完整游戏服启动。

本轮最终 Release 目录：

```text
C:\Users\shuai\AppData\Local\Temp\ZirconBotPackage-36eb629fc7f4423c8ec0de159f66fa06
```

实际打包的 BotService 引用 BotContracts 与标准 .NET 程序集，没有携带游戏库。双方本次只验证协议 v1 同一发布组合；独立升级前仍需验证协议兼容。

## 4. 运行设置与启动顺序

游戏服 Server.ini 增加以下区段，默认配置保持关闭：

```ini
[BotGateway]
BotGatewayEnabled=True
BotGatewayPrefix=http://127.0.0.1:7081/bot/v1/
BotServiceId=local-bots
BotTokenEnvironment=ZIRCON_BOT_TOKEN
BotQueueCapacity=128
BotWorkPerTick=16
BotServiceTimeoutMs=10000
BotLeaseTimeoutMs=10000
```

BotService.exe.config 的 Endpoint、ServiceId、TokenEnvironment 应分别与游戏服对应配置一致。A0 只接受 127.0.0.1 上的专用 HTTP 回环地址，拒绝直接配置公网或其他主机；异机 HTTPS、证书与访问限制需另外设计和验证。

凭据通过两个进程的环境变量传入，长度为 32～256 字符，使用同一份随机值，不能写入 Server.ini、exe.config 或日志。先设置环境变量再启动进程；已经运行的进程不会获得随后设置的环境变量。可在同一个受控 PowerShell 会话里生成随机值，再用该会话先启动游戏服、后启动 BotService，使两个子进程继承相同变量：

```powershell
$botTokenBytes = New-Object byte[] 32
$botTokenRng = [Security.Cryptography.RandomNumberGenerator]::Create()
try { $botTokenRng.GetBytes($botTokenBytes) } finally { $botTokenRng.Dispose() }
$env:ZIRCON_BOT_TOKEN = [Convert]::ToBase64String($botTokenBytes)
# 通过本会话启动已配置的隔离游戏服；确认日志出现 BotGateway ready 后，启动独立 BotService：
& '<OutputRoot>\BotService\BotService.exe'
```

真实部署可以由进程管理器注入同一个凭据；重建凭据时须同步重启使用它的进程。上述示例是操作说明，本轮没有启动实际游戏服。

非管理员部署需由管理员按实际服务运行身份授予这个精确前缀的 HTTP URL ACL，例如以实际 Windows 身份替换占位符执行：

```powershell
netsh http add urlacl url=http://127.0.0.1:7081/bot/v1/ user='<域或机器名>\<游戏服运行用户>'
```

本轮已在当前执行身份下验证监听、关闭及同端点重开；没有替部署账号配置机器权限。启动失败会记录 BotGateway disabled 和原因，正常游戏服继续运行，BotService 会显示未连接。

BotService 提供：

| 命令/参数 | 行为 |
| --- | --- |
| --probe | 只查询已鉴权状态；连接不上退出码 2，鉴权/协议失败退出码 3，配置错误退出码 1 |
| --once | 注册、心跳、注销后退出，适合接入检查；已有活动服务占用时等待，不能作为带超时探针 |
| status | 查询已发布服务状态 |
| acquire ID | 申请控制；当前生产适配器返回 RoleNotReady |
| renew ID / release ID | 手动续租或释放当前进程已持有的角色 |
| inspect ID / observe ID / results ID | 查询受控角色观察与命令结果，当前生产环境需等待 A1 |
| quit 或 Ctrl+C | 停止并尝试注销；无法确认时由游戏服截止机制回收 |

此阶段只自动维护服务心跳，不自动续租角色，也不自动安排玩法。控制台输入仅在交互控制台启用，普通重定向输入不作为控制 API。

## 5. 会话、租约和结果语义

- 服务身份由凭据及配置 ServiceId 授权，单个 Gateway 当前只允许一个活动控制进程；新进程不能覆盖原会话。没有角色的服务同样受超时约束。
- processInstanceId 每次进程启动重新生成。注册使用稳定 registrationRequestId 和完整请求摘要；首次与查询/重试显式区分。同 ID 同载荷返回原会话当前状态，不延长截止；不同载荷返回 Conflict。未知重试返回 RegistrationUnknown，不创建会话。
- 服务心跳默认每 2 秒提交，连接失败退避有上限。服务会话与角色租约分别使用服务器单调时钟，默认均 10 秒；Heartbeat 不延长角色租约，RenewLease 不恢复失效服务。客户端看到新 serverRunId 或失效会话后重新注册。
- 角色持有 generation 与随机 fencingToken。过期/释放后先进入 Releasing，适配器确认旧交互清理结束才允许新控制；不能把撤销标记等同于真实玩家已经退出世界。生产退出、延迟动作清理须 A1 继续实现。
- commandId 必须等于 fencingToken + ':' + commandSeq。序号从 1 开始，严格递增，允许的前跳最多 1024；同 ID 同摘要返回原结果，不同摘要返回 Conflict。结果淘汰后旧序号返回 Unknown，不能换新序号复用旧 ID。
- 结果区分 Accepted、Running 和终态；A0 Inspect 在同一次游戏线程处理里完成。HTTP 请求排队不是角色动作成功。结果支持按 ID 或游标查询，历史缺失返回 HistoryTruncated。
- 超时前未被游戏线程接受的排队任务会取消并返回 Busy；已被接受但响应不确定时返回 Unknown。客户端先查询/观察，不能盲目重放资产操作。
- 结果与去重记录仅在内存中，没有跨崩溃 exactly-once 承诺。ItemRef 已定义实例、容器/槽位、预期数量、操作数量和属性修订；实际资产执行器仍需在同一游戏线程片段校验后执行，陈旧引用验收归 T14/T17/T18。

## 6. 限额与退出顺序

| 边界 | 当前值 |
| --- | --- |
| 单个 JSON 请求体 | 64 KiB；UTF-8；JSON 递归深度 16 |
| 单批角色/结果 ID | 32 |
| 并发 HTTP 处理 | 16 |
| 全局速率 | 每个单调时钟秒窗口 64 个请求；超出返回 Busy/429 |
| 待处理游戏线程队列 | 默认 128，可配置 |
| 每轮游戏循环处理 | 默认 16，可配置 |
| 排队接受期限 / HTTP 等待 | 2 秒 / 2.1 秒 |
| 请求体读取期限 | 3 秒 |
| HTTP.sys HeaderWait / EntityBody / IdleConnection | 各 5 秒 |
| 单租约结果保留 | 最近 128 条 |
| 角色租约数量 / 注册结果数量 | 64 / 128 |
| 注册历史保留 | 至少 60 秒；活动注册仍保留；容量满返回 Busy |
| 单命令 Payload | 最多 4096 字符 |
| BotService HTTP 读写超时 | 4 秒 |

64/128/128 等未暴露到 Server.ini 的值是 A0 固定默认限额；不代表容量基准。本轮没有做慢连接压力、长期负载或真人在线性能测试。

关服先进入 Draining 并撤销会话，等待已经进行中的数据保存结束，再停止 Gateway/调用清理，随后继续原关网络和最终保存流程。此顺序为后续角色退出留出正确位置；生产真实角色清理尚需 A1/A2 联机验收。

## 7. 身份兼容与回退

AccountInfo 新增持久化 ControlMode，Human=0、SystemBot=1。旧数据没有该字段时保持 Human。普通和主密码路径在任何踢人、绑定、失败计数修改或临时提权之前统一拒绝系统账号；改密/重置/激活、角色管理、观察和 Web 变更入口也限制系统身份。系统账号不能取得 Admin/TempAdmin，普通账号网格禁止直接编辑系统行。

真实 MirDB 序列化和旧版缺字段映射已经用临时数据验证。本轮不创建正式系统账号、不迁移或保存当前运行库。一旦后续版本把 SystemBot 身份写入游戏数据，不能直接回退到忽略该身份的旧 Server 二进制；需保留新版本的登录拒绝补丁，或通过受控迁移完成账号隔离后再回退。此处不提供会降级成真人身份的自动回退。

## 8. 验收证据与未完成项

```powershell
.\tests\dummy-player\Run-BotGatewayTests.ps1
.\tests\dummy-player\Run-AccountIsolationTests.ps1
```

| 项目 | 结果 |
| --- | --- |
| 原 Server 改动前构建基线 | 成功，隔离输出 |
| 最终 Server + BotService Release 构建 | 成功，分目录出包 |
| 协调器、真实 HttpListener、独立 BotService 进程 | 72 项断言通过；包含注册重试/占用、独立超时、代次、去重、队列、鉴权、监听重开与服务进程重连 |
| 实际 Server 登录入口与实际 MirDB 保存/重载 | 23 项断言通过；含普通/主密码、在线/离线身份拒绝、无踢人/提权副作用、旧映射缺字段兼容 |
| 正式游戏数据、正式端口 | 未访问；夹具均在显式临时目录，账号夹具要求随机标记 |
| 真人移动/受击、地图加载及真实假人上线退出 | 未执行，T00 对应基线和 A1 门槛尚未通过 |
| HTTPS/异机部署、目标部署账号权限、慢连接压力/容量 | 未执行，A0 不开放异机接入 |

账号夹具包含一名战士、一张地图模型、一个 NPC 和一个物品模型；没有真实地图地形、移动或战斗。测试使用实际编译的 Library/MirDB 序列化实现。构建仍有原有的 MapViewer.CancelButton 隐藏成员及三处 PlayerObject 不可达代码警告，本次未增加同类警告。

最终接入测试目录：C:\Users\shuai\AppData\Local\Temp\ZirconBotTests-0f853c16226d47c2a4dffb1ab3e3ee0b。

最终账号测试目录：C:\Users\shuai\AppData\Local\Temp\ZirconBotAccountTests-f8416dda5ad24a38adb3d688919bf84f。

S01～S03 与最小 T01 已验收；S04 控制协议核心通过夹具验证，真实角色清理安全点待 A1 联验；T00 保留未完成。不能将本记录理解成 A0/A1 整阶段联机放行或完整假人产品验收。
