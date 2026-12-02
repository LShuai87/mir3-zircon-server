# T20.4 补充取证：进程外转储校准与计时探针边界

日期：2026-11-17。状态：**已校准已知锁等待的进程外转储及托管调用栈读取；历史启动超时定因仍未完成。**

本次将[初始化诊断](dummy-player-t20.4-initialization-investigation.md)中缺少同步栈的取证路径向前推进：在当前非管理员会话中，用独立校准进程证明可以保存转储、关联主线程原生ID并还原已知等待方法；随后按预登记执行2次代理启动专项。游戏专项没有达到预设长等待触发条件，因此没有取得历史慢区间的栈，不能据此关闭T20.4。

## 1. 执行身份与固定边界

- [执行前登记、执行源码及原始工件索引](evidence/t20.4-snapshots/20261117-214812-f2d0a69f/manifest.json)：689项执行源码快照、740个工件摘要；构建及运行期间源码不变。
- [离线校准、探针及请求关联](evidence/t20.4-snapshot-investigation.json)：验证原始摘要后生成，并记录复核器自身摘要。
- [入口脚本](../../tools/analysis/investigate_dummy_player_t20_snapshots.py)、[进程外采集/离线栈工具](../../tools/analysis/t20_4_snapshot/SnapshotTool.cs)、[实时发布器](../../tools/analysis/t20_4_snapshot/LiveInitialization.cs)、[校准用例](../../tools/analysis/t20_4_snapshot/SnapshotCalibration.cs)、[离线复核器](../../tools/analysis/summarize_dummy_player_t20_snapshots.py)。

工具使用独立的.NET 8进程和锁定版本Microsoft.Diagnostics.Runtime 3.1.512801；`packages.lock.json`保留完整依赖版本与内容摘要。工具及校准构建结束、校准进程退出并完成离线栈确认后，才配对构建实际Server专项和独立BotService；再串行运行预登记的proxy/RuntimeTrace关、proxy/RuntimeTrace开，共2次。工具依赖没有加入Server/BotService的生产项目，BotService仍不依赖Server/Library/MirDB。

两次游戏使用相同Server二进制SHA256：`978e59a019af5e9cbdf0aad7edf5eca66afd59427f47284bb0c2ffedc32c5b4d`。它们与此前8次、4次、2次专项的夹具身份不同，单列归档。**本次RuntimeTrace关组仍开启实时发布及进程外观察器，不能称为无诊断组。**

保持默认GC、原24×24夹具地图、普通角色行为、20秒Until和180秒进程外看门狗。失败即停止本轮矩阵；未加跑以挑选成功样本，没有与构建、负载或其他游戏专项并发。

## 2. 采集协议与开销归属

临时编译副本在原InitializationTiming.Mark之前、之后向512字节共享文件发布阶段名、QPC、PID、主线程原生ID及是否处于原计时探针内部。发布使用奇偶序列和内存屏障，观察器只接受两次读取序列相同的完整记录。发布器不读取进程CPU或GC计数；原探针保留，且现在具有单独的前后边界。

观察器在ready之后约每50ms读取一次共享状态，先验证目标PID的可执行文件确实位于该GUID临时夹具的bin/Server.exe。普通初始化阶段2秒未更新、启动等待阶段4秒未更新时，保存一次含内存及线程信息的转储；每进程最多2份，同一发布序列最多1份。转储通过进程外MiniDumpWriteDump保存，采集起止QPC、触发时状态、采集后状态及返回码都写入原始JSONL。

转储可能暂停目标并影响后续时延。因此转储后的计时带有采集干预，不能据此回推未干预情况下的完整停顿长度。若捕获后状态变化，还须以实际栈判定拍到的是哪个阶段，不能只凭触发标签认定根因。托管栈离线解析在游戏进程全部退出之后执行。

仍有明确边界：首次实时发布之前的CLR加载/发布器初始化、最后complete之后的发布文档写出/进程退出，没有主线程实时状态；线程调度、CLR Suspend/Restart与全部原生调用栈也不在本工具覆盖内。50ms是轮询目标，不是连续覆盖保证。当前会话原ETW失败预检原样保留，未再次提权或尝试采集。

## 3. 已知等待校准

校准进程与游戏进程分开计数。持锁线程先占有gate并保持6秒；主线程调用WaitForCalibrationLock等待同一gate。实时标签为calibration-lock-wait，原生主线程ID28392。

- 标签保持2002.199ms后触发一次转储，采集耗时912.508ms，返回成功；采集前后仍为同一标签与序列。
- 原始转储100,105,614字节，SHA256为`4bcc9deef4cba2fb2296c5c97decb7864ee79aea1cf05cada00164fb2313f51b`，完整保留于原始工件目录。
- [解析栈](evidence/t20.4-snapshots/20261117-214812-f2d0a69f/calibration/slow-01.stacks.json)还原主线程`SnapshotCalibration.WaitForCalibrationLock()`及持锁线程45680的`SnapshotCalibration.HoldCalibrationLock()`；两线程栈解析均无错误。
- 目标运行时为Desktop CLR 4.8.10008.0；对应本机Framework64 DAC的路径和SHA256记录在manifest。离线重读原始转储需要匹配的x64 DAC及锁定版本工具。

