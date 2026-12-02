# T20.4 补充取证：初始化子阶段与观察器覆盖

日期：2026-11-17。状态：**完成两组预登记的补充诊断，启动超时定因仍未完成。**

本次补齐了此前注册前区间的阶段计时和主线程原生ID，在4次子阶段专项中再次观察到慢初始化：代理/诊断关组在注册等待开始前耗时36.997秒，其中29.063秒位于管理预检、激活与两次角色创建的计时区间。后续两次检查点细分未复现长停顿。这里的慢初始化发生在原20秒等待点开始之前，不是一次启动等待超时，也不能解释历史计划启动/显式重启超时。

## 1. 范围与执行身份

沿用[首次T20.4报告](dummy-player-t20.4-startup-investigation.md)的默认GC、24×24夹具地图、普通角色生命周期及20秒Until；进程外看门狗仍为180秒。未修改生产源码、原功能测试源码或旧专项夹具。子阶段探针只加入临时编译副本，临时源码的每个替换锚点要求唯一匹配。原GameplayTests、InternalSessionTests和StartupHarness按各轮构建前的摘要完整保留。

新增[诊断入口](../../tools/analysis/investigate_dummy_player_t20_initialization.py)、[子阶段计时器](../../tools/analysis/t20_4_startup/InitializationTiming.cs)、[预热观察器](../../tools/analysis/t20_4_startup/Watch-StartupInitialization.ps1)及[离线复核器](../../tools/analysis/summarize_dummy_player_t20_initialization.py)。BotService仍独立构建，未增加Server/Library/MirDB依赖；一次配对构建完成后再串行运行对应矩阵，未与负载或其他构建并发。

- 第一组：[构建前预登记及原始索引](evidence/t20.4-initialization/20261117-173419-8effccb3/manifest.json)，[子阶段/QPC/请求关联](evidence/t20.4-initialization-investigation.json)。固定直连开、代理开、代理关、直连关，共4次。
- 第二组：[检查点细分预登记及原始索引](evidence/t20.4-initialization/20261117-173855-ad0d0cf5/manifest.json)，[检查点/QPC/请求关联](evidence/t20.4-checkpoint-investigation.json)。在第一组新发现之后，先细分再预登记代理开、代理关，共2次；不是为选择通过结果追加的验收样本。

两组Server专项二进制身份不同，原件逐份记录exe/config和构建输出摘要，不与先前8次结果拼成相同版本的验收重复。每组683项执行源码摘要稳定，第一组731个、第二组713个工件摘要已复核（含各自683份执行源码快照）。逐轮实际config副本可复核，分析JSON也记录离线复核器自身摘要。

准备期两次锚点唯一性校验失败，分别为Config.BotServiceId和BotManagement构造器在其他用例也出现；在构建或启动游戏进程之前就拒绝执行，游戏运行次数均为0。失败目录、原manifest与说明原样保留：[第一次](evidence/t20.4-initialization/20261117-173404-dbf6e9a0/preparation-failure.json)、[第二次](evidence/t20.4-initialization/20261117-173829-67bce9a9/preparation-failure.json)。修正仅缩小到初始化上下文；未删除失败或补造成功轮次。

## 2. 全部运行结果

第一组：

| ID | 路径/诊断 | 进程墙钟ms | 启动→注册等待ms | Setup区间ms | 最长启动等待ms |
| --- | --- | ---: | ---: | ---: | ---: |
| 01-direct-diag-1 | direct/开 | 18642.199 | 672.986 | 391.145 | 2112.437 |
| 02-proxy-diag-1 | proxy/开 | 24493.896 | 512.741 | 316.869 | 2105.036 |
| 03-proxy-diag-0 | proxy/关 | 60443.449 | 36997.266 | 32789.117 | 2105.464 |
| 04-direct-diag-0 | direct/关 | 18157.174 | 491.018 | 288.309 | 2104.951 |

4次退出0，20次角色启动转换及52个原20秒等待点通过。进程墙钟合计121.737秒；两次诊断各49个请求全部完成，最大129.268ms。每轮夹具报告27项断言，原始输出28个ok行，额外1行来自InternalSessionTests自己的地图断言。

第二组：

| ID | 路径/诊断 | 进程墙钟ms | 启动→注册等待ms | Setup区间ms | 最长启动等待ms |
| --- | --- | ---: | ---: | ---: | ---: |
| 01-proxy-diag-1 | proxy/开 | 18412.475 | 488.890 | 305.494 | 2106.186 |
| 02-proxy-diag-0 | proxy/关 | 18319.929 | 531.699 | 312.448 | 2109.475 |

2次退出0，10次角色启动转换及26个等待点通过。进程墙钟合计36.732秒；诊断组49个请求全部完成，最大95.914ms。两组均没有连接/会话丢失、代理错误、子进程非零退出或看门狗超时。失败即停止规则没有触发；两组各自按声明次数结束，没有继续追加样本。

## 3. 新慢区间能证明什么

第一组03-proxy-diag-0，Server PID57120、主线程原生ID19952：

- 启动→entry计时点3028.118ms；entry→注册等待33969.148ms，合计36997.266ms。
- Setup区间32789.117ms；Session构造计时区间2657.016ms、写合成地形区间970.305ms。
- management-preflight-begin→management-provision-end为29063.244ms，QPC与UTC均对应2026-11-17 17:35:49.944～17:36:19.007（北京时间）。源码覆盖Preflight、ActivateConfiguration、alpha与beta两次Provision。
- 该区间Server进程累计CPU只增加109.375ms，GC三代计数均不变。**这些计数不能证明运行时未暂停，也不能区分锁、线程池、文件系统或系统调度。** 这组关闭可选诊断，没有外部线程快照或运行追踪。
- 注册等待本身206.524ms，后续最长启动等待仍约2.1秒。

