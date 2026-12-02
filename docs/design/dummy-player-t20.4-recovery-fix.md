# T20.4 故障恢复修复与回归

日期：2026-11-18。范围：修复本轮可重复的配置激活、心跳、角色启动及停止后显式重启失败。当前源码完整功能 **494项通过**，网关 **72项通过**；原20秒Until、HTTP 4000ms、网关2100ms、会话及租约10000ms保持不变，使用默认Server GC。

本轮完成的是可重复代码缺陷的修复与回归。历史14～55秒空档、客户端长时间离CPU以及长GC／操作系统停顿仍未全部定因，也未证明这些停顿已被消除；T20.4整体因果调查及T20验收仍未完成，B不整体放行。未执行T20.5容量、部署、真实玩家资产或长稳验收。

## 修复与安全边界

| 触发 | 原行为及影响 | 当前行为 |
| --- | --- | --- |
| 激活已持久化，但回执丢失，或慢检查点超过网关窗口返回Unknown | 客户端无法确认已提交配置，原20秒等待失败 | 发送前保存候选配置；只通过原会话List核对已接受版本／摘要；仅Ok且ServerRunId、ServiceSessionId、版本和摘要全部匹配才本地生效 |
| 激活请求到达服务端前丢失 | 结果不确定，自动重放可能产生错误配置切换 | 自动恢复只查询；操作员可显式reload同一摘要，不同摘要在待确认期间被拒绝。没有自动重发激活 |
| 心跳返回Unknown／Busy／NotReady | 把暂时不确定当作会话失效，清空配置／启动状态 | 保留原身份进行对账；实际SessionExpired或Ok身份变化仍清理，不复活过期会话 |
| 已注册服务发生传输失败，或者无租约时等待控制台输入 | 递增2／4／6／8秒退避消耗维护期限，输入还要等空闲睡眠 | 已注册恢复间隔250ms；输入事件唤醒等待；未注册重连退避保留，截止时间不延长 |
| List／Acquire暂时Busy／Unknown／NotReady | 显式run启动意图丢失 | 保留有界启动意图，重试只读List和同会话幂等Acquire；只创建一个脑。未知资产命令的保守停止策略不变 |
| stop-all的Release已完成但回执丢失，紧接显式run | 内部清理通过手动release路径删除新run意图 | 内部ReleaseGameplayLease只处理原租约；停止中的脑保留新run，清理完成后显式重启。手动release／stop仍取消待启动意图 |
| 网关测试独立编译 | 漏掉BotRuntimeTrace.cs，报CS0246 BotDiagnostics | 修正测试脚本源文件清单 |

主要源码：`BotService/Program.cs`、`GameplayDispatch.cs`、`GameplayScheduler.cs`、`BatchScheduler.cs`。未改服务端检查点实现、网关窗口、HTTP超时、租约期限或GC配置。原有T20.3脑修改和历史证据保留。

List只暴露检查点成功后接受的配置。回归强制检查点休眠2400ms，确认休眠前及网关Unknown后都没有提前打印新配置生效；随后检查点成功仅提交一次，通过List确认。另强制检查点失败，确认服务端接受版本／摘要保持原值，客户端不接受失败版本。配置恢复不依赖“发出HTTP请求即视为成功”。

## 失败与通过记录

所有日志在[evidence/t20.4-recovery-fix](evidence/t20.4-recovery-fix/manifest.json)，逐轮保留，不覆盖失败样本。

| 日志 | 结果 | 说明 |
| --- | --- | --- |
| before-functional.txt | 失败 | 原代码在丢失已完成激活回执后，原20秒等待配置激活超时 |
| after-functional-01.txt | 失败 | 初版恢复后发现stop-all后显式run仍超时；进一步定位内部release删除新run意图 |
| after-functional-02.txt | 483项通过 | 修正内部释放后，激活丢回执、心跳Unknown、Acquire Unknown、释放丢回执及显式重启通过 |
| after-functional-03.txt | 489项通过 | 加入真实慢检查点与失败回滚；构建前选定源码摘要见after-functional-03-sources.json |
| after-functional-04.txt | **494项通过** | 最终源码额外验证激活未执行时不自动重发、拒绝不同摘要、显式同摘要重试 |
| gateway-01.txt | 编译失败 | 原测试脚本漏编译诊断源文件 |
| gateway-02.txt／gateway-03.txt | 各72项通过 | 最后一轮编译最终源码；覆盖真实期限失效和禁止自动复活 |

最终功能流程使用独立BotService进程、真实隔离地图和规则，验证打怪、拾取、回城出售、资产回执幂等、计划启动／停止、显式重启、杀服务后的清理及替换进程不自动恢复角色。最后一轮进程阶段43,351ms，280次代理请求，p95约18.06ms；这些是功能夹具观测，不是容量结论。

最终日志保留故意Kill服务子进程后代理写关闭连接产生的HttpListenerException；之后实际租约清理、替换服务注册及不复活断言均通过，最终退出0。构建仍有既有MapViewer.CancelButton隐藏和PlayerObject不可达代码警告，本轮未扩大范围处理。

## 可复核证据

- `final-sources.json`：最终构建前18个选定源码／配置文件摘要；这是选定文件的摘要，不是整个仓库源码快照。早期未预先采样的轮次不补造快照。
- `final-runtime-trace/`、`final-process-metrics.json`、`final-Server.exe.config`：最终夹具的原始进程跟踪、指标和运行配置；独立产物摘要及临时夹具路径在manifest.json。
- `t20.3-safety-final.json`／`.txt`：当前源码82项安全检查、55项决策回放通过；历史负对照保留预期6项安全失败及进度失败，重复当前回放字节一致。输出写入本轮目录，未覆盖T20.3封存证据。
- `t20.1-2-history.txt`：冻结源码按原摘要还原，历史T20.1／T20.2证据字节检查通过，历史文件未重写。
- `manifest.json`：各轮状态、日志／跟踪摘要、不变门槛、原历史证据摘要和剩余边界。

复验命令（仓库根目录PowerShell）：

```powershell
& tests/dummy-player/Run-GameplayTests.ps1 -FunctionalOnly -RuntimeTrace
& tests/dummy-player/Run-BotGatewayTests.ps1
python -X utf8 tools/analysis/verify_dummy_player_t20_history.py
git diff --check
```

不要直接用T20.3旧证据生成器覆盖其封存结果；本轮回放将OUTPUT指向`t20.4-recovery-fix/t20.3-safety-final.json`。历史停顿若再次超过真实会话期限，仍应安全清理；这轮修复不以延长期限或重放不确定资产操作换取通过。
