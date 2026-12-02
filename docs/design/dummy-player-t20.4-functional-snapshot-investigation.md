# T20.4 完整功能场景：条件转储与首次发布前校准

日期：2026-11-17。状态：**完整功能诊断通过，捕获两份实际游戏进程转储；历史超时仍未定因。**

本轮承接[启动专项转储校准](dummy-player-t20.4-snapshot-investigation.md)，把条件采集接入此前失败的完整功能场景。执行一次预登记的`--functional-only`，保留Busy、丢失响应、强杀服务及替代进程等原有步骤，不追加通过样本，不执行容量负载。

## 1. 执行身份与边界

- [冻结执行清单](evidence/t20.4-functional-snapshots/20261117-220638-45e18cda/manifest.json)：691份源码快照、739项工件摘要，构建和执行期间源码一致。
- [结构化复核结果](evidence/t20.4-functional-snapshot-investigation.json)、[工具边界复核](evidence/t20.4-functional-snapshot-tool-review.json)。
- [执行入口](../../tools/analysis/investigate_dummy_player_t20_functional_snapshots.py)、[离线复核器](../../tools/analysis/summarize_dummy_player_t20_functional_snapshots.py)。
- [完整控制台](evidence/t20.4-functional-snapshots/20261117-220638-45e18cda/01-full-functional-trace-1/console.txt)、[26个原等待点](evidence/t20.4-functional-snapshots/20261117-220638-45e18cda/01-full-functional-trace-1/functional-waits.json)、[进程指标](evidence/t20.4-functional-snapshots/20261117-220638-45e18cda/01-full-functional-trace-1/process-metrics.json)。

只修改临时编译副本，生产Server/BotService行为与配置保持原样。Server及独立BotService串行构建完成后运行游戏；转储离线解析在游戏退出后执行。沿用默认serverGC、原合成地图及资源规则、原20秒Until、180秒进程外看门狗，开启RuntimeTrace和外部观察器。本轮构建身份与历史专项分开，不能合并为统一版本验收。

共享标签发布于每个功能段和Until前后；启动/重启类Until在4秒后触发，其他Until在16秒后触发，普通功能段2秒。两份转储上限不变。阈值决定何时采集，不修改原20秒断言。采集会干预目标，不能将采集后的时延当成无干预成绩。

## 2. 两项独立校准

进程外工具新增首次实时发布前的状态：确认目标PID与临时夹具Server.exe匹配后，若2秒仍无有效发布记录，则使用`before-first-live`标签采集。此时主线程原生ID未知，记录为0；不得把0当成已识别线程。PID验证以前的时间尚不覆盖。

独立校准进程先人工Sleep 6秒，再初始化发布器并进入已知锁等待。两次采集均成功：

| 校准段 | 触发年龄 | 转储耗时 | 离线结果 |
| --- | ---: | ---: | --- |
| 首次发布前人工等待 | 2008.098ms | 166.147ms | 还原`SnapshotCalibration.Run` |
| 已知托管锁等待 | 2038.308ms | 169.773ms | 按发布的主线程ID还原`WaitForCalibrationLock`，并找到`HoldCalibrationLock` |

这只校准“已进入托管代码但尚未发布状态”和已知托管锁等待。它没有模拟CLR加载器停顿，也没有取得CLR Suspend/Restart、系统调度或完整原生栈。首次发布前的真实加载异常仍可能没有可解析的托管帧。最后complete之后的输出/退出区间亦不在实时状态覆盖内。

## 3. 完整功能执行

进程退出0，墙钟62.818秒，夹具报告**478项检查通过**，原始日志479条`ok`（地图有独立计数）。26个Until均通过：

| 原功能等待 | 本轮耗时 | 说明 |
| --- | ---: | --- |
| 显式计划遇到Busy后重试启动 | 6493.573ms | 首份游戏转储发生在此，耗时受到采集干预 |
| 停止后显式run重启角色 | 2108.484ms | 此前失败点，本轮通过，未取得该点超时栈 |
| 强杀服务后租约清理 | 9924.008ms | 本轮最长Until，保留原有到期清理语义 |
| 替代服务注册后不自动复起 | 通过 | 保留原有断言 |

进程指标为264个代理计数请求、p95 16.156ms、1次丢失响应重放。RuntimeTrace中268个客户端请求有完整begin/end；代理计数位于部分故障注入提前返回之后，两个计数口径不同。强杀时仍有1次代理HttpListenerException，原始错误完整保留，不能描述为无错误运行。

最长关联Heartbeat请求1594.169ms：写入区间约361.018ms，proxy-received在开始后1576.439ms，Gateway执行约0.0383ms。该请求与首份转储采集重叠，不能作为无采集干预的网络或业务性能结果。

## 4. 两份实际转储能说明什么

