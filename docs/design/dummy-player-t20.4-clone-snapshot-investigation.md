# T20.4 进程克隆快照校准与有界诊断

日期：2026-11-17。**T20.4 仍未完成。** 使用 ClrMD `CreateSnapshotAndAttach` 读取冻结的 Windows PSS 克隆，避免对正在运行且未暂停的 CLR 直接做不受支持的栈读取。创建克隆仍会短暂干预原进程，实际窗口与开销保留。

- [结构化结果](evidence/t20.4-clone-snapshot-investigation.json)；[运行入口](../../tools/analysis/investigate_dummy_player_t20_clones.py)；[采集实现](../../tools/analysis/t20_4_paired/CloneTool.cs)。
- 校准门禁：每次克隆创建 ≤250ms，工作进程墙钟 ≤1500ms，恢复已知锁和已知 Sleep 方法边界；未通过则不运行游戏。
- Server 与 BotService 顺序采集，工作进程期望等待上限 4000ms；该设置不能当作 OS 调度下的严格墙钟保证。
- 原 Until 20 秒与玩法不变，不输出全量 dump。每次游戏最多一次通用陈旧进度配对和一次历史重启点专用配对。

尝试 `20261117-225027-b8fed6bc`：stopped-at-calibration；原门禁记录通过=False。

该轮原校准覆盖实际 Server x64 / BotService x86 组合=False。早期校准的两个进程均为 x64，不能证明真实 x86 BotService 可读。

校准门禁失败：clone-02-Server.jsonl: missing known stack。

| 场景 | 进程 | 创建克隆 ms | 工作进程 ms | 结果 |
| --- | --- | ---: | ---: | --- |
| calibration / 1 | Server | 23.4322 | 368.361 | ok=True |
| calibration / 1 | BotService | 24.4644 | 376.216 | ok=True |
| calibration / 2 | Server | 24.6538 | 361.098 | ok=True |

尝试 `20261117-225152-2dfb9935`：stopped-at-calibration；原门禁记录通过=False。

该轮原校准覆盖实际 Server x64 / BotService x86 组合=False。早期校准的两个进程均为 x64，不能证明真实 x86 BotService 可读。

校准门禁失败：clone-01-Server.jsonl: missing known stack；clone-01-BotService.jsonl: missing known stack。

| 场景 | 进程 | 创建克隆 ms | 工作进程 ms | 结果 |
| --- | --- | ---: | ---: | --- |
| calibration / 1 | Server | 25.2301 | 368.959 | ok=True |
| calibration / 1 | BotService | 25.2385 | 377.254 | ok=True |
| calibration / 2 | Server | 24.4759 | 354.892 | ok=True |

尝试 `20261117-225438-2fd2d5f6`：stopped-on-failure；原门禁记录通过=True。

该轮原校准覆盖实际 Server x64 / BotService x86 组合=False。早期校准的两个进程均为 x64，不能证明真实 x86 BotService 可读。

| 场景 | 进程 | 创建克隆 ms | 工作进程 ms | 结果 |
| --- | --- | ---: | ---: | --- |
| calibration / 1 | Server | 25.2301 | 368.959 | ok=True |
| calibration / 1 | BotService | 25.2385 | 377.254 | ok=True |
| calibration / 2 | Server | 24.4759 | 354.892 | ok=True |
| 01-full-functional-clone / 1 | Server | 30.9614 | 404.735 | ok=True |
| 01-full-functional-clone / 1 | BotService | 无 | 150.713 | ok=False |

游戏退出 1、观察器退出 0，墙钟 27.984 秒；记录 6 个 Until，历史显式重启点已到达=False；失败异常 `System.NullReferenceException`，不是原 20 秒 Until 的 Timeout。

`low HP causes independent return to town`：14936.913ms，passed=False。

观察到主线程进度最大陈旧 14682.511ms，step=2、阶段 wait-long-6。

PID 6708 的 runtime 日志保留 2909 条有效记录；未完成末行 1 条，最后有效事件至失败结束相隔 14734.353ms。已记录相邻 sample 最大间隔 1101.805ms、sample 自报最大 gap 110.447ms。两者只描述留存采样，不覆盖尾部缺证窗口；不能作为没有长暂停的证据。

原日志第 2910 行未完成：169 字符，错误 `Unterminated string starting at: line 1 column 165 (char 164)`；原件与摘要保留，未分析该条，未跳过任何中间坏行。

