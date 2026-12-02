# T20.4 经校准 ETW 的运行时暂停定因

日期：2026-11-18。已用 CLR 与调度事件解释本轮实际长停顿；历史启动/重启超时是否同因仍未证明，T20.4 继续未完成。

[结构化证据](evidence/t20.4-etw-investigation.json) · [离线重建与检查](../../tools/analysis/summarize_dummy_player_t20_etw.py) · [采集入口](../../tools/analysis/investigate_dummy_player_t20_etw.py)

仅固定功能采集器通过 Windows UAC 提升权限，校准和游戏由普通权限控制器启动。人工 GC、350ms Sleep 和持锁等待在实际 x64/x86 两种 CLR 进程上验证后，才允许启动游戏采集。采集器不执行任意脚本或游戏，独立会话上限 240 秒、环形 256MiB；失败保留且不自动重试。生产源码、默认运行时配置、原 20 秒 Until 均未修改，没有游戏转储。默认配置仍含 gcServer=true；它不是 Workstation GC，也没有增加 GCNoAffinitize。

首次预登记一次完整功能运行，随后针对已观察到的 GC 暂停再预登记两次独立完整功能运行。两次固定运行不因前一次结果增减；所有尝试保留，未执行 T20.5 的 1/10/50 负载。

| 采集清单 | 游戏 | 退出 | 墙钟秒 | 断言 | 历史显式重启点 ms |
| --- | --- | ---: | ---: | ---: | ---: |
| [20261118-080735-ebf90f58](evidence/t20.4-etw/20261118-080735-ebf90f58/manifest.json) | 01-full-functional-etw | 0 | 58.690 | 478 | 2099.176 |
| [20261118-081511-8e13eb2d](evidence/t20.4-etw/20261118-081511-8e13eb2d/manifest.json) | 01-full-functional-etw | 1 | 26.808 | 未通过 | 未到达 |
| [20261118-081511-8e13eb2d](evidence/t20.4-etw/20261118-081511-8e13eb2d/manifest.json) | 02-full-functional-etw | 1 | 35.972 | 未通过 | 未到达 |

每轮同时要求目标进程 Process/Start 与 Process/Stop 完整覆盖、RuntimeTrace 和功能边界落在生命周期内、ETW 丢失事件为 0；人工 GC/已知等待校准从原始事件重新计算。工件、冻结采集源码及基础配对包摘要逐项验证。等待记录中的 thresholdMilliseconds 是取证触发阈值，实际 Until 超时仍是 20000ms。

| 清单 / 游戏 | PID/TID | CLR 暂停 ms | 主线程离 CPU ms | 等待到 Ready ms | Ready 后调度 ms | 所在功能阶段 |
| --- | --- | ---: | ---: | ---: | ---: | --- |
| 20261118-080735-ebf90f58 / 01-full-functional-etw | 11972/22660 | 5517.7337 | 5503.0285 | 5503.0238 | 0.0047 | wait-long-6 |
| 20261118-081511-8e13eb2d / 01-full-functional-etw | 26524/29616 | 14518.6958 | 14518.6902 | 14518.6862 | 0.0040 | wait-long-6 |
| 20261118-081511-8e13eb2d / 02-full-functional-etw | 26216/53000 | 4088.9840 | 4089.0128 | 4089.0026 | 0.0102 | section-BoundsAndRecovery |
| 20261118-081511-8e13eb2d / 02-full-functional-etw | 26216/53000 | 12400.6216 | 12386.0230 | 12386.0118 | 0.0112 | wait-long-9 |

下列 QPC 使用同一 10MHz 时钟。SuspendEEStart 到 RestartEEStop 是实际运行时暂停边界，CSwitch out → ReadyThread → CSwitch in 区分阻塞和恢复调度；UserRequest 本身不足以归因 GC。此处依靠同时段的 CLR 事件完成归因。

| 游戏 / QPC | 事件 | PID/TID | 关键字段 |
| --- | --- | --- | --- |
| 11972 / 4629010923474 | GC/SuspendEEStart | 11972/25920 | {"Reason": "SuspendForGC", "Count": "0", "ClrInstanceID": "6"} |
| 11972 / 4629010923531 | GC/SuspendEEStop | 11972/25920 | {"ClrInstanceID": "6"} |
| 11972 / 4629026512141 | GC/Start | 11972/43800 | {"Count": "1", "Reason": "AllocSmall", "Depth": "0", "Type": "NonConcurrentGC", "ClrInstanceID": "6", "ClientSequenceNumber": "0"} |
| 11972 / 4629066099559 | GC/GlobalHeapHistory | 11972/46984 | {"FinalYoungestDesired": "10485760", "NumHeaps": "16", "CondemnedGeneration": "0", "Gen0ReductionCount": "0", "Reason": "AllocSmall", "GlobalMechanisms": "Compaction, Promotion, Demotion, CardBundles", "ClrInstanceID": "6", "PauseMode": "Interactive", "MemoryPressure": "0", "CondemnReasons0": "", "CondemnReasons1": "", "Count": ""} |
| 11972 / 4629066100133 | GC/Stop | 11972/25920 | {"Count": "1", "Depth": "0", "ClrInstanceID": "6"} |
| 11972 / 4629066100265 | GC/RestartEEStart | 11972/25920 | {"ClrInstanceID": "6"} |
| 11972 / 4629066100811 | GC/RestartEEStop | 11972/25920 | {"ClrInstanceID": "6"} |

