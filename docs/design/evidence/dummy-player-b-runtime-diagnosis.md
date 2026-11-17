# B 运行时诊断摘要

本地验收日志日期：2026-11-17 UTC。此文件保存运行时阻塞证据；不代表 T20 放行。

## 独立最小复现

执行 tests/dummy-player/Test-GcRuntime.ps1 -GcMode Both。不引用游戏程序集、不联网或读写游戏库。默认 45 秒进程超时，1000ms 是诊断失败阈值，不是游戏 SLA。

| 模式 | Gen0 (ms) | Gen1 (ms) | Gen2 (ms) | 判定 |
| --- | --- | --- | --- | --- |
| Server | 4034.5628 | 17168.8490 | 2950.8349 | 失败 |
| Workstation | 0.0888 | 0.0464 | 0.0391 | 通过 |

Both 调用整体报错是预期结果；两个进程实际模式匹配，退出码均为 0，但 Server 回收耗时不合格。另一次 1 秒超时控制 completed=false、passed=false，脚本在终止自己启动的进程后保存证据并报错；收尾无遗留自建探针。

## 线程栈摘录（不是性能测量）

托管栈来源 zircon-b-capacity-live-stacks.log：

```text
THREAD managed=1 os=4172 preemptive=Preemptive
  [HelperMethodFrame]
  Server.Bots.BotIdentity.Binding(Int64)
  Server.Bots.BotManagement.CanControl(Int64)
  Server.Bots.BotCoordinator.Sweep()
  Server.Bots.BotCoordinator.Tick()
  Server.Bots.BotGateway.Pump()
  GameplayTests+<>c__DisplayClass55_6.<Capacity>b__7()
  GameplayTests.Until(System.Action, System.Func`1<Boolean>, System.String, Service)
  GameplayTests.Capacity()
  GameplayTests.Main(System.String[])
  [GCFrame]
```

另一次原生采样来源 zircon-b-capacity-localwalk-stacks.log，SAMPLE 2 / NATIVE THREAD 26864：

```text
SAMPLE 2 2026-11-17T00:16:28.3366905Z
NATIVE THREAD 26864
  7ff9930d6464 NtWaitForSingleObject+0x14
  7ff99083427f WaitForSingleObjectEx+0xaf
  7ff96baa7eba CLREventWaitHelper2+0x32
  7ff96baa7e5b CLREventWaitHelper+0x1f
  7ff96baa7dc3 CLREventBase::WaitEx+0x67
  7ff96baa7d17 SVR::gc_heap::wait_for_gc_done+0x97
  7ff96bb71e98 SVR::GCHeap::GarbageCollectGeneration+0x128
  7ff96bb71657 SVR::gc_heap::trigger_gc_for_alloc+0x27
  7ff96bc1f333 SVR::gc_heap::try_allocate_more_space+0x7f3
  7ff96bb7eb26 SVR::GCHeap::Alloc+0xa6
  7ff96ba9961d FramedAllocateString+0x17d
