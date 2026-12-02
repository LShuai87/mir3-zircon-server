# T20.4 原生等待栈取证

日期：2026-11-18。T20.4定因尚未完成；本轮通过不回填历史启动／重启超时。

本轮增加可校准的原生切出栈，把进程外等待观察细化到CLR同步、socket请求和主循环节拍／退避等待。只处理T20.4诊断；目标进程保持普通权限，只有固定采集器提权。生产源码与GC配置、20000ms Until、地图、导航预算和容量门槛保持原样。

## 执行与证据完整性

所有构建／提权／采集失败均列入下表。声明的轮次包括未启动部分，未启动不计作游戏通过。游戏检查通过与同步证据完整性分别报告。

| 清单 | 状态 | 声明／实际游戏轮次 |
| --- | --- | --- |
| [20261118-100248-520f13de](evidence/t20.4-wait-stacks/20261118-100248-520f13de/manifest.json) | preparation-failed | 2／0 |
| [20261118-100335-b3741953](evidence/t20.4-wait-stacks/20261118-100335-b3741953/manifest.json) | stopped-before-game | 2／0 |
| [20261118-100828-fca8505d](evidence/t20.4-wait-stacks/20261118-100828-fca8505d/manifest.json) | captured-awaiting-causal-analysis | 2／2 |
| [20261118-101432-99ebd9d4](evidence/t20.4-functional-wait-stacks/20261118-101432-99ebd9d4/manifest.json) | stopped-before-game | 1／0 |
| [20261118-101639-1f9396b8](evidence/t20.4-functional-wait-stacks/20261118-101639-1f9396b8/manifest.json) | incomplete | 1／1 |
| [20261118-103356-5c50aaaa](evidence/t20.4-functional-wait-stacks/20261118-103356-5c50aaaa/manifest.json) | captured-awaiting-causal-analysis | 2／2 |

累计声明 10 轮，实际游戏 5 轮，退出0 5 轮、失败 0 轮；等待点通过 104、失败 0。完整同步证据 4 轮。不同夹具的断言数独立列示，不合并成容量验收成绩。

| 清单／游戏 | 墙钟 ms | 断言通过 | 等待点通过／失败 | 同步证据完整 | ≥50ms主线程有栈／总段数 |
| --- | ---: | ---: | --- | --- | --- |
| 20261118-100828-fca8505d／01-proxy-default-gc | 20055.286 | 27 | 13／0 | False | 不作完整归因 |
| 20261118-100828-fca8505d／02-direct-default-gc | 18455.259 | 27 | 13／0 | True | 8/8 |
| 20261118-101639-1f9396b8／01-proxy-default-gc | 55004.037 | 478 | 26／0 | True | 22/22 |
| 20261118-103356-5c50aaaa／01-proxy-default-gc | 55808.106 | 478 | 26／0 | True | 22/22 |
| 20261118-103356-5c50aaaa／02-proxy-default-gc | 54602.691 | 478 | 26／0 | True | 22/22 |

首次启动采样使用256MiB环形文件，代理轮虽丢失事件数为0，仍缺少两进程Process/Start及Runtime/Start，证明开头已被环形覆盖；不把该轮当作完整因果证据。后续完整功能采样采用1024MiB环形文件和栈压缩，并逐一检查Server、原BotService及替换进程的完整起止／CLR边界。ETW的EventsLost=0不能单独证明完整。

清单 `20261118-100248-520f13de` 工具失败保留：`RuntimeError('Command failed (1); see E:\\workspace\\mir3-zircon-server\\docs\\design\\evidence\\t20.4-wait-stacks\\20261118-100248-520f13de\\collector-build.txt')`。

清单 `20261118-100335-b3741953` 工具失败保留：`TimeoutExpired(['powershell.exe', '-NoProfile', '-Command', '$p=Start-Process -FilePath $env:ZIRCON_T204_ETW_TOOL -ArgumentList @("sequence", ("`""+$env:ZIRCON_T204_ETW_DIR+"`"")) -Verb RunAs -WindowStyle Hidden -PassThru; $p.Id'], 60)`。

清单 `20261118-101432-99ebd9d4` 工具失败保留：`TimeoutError('E:\\workspace\\mir3-zircon-server\\docs\\design\\evidence\\t20.4-functional-wait-stacks\\20261118-101432-99ebd9d4\\game-01\\ready.json')`。

