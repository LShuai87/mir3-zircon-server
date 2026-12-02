# T20.3 最小行为修复与验证

日期：2026-11-17。历史对照基线：`66a9fcd3afb8fcfeeca60a00f8bb3f16096b4838`。本项已完成认领期限的最小修复及相关定向回归；功能全集保留一次超时失败和一次开启追踪后的通过。T20.4 的间歇超时仍未定因，T20.5 逐级负载未执行，T20 保持未完成，B 不整体放行。

## 1. 修改与边界

业务修改仅在 [GameplayBrain.ClaimedTarget](../../BotService/GameplayBrain.cs)：原先任何 `Pending != null` 都使 focus 的认领跨过 3 秒期限继续有效；现在只有未完成的 `Attack`、`Loot` 保留这项保护，`MoveTo` 使用现有 `focusUntil`。未增加计时器、状态字段或配置项。

| 状态 | 修复后服务内建议认领 |
| --- | --- |
| Hunt、未停止，距 focus 截止时刻尚有时间 | 保持现有认领，包含最近选定的 MoveTo |
| MoveTo 已到 focus 截止时刻，仍 Running/Accepted 或尚未发送 | 不再向其他脑声明该目标被占用 |
| Attack/Loot 仍有 Pending，即使超过 3 秒 | 保持原认领，避免重复争抢正在交互的单目标 |
| 长 MoveTo 成功 | 保留原有到达后 3 秒观察窗口；新观察仍决定是否继续跟踪 |
| Attack/Loot 成功，或任一目标命令被拒绝 | 保持原有释放、避让及退避规则 |
| HaltReason 非空或已离开 Hunt | 不声明 Hunt 目标认领 |

认领是同一 BotService 内的建议排除信息，不替代服务器的目标身份、距离、所有权及执行授权。移动认领过期只影响其他脑筛选候选；原角色的 Pending、命令 ID、序号、payload 和后续轮询全部保留。Running/Accepted 回执不会续期移动认领。原命令未终结时仍不能生成第二个命令。

修改没有触碰目标排序、地图、刷怪、授权范围、导航搜索/重规划/截止预算、三拒绝停止阈值、生产 GC 或容量门槛。角色20已有真实移动进展，当前条件回放没有证明独立导航缺陷，因此本项没有改导航。BotService 项目依赖仍只有 BotContracts，没有新增 Server/Library/MirDB 引用。

## 2. 两个真实观察的修复前后对照

沿用 [T20.2](dummy-player-t20.2-decision-replay.md) 中完整输入与显式重建假设，直接编译真实 Brain/Dispatch 类；测试没有删除候选、调整顺序或人为取消其他角色的 Pending。

| 观察及原始来源 | 固定旧基线的选择 | 当前源码的选择 | 独立近身进展门禁 |
| --- | --- | --- | --- |
| 角色18，T29961，trace:1471；已到(9,13)，旧80缺席 | MoveTo 85，距离7 | Attack 70，距离1 | 退出2 → 退出0 |
| 角色18，T41627，trace:2152；已到(12,20)，旧85缺席 | MoveTo 118，距离9 | Attack 157，距离1 | 退出2 → 退出0 |

第一例的四个近身目标均由超过 3 秒的重建移动认领排除；第二例中157、78的移动认领过期，但178、182分别只有361ms、113ms，当前源码仍排除这两个最近认领的目标。回放入口额外断言178、182的排除原因仍为 `ClaimedByPeer`，不会为了取得近身进展而放开全部认领。

独立门禁在前后版本各执行55项输入/状态检查和4个事件；旧版保留两个实际行为失败，新版两个均通过。当前版重复执行输出逐字节一致。完整候选、排除原因、peer状态、focus/avoided/Pending 和真实来源保存在 [T20.3结构化证据](evidence/t20.3-minimal-behavior-fix.json) 的 `input`、`results.*.progress` 中。

这些是基于真实观察、payload和回执的条件回放。历史 claims/focus/avoided/Pending 并未完整记录；owner 的最后观察位置也可能陈旧。本项证明该重建条件下的失效路径及修复效果，不宣称证明历史唯一根因，更不能由此推算50人产出收益。

## 3. 相关安全回归

[T20.3夹具](../../tools/analysis/t20_3_replay/Program.cs) 对同一组82项检查执行修复前后对照：旧基线76项通过、6项失败；当前源码82项通过、0项失败。六项失败均属于移动认领期限及到期后的近身进展，Attack/Loot正常归属和命令安全检查在前后均通过。

覆盖内容：