```

两组摘录不是同一次采样。原生采样短暂挂起线程，可能干扰时序；完整诊断日志摘要保存在 acceptance.json，不用采样轮的耗时做容量结论。关键独立证据来自未附加采样器的 GC 对照。临时生产探针已恢复，之前记录的生产源码摘要未变。

## 游戏对照与边界

- Workstation 容量单套 29 PASS。
- 同一进程 B 全功能＋10/50 空闲容量 266 PASS。包括已有功能覆盖，不与历史 591 项分套断言累计。
- 默认生产配置及已验证配对发布包仍为 gcServer=true，均未被对照脚本修改；发布包复核通过。
- 本机 Server GC 长停顿可独立复现，但没有证明普遍的 .NET 缺陷或具体系统补丁根因。T20 默认容量、目标部署、真人客户端、长时持续战斗仍未放行。

## 留存副本

以下是临时日志的逐字节副本；SHA256、原始路径与样本数值见 dummy-player-b-acceptance.json。副本不依赖临时目录仍存在。

- zircon-b-capacity-workstation.txt — 85012744892586eb391933ce0c0fb9f1a0cc65c5919d1f234124f32cd9da8536
- zircon-b-full-workstation.txt — 1b3601faeefbcfab413d5a116791f6bc6cda9ee061656cd1e8b86c1c649045d3
- zircon-b-gc-runtime-comparison.txt — 5b2a38bc4d473ede436ea728bae29c5e7fb5458676be65280d7a9ac521e5e56a
- zircon-b-gc-runtime-timeout.txt — e04d7ed3c33ac60e567c26ed0a26e546e8ae3c0eae982b9e72e13e80309a5b43
- zircon-b-package-recheck-gc.txt — 1787b13f8ad09d592a2da5db69aae3b6f9cb5255e9cf0c8b768f3806d5a1a97e

## 后续：保持 Server GC 的亲和性对照

默认 Server GC 两轮未附加采样器的复核仍失败：第一轮 Gen0=17488.7859ms，进程在 30 秒截止后被终止；第二轮正常退出 0，但 Gen0/1/2=8838.4646/1336.9853/7541.6070ms，仍超过 1000ms 阈值。这不是把业务维护代码定位为根因。

仅在临时 EXE runtime 中同时保留 gcServer=true 并增加 GCNoAffinitize=true。最终源码版三轮 Server × Gen0/1/2 共 9 次为 **4.0488～4.2491ms**，全部通过；Workstation 对照仍通过。GCSettings.IsServerGC 实测核对模式，requestedGCNoAffinitize 只记录配置请求，不等于已内省 GC 线程实际 affinity。结果支持本机线程亲和性相关的候选缓解，不证明具体 Windows/CLR 内部缺陷、系统补丁根因或其他主机均适用。

游戏侧保持原有 20 秒上线等待与 64 实例上限：

| 运行 | 断言 | 50 人观察时长 | 往返 p95 | 玩家+Gateway 片段 p95 / 最大 | 判定 |
| --- | --- | --- | --- | --- | --- |
| Server + GCNoAffinitize 全功能＋容量 | 266 | 12008ms | 22.4976ms | 3.2738 / 13.0135ms | 候选夹具通过 |
| 另起夹具容量复测 | 29 | 12014ms | 16.1200ms | 2.5899 / 8.2979ms | 候选夹具通过 |

两轮均覆盖 10/50 人空闲注册、上线、观察、续租、临时保存和注销清理，不代表 50 人持续打怪。266 包含既有功能断言，不与历史 591 或 Workstation 对照累加。生产 Server/App.config 未变，旧发布包未改，新发布包仍是默认 Server GC 且不含 GCNoAffinitize，T20 不放行。

## 目标机便携诊断与验收顺序

构建时可选 -IncludeRuntimeDiagnostics。最终配对 Release 包为 ZirconBotPackage-f7e5bd07649e4805947181a23bded223（完整路径和摘要见 JSON），Diagnostics/ 中包含独立 net48 x64 EXE、PowerShell runner 和 README。探针仅引用 mscorlib/System，不加载游戏程序集、不联网、不访问游戏库。预编译入口不要求目标机安装 VS/MSBuild 或 targeting pack。

1. 将 Diagnostics 复制到目标机，在游戏服启动前的维护窗口运行；不要与游戏容量测量或其他 CPU 密集任务同时执行。保留默认/候选两份不同 GUID 结果目录，不覆盖旧记录。
2. Windows PowerShell 5.1 下先跑默认基线，再跑候选。默认检查不通过应保留失败，不要改大阈值让它变绿：

```powershell
powershell.exe -NoProfile -File .\Test-GcRuntime.ps1 -GcMode Both -Iterations 3
powershell.exe -NoProfile -File .\Test-GcRuntime.ps1 -GcMode Both -Iterations 3 -DisableServerGcAffinity
```

3. 回收 results.json、stdout/stderr 和 EXE 配置；比较主机、CLR 文件版本、.NET Release、探针 SHA256、实际 GC 模式及请求配置。1000ms 是诊断阈值，不是性能 SLA，探针通过也不等于游戏通过。
4. 只有目标环境评审批准后，才将候选 runtime 项局部合并到该服务器实际 EXE 配置，保留回滚副本；不覆盖整份配置、不自动部署、不切换 Workstation。重新启动后的实际配置需要重新验证。
5. 再做配对 Server/BotService 实际启停、短容量、真实忙碌地图持续打怪、真人购买/操作延迟、生产规模整库保存和长时间运行。所有 T20 必需项完成后才可标整体放行。

便携入口在本机含空格与方括号路径下，故意提供不存在的 MSBuild 路径，Windows PowerShell 5.1 与 PowerShell 7 各三轮 Both 成功；资产文件前后摘要不变。另测 1 秒超时，completed=false、exitCode=-1、passed=false，证据落盘且子进程终止。四个修改的脚本通过 5.1 AST 解析；纯 Workstation+关闭 affinity、游戏 Default/Workstation+关闭 affinity 都提前拒绝。

实际 5.1 首测发现 Start-Process 对快速退出探针返回空 ExitCode，runner 将其判失败；这是脚本兼容性问题，不是 GC 性能失败。已改用创建时持有句柄的 Diagnostics.Process，并异步排空两个输出流，修复后的最终发布包在 5.1/7 下复测通过。失败日志与最终通过日志都保留，未把初测失败擦除。

## 本轮新增留存副本

以下 12 份日志均逐字节复制；路径、长度和 SHA256 见 acceptance.json 的 runtimeDiagnosis.affinityFollowUp.snapshots。旧副本保持不变。

- zircon-b-gc-default-recheck.txt — 2b9a500224b918a2d94b39bff3fb326ae512718f9dc51c950222d5bc3615da49
- zircon-b-gc-noaffinity-final.txt — 586b7b67bc79e698d2935c88abc9c82eabb0fe2af7822ee709af70290e7228e2
- zircon-b-gc-noaffinity-source-final.txt — 7e3f042bc8ddef45ca74a34571833172c82346cf919a62ff5c11141a21f0d49d
- zircon-b-full-server-noaffinity.txt — 53bd8c0e0d5f20282f43d8339a0e21c8b3f6a8f072be84350d72c9de286a073b
- zircon-b-capacity-server-noaffinity-recheck.txt — 7d446cc9d8c14e2db5bf8179be77a7dd9e345fdce36406d8449a5df92ec57aaa
- zircon-b-package-runtime-diagnostics-final.txt — e4579619cada40abf56ac666adc828ed27121c97fae9eeb755dfeede2897d4f0
- zircon-b-package-diagnostics-validation-final.txt — f159b4d188b32e0db4bf3cc462c02744ed83738c83c46949060b2b187b647125
- zircon-b-portable-diagnostics-ps51.txt — f91bb2964ff6bdbccd64b669d10cd4e43f91806bc79319f5ac34e1b7f44a4fd6
- zircon-b-portable-diagnostics-ps51-final.txt — e595e3e71d09791628fa2c340247805238fb8c931e2f62bf4762710a5573b944
- zircon-b-portable-diagnostics-ps7-final.txt — 621a30803beb9ccd3cf9811b2ef3063608d1f13aa6becd01c984bf5182a48d48
- zircon-b-portable-diagnostics-timeout-final.txt — fe73bc4e090f1cc00a143fa5530ab5be06da4d647ce546a843d1cecb2331a167

- zircon-b-diagnostics-static-validation-final.txt — c351509ece2d42234cb09c0b4b42a3be695f0db160642250bfb985d99848a0d0
