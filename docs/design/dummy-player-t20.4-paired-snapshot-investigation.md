# T20.4 双进程同步取证与采集开销控制

日期：2026-11-17。**T20.4 定因仍未完成。** 本轮补齐了独立 BotService 转储路径及历史重启点专用额度，保留采集失败和校准失败。没有证据支持修改生产 GC、超时、地图或玩法。

- [结构化结果](evidence/t20.4-paired-snapshot-investigation.json)；[运行入口](../../tools/analysis/investigate_dummy_player_t20_paired_snapshots.py)；[离线核验](../../tools/analysis/summarize_dummy_player_t20_paired_snapshots.py)。
- Server 与 BotService 按顺序转储，不能称为同一时刻快照。QPC 记录每段干预窗口。
- 原 Until 的 20 秒、done/pump/Sleep(10) 决策保留；主线程进度探针只编译到临时测试副本。step 1 为 pump 前，2 为 pump 后、Sleep 前，3 为 Sleep 后。
- 通用捕获与 critical 捕获分别计数；critical 绑定原描述 `explicit run can restart stopped role`，1000ms 阈值仅保证该阶段可取证，不能当成异常阈值。

| 尝试 | 游戏执行 | 结果 |
| --- | ---: | --- |
| [20261117-222118-559a69b0](evidence/t20.4-paired-snapshots/20261117-222118-559a69b0/manifest.json) | 1/2 | incomplete；RuntimeError('Command failed (1); see E:\\workspace\\mir3-zircon-server\\docs\\design\\evidence\\t20.4-paired-snapshots\\20261117-222118-559a69b0\\01-full-functional-paired\\slow-01-service.analysis.txt') |
| [20261117-222714-d5e8e289](evidence/t20.4-paired-snapshots/20261117-222714-d5e8e289/manifest.json) | 0/1 | incomplete；AssertionError() |
| [20261117-223047-ffa157e4](evidence/t20.4-paired-snapshots/20261117-223047-ffa157e4/manifest.json) | 1/1 | incomplete；RuntimeError('Command failed (1); see E:\\workspace\\mir3-zircon-server\\docs\\design\\evidence\\t20.4-paired-snapshots\\20261117-223047-ffa157e4\\01-full-functional-paired\\slow-01-server.analysis.txt') |
| [20261117-223454-bce4980a](evidence/t20.4-paired-snapshots/20261117-223454-bce4980a/manifest.json) | 0/1 | incomplete；AssertionError() |
| [20261117-223537-5c2782d3](evidence/t20.4-paired-snapshots/20261117-223537-5c2782d3/manifest.json) | 1/1 | stopped-on-failure；无工具终止异常 |

首次尝试校准能恢复双进程已知锁。游戏在 `independent process travels and kills actual wild monster` 超时，50.027秒退出1。通用触发前主线程已停在 step2 达1552.395ms，Server 转储主线程为 Thread.Sleep；随后 BotService 转储用时36321.441ms并报0x80070005，工件缺system-info，离线解析失败。等待总计43512.036ms，重启点未到达。该失败有重大采集干预，不能直接认定为历史超时同因。

第二次使用轻量0x1864转储及独立工作进程3秒上限。校准本身退出0，转储约0.25秒，但自定义方法名缺失，已知锁恢复断言失败，游戏矩阵未启动。此失败也完整保留。

第三次保留完整0x1826内存与独立工作进程，期望3秒超时；但观察器实际恢复耗时11020.093ms，不能声称墙钟硬上限已满足。触发在Setup，转储残缺。之后低HP返回等待30037.405ms失败；其末尾主线程step2已陈旧29302.939ms，外部观察器仍约每62ms读到同一值，Server采样器也间隔29352.422ms。这是发生在dump结束之后的新长空档；没有同步栈，不能简单全部归因采集。第四次将游戏通用额度设为0，但旧校准仍期待通用样本而失败，未构建游戏；第五次校准同步改成critical已知锁，仅在历史重启点允许一对完整转储，工作进程期望等待15秒（实际仍受调度和退出影响），再开始一次游戏。

最终单次游戏退出1，墙钟49.220秒，最终PASS汇总=None，原日志448条ok，记录4个Until；独立观察器退出0。

实际游戏未触发转储；未到达历史重启点。

主线程探针2107次，总计2.777ms，单次最长0.072ms；这些只度量已返回的发布调用，不覆盖线程未被调度的时段。
外部观察器记录主线程进度最长陈旧28339.294ms，step=2，阶段wait-long-4；本次无dump，不能归因本次dump干预，也不能据此认定CLR原因。

- PID 27712，serverGC=True，采样器最长间隔28372.829ms。须与采集窗口关联，不能单凭间隔或GC计数判定暂停原因。
- PID 32588，serverGC=False，采样器最长间隔111.228ms。须与采集窗口关联，不能单凭间隔或GC计数判定暂停原因。

后续已执行[无转储 OS 等待状态分析](dummy-player-t20.4-passive-os-wait-investigation.md)与[克隆快照校准/诊断](dummy-player-t20.4-clone-snapshot-investigation.md)。无dump仍有约14秒空档；克隆在主线程进度陈旧时取得Sleep栈。两轮后续玩法终态为NullReferenceException，不能混写为本报告的Timeout。真实x86 BotService校准未通过，未启动追加游戏，T20.4仍未定因。

离线核验逐项复核源码快照、临时编译源、全部工件摘要及字节数；失败/残缺转储保持原样。完整结果中的栈、请求与QPC供进一步定因。ETW原失败预检仍为Access denied / 0xc5585011，未获取CLR Suspend/Restart或调度事件。已知锁校准不等于CLR暂停校准。

T20.4 的完成条件仍是对主要空档取得足够同步证据，定位具体等待或运行时层；本轮没有满足。首次采集诱发失败、之后采集成功或功能通过都不等价于修复。T20/B不放行；未执行T20.5、未部署、未改变canonical容量结果。
