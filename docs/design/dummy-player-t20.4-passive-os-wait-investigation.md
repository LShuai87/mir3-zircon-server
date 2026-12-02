# T20.4 无转储 OS 等待状态与请求关联

日期：2026-11-17。**本轮定位了采样时的线程等待状态及最后一条请求的执行边界，尚未定位历史长停顿根因，T20.4 未完成。**

- [结构化报告](evidence/t20.4-passive-os-wait-investigation.json)；[冻结清单](evidence/t20.4-passive/20261117-224026-0538dfd8/manifest.json)。
- [运行入口](../../tools/analysis/investigate_dummy_player_t20_passive.py)；[确定性摘要及摘要校验](../../tools/analysis/summarize_dummy_player_t20_passive.py)。

仅执行一次预登记完整功能诊断，夹具退出 1、观察器退出 0，墙钟 46.805 秒。前六个 Until 通过，第七个 `independent return sells real combat loot at NPC` 失败，耗时 16453.036ms，退出异常为 `System.NullReferenceException`；不是原 20 秒 Until 的 Timeout。未到达历史 `explicit run can restart stopped role`。全程没有游戏转储；已知锁校准有 23 个 OS 线程快照，能观察到主线程等待。

失败栈位于冻结 GameplayTests.cs 第 708 行的 done 条件、Until 第 616 行。`P` 是 `character.Player`；角色引用已不可用。没有同步移除原因事件，不能直接认定租约过期。未改 Until 条件、20 秒阈值或角色存续断言。

| 等待 | 结果 | 耗时 ms |
| --- | --- | ---: |
| independent gameplay process registers after server | 通过 | 172.523 |
| independent process activates B configuration | 通过 | 2104.311 |
| explicit run retains startup intent across List and Acquire Busy then spawns B role over HTTP | 通过 | 2419.088 |
| independent process travels and kills actual wild monster | 通过 | 6486.186 |
| independent process picks ordinary combat drop | 通过 | 46.553 |
| low HP causes independent return to town | 通过 | 1469.743 |
| independent return sells real combat loot at NPC | 失败 | 16453.036 |

失败阶段主线程在 42 个 OS 采样中均为 `Wait / UserRequest`，进度停在 step=2，陈旧范围 1053.101–13933.675ms；这些采样中该线程 CPU 均为 828.125ms。step=2 的发布位置在 `pump()` 返回后、`Thread.Sleep(10)` 前；该边界能缩小观察范围，不能证明所有空档都耗在 Sleep 内，也不能将 UserRequest 等同于 CLR GC 或业务锁。

Server 两个相邻已记录采样之间相隔 13987.660ms（报告 gap=13987.660ms），GC0/1/2 计数变化为 {'gc0': 1, 'gc1': 1, 'gc2': 0}，进程 CPU 增加 234.375ms。BotService 本轮最长已报告采样间隔 112.143ms。有 GC 发生不等于已度量 GC 暂停时长，不能把整个约 14 秒都归因 GC。

最后一条关联请求 `ebb6e2ee07f3449592734d007ae28241` 是角色 3 的 Command。服务端已执行完成，且 gateway-send-end 与 proxy-forward-end 仍在主线程进度最后发布后的亚毫秒范围内发生。客户端最后记录到 client-response-begin，随后约 4013.055ms 报 Timeout。proxy-forward-end 在源码中位于向 BotService 写出最终响应之前，因此该日志不能证明 BotService 已收到响应；完整链条按事件自身 QPC 排序如下。

| QPC | PID | 阶段 |
| ---: | ---: | --- |
| 4288408934415 | 34512 | client-begin |
| 4288408935520 | 34512 | client-write-begin |
| 4288408937109 | 50880 | proxy-received |
| 4288408938049 | 34512 | client-write-end |
| 4288408938076 | 34512 | client-response-begin |
| 4288408939293 | 50880 | proxy-forward-begin |
| 4288408940696 | 50880 | gateway-received |
| 4288408943218 | 50880 | gateway-queued |
| 4288409084841 | 50880 | gateway-execute-begin |
| 4288409085962 | 50880 | gateway-execute-end |
| 4288409086186 | 50880 | gateway-send-begin |
| 4288409088299 | 50880 | gateway-send-end |
| 4288409088730 | 50880 | proxy-forward-end |
| 4288449064969 | 34512 | client-error |

主线程进度发布 2914 次，已返回调用合计 2.555ms、最长 0.037ms。这些数字不覆盖未返回或未调度时间。外部观察器最长采样间隔 78.541ms；OS 线程状态按线程顺序读取，不是同一时刻的原子进程快照。

离线校验冻结的源码、全部工件 SHA-256/字节数、基础配对清单、二进制及 Server 配置一致性；BotService 配置仅临时 loopback 端口不同，其余 appSettings 一致；不回写原始样本。运行保留默认 GC 配置，Server 的实际 runtime-start 为 serverGC=True，BotService 为 False。默认配置与实际 GC 模式分开记录。

该证据排除了“本轮 dump 干预造成这段空档”的解释，也显示该 Command 的 coordinator 执行已经结束；仍不能排除后续响应写出、CLR 等待或 OS 调度问题，更不能据此证明历史启动/重启超时同因。ETW 仍缺 Suspend/Restart 和调度事件。

后续克隆快照校准与有界诊断见 [克隆快照报告](dummy-player-t20.4-clone-snapshot-investigation.md)。T20.4/T20 继续未完成，B 不整体放行；未执行 T20.5，未部署，未改 canonical 容量结果。