| 转储 | 触发标签/年龄 | 采集耗时 | 主线程栈 |
| --- | --- | ---: | --- |
| slow-01 | wait-startup-16 / 4011.340ms | 2471.633ms | `Thread.Sleep` → `GameplayTests.Until` → `Processes` |
| slow-02 | until-end-18 / 2047.550ms | 608.133ms | `Thread.Sleep` → `GameplayTests.Processes` |

两份转储都按发布的原生主线程ID29768定位，主线程栈解析无错误，采集前后标签和序列相同。第一份是计划Busy重试等待，第二份位于“单独stop后不自动复起”的原240次pump/Sleep(10)固定观察循环。标签相同不能证明线程从发布开始就持续阻塞；`Thread.Sleep`也是轮询用例的正常动作，一份栈不能证明整个数秒区间都在同一次Sleep。

首份还显示代理线程在HttpListener.GetContext中；这只是该瞬间的托管调用路径。两份只含Server进程，未同步采集独立BotService栈，不能由此判断BotService的退避、I/O或调度原因，也不能用它们解释历史20秒/29秒事件。部分线程没有托管方法帧，不能将“解析未报错”解释为所有原生等待都已覆盖。

第二份暴露了标签缺口：Until已结束，其后固定2.4秒循环仍沿用`until-end-18`，达到普通功能段2秒阈值，消耗第二份采集名额。因此此前失败的重启点到来时，本轮名额已耗尽；本轮虽通过，也不能声称该点全程有可用条件转储。

当前入口已为原有四段80/80/240/30次固定循环分别补上`wait-long-fixed-*`标签，使用16秒阈值，循环内容和次数保持原样。仅验证生成源码和入口边界，**未重跑游戏，也未重写本轮冻结源码/清单**。当前入口与冻结入口的差异及摘要见工具复核。16秒阈值并不保证永不耗尽两份名额；后续若仍需保留重启点名额，应预登记专用采集预算，不能事后补写覆盖。

## 5. 尚未解释的采样空档

实时发布区间最长0.727ms，外部观察器最大采样间隔2545.204ms，包含其自身转储采集开销。不能将观察器采样空档直接当成游戏线程停顿。

Server内部RuntimeTrace采样器另有5583.368ms空档，发生在低HP返回城镇的6699.827ms等待中，早于两次游戏转储，与采集窗口不重叠。该Until未达到16秒阈值，没有对应转储。它只说明该诊断线程在两次采样之间没有记录，不能证明主线程同步停止，也不能由缺少GC计数变化归因或排除GC、调度与其他等待。该条独立线索继续保留。

## 6. 复核及收尾状态

```powershell
python tools/analysis/summarize_dummy_player_t20_functional_snapshots.py --manifest docs/design/evidence/t20.4-functional-snapshots/20261117-220638-45e18cda/manifest.json --check
python tools/analysis/replay_dummy_player_t20_fix.py --check
```

离线复核校验全部冻结工件及源码摘要、校准方法、实际转储与原生线程ID、26个等待边界、478项通过及历史失败点。工具边界复核确认仓库根目录不能作为采集目标，错误夹具标记在首次发布前被拒绝；新增标签版仍完整保留原Until正文和四段固定循环。构建只有Server既有CS0108/CS0162警告，独立工具0警告0错误。

本轮推进了完整场景及首次发布前的取证能力，但没有历史失败的同步证据。下一轮应先保留历史重启点的采集预算，并补充参与进程同步栈或可用调度/CLR事件；对于低HP返回时的采样空档，需要同时区分诊断线程自身延迟与主线程推进。不得用通过次数或Sleep栈推断根因，不据此改生产行为/GC配置。

T20.4仍未完成，T20不勾选，B不整体放行。没有执行T20.5的1/10/50人负载、目标部署、真人资产闭环或长稳验收。

后续取证已保留全部失败：[双进程配对转储](dummy-player-t20.4-paired-snapshot-investigation.md)、[无转储 OS 等待分析](dummy-player-t20.4-passive-os-wait-investigation.md)、[PSS 克隆快照](dummy-player-t20.4-clone-snapshot-investigation.md)。无 dump 的约 14 秒空档和陈旧进度时的 Sleep 栈进一步缩小观察范围，但不能证明历史启动/重启超时同因。两轮后续玩法终态实际为角色条件中的空引用；x86 进程克隆读取校准失败后没有追加游戏。下一步需要可用且经校准的 CLR 暂停/恢复与调度事件，继续保持 T20.4 未完成。

2026-11-18后续已取得经真实x64/x86人工GC及等待校准的[ETW运行时与调度证据](dummy-player-t20.4-etw-investigation.md)：新样本的数秒至14.519秒空档为CLR GC暂停，并存在GC工作线程Ready后数秒未运行及对应CPU的高优先级线程占用。该结果解除先前工具阻塞，历史启动/重启Timeout是否同因仍未证明。