PID 11972 暂停分段（ms）：`{"suspendEE": 0.0057, "suspendedToGCStart": 1558.861, "gcStartToStop": 3958.7992, "stopToRestart": 0.0678}`。这是运行时边界分解；不能把 GC/Start 前的间隔误称为尚未暂停，也不能将整个暂停都写成 GC 算法执行时间。GC Join 与堆信息保留在结构化证据中，GC 工作线程调度分解见后表；不能把同步等待总和当作额外墙钟时间。硬缺页在同段有 5 条，单条最长报告 5.3293ms，不能代替对整个暂停的解释。


| 游戏 / QPC | 事件 | PID/TID | 关键字段 |
| --- | --- | --- | --- |
| 26524 / 4633264524491 | GC/SuspendEEStart | 26524/13124 | {"Reason": "SuspendForGC", "Count": "0", "ClrInstanceID": "6"} |
| 26524 / 4633264524544 | GC/SuspendEEStop | 26524/13124 | {"ClrInstanceID": "6"} |
| 26524 / 4633276528797 | GC/Start | 26524/45456 | {"Count": "1", "Reason": "AllocSmall", "Depth": "0", "Type": "NonConcurrentGC", "ClrInstanceID": "6", "ClientSequenceNumber": "0"} |
| 26524 / 4633409710169 | GC/GlobalHeapHistory | 26524/29652 | {"FinalYoungestDesired": "10485760", "NumHeaps": "16", "CondemnedGeneration": "0", "Gen0ReductionCount": "0", "Reason": "AllocSmall", "GlobalMechanisms": "Compaction, Promotion, Demotion, CardBundles", "ClrInstanceID": "6", "PauseMode": "Interactive", "MemoryPressure": "0", "CondemnReasons0": "", "CondemnReasons1": "", "Count": ""} |
| 26524 / 4633409710738 | GC/Stop | 26524/13124 | {"Count": "1", "Depth": "0", "ClrInstanceID": "6"} |
| 26524 / 4633409710790 | GC/RestartEEStart | 26524/13124 | {"ClrInstanceID": "6"} |
| 26524 / 4633409711449 | GC/RestartEEStop | 26524/13124 | {"ClrInstanceID": "6"} |

PID 26524 暂停分段（ms）：`{"suspendEE": 0.0053, "suspendedToGCStart": 1200.4253, "gcStartToStop": 13318.1941, "stopToRestart": 0.0711}`。这是运行时边界分解；不能把 GC/Start 前的间隔误称为尚未暂停，也不能将整个暂停都写成 GC 算法执行时间。GC Join 与堆信息保留在结构化证据中，GC 工作线程调度分解见后表；不能把同步等待总和当作额外墙钟时间。硬缺页在同段有 1 条，单条最长报告 0.4879ms，不能代替对整个暂停的解释。

PID 26524 实际终态为 `System.NullReferenceException`（Until Timeout=False）；失败等待：`[{"id": 6, "label": "wait-long-6", "description": "low HP causes independent return to town", "beginQpc": 4633264053408, "endQpc": 4633410100982, "passed": false, "thresholdMilliseconds": 16000, "servicePid": 22788, "milliseconds": 14604.7574}]`。保留原失败，不与历史启动 Timeout 混记。

| 游戏 / QPC | 事件 | PID/TID | 关键字段 |
| --- | --- | --- | --- |
| 26216 / 4633784889546 | GC/SuspendEEStart | 26216/11696 | {"Reason": "SuspendForGC", "Count": "0", "ClrInstanceID": "6"} |
| 26216 / 4633784889607 | GC/SuspendEEStop | 26216/11696 | {"ClrInstanceID": "6"} |
| 26216 / 4633790227374 | GC/Start | 26216/39460 | {"Count": "1", "Reason": "AllocSmall", "Depth": "0", "Type": "NonConcurrentGC", "ClrInstanceID": "6", "ClientSequenceNumber": "0"} |
| 26216 / 4633825777931 | GC/GlobalHeapHistory | 26216/6044 | {"FinalYoungestDesired": "10485760", "NumHeaps": "16", "CondemnedGeneration": "0", "Gen0ReductionCount": "0", "Reason": "AllocSmall", "GlobalMechanisms": "Compaction, Promotion, CardBundles", "ClrInstanceID": "6", "PauseMode": "Interactive", "MemoryPressure": "0", "CondemnReasons0": "", "CondemnReasons1": "", "Count": ""} |
| 26216 / 4633825778910 | GC/Stop | 26216/11696 | {"Count": "1", "Depth": "0", "ClrInstanceID": "6"} |
| 26216 / 4633825778959 | GC/RestartEEStart | 26216/11696 | {"ClrInstanceID": "6"} |
| 26216 / 4633825779386 | GC/RestartEEStop | 26216/11696 | {"ClrInstanceID": "6"} |