清单 `20261118-101639-1f9396b8` 工具失败保留：`TimeoutExpired(['C:\\Users\\shuai\\AppData\\Local\\Temp\\ZirconT204WaitStacks-build-qumkok73\\etw\\EtwTool.exe', 'decode', 'E:\\workspace\\mir3-zircon-server\\docs\\design\\evidence\\t20.4-functional-wait-stacks\\20261118-101639-1f9396b8\\game', 'E:\\workspace\\mir3-zircon-server\\docs\\design\\evidence\\t20.4-functional-wait-stacks\\20261118-101639-1f9396b8\\game\\targets.json'], 179.99999390001176)`。

完整功能首轮的原解码超过180秒上限，原清单保留incomplete。独立恢复目录校验并复制同一ETL，仅放宽离线解码时限；不重新启动游戏、不更改原清单或原部分输出。恢复输入、输出和脚本摘要单独封存。后续执行器将离线解码移到所有采集结束后，使用600秒解码上限；游戏Until仍为20000ms。

## 校准与栈归属

每组采集先验证真实x64／x86 CLR的人工GC、350ms Sleep及锁等待。离线按OldThreadID和完全相同的切出QPC，将已知等待与BlockingStack()匹配。切换事件的新线程／当前线程栈不能归给旧线程。符号来自捕获模块身份所匹配的Microsoft PDB；只解析跟踪中实际出现的OS／CLR模块。

| 架构 | 已知等待 | 实测 ms | 验证到的方法 |
| --- | --- | ---: | --- |
| 32位 | sleep | 360.3988 | `ThreadNative::Sleep` |
| 32位 | lock | 359.9462 | `AwareLock::Enter` |
| 64位 | sleep | 352.5369 | `ThreadNative::Sleep` |
| 64位 | lock | 359.3834 | `AwareLock::Enter` |

游戏符号输出与无符号输出逐条校验切出QPC、TID及每个栈地址／模块；符号解析只补充名称。表中覆盖范围是与功能等待阶段重叠的Server及全部BotService主线程离CPU区间，最小50ms；不是对全机所有等待栈的完整率声明。

## 20261118-100828-fca8505d／01-proxy-default-gc

退出 0。缺失边界：`[{'pid': 8956, 'event': 'Process/Start'}, {'pid': 8956, 'event': 'Runtime/Start'}, {'pid': 57964, 'event': 'Process/Start'}, {'pid': 57964, 'event': 'Runtime/Start'}]`。仅确认夹具结果，不对覆盖前的等待作归因。

## 20261118-100828-fca8505d／02-direct-default-gc

Server PID 26104／主TID 2920；服务主线程 `[{'pid': 36096, 'tid': 52988}]`。完成HTTP调用 49，最长 103.1734ms；退出时未闭合请求 0。退出时未闭合请求保留在JSON，不补造返回。

| PID | Server GC | 收集次数 | GC暂停最长 ms |
| --- | --- | ---: | ---: |
| 26104 | True | 0 | 0.0000 |
| 36096 | False | 2 | 1.4696 |

| 阶段 | 耗时 ms | 通过 |
| --- | ---: | --- |
| activate | 2104.4029 | True |
| initial-plan-start | 2106.6942 | True |
| explicit-run-after-stop-all | 2094.7262 | True |

| 主线程PID/TID | 离CPU ms | Ready后 ms | 直接栈层 | 同段请求数 | Server GC重叠 ms |
| --- | ---: | ---: | --- | ---: | ---: |
| 36096/52988 | 2015.0896 | 0.0055 | CLR WaitHandle wait | 0 | 0.0000 |

代表栈 `CLR WaitHandle wait`：`BotService.Program.Main(class System.String[]) → WaitHandleNative::CorWaitOneNative → Thread::DoAppropriateWait → Thread::DoAppropriateWaitWorker → NtWaitForMultipleObjects → NtWaitForMultipleObjects32`。QPC切出／Ready／切入：`4701926785431 / 4701946936272 / 4701946936327`。

## 20261118-101639-1f9396b8／01-proxy-default-gc

Server PID 24512／主TID 60008；服务主线程 `[{'pid': 11036, 'tid': 49316}, {'pid': 4144, 'tid': 60336}]`。完成HTTP调用 274，最长 1447.1996ms；退出时未闭合请求 1。退出时未闭合请求保留在JSON，不补造返回。

| PID | Server GC | 收集次数 | GC暂停最长 ms |
| --- | --- | ---: | ---: |
| 4144 | False | 0 | 0.0000 |
| 11036 | False | 11 | 4.6094 |
| 24512 | True | 1 | 1448.6532 |

