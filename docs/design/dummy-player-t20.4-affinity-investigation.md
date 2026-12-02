# T20.4 线程亲和性、直连对照与 activate 超时取证

日期：2026-11-18。预登记六轮，实际启动五轮：四轮通过，一轮在 activate 阶段触发原 20000ms Until 超时，第六轮未启动。矩阵状态 incomplete，不能作为完整的三组配对实验。

本次把新复现的主要空档定位到同步检查点提交，以及客户端 OS I/O／硬缺页等待；Server 没有出现实际 GC 收集。历史 plan-start／restart 的 20 秒失败是否同因仍未证明，T20.4 保持未完成。

原始清单：`docs\design\evidence\t20.4-affinity\20261118-091708-3b4af72e\manifest.json`。原 20 秒 Until、24×24 地图、导航预算和功能断言保持原值；默认 GC 代理、默认 GC 直连、临时 GCNoAffinitize 代理各计划两轮，第二组逆序。仅采集器提升权限，Server 与 BotService 保持普通权限。人工 GC、350ms Sleep 和锁等待在真实 x64／x86 CLR 校准通过。

## 实际运行与证据完整性

| 轮次 | 退出码 | 墙钟秒 | activate ms | 初次计划启动 ms | 计划重启 ms | 显式重启 ms | 最长 Server CLR 暂停 ms |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| 01-proxy-noaffinitize-0 | 0 | 18.657 | 2126.0597 | 2122.2420 | 2109.4716 | 2093.4089 | 0.0481 |
| 02-direct-noaffinitize-0 | 0 | 18.227 | 2111.3520 | 2134.1477 | 2102.4691 | 2094.9309 | 0.0289 |
| 03-proxy-noaffinitize-1 | 0 | 18.180 | 2117.1514 | 2107.4920 | 2105.9167 | 2106.9357 | 0.0393 |
| 04-proxy-noaffinitize-1 | 0 | 18.437 | 2109.7361 | 2106.9913 | 2100.7649 | 2106.2060 | 0.0280 |
| 05-direct-noaffinitize-0 | 1 | 34.997 | 20015.1938 | 未到达 | 未到达 | 未到达 | 0.0344 |
| 06-proxy-noaffinitize-0 | 未启动 | — | — | — | — | — | — |

五次实际运行的双进程生命周期、runtime 日志首尾和阶段记录均完整，ETW 丢失事件均为 0。失败轮保留控制台、阶段 QPC、请求关联 ID、线程调度、I/O／硬缺页、线程亲和性、冻结源码／包及摘要。四次通过不抵消第五次失败。

采集错误：`TimeoutError('E:\\workspace\\mir3-zircon-server\\docs\\design\\evidence\\t20.4-affinity\\20261118-091708-3b4af72e\\game-06\\ready.json')`。原执行器在各轮间离线解码 ETL；第五轮解码耗时 120.35 秒，超过采集器等待下一轮授权的 120 秒期限，与随后没有 game-06/ready.json 的记录吻合，第六轮没有目标进程。未留采集器退出码，因此不把推定的退出码写作实测值；结构化证据保留解码起止时间及冻结采集器的超时条件行。未启动不记为游戏失败或通过。

后续执行器已将离线解码移到全部采集结束之后，并检查解码退出码及服务 PID；该调整仅修正取证编排，未用于重跑本矩阵。已执行脚本的冻结副本与 incomplete 清单保持原样。

## 新复现的 20 秒超时

轮次 `05-direct-noaffinitize-0`，Server PID 14120／主线程 36548，BotService PID 2208／主线程 24240。服务主线程的 ETW Thread/Start 父进程／线程与 Server 启动调用对应，运行时记录确认客户端与服务端执行均为 managed thread 1。

原 Until 在 `activate` 阶段耗时 20015.1938ms 后失败；异常为 `Timeout: activate`。后续计划启动、计划重启与 stop-all 后显式重启均未到达。关联请求 `7559e691cf5a434e9a9ff3bb7534af1d` 为 ActivateConfiguration。