PID 26216 暂停分段（ms）：`{"suspendEE": 0.0061, "suspendedToGCStart": 533.7767, "gcStartToStop": 3555.1536, "stopToRestart": 0.0476}`。这是运行时边界分解；不能把 GC/Start 前的间隔误称为尚未暂停，也不能将整个暂停都写成 GC 算法执行时间。GC Join 与堆信息保留在结构化证据中，GC 工作线程调度分解见后表；不能把同步等待总和当作额外墙钟时间。硬缺页在同段有 0 条，单条最长报告 0.0000ms，不能代替对整个暂停的解释。


| 游戏 / QPC | 事件 | PID/TID | 关键字段 |
| --- | --- | --- | --- |
| 26216 / 4634001646148 | GC/SuspendEEStart | 26216/11696 | {"Reason": "SuspendForGC", "Count": "1", "ClrInstanceID": "6"} |
| 26216 / 4634001646316 | GC/SuspendEEStop | 26216/11696 | {"ClrInstanceID": "6"} |
| 26216 / 4634023202141 | GC/Start | 26216/39460 | {"Count": "2", "Reason": "AllocSmall", "Depth": "1", "Type": "NonConcurrentGC", "ClrInstanceID": "6", "ClientSequenceNumber": "0"} |
| 26216 / 4634125651516 | GC/GlobalHeapHistory | 26216/6044 | {"FinalYoungestDesired": "10485760", "NumHeaps": "16", "CondemnedGeneration": "1", "Gen0ReductionCount": "0", "Reason": "AllocSmall", "GlobalMechanisms": "Compaction, Promotion, Demotion, CardBundles", "ClrInstanceID": "6", "PauseMode": "Interactive", "MemoryPressure": "80", "CondemnReasons0": "", "CondemnReasons1": "", "Count": ""} |
| 26216 / 4634125652000 | GC/Stop | 26216/11696 | {"Count": "2", "Depth": "1", "ClrInstanceID": "6"} |
| 26216 / 4634125652050 | GC/RestartEEStart | 26216/11696 | {"ClrInstanceID": "6"} |
| 26216 / 4634125652364 | GC/RestartEEStop | 26216/11696 | {"ClrInstanceID": "6"} |

PID 26216 暂停分段（ms）：`{"suspendEE": 0.0168, "suspendedToGCStart": 2155.5825, "gcStartToStop": 10244.9859, "stopToRestart": 0.0364}`。这是运行时边界分解；不能把 GC/Start 前的间隔误称为尚未暂停，也不能将整个暂停都写成 GC 算法执行时间。GC Join 与堆信息保留在结构化证据中，GC 工作线程调度分解见后表；不能把同步等待总和当作额外墙钟时间。硬缺页在同段有 3 条，单条最长报告 0.6619ms，不能代替对整个暂停的解释。

PID 26216 实际终态为 `System.NullReferenceException`（Until Timeout=False）；失败等待：`[{"id": 9, "label": "wait-long-9", "description": "independent service reaches configured activity area for next hunt cycle", "beginQpc": 4634000530321, "endQpc": 4634125909346, "passed": false, "thresholdMilliseconds": 16000, "servicePid": 28980, "milliseconds": 12537.9025}]`。保留原失败，不与历史启动 Timeout 混记。

## GC 工作线程与完整 CPU 调度核对

离线导出复用原 ETL，不启动游戏。校验冻结源码、输入 ETL/清单及全部导出摘要；按 CPU 逐条核对相邻 CSwitch 的线程身份。每段 Ready 区间同时累计其最终换入 CPU 的全部线程占用，避免只依据换入瞬间归因。窗口首段由第一条 CSwitch 的 OldThread 身份回溯至窗口起点，末段使用最后 NewThread；导出保证整个窗口的 CSwitch 均保留。时间表示被调度区间，包含无法从 CSwitch 单独扣除的中断开销。