计时点使用同一QPC，但还会读取当前进程CPU、线程ID与GC计数；本次没有独立测出计时点自身开销，区间也包含JIT等一次性成本。因此29.063秒仅限定到这一组操作及探针开销，不证明其中某一个调用发生阻塞，更不能视为历史超时的唯一根因。

另外，第一组02与03从末尾exit标记到Python收到进程返回，还分别约6218ms、6224ms；这段包含计时文档写出、运行时/进程退出与父进程回收等待，尚未细分。完整墙钟已保留，不能把这些时间全部塞入Setup，也不能把它们解释成相同原因。

## 4. 检查点细分与源码关系

源码核查发现：GameplayTests.Setup调用BotManagement的Preflight/ActivateConfiguration/Provision；Provision调用同步checkpoint回调。[SEnvir.BotCheckpoint](../../Server/Envir/SEnvir.cs)依次调用Session.Save(false)和Session.Commit；[MirDB.Session](../../MirDB/Session.cs)的Save会派发SaveObjects任务后Task.WaitAll，Commit再执行正常系统/用户持久化。此调用关系同时存在任务等待与文件I/O，源码本身不能判断29秒落在哪一层。

第二组仅在临时GameplayTests副本中将回调包装为“记录起点→原BotCheckpoint→finally记录终点”，不替换或跳过真实持久化。另细分Preflight、激活和每个Provision，保留原日志中的snapshot与commit+backup计时。每轮共5次检查点（包括后续正常配置激活），所有调用为7.094～17.749ms；原日志snapshot为0～7ms、commit+backup为7～11ms。**本组没有复现长检查点，因此不能认定29秒是写盘导致，也不能由本组排除历史间歇等待。**

## 5. 观察器改进与仍有的缺口

旧观察器在首次有效进程/线程读取和JSON序列化前便发出ready。本次观察器先预热这些路径，再写出并Flush ready；只枚举Server/BotService名称，仍按绝对GUID临时目录过滤。每个采样同时记录整体begin/end、每个目标线程读取begin/end，避免把批次开头QPC当成所有线程的瞬时状态。不会挂起线程。

第一组01/02和第二组01分别在entry后225.504/243.721/216.663ms取得Server线程读取起点；各有2/1/1份完整位于初始化区间内的主线程快照，所见均为Running。它们都发生于较快的初始化样本，不覆盖第一组03的慢区间；这些稀疏读取区间也不是连续或原子观测。

第一组02仍出现6930.955ms采样起点间隔，其前一采样整体读取耗时6667.470ms，而该批Server自身的线程读取只有约9ms。其余时间位于该批剩余枚举/进程筛选/读取等路径，未进一步拆分。这个新样本证明观察器自身的读取批次也能出现多秒耗时，**不能回推旧05轮17.455秒空档的原因，更不能把观察器空档直接当作目标进程暂停。** 其他两次诊断最大采样起点间隔约314.064/312.823ms。

本次复用同一会话已失败的ETW权限预检原件，没有再试提权、没有采集到ETW或完成已知暂停校准。WPR未录制、原有8次工件未改。外部调度/等待事件、调用栈，以及慢样本的同步证据仍缺失。

## 6. 复核命令及状态

~~~powershell
python tools/analysis/summarize_dummy_player_t20_initialization.py --manifest docs/design/evidence/t20.4-initialization/20261117-173419-8effccb3/manifest.json --check
python tools/analysis/summarize_dummy_player_t20_initialization.py --manifest docs/design/evidence/t20.4-initialization/20261117-173855-ad0d0cf5/manifest.json --output docs/design/evidence/t20.4-checkpoint-investigation.json --check
python tools/analysis/summarize_dummy_player_t20_startup.py --manifest docs/design/evidence/t20.4-startup/20261117-170945-001dec59/manifest.json --check
python tools/analysis/replay_dummy_player_t20_fix.py --check
~~~

历史T20.1/2、T20.3修复前后进展/82项安全检查与证据字节复核均通过；旧失败不被此次通过覆盖。两组配对构建均成功，仅有原有CS0108/CS0162警告。

后续仍需在具备采集能力的隔离会话中完成ETW校准，覆盖原完整功能场景的计划启动/显式重启超时；同时预置当前初始化子阶段、细分checkpoint的Save/Commit和计时器自身成本，覆盖慢样本后再依据同步证据定因。注册前慢初始化是新线索，与原超时是否同因尚未证明。

没有新增生产行为、GC、地图、刷怪、导航预算或容量阈值修改；T20.5的1/10/50负载和目标部署尚未执行。本次补充证据不解除T20.4未解释风险，T20保持未完成，B不整体放行。

后续已增加[进程外转储校准及原计时探针边界](dummy-player-t20.4-snapshot-investigation.md)：独立校准恢复已知锁等待栈，预登记的2次游戏专项未复现此前慢初始化、未触发长等待转储。历史29秒区间仍缺同步证据，不能由新探针的较小开销反推其原因。

完整功能与首次发布前的取证进展见[完整功能条件转储](dummy-player-t20.4-functional-snapshot-investigation.md)。该校准不是CLR加载器/调度校准；实际Sleep栈不能解释此前29秒区间。
