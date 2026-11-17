# 目标机运行时预检（独立诊断，不启动游戏）

适用：x64 Windows、.NET Framework 4.8 和 Windows PowerShell 5.1。此目录只有独立 GC 探针，不依赖 Server、BotService、游戏资源、凭据或数据库；无需 Visual Studio/MSBuild，也不会自动部署或改生产配置。

建议在目标机器维护窗口、启动游戏服之前执行。探针会触发自身进程的垃圾回收；不要与容量测量同时运行。

## 1. 保留默认设置的基线

在此目录运行（从原目录或复制到含空格的路径都可以）：

```powershell
powershell.exe -NoProfile -File .\Test-GcRuntime.ps1 -GcMode Both -Iterations 3
```

脚本为每轮创建独立 EXE/配置，记录实际 GC 模式、主机/CLR 版本、二进制 SHA256、回收耗时、退出码和超时状态。打印的临时目录含 results.json 以及每进程标准输出/错误。默认 45 秒进程超时、1000ms 单次回收诊断阈值；任一失败会保存结果后报错，不应忽略退出失败或抬高阈值制造通过。这个小探针不是游戏性能 SLA 或容量认证。

## 2. 仅作候选配置对照

默认 Server GC 有异常时，另运行：

```powershell
powershell.exe -NoProfile -File .\Test-GcRuntime.ps1 -GcMode Both -Iterations 3 -DisableServerGcAffinity
```

这仍运行 Server GC，仅为 Server 测试进程加上 GCNoAffinitize=true；Workstation 对照不变。报告的 requestedGCNoAffinitize 是请求写入的配置值，并非通过运行时 API 读取的线程绑定状态；实际 Server/Workstation 模式单独核验。

本地已观察到该候选配置消除探针长停顿及通过隔离游戏测试，但不能推断所有目标机器均相同，也未证明具体 OS/CLR 内部缺陷。不减少 GC 堆数，不改变进程优先级/系统 CPU 设置，不自动将 Server GC 改为 Workstation。

## 3. 回传证据和放行边界

分别保留两次运行完整临时目录，并标明目标机器、时间和候选配置。若两种模式都失败或进程模式不匹配，先调查运行时/环境，不直接开始放量。

探针通过仅允许进入下一步隔离功能、空闲容量及持续战斗验收；还需真实客户端延迟、忙碌地图、保存和长期稳定性。要采用候选配置，必须单独审批并安排维护窗口；本工具不会编辑游戏服的 Server.exe.config。不要将这个独立配置片段直接覆盖完整生产配置。

候选片段仅供评审，应合并到既有 runtime 节点而非替换整份配置：

```xml
<gcServer enabled="true" />
<GCNoAffinitize enabled="true" />
```

## 源码环境

在源码仓库调用同名脚本时，没有邻近预编译 EXE 才调用 MSBuild；也可显式传 -ProbeExecutable 指向已有探针。源码出包命令：build/Build-BotService.ps1 -IncludeServer -IncludeRuntimeDiagnostics。生产 Server 默认配置和输出包中的 Server 配置不会因此改变。