| Server PID / 暂停 ms | GC TID / CPU | Ready QPC → 运行 QPC | Ready 后延迟 ms | 该 CPU 最长占用线程 / 优先级 | 占用 ms / Ready 区间比例 |
| --- | --- | --- | ---: | --- | ---: |
| 11972 / 5517.7337 | 43800 / 5 | 4629030983353 → 4629049248155 | 1826.4802 | Zed 21440/31068 / 16 | 1826.4802 / 100.0000% |
| 11972 / 5517.7337 | 23248 / 7 | 4629049248522 → 4629059037095 | 978.8573 | Zed 21440/31068 / 16 | 978.8573 / 100.0000% |
| 11972 / 5517.7337 | 23248 / 7 | 4629026516549 → 4629030982884 | 446.6335 | Zed 21440/31068 / 16 | 446.6335 / 100.0000% |
| 26524 / 14518.6958 | 37780 / 5 | 4633326000354 → 4633362101239 | 3610.0885 | Zed 21440/31068 / 16 | 3610.0885 / 100.0000% |
| 26524 / 14518.6958 | 29652 / 6 | 4633371044265 → 4633398670828 | 2762.6563 | Zed 21440/31068 / 16 | 2762.6563 / 100.0000% |
| 26524 / 14518.6958 | 45456 / 4 | 4633277186697 → 4633301803153 | 2461.6456 | Zed 21440/31068 / 16 | 2461.6456 / 100.0000% |
| 26216 / 4088.9840 | 25428 / 5 | 4633804862775 → 4633811239271 | 637.6496 | Zed 21440/31068 / 16 | 637.6496 / 100.0000% |
| 26216 / 4088.9840 | 39460 / 7 | 4633811239930 → 4633816385640 | 514.5710 | Zed 21440/31068 / 16 | 514.5710 / 100.0000% |
| 26216 / 4088.9840 | 6044 / 4 | 4633821229331 → 4633825777686 | 454.8355 | Zed 21440/31068 / 16 | 454.7527 / 99.9818% |
| 26216 / 12400.6216 | 6044 / 4 | 4634093606212 → 4634125651153 | 3204.4941 | Zed 21440/31068 / 16 | 3204.4882 / 99.9998% |
| 26216 / 12400.6216 | 25428 / 5 | 4634023202324 → 4634052132731 | 2893.0407 | Zed 21440/31068 / 16 | 2893.0407 / 100.0000% |
| 26216 / 12400.6216 | 24820 / 6 | 4634063435286 → 4634070933252 | 749.7966 | Zed 21440/31068 / 16 | 749.7816 / 99.9980% |

调度导出：`docs\design\evidence\t20.4-etw-scheduler\20261118-082536-9db34cfc\manifest.json`；事件数与解码记录一致，丢失事件为 0，相邻线程链断裂数为 0。每个暂停的 16 个 CPU 覆盖、占用汇总和原始换出/Ready/换入事件见结构化证据。

这些样本确认：主线程受 CLR 暂停阻塞；参与 GC Join 的工作线程存在数秒 Ready 延迟，其最终换入 CPU 在对应区间由优先级 16 的 Zed 线程占据。全机仍有大量 Idle，不能称整机 CPU 耗尽。GC 线程在其他 CPU 上运行的资格及亲和性未采集，不能仅据此声称 Zed 是唯一根因或 GCNoAffinitize 已被验证。没有更改、终止外部进程，也没有执行配置修复对照。


## 原启动点补充专项的执行边界

另预登记两轮启动专项，覆盖计划启动及stop-all后显式重启，保留原20秒Until。隔离构建成功，固定采集器的Windows提权启动在60秒后触发TimeoutExpired；清单状态为 `stopped-before-game`，两轮游戏均未启动，不计作复现、通过或校准失败。没有自动重试该清单。失败原件：`docs\design\evidence\t20.4-etw\20261118-083357-56dd8394\manifest.json`；错误全文与构建输出保留在清单及原工件中。


收尾进程/会话检查见[独立观察记录](evidence/t20.4-etw-cleanup-observation.json)：检查时两个已知采集器均退出，按本任务命令行过滤没有残留，logman查询退出0且本任务会话命中0。该观察不能代替角色保存与正常退出验收。

本轮证据将新捕获的长停顿定位到 CLR GC 暂停，排除了该段主线程长时间 Ready 却未获得 CPU 的解释。它不证明历史约 20 秒计划启动、约 55 秒请求空档及旧样本约 14～29 秒空档同因；旧样本缺少同时段 CLR 事件，必须保留未解释状态。没有据此修改 GC、HTTP 超时或业务逻辑，也没有用后续通过覆盖旧失败。

下一步应继续在原启动/显式重启失败点预置同样的校准采集；若仅在其他玩法阶段复现，就按实际范围报告。若提出运行时配置候选，需另立目标主机、CLR、配置与回滚对照，不能将候选直接写入生产。T20.4 和 T20 保持未完成，B 不整体放行。