PID 4548 的 runtime 日志保留 981 条有效记录；未完成末行 0 条，最后有效事件至失败结束相隔 271.297ms。已记录相邻 sample 最大间隔 1101.335ms、sample 自报最大 gap 111.790ms。两者只描述留存采样，不覆盖尾部缺证窗口；不能作为没有长暂停的证据。

捕获 1 / Server，触发 `wait-long-6`：

主线程 native TID=47088、GCMode=Preemptive、原始 CLR state=172064；栈边界：

```text
System.Threading.Thread.SleepInternal(Int32)
System.Threading.Thread.Sleep(Int32)
GameplayTests.Until(System.Action, System.Func`1<Boolean>, System.String, Service)
GameplayTests.Processes()
GameplayTests.Main(System.String[])
T204FunctionalEntry.Main(System.String[])
[GCFrame]
```

捕获 1 / BotService，触发 `wait-long-6`：

采集失败：`System.InvalidOperationException: Mismatched architecture between this process and the target process.`；没有取得该进程的可用栈。

尝试 `20261117-225950-15a395a6`：stopped-at-calibration；原门禁记录通过=False。

该轮原校准覆盖实际 Server x64 / BotService x86 组合=True。早期校准的两个进程均为 x64，不能证明真实 x86 BotService 可读。

校准门禁失败：expected x64 Server + x86 BotService lock and Sleep captures；clone-01-BotService.jsonl: missing known stack；clone-01-BotService.jsonl: capture overhead gate。

| 场景 | 进程 | 创建克隆 ms | 工作进程 ms | 结果 |
| --- | --- | ---: | ---: | --- |
| calibration / 1 | Server | 16.9428 | 378.978 | ok=True |
| calibration / 1 | BotService | 84.7636 | 8073.836 | ok=False |

事实边界：本轮前五个等待通过，低 HP 返回条件在冻结源码第 707 行因角色引用不可用失败。服务日志有 NotConnected/Timeout，但没有同步角色移除原因事件，不把空引用直接归因为租约过期。Server 主线程进度在取证前已经陈旧 1555ms；PSS 创建 30.961ms，整个 Server 工作进程 404.735ms。快照证明那个采集点处于 Sleep，不能把后续总计约 14.7 秒陈旧时间都算作 Sleep、GC 或快照干预。运行时写线程在快照中位于 JavaScriptSerializer/Dictionary.Initialize，属于分配边界；这也不能代替 GC Suspend/Restart 事件。

第四次使用真实位数组合校准，x86 目标和 x86 worker 的位数匹配，克隆创建 84.764ms 后未能在等待上限内完成读取。观察器记录 timedOut=True，退出与清理后共 8073.836ms；该值显式说明 4000ms 不是墙钟硬上限。没有恢复 x86 锁栈，也没有完成两进程 Sleep 校准；门禁失败后没有启动游戏。

首次校准恢复双进程锁栈，Sleep 位于 CLR 辅助帧且没有可识别方法名；门禁失败后未启动游戏。第二次给人工 Sleep 增加 NoInlining 命名包装，实际恢复出锁与 Sleep 栈；校验器仍匹配旧锁方法名而误报失败。第三次修正匹配规则，逐项校验第二次冻结工件及工具/夹具源码一致性后复用校准证据，没有重跑校准，也没有覆写前两次失败记录。

已知锁/Sleep 校准只验证对应栈与采集开销，不校准 CLR 暂停/恢复或 OS 调度。克隆点瞬时栈和原始 CLR state 不能单独证明整个空档同因。新证据不覆盖历史失败，不修改运行时或超时配置。T20.4/T20 未完成，B 不整体放行，未运行 T20.5。

当前继续执行的前置条件：取得有权限的隔离采集窗口，先用 `tools/analysis/t20_4_startup/Test-StartupEtw.ps1 -OutputDirectory <新的目录>` 验证 CLR 与 WPR 采集可用性。成功启动仍须人工 GC/已知等待校准事件，再把有界 ETW 接入游戏启动前后。现有 startup/initialization runner 会拒绝把成功预检当成无 ETW 继续运行，不能直接重跑以跳过集成。需要 CLR Suspend/Restart 的起止/原因与目标 TID 的 CSwitch/ReadyThread/等待时间；本地低权限替代路径尚未满足这些条件。