| 事件 | 相对 activate 阶段开始 ms | 说明 |
| --- | ---: | --- |
| client-begin | 2063.5324 |  |
| client-write-begin | 2063.8287 |  |
| gateway-received | 2063.9571 |  |
| client-write-end | 2064.0759 |  |
| client-response-begin | 2064.0794 |  |
| gateway-queued | 2064.3975 |  |
| gateway-execute-begin | 2076.2566 |  |
| gateway-expired | 4171.7890 | 已被主线程认领，超过 2100ms 后返回 Unknown |
| gateway-send-begin | 4171.8201 |  |
| gateway-send-end | 4172.0720 | 服务端发送 API 完成，不证明客户端已收到 |
| gateway-execute-end | 9057.4161 | 同步检查点结束后执行返回 |
| client-response-headers | 18029.1364 | GetResponse API 返回的记录点，不是线上首包时间 |
| client-error | 19225.0206 | RequestCanceled，未完成响应确认 |
| Until 失败 | 20015.1938 | 原超时阈值未改 |

控制台检查点及慢操作原行：

```text
[2026年11月18日 1:24:27]: Bot checkpoint: snapshot=12ms commit+backup=7ms
[2026年11月18日 1:24:35]: Bot checkpoint: snapshot=0ms commit+backup=7506ms
[2026年11月18日 1:24:35]: Bot checkpoint: snapshot=0ms commit+backup=83ms
[2026年11月18日 1:24:35]: Bot checkpoint: snapshot=0ms commit+backup=86ms
[2026年11月18日 1:24:44]: Bot checkpoint: snapshot=0ms commit+backup=6978ms
[2026年11月18日 1:24:44]: Bot gateway slow operation: ActivateConfiguration/ 6981ms
```

| 同步窗口 | 墙钟 ms | 主线程离 CPU ms | 已知 Ready 前等待 ms | Ready 后延迟 ms | 未知等待／Ready 划分 ms | CPU 上 ms | DiskIO／HardFault 区间并集 ms |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| serverExecute | 6981.1595 | 6970.8550 | 6970.5370 | 0.2715 | 0.0465 | 10.3045 | 1711.7057 |
| clientRequest | 17161.4882 | 17033.5793 | 17031.9238 | 1.4017 | 0.2538 | 127.9089 | 12158.9192 |
| clientAfterServerSend | 13857.0644 | 13730.5818 | 13729.0702 | 1.2578 | 0.2538 | 126.4826 | 10963.4459 |
| clientAfterHeaders | 1195.8842 | 1194.9145 | 1194.8120 | 0.1025 | 0.0000 | 0.9697 | 1195.4733 |

区间按同一 QPC 时钟裁剪；DiskIO 与同一次硬缺页可重叠，表中取并集，不把二者相加。结构化证据保留全部匹配事件与上下文切换区间，可复核区间起止和缺失 Ready 的部分。

Server Execute 共约 6981ms，checkpoint 日志的 commit+backup 为 6978ms。主线程约 6971ms 离 CPU，Ready 后延迟只有约 0.27ms；其中约 1712ms 与同线程 DiskIO／HardFault 直接重叠，写路径包括 Database/Users.db。其余等待缺少原生栈，不能把全部 6978ms 都归为磁盘写入。最长一次等待约 2675ms，记录 WaitReason 数值 27，未找到可直接匹配的 I/O。

服务端发送完成到 GetResponse 返回间隔约 13857ms，客户端主线程约 13731ms 离 CPU，约 10963ms 与读取／硬缺页区间重叠。单次约 1107ms 硬缺页还与对应读请求及离 CPU 区间吻合；GetResponse 返回后到 RequestCanceled 的约 1196ms 也几乎全部有 I/O／硬缺页区间覆盖。缺少文件名的事件不能据此认定具体模块、杀毒软件或底层存储故障原因。

本轮两进程均没有 GC/Start，失败阶段没有 CLR 暂停重叠，因而这一次失败不能归因于 GC。日志为 NotConnected: RequestCanceled，并明确保留注册／会话身份，没有 Session lost 记录。Unknown 已发送不代表客户端收到或激活已确认；不应重放结果不确定的状态变更指令。

## 同步调用链与冻结源码

以下位置取自实际执行构建的冻结源码，每个位置及文件 SHA-256 均由分析器核验：