- 2999ms仍认领，3000ms到期；20秒的Accepted/Running不续期，也不替换Pending。
- 到期后的近身角色可选Attack；原移动命令仍只轮询原信封，没有新Observe或第二个命令。
- 长移动成功后的窗口仍有界；到达附近但旧目标缺席时不从记忆盲攻。
- 未完成Attack和Loot跨过移动TTL仍保留认领，其他脑不重复选择唯一目标；成功、拒绝或停止后释放。
- 请求数32、耗时200ms、maintenance到期三种让出，对MoveTo/Attack/Loot分别验证：保留唯一未发送信封，恢复时只发送同一ID/序号/payload，认领期限按动作类型处理。
- 将角色20三次真实Blocked payload/回执交给实际Dispatch/Complete，errors依次1/2/3；第三次停止且不再Observe，后续Visit无I/O；中间成功可重置连续拒绝计数。Scheduler后续release的历史精确时刻仍未补证。

[正式功能测试](../../tests/dummy-player/GameplayTests.cs) 另补四项移动认领回归，保留原有未完成Attack长期认领断言。夹具的信封快照按属性名排序，比较完整字段值和对象身份；JavaScriptSerializer的反射属性输出顺序不能充当字段被修改的证据。

## 4. 功能全集：失败与复核分别保留

两次均通过Server夹具和独立BotService的隔离构建，使用GUID临时目录、实际规则和合成地图。两次都用 `-FunctionalOnly`、默认运行配置，记录 `serverGC=True`、16处理器、CLR `4.0.30319.42000`，没有设置GCNoAffinitize。构建仍输出既有CS0108/CS0162警告。

| 本轮运行 | 结果 | 保留证据 |
| --- | --- | --- |
| 首次，未开RuntimeTrace | 退出1；日志有474条成功检查，碰撞/重规划/本次脑策略均已通过；在 `explicit run can restart stopped role` 超时，未得到全集PASS | [完整失败日志](evidence/t20.3-functional.txt) |
| 第二次，同配置加 `-RuntimeTrace` | 退出0；夹具报告478项通过，含停止后重新启动、强杀后的租约清理、替代进程注册及不自动复起 | [完整复核日志](evidence/t20.3-functional-traced.txt)、[QPC原始记录和进程指标](evidence/t20.3-functional-trace/) |

首次日志同时记录代理WebException Timeout、`Command/MoveTo 12268ms`、`SessionExpired` 和重新激活配置要求。没有该次同步CLR暂停/线程等待证据，不能把12.268秒全部归因于GC、导航计算或网关排队。

第二次保留代理写回 `HttpListenerException`，出现在强杀服务附近；夹具最终退出0。该次进程指标为267请求、p95 16.214ms、55,259ms、1次丢失响应重放。仅描述该次功能夹具，不用作容量成绩。原始日志有479条 `ok`、最终计数器报告478，结构化索引分别保留这两种计数，不相加也不隐藏差异。

开启追踪的复核通过不能抵消首次失败，追踪本身也是运行条件差异。间歇超时继续列入T20.4；本项没有因第二次通过而宣布稳定性问题修复。全部运行均未更改原canonical验收工件。

## 5. 历史可复核性与复现入口

T20.1/T20.2的JSON、报告及旧脚本保持原样。旧入口有意要求当时的源码摘要；修复后直接对当前工作区运行旧入口会拒绝源码漂移，不应通过改写历史摘要绕过检查。

新增 [历史复核入口](../../tools/analysis/verify_dummy_player_t20_history.py) 在临时目录物化固定Git基线源码，按归档SHA256逐个校验；仅在摘要完全相符时恢复Windows CRLF字节。原证据和工具也按原路径复制，旧归档/回放在临时目录执行，仍逐字节匹配。Git只用于读取原对象库，无新worktree、无源码回退。

```powershell
# 历史归档与历史反例仍原样成立
python tools/analysis/verify_dummy_player_t20_history.py

# 同时复核历史、修复前后门禁、82项安全检查、重复输出及本轮保存的功能日志摘要
python tools/analysis/replay_dummy_player_t20_fix.py --check

# 需要重新执行功能全集时，生成新一轮日志；不要覆盖本次失败或追踪证据
& tests/dummy-player/Run-GameplayTests.ps1 -FunctionalOnly -RuntimeTrace
```

修复回放入口编译到GUID临时目录，关闭服务器启动与负载执行；它只校验已经单独执行的功能日志，不会伪造一次新的功能运行。结构化证据包含源码、脚本、项目、历史工件、两次功能日志和三个runtime JSONL及进程指标文件的SHA256。当前版重复结果、历史工件字节核对和 `git diff --check` 均通过。

## 6. 当前收尾状态

T20.3 的最小修复和指定行为回归已完成。仍需T20.4同步等待/暂停证据定因，以及T20.5在最终统一版本的功能→1→10→50逐级验收；本项没有重跑这些负载。默认运行时风险、目标部署、真人资产闭环和长稳验收保持原有门禁，T20不勾选，B不整体放行。