这只校准“已知托管锁等待→触发→转储→线程ID→方法栈”链路。**没有校准CLR暂停、操作系统调度或已知进程挂起，也不能用该校准解释历史29秒区间。**

## 4. 两次游戏专项的全部结果

| ID | RuntimeTrace | 墙钟ms | 启动→注册等待ms | Setup区间ms | 最长启动等待ms | 游戏转储数 |
| --- | --- | ---: | ---: | ---: | ---: | ---: |
| 01-proxy-trace-0 | 关 | 19461.928 | 488.382 | 288.916 | 2105.363 | 0 |
| 02-proxy-trace-1 | 开 | 21131.101 | 465.871 | 270.750 | 3105.525 | 0 |

两次均退出0，10次启动转换、26个原20秒等待点通过；进程墙钟合计40.593秒。每轮报告27项断言、原始28个ok行，地图用例另有自己的计数。无Session lost、NotConnected、代理错误或看门狗超时。两轮均未触发游戏转储，不能报告游戏慢等待的调用栈。

每轮69个原计时探针均取得前后边界，共138个。本轮最长探针区间分别0.971/1.103ms；该区间仍包含前一次实时发布记录入队等少量簿记，不能当成原Mark的纯CPU成本。实时发布自身的最长记录区间分别0.623/0.625ms；这些记录区间尚不包含末尾入队成本。操作区间也包含少量发布簿记及JIT。本轮没有复现此前29秒区间，因此不能由这些较小值证明旧探针没有贡献，也不能认定它就是历史慢因。

初始化区间内分别有7/6次完整读取的主线程发布状态。这些是共享状态读取，**不是原生线程Running/Wait快照**。最大采样起点间隔分别64.553/1178.280ms，全部采样中读取区间最长分别为5.606/6.405ms。缺口不能当作目标暂停。

RuntimeTrace开组49个请求完整关联。最长Acquire为1394.306ms：client-write-begin到client-write-end约359.494ms，proxy-received到proxy-forward-begin约624.933ms，Gateway执行约0.135ms；原始阶段全部保留，不能将端到端耗时全部归给Gateway业务。该请求开始后约200.486～1378.766ms与观察器1178.280ms采样空档重叠，空档前一次共享读取仅0.0048ms。它保留了多进程同期延迟的线索，但没有调度事件或当时栈，不能确定系统调度、运行时、I/O或其他等待原因。

## 5. 准备失败与工具边界验证

此前两个准备目录没有启动游戏矩阵，完整保留：

- [214701准备失败](evidence/t20.4-snapshots/20261117-214701-0f1be7dc/manifest.json)：将restore专用的`--locked-mode`传给build，MSBuild拒绝。已改为`-p:RestoreLockedMode=true`。
- [214725校准失败](evidence/t20.4-snapshots/20261117-214725-aadb43d9/manifest.json)：校准进程异常退出，原始异常文本未能格式化；观察器另暴露了读取非自身启动进程ExitCode的错误。随后显式允许共享文件读写，并移除该ExitCode读取；修正后的独立校准通过。失败进程不计作游戏运行，也没有把未格式化异常补写为已确认的业务原因。

[工具边界复核](evidence/t20.4-snapshot-tool-review.json)确认观察器拒绝仓库根目录且不创建输出；游戏入口在标记不匹配时退出1，未进入游戏初始化，也未产生计时/转储文件。689项执行源码仍与冻结快照一致。工具构建0警告0错误；实际Server构建只有原有CS0108/CS0162警告，独立BotService构建成功。

## 6. 复核与后续条件

~~~powershell
python tools/analysis/summarize_dummy_player_t20_snapshots.py --manifest docs/design/evidence/t20.4-snapshots/20261117-214812-f2d0a69f/manifest.json --check
python tools/analysis/replay_dummy_player_t20_fix.py --check
~~~

新增摘要按740个工件摘要及689份源码快照复核，并关联校准线程、原探针边界、原20秒等待点和HTTP阶段。历史T20.1/T20.2、T20.3修复前后的55项进展/82项安全回放及字节一致性复核通过；旧基线的预期失败仍存在。首次T20.4与此前4+2次初始化/检查点归档也逐份复核通过，没有重写历史原件。

后续取证应覆盖首次失败的完整功能场景，并在首次长等待时保留实际线程栈；还需补齐发布器进入前的加载区间及可用的CLR/调度事件，才能区分运行时、原生等待与系统调度。未经慢样本同步证据支持，不修生产行为或调整运行时配置。

本轮未执行T20.5的1/10/50人负载、目标部署或真实资产闭环。T20.4定因仍未完成，T20保持未完成，B不整体放行。

完整功能场景后续已接入条件转储，见[完整功能取证](dummy-player-t20.4-functional-snapshot-investigation.md)：一次478项通过、26个Until通过，取得两份实际转储；其中固定观察循环标签误触发消耗一份名额，已补齐后续入口标签但未重跑。本轮不能关闭历史超时。