- `docs\design\evidence\t20.4-affinity\20261118-091708-3b4af72e\executed-sources\Server\Envir\SEnvir.cs:1340`：`internal static bool BotCheckpoint()`。
- `docs\design\evidence\t20.4-affinity\20261118-091708-3b4af72e\executed-sources\Library\MirDB\Session.cs:207`：`public void Commit()`。
- `docs\design\evidence\t20.4-affinity\20261118-091708-3b4af72e\executed-sources\Server\Bots\BotManagement.cs:205`：`case "ActivateConfiguration":`。
- `docs\design\evidence\t20.4-affinity\20261118-091708-3b4af72e\executed-sources\Server\Bots\BotGateway.cs:122`：`await Task.WhenAny(work.Done.Task, Task.Delay(2100))`。
- `docs\design\evidence\t20.4-affinity\20261118-091708-3b4af72e\executed-sources\BotService\Program.cs:198`：`var activated = Send(request);`。
- `docs\design\evidence\t20.4-affinity\20261118-091708-3b4af72e\executed-sources\BotService\Program.cs:258`：`try { response = http.GetResponse(); }`。

ActivateConfiguration 校验配置并更新候选对象后，在 Server 主线程同步执行 checkpoint；BotCheckpoint 调用 Session.Save(false) 与 Session.Commit()，Commit 继续保存系统／用户数据、备份和文件替换。成功提交后 coordinator 才返回 Ok。网关等待 2100ms 后，对已经认领的未完成工作返回 Unknown；BotService 仅在取得 Ok 且 digest 匹配后更新本地活动配置。客户端 HTTP 的 4000ms 配置不是操作系统挂起／缺页下整个调用耗时的严格上界。

现有证据未证明某段锁实现错误、持久化语义错误或可以安全异步提交。修改持久化顺序或重放 Unknown 会改变状态与资产一致性，不能作为这轮定因的最小修复。

## 线程亲和性观察与候选配置边界

进程外探针每 100ms 查询 GetThreadGroupAffinity、GetThreadIdealProcessorEx、GetThreadSelectedCpuSets 及优先级；不暂停线程、不抓转储、不修改调度。下表的单 CPU 线程仅表示抽样掩码，不能凭掩码认定其为 GC 工作线程。GC 线程身份需要同一轮 ETW GC/Join；本次 Server 没有实际收集，身份观测数均为 0。

| 轮次 | Server 抽样数 | 仅观测到单 CPU 掩码的线程数 | 以 GC/Join 识别的工作线程数 | API／线程读取错误数 | 最大观察器间隔 ms |
| --- | ---: | ---: | ---: | ---: | ---: |
| 01-proxy-noaffinitize-0 | 131 | 16 | 0 | 0 | 170.6969 |
| 02-direct-noaffinitize-0 | 139 | 16 | 0 | 0 | 170.2808 |
| 03-proxy-noaffinitize-1 | 116 | 0 | 0 | 0 | 1686.7893 |
| 04-proxy-noaffinitize-1 | 141 | 0 | 0 | 0 | 154.8594 |
| 05-direct-noaffinitize-0 | 195 | 16 | 0 | 0 | 3109.7146 |

五轮 Server 均没有 GC/Start；表中的极短 Server CLR 暂停出现在进程关闭阶段。前四轮 BotService 各有 2 次 GC/Start，失败轮两进程均无 GC/Start；不能将 Server 无收集扩大为整个矩阵双进程无收集。两个临时 GCNoAffinitize 样本通过没有覆盖实际 GC 失败条件，默认配置也有通过样本，且矩阵少一轮，不能计算配置修复收益。历史 Zed 高优先级占用、历史 GC Ready 延迟与本轮掩码不可拼成同一次完整因果事件。

## 验收状态与下一步

本次复现原 20 秒 Until 机制，主要等待层有同期证据，但失败位于 activate。历史初次计划启动／重启的 20 秒超时及既有 14～55 秒空档仍未逐段对应；本次不回填历史同因结论。T20.4、T20 保持未完成，B 不整体放行。

继续取证需针对原 plan-start／restart 失败阶段补同次 CLR、调度与有界原生等待栈；对同步提交的剩余等待，需同时保留文件／存储延迟证据才能进一步定因。若比较 GCNoAffinitize，须有实际可比收集和同次 GC 线程运行资格，空收集窗口的通过不满足条件。既定失败与 incomplete 矩阵保留，不追加重试来筛选通过样本。

本次只执行 T20.4 启动专项，未执行 T20.5 容量、部署、真实资产或长稳验收。生产行为与 GC 配置未新增修改，原地图、导航预算、容量门槛及 canonical 容量结果保持原样。

离线复核与清理观察分别保存于 `evidence/t20.4-affinity-verification.json`、`evidence/t20.4-affinity-cleanup-observation.json`；离线通过只表示证据及生成文档可复核。