| 阶段 | 耗时 ms | 通过 |
| --- | ---: | --- |
| independent process activates B configuration | 2131.8254 | True |
| explicit plan retries busy role startup without permanent suppression | 4974.8975 | True |
| explicit run can restart stopped role | 2096.5530 | True |

| 主线程PID/TID | 离CPU ms | Ready后 ms | 直接栈层 | 同段请求数 | Server GC重叠 ms |
| --- | ---: | ---: | --- | ---: | ---: |
| 11036/49316 | 2014.9876 | 0.0042 | CLR WaitHandle wait | 0 | 0.0000 |
| 24512/60008 | 1448.5554 | 0.0052 | CLR GC synchronization | 0 | 1448.5554 |
| 11036/49316 | 1086.9295 | 0.0128 | socket wait in Send/SendCore | 1 | 1073.3641 |

代表栈 `CLR WaitHandle wait`：`BotService.Program.Main(class System.String[]) → WaitHandleNative::CorWaitOneNative → Thread::DoAppropriateWait → Thread::DoAppropriateWaitWorker → NtWaitForMultipleObjects → NtWaitForMultipleObjects32`。QPC切出／Ready／切入：`4707021833488 / 4707041983322 / 4707041983364`。


代表栈 `CLR GC synchronization`：`GameplayTests.Main(class System.String[]) → GameplayTests.Processes() → GameplayTests.Until(class System.Action,class System.Func`1<bool>,class System.String,class Service) → Server.Bots.BotGateway.Pump() → BotDiagnostics.BotRuntimeTrace.Event(class System.String,class System.String,class System.String,int64,class System.String) → JIT_RareDisableHelper → JIT_RareDisableHelperWorker → Thread::RareDisablePreemptiveGC → CLREventBase::WaitEx → NtWaitForSingleObject → NtWaitForSingleObject`。QPC切出／Ready／切入：`4706857505716 / 4706871991218 / 4706871991270`。


代表栈 `socket wait in Send/SendCore`：`BotService.Program.Main(class System.String[]) → BotService.Program.TickBrains() → BotService.GameplayDispatch.Visit(class BotService.GameplayBrain,class BotContracts.Request,class System.Func`2<class BotContracts.Request,class BotContracts.Response>,class System.Func`2<class BotContracts.Request,class BotContracts.Request>,class System.Func`1<class System.Collections.Generic.ISet`1<unsigned int32>>,class System.Func`1<value class System.DateTime>) → BotService.GameplayDispatch.Receipt(class BotService.GameplayBrain,class System.Func`2<class BotContracts.Request,class BotContracts.Response>,class System.Func`1<value class System.DateTime>) → BotService.Program+<>c__DisplayClass33_0.<TickBrains>b__1(class BotContracts.Request) → BotService.Program.Send(class BotContracts.Request) → BotService.Program.SendCore(class BotContracts.Request,class System.String) → NtWaitForSingleObject → NtWaitForSingleObject`。QPC切出／Ready／切入：`4706861257646 / 4706872126813 / 4706872126941`。

慢请求 `232831038022441da0ea4094a67de4b1`，Command，1447.1996ms，终态 `client-end/Ok`。QPC关联链如下（同一10MHz时钟）：

| QPC | PID | 阶段 | 结果 |
| --- | --- | --- | --- |
| 4706857657216 | 11036 | client-begin |  |
| 4706857658775 | 11036 | client-write-begin |  |
| 4706861257350 | 11036 | client-write-end |  |
| 4706861257446 | 11036 | client-response-begin |  |
| 4706871991800 | 24512 | proxy-received |  |
| 4706871996436 | 24512 | proxy-forward-begin |  |
| 4706871998606 | 24512 | gateway-received |  |
| 4706872001561 | 24512 | gateway-queued |  |
| 4706872116251 | 24512 | gateway-execute-begin |  |
| 4706872119298 | 24512 | gateway-execute-end |  |
| 4706872119770 | 24512 | gateway-send-begin | Ok |
| 4706872122760 | 24512 | gateway-send-end | Ok |
| 4706872123252 | 24512 | proxy-forward-end |  |
| 4706872127560 | 11036 | client-response-headers |  |
| 4706872129212 | 11036 | client-end | Ok |

## 20261118-103356-5c50aaaa／01-proxy-default-gc

Server PID 52356／主TID 21084；服务主线程 `[{'pid': 7372, 'tid': 55428}, {'pid': 40632, 'tid': 40612}]`。完成HTTP调用 283，最长 1603.4822ms；退出时未闭合请求 1。退出时未闭合请求保留在JSON，不补造返回。

| PID | Server GC | 收集次数 | GC暂停最长 ms |
| --- | --- | ---: | ---: |
| 7372 | False | 11 | 6.2804 |
| 40632 | False | 0 | 0.0000 |
| 52356 | True | 1 | 1600.0414 |

| 阶段 | 耗时 ms | 通过 |
| --- | ---: | --- |
| independent process activates B configuration | 2121.8515 | True |
| explicit plan retries busy role startup without permanent suppression | 4972.7456 | True |
| explicit run can restart stopped role | 2108.2156 | True |

| 主线程PID/TID | 离CPU ms | Ready后 ms | 直接栈层 | 同段请求数 | Server GC重叠 ms |
| --- | ---: | ---: | --- | ---: | ---: |
| 7372/55428 | 2013.7219 | 0.0024 | CLR WaitHandle wait | 0 | 0.0000 |
| 7372/55428 | 1602.7351 | 0.0093 | socket wait in Send/SendCore | 1 | 1600.0414 |
| 52356/21084 | 1584.7506 | 0.0068 | CLR GC synchronization | 0 | 1584.7495 |

代表栈 `CLR WaitHandle wait`：`BotService.Program.Main(class System.String[]) → WaitHandleNative::CorWaitOneNative → Thread::DoAppropriateWait → Thread::DoAppropriateWaitWorker → NtWaitForMultipleObjects → NtWaitForMultipleObjects32`。QPC切出／Ready／切入：`4717060322512 / 4717080459707 / 4717080459731`。


代表栈 `socket wait in Send/SendCore`：`BotService.Program.Main(class System.String[]) → BotService.Program.TickBrains() → BotService.GameplayDispatch.Visit(class BotService.GameplayBrain,class BotContracts.Request,class System.Func`2<class BotContracts.Request,class BotContracts.Response>,class System.Func`2<class BotContracts.Request,class BotContracts.Request>,class System.Func`1<class System.Collections.Generic.ISet`1<unsigned int32>>,class System.Func`1<value class System.DateTime>) → BotService.GameplayDispatch.Receipt(class BotService.GameplayBrain,class System.Func`2<class BotContracts.Request,class BotContracts.Response>,class System.Func`1<value class System.DateTime>) → BotService.Program+<>c__DisplayClass33_0.<TickBrains>b__1(class BotContracts.Request) → BotService.Program.Send(class BotContracts.Request) → BotService.Program.SendCore(class BotContracts.Request,class System.String) → NtWaitForSingleObject → NtWaitForSingleObject`。QPC切出／Ready／切入：`4716783494792 / 4716799522050 / 4716799522143`。


代表栈 `CLR GC synchronization`：`GameplayTests.Main(class System.String[]) → GameplayTests.Processes() → GameplayTests.Until(class System.Action,class System.Func`1<bool>,class System.String,class Service) → ThreadNative::Sleep → Thread::UserSleep → Thread::RareDisablePreemptiveGC → CLREventBase::WaitEx → NtWaitForSingleObject → NtWaitForSingleObject`。QPC切出／Ready／切入：`4716783649729 / 4716799497167 / 4716799497235`。

慢请求 `2b9e25f467854fc0846555cce3dc3f42`，Command，1603.4822ms，终态 `client-end/Ok`。QPC关联链如下（同一10MHz时钟）：

| QPC | PID | 阶段 | 结果 |
| --- | --- | --- | --- |
| 4716783489905 | 7372 | client-begin |  |
| 4716783491442 | 7372 | client-write-begin |  |
| 4716783493379 | 52356 | proxy-received |  |
| 4716783494594 | 7372 | client-write-end |  |
| 4716783494627 | 7372 | client-response-begin |  |
| 4716783496114 | 52356 | proxy-forward-begin |  |
| 4716799497817 | 52356 | gateway-received |  |
| 4716799504114 | 52356 | gateway-queued |  |
| 4716799509297 | 52356 | gateway-execute-begin |  |
| 4716799512883 | 52356 | gateway-execute-end |  |
| 4716799513060 | 52356 | gateway-send-begin | Ok |
| 4716799516065 | 52356 | gateway-send-end | Ok |
| 4716799516714 | 52356 | proxy-forward-end |  |
| 4716799522563 | 7372 | client-response-headers |  |
| 4716799524727 | 7372 | client-end | Ok |

## 20261118-103356-5c50aaaa／02-proxy-default-gc

Server PID 56716／主TID 35508；服务主线程 `[{'pid': 17072, 'tid': 15064}, {'pid': 10720, 'tid': 29576}]`。完成HTTP调用 277，最长 1198.8715ms；退出时未闭合请求 1。退出时未闭合请求保留在JSON，不补造返回。

| PID | Server GC | 收集次数 | GC暂停最长 ms |
| --- | --- | ---: | ---: |
| 10720 | False | 0 | 0.0000 |
| 17072 | False | 11 | 3.2943 |
| 56716 | True | 2 | 1195.9027 |

| 阶段 | 耗时 ms | 通过 |
| --- | ---: | --- |
| independent process activates B configuration | 2108.1088 | True |
| explicit plan retries busy role startup without permanent suppression | 4949.5261 | True |
| explicit run can restart stopped role | 2109.3080 | True |

| 主线程PID/TID | 离CPU ms | Ready后 ms | 直接栈层 | 同段请求数 | Server GC重叠 ms |
| --- | ---: | ---: | --- | ---: | ---: |
| 17072/15064 | 2014.9740 | 0.2806 | CLR WaitHandle wait | 0 | 0.0000 |
| 17072/15064 | 1198.0214 | 0.012 | socket wait in Send/SendCore | 1 | 1195.9027 |
| 56716/35508 | 1180.7929 | 0.0106 | CLR GC synchronization | 0 | 1180.7877 |

代表栈 `CLR WaitHandle wait`：`BotService.Program.Main(class System.String[]) → WaitHandleNative::CorWaitOneNative → Thread::DoAppropriateWait → Thread::DoAppropriateWaitWorker → NtWaitForMultipleObjects → NtWaitForMultipleObjects32`。QPC切出／Ready／切入：`4717471299429 / 4717491446363 / 4717491449169`。


代表栈 `socket wait in Send/SendCore`：`BotService.Program.Main(class System.String[]) → BotService.Program.TickBrains() → BotService.GameplayDispatch.Visit(class BotService.GameplayBrain,class BotContracts.Request,class System.Func`2<class BotContracts.Request,class BotContracts.Response>,class System.Func`2<class BotContracts.Request,class BotContracts.Request>,class System.Func`1<class System.Collections.Generic.ISet`1<unsigned int32>>,class System.Func`1<value class System.DateTime>) → BotService.GameplayDispatch.Receipt(class BotService.GameplayBrain,class System.Func`2<class BotContracts.Request,class BotContracts.Response>,class System.Func`1<value class System.DateTime>) → BotService.Program+<>c__DisplayClass33_0.<TickBrains>b__1(class BotContracts.Request) → BotService.Program.Send(class BotContracts.Request) → BotService.Program.SendCore(class BotContracts.Request,class System.String) → NtWaitForSingleObject → NtWaitForSingleObject`。QPC切出／Ready／切入：`4717320955195 / 4717332935289 / 4717332935409`。


代表栈 `CLR GC synchronization`：`GameplayTests.Main(class System.String[]) → GameplayTests.Processes() → GameplayTests.Until(class System.Action,class System.Func`1<bool>,class System.String,class Service) → ThreadNative::Sleep → Thread::UserSleep → Thread::RareDisablePreemptiveGC → CLREventBase::WaitEx → NtWaitForSingleObject → NtWaitForSingleObject`。QPC切出／Ready／切入：`4717321108398 / 4717332916221 / 4717332916327`。

慢请求 `cb7c1f905471440fb81345fddc5d5d96`，Command，1198.8715ms，终态 `client-end/Ok`。QPC关联链如下（同一10MHz时钟）：

| QPC | PID | 阶段 | 结果 |
| --- | --- | --- | --- |
| 4717320948894 | 17072 | client-begin |  |
| 4717320950627 | 17072 | client-write-begin |  |
| 4717320953482 | 56716 | proxy-received |  |
| 4717320954987 | 17072 | client-write-end |  |
| 4717320955034 | 17072 | client-response-begin |  |
| 4717320957024 | 56716 | proxy-forward-begin |  |
| 4717332918642 | 56716 | gateway-received |  |
| 4717332924523 | 56716 | gateway-queued |  |
| 4717332925405 | 56716 | gateway-execute-begin |  |
| 4717332927891 | 56716 | gateway-execute-end |  |
| 4717332928302 | 56716 | gateway-send-begin | Ok |
| 4717332931163 | 56716 | gateway-send-end | Ok |
| 4717332931742 | 56716 | proxy-forward-end |  |
| 4717332935897 | 17072 | client-response-headers |  |
| 4717332937609 | 17072 | client-end | Ok |

## 当前结论与未闭环项

已解析的约2秒BotService等待包含Program.Main → WaitHandleNative::CorWaitOneNative，且同段无该主线程进行中的HTTP请求。冻结源码Program.cs的主循环末尾调用Quit.WaitOne(GameplayCadence.Delay(...))，GameplayDispatch.cs给无租约／无待启动任务或失败退避分支返回2000ms及以上；因此这些段属于既有主循环节拍／退避路径。单凭WaitReason=UserRequest无法作此区分。该结果不解释历史20秒空档。

完整功能首轮Server的一段1448.6532ms CLR暂停与主线程1448.5554ms离CPU相符，栈包含RareDisablePreemptiveGC、BotRuntimeTrace.Event和BotGateway.Pump。同期服务主线程在SendCore／socket路径等待1086.9295ms，请求232831038022441da0ea4094a67de4b1在服务端恢复后收到并执行，最终返回Ok。此处同步运行时、调度、请求及原生栈共同解释本次短暂停；栈停在诊断入口不证明诊断锁或业务锁造成GC。

随后两轮完整功能还观察到1600.0414ms、1195.9027ms及855.2799ms的Server GC暂停。主线程分别离CPU1584.7506ms、1180.7929ms及839.4971ms，栈虽经过ThreadNative::Sleep／Thread::UserSleep，实际阻塞入口仍是Thread::RareDisablePreemptiveGC → CLREventBase::WaitEx → NtWaitForSingleObject，不能把这些长段当作夹具主动Sleep相同时长。前两段对应的Command请求分别1603.4822ms／1198.8715ms，最终Ok；同线程socket离CPU1602.7351ms／1198.0214ms，均覆盖完整Server GC暂停。

历史activate超时的6981ms同步执行（其中commit+backup日志为6978ms）与客户端13730ms离CPU，以及更早plan-start／restart的20秒失败和14～55秒空档，不能由本轮通过或短GC倒推同因。本轮未形成可复现的生产代码缺陷，未据此改GC、异步化持久化、放宽超时或改变Unknown重放。历史原件保留，T20.4与T20继续未完成，B不整体放行。

下一步闭环仍要求原失败窗口的同步等待栈；若主要段再次位于持久化，则把文件I/O／硬缺页与具体等待入口关联。若再次位于GC，则按已建立的CLR边界及GC线程调度分解。若持续不能复现，只能保留实际尝试与未解释风险，不能把诊断通过写成根因修复。

离线复核入口：`python -X utf8 tools/analysis/summarize_dummy_player_t20_wait_stacks.py --manifest <每次原清单> --recovery <恢复清单> --symbols <每次符号清单> --check`。所有摘要、缺失边界、校准栈及完整等待列表见[evidence/t20.4-wait-stack-investigation.json](evidence/t20.4-wait-stack-investigation.json)。

完整只读复核命令：

```powershell
python -X utf8 tools/analysis/summarize_dummy_player_t20_wait_stacks.py --manifest docs/design/evidence/t20.4-wait-stacks/20261118-100248-520f13de/manifest.json --manifest docs/design/evidence/t20.4-wait-stacks/20261118-100335-b3741953/manifest.json --manifest docs/design/evidence/t20.4-wait-stacks/20261118-100828-fca8505d/manifest.json --manifest docs/design/evidence/t20.4-functional-wait-stacks/20261118-101432-99ebd9d4/manifest.json --manifest docs/design/evidence/t20.4-functional-wait-stacks/20261118-101639-1f9396b8/manifest.json --manifest docs/design/evidence/t20.4-functional-wait-stacks/20261118-103356-5c50aaaa/manifest.json --recovery docs/design/evidence/t20.4-wait-decode-recovery/20261118-102432-b3b92dae/manifest.json --symbols docs/design/evidence/t20.4-wait-symbols/20261118-102453-771082b6/manifest.json --symbols docs/design/evidence/t20.4-wait-symbols/20261118-102703-a4501129/manifest.json --symbols docs/design/evidence/t20.4-wait-symbols/20261118-104630-9055fcfa/manifest.json --symbols docs/design/evidence/t20.4-wait-symbols/20261118-104651-f64563df/manifest.json --check
```
