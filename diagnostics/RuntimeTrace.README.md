# BotService 与服务端关联时序诊断

默认关闭。为两个进程设置 ZIRCON_BOT_TRACE_DIRECTORY（本地可写目录）即可启用；各进程生成 runtime-<pid>-<guid>.jsonl。服务端与 BotService 各自编译同一份诊断源文件，不增加彼此的程序集依赖。不要把环境变量当作生产默认配置；本轮未部署。

## 关联口径

X-Zircon-Bot-Trace 是每次 HTTP 尝试的 GUID N，只接受这一格式。它与业务 CommandId/Sequence 不同；重试会生成新的关联号。相同机器上可用 qpc 和 runtime-start.qpcFrequency 对齐两进程事件；UTC 用于查找窗口。跨机器不可直接相减 QPC，应另做时钟对齐。

服务端记录接收、入队、Tick、执行和发送；BotService 记录请求开始、写入、读取响应头、结束/错误以及服务循环。夹具代理转发该头并记录接收、转发和错误；fixture-input 只记操作名，fixture-until 记录等待区间。排空、接收拒绝、强制结束等路径可能没有完整 execute/client-end，不应假定所有关联均完整。

运行时每约 100ms 检查一次，在约 1 秒或检查间隔达到 250ms 时记录样本，包括 CPU、GC 次数、可用线程池线程和丢弃计数。间隔包含线程调度、GC、序列化和写盘成本；采样间隔与主循环/Tick 间隔只能证明未及时取得进展，不能单独证明 CLR 暂停或操作系统暂停。GC 次数不变也不能排除所有运行时原因。记录实际 serverGC，不能只凭配置判断运行模式。

队列上限 8192 条，超限增加 dropped。文件在写完一个批次后检查 16MiB 停止阈值，可超过一个批次，并非严格字节上限。文件写失败会关闭记录；ProcessExit 最多等待 500ms，强杀可能丢尾部。诊断写盘与进程外采样均有开销。运行时文件不记录请求正文、凭据、认证或 fencing token；夹具战斗轨迹另记录角色和动作，用于隔离环境验收。

## 隔离验证

在仓库根目录顺序运行，每步通过后才进入下一档；容量测试期间不要并行 Release 构建：

~~~powershell
./tests/dummy-player/Run-GameplayTests.ps1 -FunctionalOnly -RuntimeTrace -GcMode Server -DisableServerGcAffinity
./tests/dummy-player/Run-GameplayTests.ps1 -CombatOnly -CombatRoles 1 -CombatSeconds 60 -RuntimeTrace -GcMode Server -DisableServerGcAffinity
./tests/dummy-player/Run-GameplayTests.ps1 -CombatOnly -CombatRoles 10 -CombatSeconds 60 -RuntimeTrace -GcMode Server -DisableServerGcAffinity
./tests/dummy-player/Run-GameplayTests.ps1 -CombatOnly -CombatRoles 50 -CombatSeconds 60 -RuntimeTrace -GcMode Server -DisableServerGcAffinity
~~~

入口创建 GUID 临时库和地图，专用 StartupObject 不启动普通服务器。候选 GC 设置仅写临时夹具 config；Server/App.config 保持原状。20 秒上线、64 实例上限、24×24 地图、随机补怪、普通碰撞、原导航预算、连续三次拒绝停脑、完整 60 秒及逐角色重复/后半段产出标准保持不变。

另一个 PowerShell 可运行无挂起的进程外观察器。先从本轮输出获得实际夹具绝对路径，并确认目录已存在：

~~~powershell
./diagnostics/Watch-BotRuntime.ps1 -FixtureRoot '<本轮 GUID 夹具目录>' -OutputPath '<本轮观察器 JSONL 绝对路径>' -DurationSeconds 180
~~~

发布包中脚本位于 Diagnostics，可从该目录调用。只观察可执行文件路径位于此夹具目录的 Server/BotService，约每 250ms 记录 CPU、工作集、操作系统线程 id、状态、等待原因及 CPU。既不附加调试器也不挂起线程。它不是 CLR suspend/restart 或调用栈证据。观察器先启动并不保证覆盖夹具输出之前的窗口；必须按首条有效进程样本核对覆盖范围。正常退出后连续四个无目标样本结束，最长 300 秒。不要用不兼容共享方式读取正在重定向的外层日志来等待路径；使用可共享读取并保留失败记录。

## 2026-11-17 两端时序阶段结果（历史）

功能 470 项通过；1 人 60015ms 为 14 杀/16 物品/14 去重拾取；10 人 60012ms 为 119/133/118，逐角色标准通过。50 人在 58502ms 中断：角色 10 的 MoveTo 连续 Blocked、Unreachable、TimedOut 触发原停脑规则，不能算 60 秒通过。50 人样本没有达到 250ms 的进程内采样空档，外部观察只覆盖后半程。

首次功能轮捕获 Heartbeat 4122ms 与下一次 List 2868ms 的慢窗口，两端均有秒级采样/循环或 Tick 间隔，未记录相应 GC 次数增加；没有覆盖该窗口的外部线程样本和 CLR 暂停事件，不能归因为 GC。计划启动重试 14671ms，本轮额外专项复查 4934ms，两次均通过原 20 秒门槛。历史计划启动超时与历史 10 人约 55 秒空档没有重现，底层原因仍未确认。T20 继续未完成。

原始文件、SHA256、源码/夹具身份、关联事件和限制见 docs/design/evidence/dummy-player-b-acceptance.json 的 correlatedTimingIteration，以及 timing-investigation.json。旧失败保留在 targetArrivalIteration；不同随机样本不累计，不据此推导容量上限。

## 有界导航记录

同一个开关还启用 navigation-start/search-start/path-ready/move/occupancy-wait/occupancy-cleared/replan/progress/end。按 role + detail.sequence 对齐战斗回执；detail.commandId 仅作命令身份，不含租约凭据。detail.clock/deadline 是服务端夹具时间，外层 qpc/utc 是记录时刻；不得直接用它们减战斗 observation duration。最多记录每命令 96 条中间事件及一条终态；全局队列、文件停止阈值及强杀丢尾限制仍适用，不能凭缺失 end 断言命令未完成。

每条包含原目标和范围、当前格、累计成功步数、累计扩展量、前沿/已发现格数、剩余路径长度及最多八个路径点、移动/动作就绪时间、等待截止和重规划次数。被阻挡下一格最多采样八个对象；搜索期间累计空格/传送格/占位拒绝次数，每轮最多四个占位样本，每个最多四个对象。终态或搜索无路等待最多采样终点周围九格、每格四个对象；这是有界样本，不能当作全区域或完整对象清单。目标位置只查现有九格近邻，null 不能推断目标消失。记录异常被隔离，不改命令结果；默认关闭时不执行这些查询。

导航前沿改用目标优先的有界搜索：已走成本 + 到授权范围的八方向距离，等价估价优先剩余距离更短的格。实际移动仍走 PlayerObject.Move，普通占位、传送格排除、每 Tick 64 次及每命令 4096 次搜索、48 格授权、500ms 等待、两次重规划及原 15 秒截止均保留。该改动减少无关扩展和出路前等待，不承诺解决动态拥堵或目标移动；最新分阶段结果见 acceptance.json 的 navigationIteration。
