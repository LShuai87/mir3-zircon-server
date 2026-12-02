# T20.1 逐角色因果归档

日期：2026-11-17。源码基线：`66a9fcd3afb8fcfeeca60a00f8bb3f16096b4838`。本项完成的是原始失败样本的离线归档；T20 仍未完成，B 不整体放行。本轮未运行负载、未修改行为、地图、预算、GC 或验收门槛，未进入 T20.2。

结构化主档：[t20.1-role-causality.json](evidence/t20.1-role-causality.json)。重建脚本：[archive_dummy_player_t20_roles.py](../../tools/analysis/archive_dummy_player_t20_roles.py)。原始文件及 canonical 验收结果保持原样。

## 归档结论与证据边界

12 名失败角色全部归档，共 170 次新观察。JSON 包含全部唯一命令、轮询来源、回执状态变化、完整新观察候选及距离、对应角色的全部已记录导航事件、排序时间线、输出尾部空档、三次无时间戳脑状态输出、截断边界和来源行号。候选附近的其他角色最近 Running 回执也逐条关联。

- **事实**：角色18两次到达后看到近身怪物，接着再次远行，全程没有 Attack/Loot；角色20三次目标移动均 Blocked，第三次回执在窗口结束前返回。
- **推断**：18 的近身候选均关联他人 Running 移动，配合“先过滤认领，再选近身”的源码，高度支持认领策略造成再次远行。还不能宣布唯一根因。
- **缺证**：精确 Hunt 转移、完整 claims/avoided/focus、预算让出原因、回执 Complete 消费以及最终 Pending/HaltReason 未同步记录。T20.2 需用确定性回放或有界记录闭合。
- 14 后半段仍有击杀，缺物品/Loot；19 后半段有拾取，缺击杀；23 三杀只有一次 Loot。14/23 的末尾 Attack 仍 Running，同时最后实际击杀已经发生。

## 统一时钟

`T` 是 trace.elapsedMs，含上线阶段；`t=T−9870ms` 是战斗窗口相对时间。下文表格统一用 **t 秒**；JSON 同时保留原始 T 毫秒。以全体 48 名有成功 Loot 的角色分别用“最后去重成功 Loot 的 T−指标 LastPickupActionMilliseconds”验证，全部得到 9870ms。后半段从 T39870/t30.000 开始，名义结束 T69870，实际捕获 T69879/t60.009。零指标表示没有事件，不能解释为 t=0 发生事件。

3,823 条代理请求与 host proxy-forward-end 逐条按顺序、operation/role 校验，并以关联 id 对齐 bot client-begin/end。两进程 QPC 频率均为 10,000,000。利用 `F−(T+1)×10000 ≤ 原点 ≤ C−T×10000` 对全部请求求交，原点区间为 **[4013052238279, 4013052241995]**，宽度 **0.3716ms**。运行时事件转换成 T 上下界，不能把区间中点当精确时刻。整数 T 的分桶仍有小于1ms的不确定性。

导航 detail.clock/deadline 是模拟 SEnvir.Now，不是墙上 UTC；原始值保留，跨进程排序使用 QPC。服务日志只有三组各50角色的输出，没有时间戳；host 留下四次 bots 输入。只能按输出顺序推断关联前三次输入，不能冒充精确15/30/45秒采样，也不能补造第四组末尾 Pending。

源码依据：[loadFixture:93](../../tests/dummy-player/CombatLoadTests.cs#L93), [loadFixture:123](../../tests/dummy-player/CombatLoadTests.cs#L123), [loadFixture:138](../../tests/dummy-player/CombatLoadTests.cs#L138), [loadFixture:149](../../tests/dummy-player/CombatLoadTests.cs#L149), [proxyFixture:636](../../tests/dummy-player/GameplayTests.cs#L636), [dispatch:37](../../BotService/GameplayDispatch.cs#L37), [brain:23](../../BotService/GameplayBrain.cs#L23), [brain:123](../../BotService/GameplayBrain.cs#L123), [scheduler:71](../../BotService/GameplayScheduler.cs#L71), [world:290](../../Server/Bots/BotGameplayWorld.cs#L290)。

## 逐角色门槛和输出尾部

最后事件/断档均为战斗相对秒；断档是从最后真实输出到捕获的区间，不表示脑没有运行。

|角色|杀/物品/Loot|最后杀/物品/Loot（t秒）|截至捕获无杀/物品/Loot（秒）|失败条件|
|---|---|---|---|---|
|[6](#角色-6)|1/1/1|49.256/52.092/52.092|10.753/7.917/7.917|kills<2, items<2, loot<2|
|[7](#角色-7)|1/1/1|37.114/38.202/38.202|22.895/21.807/21.807|kills<2, items<2, loot<2|
|[14](#角色-14)|3/2/2|58.726/29.975/29.976|1.283/30.034/30.033|lastHalfItem, lastHalfLoot|
|[18](#角色-18)|0/0/0|无/无/无|60.009/60.009/60.009|kills<2, items<2, loot<2, lastHalfKill, lastHalfItem, lastHalfLoot|
|[19](#角色-19)|2/2/2|28.741/30.209/30.209|31.268/29.800/29.800|lastHalfKill|
|[20](#角色-20)|0/0/0|无/无/无|60.009/60.009/60.009|kills<2, items<2, loot<2, lastHalfKill, lastHalfItem, lastHalfLoot|
|[22](#角色-22)|1/1/1|12.099/13.295/13.295|47.910/46.714/46.714|kills<2, items<2, loot<2, lastHalfKill, lastHalfItem, lastHalfLoot|
|[23](#角色-23)|3/1/1|59.159/36.971/36.971|0.850/23.038/23.038|items<2, loot<2|
|[32](#角色-32)|1/1/1|41.364/42.737/42.737|18.645/17.272/17.272|kills<2, items<2, loot<2|
|[37](#角色-37)|1/1/1|46.892/49.878/49.878|13.117/10.131/10.131|kills<2, items<2, loot<2|
|[39](#角色-39)|1/1/1|55.489/59.362/59.363|4.520/0.647/0.646|kills<2, items<2, loot<2|
|[52](#角色-52)|1/1/1|40.180/43.240/43.240|19.829/16.769/16.769|kills<2, items<2, loot<2|

## 重点18：到达—新观察—再次远行

|新观察 T / t|位置与近身候选|他人最近 Running 回执关联|下一条命令|
|---|---|---|---|
|29961 / 20.091 [trace:1471](evidence/navigation-fifty-combat-trace.jsonl#L1471)|(9,13)：70@(10,12), 76@(8,13), 119@(10,13), 93@(10,14)|70←28 seq4 [trace:1389](evidence/navigation-fifty-combat-trace.jsonl#L1389); 76←41 seq4 [trace:1414](evidence/navigation-fifty-combat-trace.jsonl#L1414); 119←45 seq5 [trace:1425](evidence/navigation-fifty-combat-trace.jsonl#L1425); 93←25 seq5 [trace:1384](evidence/navigation-fifty-combat-trace.jsonl#L1384)|seq5 MoveTo 85@(13,20)|
|41627 / 31.757 [trace:2152](evidence/navigation-fifty-combat-trace.jsonl#L2152)|(12,20)：157@(11,19), 178@(12,19), 78@(13,19), 182@(11,20)|157←5 seq8 [trace:2127](evidence/navigation-fifty-combat-trace.jsonl#L2127); 178←6 seq7 [trace:2129](evidence/navigation-fifty-combat-trace.jsonl#L2129); 78←51 seq5 [trace:2111](evidence/navigation-fifty-combat-trace.jsonl#L2111); 182←17 seq5 [trace:2145](evidence/navigation-fifty-combat-trace.jsonl#L2145)|seq6 MoveTo 118@(11,11)|

事实链在这里闭合到“观察中有近身候选→实际再次远行”。认领排除由源码及其他角色回执关联支持，但 Running 不直接证明决策时该脑仍持有认领；没有 claims 所有者、focus TTL、avoided 的完整记录。此处的可近身是 Chebyshev 距离≤1，不保证候选经策略过滤后可选。目标80/85后续被他人攻击，也不能倒推其在本角色到达前死亡。

## 重点20：三段失败导航与窗口边界

|seq/目标|服务端起止 t秒|终态 steps/expansions/replans|等待/重规划采样数|终态证据|
|---|---|---|---|---|
|4 / 105|13.231177…13.231549 → 26.826391…26.826762|Rejected:Blocked 15/90/3|4/3|[host:23169](evidence/navigation-fifty-runtime-10000-002bcc0758374b96af40ac05350b6753.jsonl#L23169)；回执 [trace:1863](evidence/navigation-fifty-combat-trace.jsonl#L1863)|
|5 / 183|30.242274…30.242645 → 42.421414…42.421786|Rejected:Blocked 13/99/3|3/3|[host:34442](evidence/navigation-fifty-runtime-10000-002bcc0758374b96af40ac05350b6753.jsonl#L34442)；回执 [trace:2893](evidence/navigation-fifty-combat-trace.jsonl#L2893)|
|6 / 295|49.222829…49.223201 → 57.997948…57.998320|Rejected:Blocked 8/126/3|3/3|[host:45425](evidence/navigation-fifty-runtime-10000-002bcc0758374b96af40ac05350b6753.jsonl#L45425)；回执 [trace:3738](evidence/navigation-fifty-combat-trace.jsonl#L3738)|

seq4 最后已记录占位等待：t=26.223151…26.223522，角色位置(6,13)，受阻格(7,13)，对象 92:MeasuredMonster dead=True blocking=False、44:PlayerObject dead=False blocking=True，来源 [host:22749](evidence/navigation-fifty-runtime-10000-002bcc0758374b96af40ac05350b6753.jsonl#L22749)。

seq5 最后已记录占位等待：t=41.781970…41.782341，角色位置(13,11)，受阻格(13,12)，对象 74:MeasuredMonster dead=False blocking=True，来源 [host:33986](evidence/navigation-fifty-runtime-10000-002bcc0758374b96af40ac05350b6753.jsonl#L33986)。

seq6 最后已记录占位等待：t=57.340949…57.341321，角色位置(17,11)，受阻格(18,10)，对象 7:PlayerObject dead=False blocking=True，来源 [host:44986](evidence/navigation-fifty-runtime-10000-002bcc0758374b96af40ac05350b6753.jsonl#L44986)。

完整路径前缀、搜索占位、到达区域占位及所有重规划见 JSON 对应命令导航数组。

以上三段都有实际步数；occupancy-wait-expired 表示等待过期后的重规划原因，不表示整个期间同一对象持续挡路。终态 replans 计数包含失败边界计数，不能直接当成成功执行的重规划次数。第三次 Blocked 回执 T68473/t58.603 已在 T69879/t60.009 前返回；若按 Complete 消费，连续三次拒绝满足源码停脑条件。没有同步消费/停止记录，因此保持停脑风险未解除。

## 全部12角色的时间线

每行命令表示首次真实 client-begin 提交至最后已见回执；轮询仍是同一命令，不能算新行动。导航起止由 host 记录；回执 Running 后实际世界可能继续变化。观察行列出全部近身候选，括号内是其他角色最近 Running 回执关联；全部候选和关联来源见 JSON。新观察的 Activity/Reason 均为空。“下一新命令”只表示时间上之后的首个新命令，可跨多次观察；不自动证明它由该行快照产生。负数 t 表示上线阶段。

### 角色 6

首次 Hunt：**推断** t=2.567542…2.568736；先前成功到区域的是seq3。精确转移未记录。证据：[trace:489](evidence/navigation-fifty-combat-trace.jsonl#L489), [bot:2989](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L2989), [bot:2990](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L2990), [brain:123](../../BotService/GameplayBrain.cs#L123), [dispatch:52](../../BotService/GameplayDispatch.cs#L52)。

- **事实**：首次区域移动后依次经历目标83 Blocked、132 Unreachable、178 Blocked；其间区域移动成功打断拒绝连续性。
- **事实**：随后目标66移动/Attack/Loot成功；末尾又提交目标321移动，最后回执Running。
- **推断**：多次长移动失败挤占输出机会；最终移动仍有未完成窗口。不能由总量确定认领是唯一原因。

|t秒 / 类型|行动、观察与后续选择|进展、回执及来源|
|---|---|---|
|-2.660324…-2.659953→-2.636 命令|seq1 Spawn|Succeeded；[bot:1112](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L1112) / [trace:183](evidence/navigation-fifty-combat-trace.jsonl#L183)|
|-2.610 新观察|位置(4,4)；快照未列近身候选|候选0，截断=True，cursor=119；下一新命令seq2；[trace:184](evidence/navigation-fifty-combat-trace.jsonl#L184)|
|-2.609028…-2.608656→-2.593 命令|seq2 Equip target=0|Succeeded；[bot:1124](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L1124) / [trace:185](evidence/navigation-fifty-combat-trace.jsonl#L185)|
|0.192 新观察|位置(4,4)；快照未列近身候选|候选0，截断=True，cursor=238；下一新命令seq3；[trace:356](evidence/navigation-fifty-combat-trace.jsonl#L356)|
|0.193014…0.193386→2.551 命令|seq3 MoveTo target=0 @(12,12) range=6|Running → Succeeded；[bot:2177](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L2177) / [trace:488](evidence/navigation-fifty-combat-trace.jsonl#L488)；导航 0.208407…0.208779→1.275735…1.276107 终态 2步/3扩展，[host:5285](evidence/navigation-fifty-runtime-10000-002bcc0758374b96af40ac05350b6753.jsonl#L5285)|
|2.567 新观察|位置(6,6)；快照未列近身候选|候选0，截断=True，cursor=357；下一新命令seq4；[trace:489](evidence/navigation-fifty-combat-trace.jsonl#L489)|
|4.110 新观察|位置(6,6)；快照未列近身候选|候选11，截断=True，cursor=476；下一新命令seq4；[trace:575](evidence/navigation-fifty-combat-trace.jsonl#L575)|
|4.112981…4.113353→9.472 命令|seq4 MoveTo target=83 @(7,10) range=1|Running → Rejected:Blocked；[bot:3516](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L3516) / [trace:861](evidence/navigation-fifty-combat-trace.jsonl#L861)；导航 4.137901…4.138272→8.048348…8.048720 终态 1步/13扩展，[host:9983](evidence/navigation-fifty-runtime-10000-002bcc0758374b96af40ac05350b6753.jsonl#L9983)|
|9.490 新观察|位置(5,7)；快照未列近身候选|候选7，截断=True，cursor=595；下一新命令seq5；[trace:862](evidence/navigation-fifty-combat-trace.jsonl#L862)|
|11.034 新观察|位置(5,7)；快照未列近身候选|候选3，截断=True，cursor=714；下一新命令seq5；[trace:954](evidence/navigation-fifty-combat-trace.jsonl#L954)|
|12.714 新观察|位置(5,7)；快照未列近身候选|候选0，截断=True，cursor=833；下一新命令seq5；[trace:1048](evidence/navigation-fifty-combat-trace.jsonl#L1048)|
|12.715413…12.715785→17.832 命令|seq5 MoveTo target=0 @(12,12) range=6|Running → Succeeded；[bot:6426](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L6426) / [trace:1346](evidence/navigation-fifty-combat-trace.jsonl#L1346)；导航 12.731435…12.731807→17.580725…17.581097 终态 7步/18扩展，[host:16692](evidence/navigation-fifty-runtime-10000-002bcc0758374b96af40ac05350b6753.jsonl#L16692)|
|17.849 新观察|位置(8,6)；快照未列近身候选|候选0，截断=True，cursor=952；下一新命令seq6；[trace:1347](evidence/navigation-fifty-combat-trace.jsonl#L1347)|
|19.640 新观察|位置(8,6)；快照未列近身候选|候选16，截断=True，cursor=1070；下一新命令seq6；[trace:1445](evidence/navigation-fifty-combat-trace.jsonl#L1445)|
|19.641588…19.641959→27.916 命令|seq6 MoveTo target=132 @(15,11) range=1|Running → Rejected:Unreachable；[bot:8871](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L8871) / [trace:1924](evidence/navigation-fifty-combat-trace.jsonl#L1924)；导航 19.654077…19.654449→27.169843…27.170215 终态 3步/1048扩展，[host:23416](evidence/navigation-fifty-runtime-10000-002bcc0758374b96af40ac05350b6753.jsonl#L23416)|
|27.933 新观察|位置(11,7)；快照未列近身候选|候选16，截断=True，cursor=1142；下一新命令seq7；[trace:1925](evidence/navigation-fifty-combat-trace.jsonl#L1925)|
|29.728 新观察|位置(11,7)；快照未列近身候选|候选16，截断=True，cursor=1238；下一新命令seq7；[trace:2030](evidence/navigation-fifty-combat-trace.jsonl#L2030)|
|31.382 新观察|位置(11,7)；快照未列近身候选|候选4，截断=True，cursor=1357；下一新命令seq7；[trace:2128](evidence/navigation-fifty-combat-trace.jsonl#L2128)|
|31.383062…31.383434→39.913 命令|seq7 MoveTo target=178 @(12,19) range=1|Running → Rejected:Blocked；[bot:13076](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L13076) / [trace:2642](evidence/navigation-fifty-combat-trace.jsonl#L2642)；导航 31.395993…31.396365→39.487321…39.487692 终态 7步/275扩展，[host:32354](evidence/navigation-fifty-runtime-10000-002bcc0758374b96af40ac05350b6753.jsonl#L32354)|
|39.930 新观察|位置(9,13)；235:Monster@(10,12)、241:Monster@(10,14)|候选2，截断=True，cursor=1476；下一新命令seq8；[trace:2643](evidence/navigation-fifty-combat-trace.jsonl#L2643)|
|41.926 新观察|位置(9,13)；235:Monster@(10,12)（关联21）|候选12，截断=True，cursor=1595；下一新命令seq8；[trace:2762](evidence/navigation-fifty-combat-trace.jsonl#L2762)|
|41.927799…41.928171→48.861 命令|seq8 MoveTo target=66 @(16,14) range=1|Running → Succeeded；[bot:16977](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L16977) / [trace:3167](evidence/navigation-fifty-combat-trace.jsonl#L3167)；导航 41.955823…41.956195→47.247590…47.247962 终态 6步/14扩展，[host:37917](evidence/navigation-fifty-runtime-10000-002bcc0758374b96af40ac05350b6753.jsonl#L37917)|
|48.878 新观察|位置(15,14)；304:Monster@(14,13)（关联53）、284:Monster@(15,13)（关联18）、243:Monster@(14,14)（关联45）、66:Monster@(16,14)、60:Monster@(16,15)（关联22）|候选16，截断=True，cursor=1640；下一新命令seq9；[trace:3168](evidence/navigation-fifty-combat-trace.jsonl#L3168)|
|48.878643…48.879015→50.471 命令|seq9 Attack target=66|Running → Succeeded；[bot:19479](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L19479) / [trace:3266](evidence/navigation-fifty-combat-trace.jsonl#L3266)|
|52.078 新观察|位置(15,14)；304:Monster@(14,13)（关联53）、284:Monster@(15,13)（关联18）、243:Monster@(14,14)（关联12）、310:Item@(16,14)、60:Monster@(16,15)（关联43）|候选16，截断=True，cursor=1717；下一新命令seq10；[trace:3362](evidence/navigation-fifty-combat-trace.jsonl#L3362)|
|52.079214…52.079586→52.092 命令|seq10 Loot target=310|Succeeded；[bot:20674](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L20674) / [trace:3363](evidence/navigation-fifty-combat-trace.jsonl#L3363)|
|53.848 新观察|位置(15,14)；304:Monster@(14,13)（关联53）、284:Monster@(15,13)（关联18）、233:Monster@(14,15)（关联7）|候选11，截断=True，cursor=1836；下一新命令seq11；[trace:3468](evidence/navigation-fifty-combat-trace.jsonl#L3468)|
|55.953786…55.954158→58.015 命令|seq11 MoveTo target=321 @(21,20) range=1|Running；[bot:22065](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L22065) / [trace:3703](evidence/navigation-fifty-combat-trace.jsonl#L3703)；导航 55.968716…55.969087→59.796137…59.796509 最后采样/缺终态 5步/71扩展，[host:46688](evidence/navigation-fifty-runtime-10000-002bcc0758374b96af40ac05350b6753.jsonl#L46688)|

输出尾部：击杀最后t=49.256，截至捕获10.753秒无新增；物品最后t=52.092，截至捕获7.917秒无新增；去重Loot最后t=52.092，截至捕获7.917秒无新增。指标 [metrics/perRole/1](evidence/navigation-fifty-combat-50.json)。

无时间戳脑状态输出（仅顺序，不充当末尾状态）：`6 Hunt cycles=1 deaths=0 pending=46a210f03c1c46ef8fdd67b152b236a0:5 NoCandidatesInSnapshot` [service:109](evidence/navigation-fifty-combat-service.log#L109)；`6 Hunt cycles=1 deaths=0 pending= Rejected:Unreachable` [service:159](evidence/navigation-fifty-combat-service.log#L159)；`6 Hunt cycles=1 deaths=0 pending=46a210f03c1c46ef8fdd67b152b236a0:8 ` [service:209](evidence/navigation-fifty-combat-service.log#L209)。

截断边界：最后传输为 seq11 MoveTo，t=58.015，Running。**最终精确脑 Pending 与 Complete 消费：缺证**。末条移动没有导航终态，不能补写成功、失败或零进展。

### 角色 7

首次 Hunt：**推断** t=9.521824…9.522266；先前成功到区域的是seq3。精确转移未记录。证据：[trace:864](evidence/navigation-fifty-combat-trace.jsonl#L864), [bot:5291](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L5291), [bot:5292](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L5292), [brain:123](../../BotService/GameplayBrain.cs#L123), [dispatch:52](../../BotService/GameplayDispatch.cs#L52)。

- **事实**：目标103移动Blocked后，目标59移动/Attack/Loot成功；目标233移动最终TimedOut。
- **推断**：一次失败追逐加最后一次超时消耗主要窗口；末尾传输已是拒绝，不能继续标作运行中移动。

|t秒 / 类型|行动、观察与后续选择|进展、回执及来源|
|---|---|---|
|-2.592852…-2.592480→-2.578 命令|seq1 Spawn|Succeeded；[bot:1130](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L1130) / [trace:186](evidence/navigation-fifty-combat-trace.jsonl#L186)|
|0.223 新观察|位置(4,4)；快照未列近身候选|候选0，截断=True，cursor=119；下一新命令seq2；[trace:358](evidence/navigation-fifty-combat-trace.jsonl#L358)|
|2.568364…2.568736→2.584 命令|seq2 Equip target=0|Succeeded；[bot:2990](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L2990) / [trace:490](evidence/navigation-fifty-combat-trace.jsonl#L490)|
|2.599 新观察|位置(4,4)；快照未列近身候选|候选0，截断=True，cursor=238；下一新命令seq3；[trace:491](evidence/navigation-fifty-combat-trace.jsonl#L491)|
|2.599571…2.599942→9.504 命令|seq3 MoveTo target=0 @(12,12) range=6|Running → Succeeded；[bot:3002](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L3002) / [trace:863](evidence/navigation-fifty-combat-trace.jsonl#L863)；导航 2.613325…2.613697→7.631941…7.632313 终态 5步/12扩展，[host:9692](evidence/navigation-fifty-runtime-10000-002bcc0758374b96af40ac05350b6753.jsonl#L9692)|
|9.521 新观察|位置(6,6)；快照未列近身候选|候选0，截断=True，cursor=357；下一新命令seq4；[trace:864](evidence/navigation-fifty-combat-trace.jsonl#L864)|
|11.068 新观察|位置(6,6)；快照未列近身候选|候选15，截断=True，cursor=476；下一新命令seq4；[trace:956](evidence/navigation-fifty-combat-trace.jsonl#L956)|
|12.760 新观察|位置(6,6)；快照未列近身候选|候选8，截断=True，cursor=595；下一新命令seq4；[trace:1050](evidence/navigation-fifty-combat-trace.jsonl#L1050)|
|14.690588…14.690959→24.750 命令|seq4 MoveTo target=103 @(10,17) range=1|Running → Rejected:Blocked；[bot:7103](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L7103) / [trace:1741](evidence/navigation-fifty-combat-trace.jsonl#L1741)；导航 14.705795…14.706167→24.075995…24.076366 终态 9步/40扩展，[host:21214](evidence/navigation-fifty-runtime-10000-002bcc0758374b96af40ac05350b6753.jsonl#L21214)|
|24.767 新观察|位置(5,14)；快照未列近身候选|候选0，截断=True，cursor=714；下一新命令seq5；[trace:1742](evidence/navigation-fifty-combat-trace.jsonl#L1742)|
|26.490 新观察|位置(5,14)；快照未列近身候选|候选3，截断=True，cursor=833；下一新命令seq5；[trace:1837](evidence/navigation-fifty-combat-trace.jsonl#L1837)|
|27.949 新观察|位置(5,14)；快照未列近身候选|候选16，截断=True，cursor=946；下一新命令seq5；[trace:1926](evidence/navigation-fifty-combat-trace.jsonl#L1926)|
|27.949776…27.950148→36.577 命令|seq5 MoveTo target=59 @(13,10) range=1|Running → Succeeded；[bot:11835](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L11835) / [trace:2442](evidence/navigation-fifty-combat-trace.jsonl#L2442)；导航 27.961280…27.961651→35.406597…35.406969 终态 9步/23扩展，[host:29365](evidence/navigation-fifty-runtime-10000-002bcc0758374b96af40ac05350b6753.jsonl#L29365)|
|36.596 新观察|位置(12,9)；59:Monster@(13,10)|候选16，截断=True，cursor=1045；下一新命令seq6；[trace:2443](evidence/navigation-fifty-combat-trace.jsonl#L2443)|
|36.597148…36.597519→38.171 命令|seq6 Attack target=59|Running → Succeeded；[bot:15016](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L15016) / [trace:2538](evidence/navigation-fifty-combat-trace.jsonl#L2538)|
|38.187 新观察|位置(12,9)；225:Item@(13,10)|候选16，截断=True，cursor=1122；下一新命令seq7；[trace:2539](evidence/navigation-fifty-combat-trace.jsonl#L2539)|
|38.187810…38.188182→38.202 命令|seq7 Loot target=225|Succeeded；[bot:15603](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L15603) / [trace:2540](evidence/navigation-fifty-combat-trace.jsonl#L2540)|
|39.945 新观察|位置(12,9)；快照未列近身候选|候选15，截断=True，cursor=1241；下一新命令seq8；[trace:2644](evidence/navigation-fifty-combat-trace.jsonl#L2644)|
|39.946561…39.946933→55.985 命令|seq8 MoveTo target=233 @(15,17) range=1|Running → Rejected:TimedOut；[bot:16252](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L16252) / [trace:3590](evidence/navigation-fifty-combat-trace.jsonl#L3590)；导航 39.959673…39.960044→55.046593…55.046964 终态 17步/191扩展，[host:43507](evidence/navigation-fifty-runtime-10000-002bcc0758374b96af40ac05350b6753.jsonl#L43507)|
|56.001 新观察|位置(9,19)；快照未列近身候选|候选2，截断=True，cursor=1360；下一新命令未见；[trace:3591](evidence/navigation-fifty-combat-trace.jsonl#L3591)|
|58.030 新观察|位置(9,19)；快照未列近身候选|候选11，截断=True，cursor=1479；下一新命令未见；[trace:3704](evidence/navigation-fifty-combat-trace.jsonl#L3704)|

输出尾部：击杀最后t=37.114，截至捕获22.895秒无新增；物品最后t=38.202，截至捕获21.807秒无新增；去重Loot最后t=38.202，截至捕获21.807秒无新增。指标 [metrics/perRole/2](evidence/navigation-fifty-combat-50.json)。

无时间戳脑状态输出（仅顺序，不充当末尾状态）：`7 Hunt cycles=1 deaths=0 pending=647736ff00f24051a2e30fada52eb7dd:4 ` [service:110](evidence/navigation-fifty-combat-service.log#L110)；`7 Hunt cycles=1 deaths=0 pending=647736ff00f24051a2e30fada52eb7dd:5 ` [service:160](evidence/navigation-fifty-combat-service.log#L160)；`7 Hunt cycles=1 deaths=0 pending=647736ff00f24051a2e30fada52eb7dd:8 ` [service:210](evidence/navigation-fifty-combat-service.log#L210)。

截断边界：最后传输为 seq8 MoveTo，t=55.985，Running → Rejected:TimedOut。**最终精确脑 Pending 与 Complete 消费：缺证**。最后已见回执与脑内 Pending 分开保留。

### 角色 14

首次 Hunt：**推断** t=7.942551…7.942974；先前成功到区域的是seq3。精确转移未记录。证据：[trace:776](evidence/navigation-fifty-combat-trace.jsonl#L776), [bot:4751](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L4751), [bot:4752](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L4752), [brain:123](../../BotService/GameplayBrain.cs#L123), [dispatch:52](../../BotService/GameplayDispatch.cs#L52)。

- **事实**：三杀/两物品/两Loot；最后Loot在t=29976ms，仅比后半段早24ms，物品增量在29975ms。
- **事实**：目标161移动TimedOut，目标237移动成功后实际Attack218；末尾Attack仍Running，但最后实际击杀在t=58726ms。
- **推断**：后半段缺的是拾取产出，不能写成完全停战；到达后目标变化需新观察解释，不能按移动目标配对击杀。

|t秒 / 类型|行动、观察与后续选择|进展、回执及来源|
|---|---|---|
|-2.326300…-2.325928→-2.311 命令|seq1 Spawn|Succeeded；[bot:1234](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L1234) / [trace:203](evidence/navigation-fifty-combat-trace.jsonl#L203)|
|-2.294 新观察|位置(4,4)；快照未列近身候选|候选0，截断=True，cursor=119；下一新命令seq2；[trace:204](evidence/navigation-fifty-combat-trace.jsonl#L204)|
|-2.292891…-2.292519→-2.281 命令|seq2 Equip target=0|Succeeded；[bot:1246](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L1246) / [trace:205](evidence/navigation-fifty-combat-trace.jsonl#L205)|
|0.473 新观察|位置(4,4)；快照未列近身候选|候选0，截断=True，cursor=238；下一新命令seq3；[trace:372](evidence/navigation-fifty-combat-trace.jsonl#L372)|
|2.895835…2.896206→7.917 命令|seq3 MoveTo target=0 @(12,12) range=6|Running → Succeeded；[bot:3107](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L3107) / [trace:775](evidence/navigation-fifty-combat-trace.jsonl#L775)；导航 2.922560…2.922931→7.662222…7.662594 终态 5步/11扩展，[host:9716](evidence/navigation-fifty-runtime-10000-002bcc0758374b96af40ac05350b6753.jsonl#L9716)|
|7.942 新观察|位置(6,6)；快照未列近身候选|候选0，截断=True，cursor=357；下一新命令seq4；[trace:776](evidence/navigation-fifty-combat-trace.jsonl#L776)|
|9.741 新观察|位置(6,6)；快照未列近身候选|候选13，截断=True，cursor=476；下一新命令seq4；[trace:877](evidence/navigation-fifty-combat-trace.jsonl#L877)|
|11.348245…11.348617→16.304 命令|seq4 MoveTo target=83 @(6,9) range=1|Running → Succeeded；[bot:5946](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L5946) / [trace:1256](evidence/navigation-fifty-combat-trace.jsonl#L1256)；导航 11.360669…11.361041→14.907003…14.907374 终态 4步/44扩展，[host:14723](evidence/navigation-fifty-runtime-10000-002bcc0758374b96af40ac05350b6753.jsonl#L14723)|
|16.321 新观察|位置(5,8)；83:Monster@(6,9)|候选8，截断=True，cursor=595；下一新命令seq5；[trace:1257](evidence/navigation-fifty-combat-trace.jsonl#L1257)|
|16.322305…16.322676→18.096 命令|seq5 Attack target=83|Running → Succeeded；[bot:7711](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L7711) / [trace:1361](evidence/navigation-fifty-combat-trace.jsonl#L1361)|
|18.113 新观察|位置(5,8)；128:Item@(6,9)|候选3，截断=True，cursor=714；下一新命令seq6；[trace:1362](evidence/navigation-fifty-combat-trace.jsonl#L1362)|
|18.113757…18.114129→18.128 命令|seq6 Loot target=128|Succeeded；[bot:8359](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L8359) / [trace:1363](evidence/navigation-fifty-combat-trace.jsonl#L1363)|
|19.980 新观察|位置(5,8)；快照未列近身候选|候选0，截断=True，cursor=833；下一新命令seq7；[trace:1464](evidence/navigation-fifty-combat-trace.jsonl#L1464)|
|19.980620…19.980992→21.825 命令|seq7 MoveTo target=0 @(12,12) range=6|Running → Succeeded；[bot:8988](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L8988) / [trace:1561](evidence/navigation-fifty-combat-trace.jsonl#L1561)；导航 19.994070…19.994442→20.509791…20.510163 终态 1步/2扩展，[host:18685](evidence/navigation-fifty-runtime-10000-002bcc0758374b96af40ac05350b6753.jsonl#L18685)|
|21.858 新观察|位置(6,8)；快照未列近身候选|候选3，截断=True，cursor=952；下一新命令seq8；[trace:1562](evidence/navigation-fifty-combat-trace.jsonl#L1562)|
|23.546 新观察|位置(6,8)；快照未列近身候选|候选15，截断=True，cursor=1071；下一新命令seq8；[trace:1666](evidence/navigation-fifty-combat-trace.jsonl#L1666)|
|24.897 新观察|位置(6,8)；快照未列近身候选|候选16，截断=True，cursor=1146；下一新命令seq8；[trace:1750](evidence/navigation-fifty-combat-trace.jsonl#L1750)|
|24.897980…24.898352→28.243 命令|seq8 MoveTo target=103 @(7,14) range=1|Running → Succeeded；[bot:10751](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L10751) / [trace:1944](evidence/navigation-fifty-combat-trace.jsonl#L1944)；导航 24.924668…24.925040→28.226285…28.226657 终态 5步/12扩展，[host:24203](evidence/navigation-fifty-runtime-10000-002bcc0758374b96af40ac05350b6753.jsonl#L24203)|
|28.259 新观察|位置(8,13)；103:Monster@(7,14)|候选1，截断=True，cursor=1265；下一新命令seq9；[trace:1945](evidence/navigation-fifty-combat-trace.jsonl#L1945)|
|28.261569…28.261940→29.944 命令|seq9 Attack target=103|Running → Succeeded；[bot:11951](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L11951) / [trace:2043](evidence/navigation-fifty-combat-trace.jsonl#L2043)|
|29.961 新观察|位置(8,13)；172:Item@(7,14)|候选1，截断=True，cursor=1384；下一新命令seq10；[trace:2044](evidence/navigation-fifty-combat-trace.jsonl#L2044)|
|29.962535…29.962906→29.976 命令|seq10 Loot target=172|Succeeded；[bot:12561](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L12561) / [trace:2045](evidence/navigation-fifty-combat-trace.jsonl#L2045)|
|31.522 新观察|位置(8,13)；快照未列近身候选|候选6，截断=True，cursor=1503；下一新命令seq11；[trace:2137](evidence/navigation-fifty-combat-trace.jsonl#L2137)|
|33.447 新观察|位置(8,13)；快照未列近身候选|候选16，截断=True，cursor=1614；下一新命令seq11；[trace:2250](evidence/navigation-fifty-combat-trace.jsonl#L2250)|
|35.129913…35.130284→50.750 命令|seq11 MoveTo target=161 @(19,14) range=1|Running → Rejected:TimedOut；[bot:14461](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L14461) / [trace:3284](evidence/navigation-fifty-combat-trace.jsonl#L3284)；导航 35.143262…35.143634→50.190599…50.190971 终态 18步/235扩展，[host:40003](evidence/navigation-fifty-runtime-10000-002bcc0758374b96af40ac05350b6753.jsonl#L40003)|
|52.310 新观察|位置(23,13)；快照未列近身候选|候选16，截断=True，cursor=1704；下一新命令seq12；[trace:3377](evidence/navigation-fifty-combat-trace.jsonl#L3377)|
|54.176 新观察|位置(23,13)；快照未列近身候选|候选15，截断=True，cursor=1823；下一新命令seq12；[trace:3488](evidence/navigation-fifty-combat-trace.jsonl#L3488)|
|54.177416…54.177788→58.306 命令|seq12 MoveTo target=237 @(19,20) range=1|Running → Succeeded；[bot:21452](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L21452) / [trace:3720](evidence/navigation-fifty-combat-trace.jsonl#L3720)；导航 54.189144…54.189515→57.982067…57.982439 终态 6步/7扩展，[host:45410](evidence/navigation-fifty-runtime-10000-002bcc0758374b96af40ac05350b6753.jsonl#L45410)|
|58.324 新观察|位置(18,19)；240:Monster@(19,19)（关联10）、218:Monster@(17,20)、237:Monster@(19,20)|候选3，截断=True，cursor=1942；下一新命令seq13；[trace:3721](evidence/navigation-fifty-combat-trace.jsonl#L3721)|
|58.326437…58.326809→58.340 命令|seq13 Attack target=218|Running；[bot:22885](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L22885) / [trace:3722](evidence/navigation-fifty-combat-trace.jsonl#L3722)|

输出尾部：击杀最后t=58.726，截至捕获1.283秒无新增；物品最后t=29.975，截至捕获30.034秒无新增；去重Loot最后t=29.976，截至捕获30.033秒无新增。指标 [metrics/perRole/9](evidence/navigation-fifty-combat-50.json)。

无时间戳脑状态输出（仅顺序，不充当末尾状态）：`14 Hunt cycles=1 deaths=0 pending=7ca317089d5b49b6908cecd755d9d6c6:4 ` [service:117](evidence/navigation-fifty-combat-service.log#L117)；`14 Hunt cycles=1 deaths=0 pending= ` [service:167](evidence/navigation-fifty-combat-service.log#L167)；`14 Hunt cycles=1 deaths=0 pending=7ca317089d5b49b6908cecd755d9d6c6:11 ` [service:217](evidence/navigation-fifty-combat-service.log#L217)。

截断边界：最后传输为 seq13 Attack，t=58.340，Running。**最终精确脑 Pending 与 Complete 消费：缺证**。最后已见回执与脑内 Pending 分开保留。

### 角色 18

首次 Hunt：**推断** t=8.073986…8.074432；先前成功到区域的是seq3。精确转移未记录。证据：[trace:783](evidence/navigation-fifty-combat-trace.jsonl#L783), [bot:4795](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L4795), [bot:4797](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L4797), [brain:123](../../BotService/GameplayBrain.cs#L123), [dispatch:52](../../BotService/GameplayDispatch.cs#L52)。

- **事实**：区域到达后目标80、85两次移动成功；两次新观察有近身怪物，随后均再次远行。
- **事实**：T29961四个近身候选70/76/119/93分别关联角色28/41/45/25先前的Running移动回执。
- **事实**：T41627四个近身候选157/178/78/182分别关联角色5/6/51/17先前的Running移动回执。
- **事实**：下一条移动分别选择远处85、118；118最终Blocked，末尾284移动无终态；全程无Attack/Loot。
- **推断**：认领过滤先于近身优先的源码与两次回执关联高度支持“近身候选被过滤后再次远行”。实际claims/avoided/focus未记录，尚未闭合唯一因果。
- **推断**：80/85不在到达后的近身候选中不证明抵达前已死亡；需以当次完整候选及位置判断，不追认他人后续击杀为死亡时刻。

|t秒 / 类型|行动、观察与后续选择|进展、回执及来源|
|---|---|---|
|-2.033589…-2.033218→-2.019 命令|seq1 Spawn|Succeeded；[bot:1350](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L1350) / [trace:222](evidence/navigation-fifty-combat-trace.jsonl#L222)|
|-2.003 新观察|位置(4,4)；快照未列近身候选|候选0，截断=True，cursor=119；下一新命令seq2；[trace:223](evidence/navigation-fifty-combat-trace.jsonl#L223)|
|-2.001774…-2.001403→-1.987 命令|seq2 Equip target=0|Succeeded；[bot:1362](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L1362) / [trace:224](evidence/navigation-fifty-combat-trace.jsonl#L224)|
|0.611 新观察|位置(4,4)；快照未列近身候选|候选0，截断=True，cursor=238；下一新命令seq3；[trace:380](evidence/navigation-fifty-combat-trace.jsonl#L380)|
|0.611755…0.612127→8.050 命令|seq3 MoveTo target=0 @(12,12) range=6|Running → Succeeded；[bot:2323](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L2323) / [trace:782](evidence/navigation-fifty-combat-trace.jsonl#L782)；导航 0.625989…0.626361→7.678042…7.678413 终态 6步/13扩展，[host:9731](evidence/navigation-fifty-runtime-10000-002bcc0758374b96af40ac05350b6753.jsonl#L9731)|
|8.073 新观察|位置(6,6)；快照未列近身候选|候选0，截断=True，cursor=357；下一新命令seq4；[trace:783](evidence/navigation-fifty-combat-trace.jsonl#L783)|
|9.833 新观察|位置(6,6)；快照未列近身候选|候选13，截断=True，cursor=476；下一新命令seq4；[trace:882](evidence/navigation-fifty-combat-trace.jsonl#L882)|
|9.833966…9.834338→20.073 命令|seq4 MoveTo target=80 @(9,12) range=1|Running → Succeeded；[bot:5403](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L5403) / [trace:1470](evidence/navigation-fifty-combat-trace.jsonl#L1470)；导航 9.846898…9.847270→18.736679…18.737051 终态 11步/25扩展，[host:17496](evidence/navigation-fifty-runtime-10000-002bcc0758374b96af40ac05350b6753.jsonl#L17496)|
|20.091 新观察|位置(9,13)；70:Monster@(10,12)（关联28）、76:Monster@(8,13)（关联41）、119:Monster@(10,13)（关联45）、93:Monster@(10,14)（关联25）|候选10，截断=True，cursor=595；下一新命令seq5；[trace:1471](evidence/navigation-fifty-combat-trace.jsonl#L1471)|
|20.092189…20.092560→31.735 命令|seq5 MoveTo target=85 @(13,20) range=1|Running → Succeeded；[bot:9030](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L9030) / [trace:2151](evidence/navigation-fifty-combat-trace.jsonl#L2151)；导航 20.106409…20.106781→30.286316…30.286688 终态 12步/29扩展，[host:25663](evidence/navigation-fifty-runtime-10000-002bcc0758374b96af40ac05350b6753.jsonl#L25663)|
|31.757 新观察|位置(12,20)；157:Monster@(11,19)（关联5）、178:Monster@(12,19)（关联6）、78:Monster@(13,19)（关联51）、182:Monster@(11,20)（关联17）|候选11，截断=True，cursor=714；下一新命令seq6；[trace:2152](evidence/navigation-fifty-combat-trace.jsonl#L2152)|
|31.758053…31.758425→43.946 命令|seq6 MoveTo target=118 @(11,11) range=1|Running → Rejected:Blocked；[bot:13224](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L13224) / [trace:2885](evidence/navigation-fifty-combat-trace.jsonl#L2885)；导航 31.779431…31.779803→42.608648…42.609020 终态 12步/74扩展，[host:34585](evidence/navigation-fifty-runtime-10000-002bcc0758374b96af40ac05350b6753.jsonl#L34585)|
|43.974 新观察|位置(9,12)；235:Monster@(10,12)（关联21）|候选1，截断=True，cursor=833；下一新命令seq7；[trace:2886](evidence/navigation-fifty-combat-trace.jsonl#L2886)|
|45.831 新观察|位置(9,12)；235:Monster@(10,12)（关联21）|候选6，截断=True，cursor=952；下一新命令seq7；[trace:2992](evidence/navigation-fifty-combat-trace.jsonl#L2992)|
|47.422 新观察|位置(9,12)；235:Monster@(10,12)（关联21）|候选16，截断=True，cursor=1047；下一新命令seq7；[trace:3089](evidence/navigation-fifty-combat-trace.jsonl#L3089)|
|47.423452…47.423824→58.573 命令|seq7 MoveTo target=284 @(15,13) range=1|Running；[bot:18990](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L18990) / [trace:3736](evidence/navigation-fifty-combat-trace.jsonl#L3736)；导航 47.436134…47.436505→59.456314…59.456685 最后采样/缺终态 15步/170扩展，[host:46435](evidence/navigation-fifty-runtime-10000-002bcc0758374b96af40ac05350b6753.jsonl#L46435)|

输出尾部：击杀最后无事件，截至捕获60.009秒无新增；物品最后无事件，截至捕获60.009秒无新增；去重Loot最后无事件，截至捕获60.009秒无新增。指标 [metrics/perRole/13](evidence/navigation-fifty-combat-50.json)。

无时间戳脑状态输出（仅顺序，不充当末尾状态）：`18 Hunt cycles=1 deaths=0 pending=f34b457b572c41c2aa3993db15e8ed2c:4 ` [service:121](evidence/navigation-fifty-combat-service.log#L121)；`18 Hunt cycles=1 deaths=0 pending=f34b457b572c41c2aa3993db15e8ed2c:5 ` [service:171](evidence/navigation-fifty-combat-service.log#L171)；`18 Hunt cycles=1 deaths=0 pending= Rejected:Blocked` [service:221](evidence/navigation-fifty-combat-service.log#L221)。

截断边界：最后传输为 seq7 MoveTo，t=58.573，Running。**最终精确脑 Pending 与 Complete 消费：缺证**。末条移动没有导航终态，不能补写成功、失败或零进展。

### 角色 19

首次 Hunt：**推断** t=8.223788…8.224233；先前成功到区域的是seq3。精确转移未记录。证据：[trace:791](evidence/navigation-fifty-combat-trace.jsonl#L791), [bot:4844](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L4844), [bot:4845](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L4845), [brain:123](../../BotService/GameplayBrain.cs#L123), [dispatch:52](../../BotService/GameplayDispatch.cs#L52)。

- **事实**：两杀均在前半段，最后击杀t=28741ms；最后物品/Loot在30209ms，已进入后半段209ms。
- **事实**：随后目标166移动Blocked，目标191末尾移动Running且无导航终态。
- **推断**：后半段缺击杀但有拾取；后续移动失败和未完成移动与产出尾部空档重合。

|t秒 / 类型|行动、观察与后续选择|进展、回执及来源|
|---|---|---|
|-1.986130…-1.985758→-1.972 命令|seq1 Spawn|Succeeded；[bot:1368](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L1368) / [trace:225](evidence/navigation-fifty-combat-trace.jsonl#L225)|
|-1.954 新观察|位置(4,4)；快照未列近身候选|候选0，截断=True，cursor=119；下一新命令seq2；[trace:226](evidence/navigation-fifty-combat-trace.jsonl#L226)|
|-1.952826…-1.952454→-1.939 命令|seq2 Equip target=0|Succeeded；[bot:1380](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L1380) / [trace:227](evidence/navigation-fifty-combat-trace.jsonl#L227)|
|0.643 新观察|位置(4,4)；快照未列近身候选|候选0，截断=True，cursor=238；下一新命令seq3；[trace:382](evidence/navigation-fifty-combat-trace.jsonl#L382)|
|0.644156…0.644528→8.206 命令|seq3 MoveTo target=0 @(12,12) range=6|Running → Succeeded；[bot:2335](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L2335) / [trace:790](evidence/navigation-fifty-combat-trace.jsonl#L790)；导航 0.657415…0.657787→7.678332…7.678703 终态 6步/13扩展，[host:9732](evidence/navigation-fifty-runtime-10000-002bcc0758374b96af40ac05350b6753.jsonl#L9732)|
|8.223 新观察|位置(6,6)；快照未列近身候选|候选0，截断=True，cursor=357；下一新命令seq4；[trace:791](evidence/navigation-fifty-combat-trace.jsonl#L791)|
|9.865 新观察|位置(6,6)；快照未列近身候选|候选13，截断=True，cursor=476；下一新命令seq4；[trace:884](evidence/navigation-fifty-combat-trace.jsonl#L884)|
|9.866298…9.866670→15.127 命令|seq4 MoveTo target=95 @(18,11) range=1|Running → Succeeded；[bot:5415](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L5415) / [trace:1184](evidence/navigation-fifty-combat-trace.jsonl#L1184)；导航 9.880190…9.880562→14.923239…14.923611 终态 7步/12扩展，[host:14737](evidence/navigation-fifty-runtime-10000-002bcc0758374b96af40ac05350b6753.jsonl#L14737)|
|15.143 新观察|位置(13,6)；95:Monster@(14,7)|候选11，截断=True，cursor=595；下一新命令seq5；[trace:1185](evidence/navigation-fifty-combat-trace.jsonl#L1185)|
|15.143902…15.144274→16.523 命令|seq5 Attack target=95|Running → Succeeded；[bot:7268](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L7268) / [trace:1270](evidence/navigation-fifty-combat-trace.jsonl#L1270)|
|18.239 新观察|位置(13,6)；122:Item@(14,7)|候选6，截断=True，cursor=714；下一新命令seq6；[trace:1369](evidence/navigation-fifty-combat-trace.jsonl#L1369)|
|18.241975…18.242347→18.255 命令|seq6 Loot target=122|Succeeded；[bot:8402](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L8402) / [trace:1370](evidence/navigation-fifty-combat-trace.jsonl#L1370)|
|20.137 新观察|位置(13,6)；快照未列近身候选|候选0，截断=True，cursor=833；下一新命令seq7；[trace:1473](evidence/navigation-fifty-combat-trace.jsonl#L1473)|
|21.949 新观察|位置(13,6)；快照未列近身候选|候选0，截断=True，cursor=952；下一新命令seq7；[trace:1567](evidence/navigation-fifty-combat-trace.jsonl#L1567)|
|23.710 新观察|位置(13,6)；快照未列近身候选|候选11，截断=True，cursor=1071；下一新命令seq7；[trace:1676](evidence/navigation-fifty-combat-trace.jsonl#L1676)|
|24.997998…24.998370→26.858 命令|seq7 MoveTo target=58 @(13,8) range=1|Running → Succeeded；[bot:10781](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L10781) / [trace:1860](evidence/navigation-fifty-combat-trace.jsonl#L1860)；导航 25.012652…25.013023→25.560381…25.560753 终态 1步/2扩展，[host:22306](evidence/navigation-fifty-runtime-10000-002bcc0758374b96af40ac05350b6753.jsonl#L22306)|
|26.876 新观察|位置(13,7)；58:Monster@(13,8)|候选16，截断=True，cursor=1135；下一新命令seq8；[trace:1861](evidence/navigation-fifty-combat-trace.jsonl#L1861)|
|28.384362…28.384733→30.162 命令|seq8 Attack target=58|Running → Succeeded；[bot:11999](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L11999) / [trace:2057](evidence/navigation-fifty-combat-trace.jsonl#L2057)|
|30.180 新观察|位置(13,7)；171:Item@(13,8)|候选16，截断=True，cursor=1212；下一新命令seq9；[trace:2058](evidence/navigation-fifty-combat-trace.jsonl#L2058)|
|30.181228…30.181600→30.209 命令|seq9 Loot target=171|Succeeded；[bot:12648](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L12648) / [trace:2059](evidence/navigation-fifty-combat-trace.jsonl#L2059)|
|31.797 新观察|位置(13,7)；快照未列近身候选|候选6，截断=True，cursor=1331；下一新命令seq10；[trace:2154](evidence/navigation-fifty-combat-trace.jsonl#L2154)|
|31.797709…31.798080→42.301 命令|seq10 MoveTo target=166 @(18,18) range=1|Running → Rejected:Blocked；[bot:13236](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L13236) / [trace:2784](evidence/navigation-fifty-combat-trace.jsonl#L2784)；导航 31.811641…31.812013→41.781726…41.782097 终态 9步/121扩展，[host:33985](evidence/navigation-fifty-runtime-10000-002bcc0758374b96af40ac05350b6753.jsonl#L33985)|
|42.317 新观察|位置(17,14)；66:Monster@(16,14)（关联6）、60:Monster@(16,15)（关联22）、216:Monster@(18,15)（关联23）|候选3，截断=True，cursor=1450；下一新命令seq11；[trace:2785](evidence/navigation-fifty-combat-trace.jsonl#L2785)|
|44.039 新观察|位置(17,14)；66:Monster@(16,14)（关联6）、60:Monster@(16,15)（关联22）、216:Monster@(18,15)（关联23）|候选16，截断=True，cursor=1566；下一新命令seq11；[trace:2889](evidence/navigation-fifty-combat-trace.jsonl#L2889)|
|45.847 新观察|位置(17,14)；66:Monster@(16,14)（关联6）、60:Monster@(16,15)（关联22）、216:Monster@(18,15)（关联23）|候选16，截断=True，cursor=1640；下一新命令seq11；[trace:2993](evidence/navigation-fifty-combat-trace.jsonl#L2993)|
|45.848406…45.848778→58.588 命令|seq11 MoveTo target=191 @(14,17) range=1|Running；[bot:18400](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L18400) / [trace:3737](evidence/navigation-fifty-combat-trace.jsonl#L3737)；导航 45.861723…45.862094→59.656872…59.657244 最后采样/缺终态 15步/122扩展，[host:46586](evidence/navigation-fifty-runtime-10000-002bcc0758374b96af40ac05350b6753.jsonl#L46586)|

输出尾部：击杀最后t=28.741，截至捕获31.268秒无新增；物品最后t=30.209，截至捕获29.800秒无新增；去重Loot最后t=30.209，截至捕获29.800秒无新增。指标 [metrics/perRole/14](evidence/navigation-fifty-combat-50.json)。

无时间戳脑状态输出（仅顺序，不充当末尾状态）：`19 Hunt cycles=1 deaths=0 pending=b71c9e1a9515416d96d54c2e5080d1c8:4 ` [service:122](evidence/navigation-fifty-combat-service.log#L122)；`19 Hunt cycles=1 deaths=0 pending=b71c9e1a9515416d96d54c2e5080d1c8:8 ` [service:172](evidence/navigation-fifty-combat-service.log#L172)；`19 Hunt cycles=1 deaths=0 pending= Rejected:Blocked` [service:222](evidence/navigation-fifty-combat-service.log#L222)。

截断边界：最后传输为 seq11 MoveTo，t=58.588，Running。**最终精确脑 Pending 与 Complete 消费：缺证**。末条移动没有导航终态，不能补写成功、失败或零进展。

### 角色 20

首次 Hunt：**推断** t=8.258174…8.258607；先前成功到区域的是seq3。精确转移未记录。证据：[trace:793](evidence/navigation-fifty-combat-trace.jsonl#L793), [bot:4856](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L4856), [bot:4857](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L4857), [brain:123](../../BotService/GameplayBrain.cs#L123), [dispatch:52](../../BotService/GameplayDispatch.cs#L52)。

- **事实**：首次区域移动成功后，105、183、295三条MoveTo依次Blocked；没有Attack/Loot。
- **事实**：三条终态记录steps/expansions分别15/90、13/99、8/126；并非导航完全无进展。
- **事实**：第三次Blocked在T68473回执，早于T69879截断；最近三次命令均拒绝，期间没有成功命令重置错误计数。
- **推断**：导航占位等待、occupancy-wait-expired重规划与最后Blocked串成可定位路径；占位对象是瞬时采样，不代表整个等待期持续占位。
- **推断**：若按Complete正常消费三次回执，源码会触发三拒绝HaltReason；缺同步消费/停止事件，不能宣布停脑风险消失或已实际触发。

|t秒 / 类型|行动、观察与后续选择|进展、回执及来源|
|---|---|---|
|-1.938383…-1.938011→-1.923 命令|seq1 Spawn|Succeeded；[bot:1386](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L1386) / [trace:228](evidence/navigation-fifty-combat-trace.jsonl#L228)|
|-1.908 新观察|位置(4,4)；快照未列近身候选|候选0，截断=True，cursor=119；下一新命令seq2；[trace:229](evidence/navigation-fifty-combat-trace.jsonl#L229)|
|-1.906693…-1.906322→-1.892 命令|seq2 Equip target=0|Succeeded；[bot:1398](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L1398) / [trace:230](evidence/navigation-fifty-combat-trace.jsonl#L230)|
|0.675 新观察|位置(4,4)；快照未列近身候选|候选0，截断=True，cursor=238；下一新命令seq3；[trace:384](evidence/navigation-fifty-combat-trace.jsonl#L384)|
|3.000750…3.001121→8.239 命令|seq3 MoveTo target=0 @(12,12) range=6|Running → Succeeded；[bot:3143](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L3143) / [trace:792](evidence/navigation-fifty-combat-trace.jsonl#L792)；导航 3.015656…3.016027→7.692297…7.692669 终态 5步/11扩展，[host:9744](evidence/navigation-fifty-runtime-10000-002bcc0758374b96af40ac05350b6753.jsonl#L9744)|
|8.256 新观察|位置(6,6)；快照未列近身候选|候选0，截断=True，cursor=357；下一新命令seq4；[trace:793](evidence/navigation-fifty-combat-trace.jsonl#L793)|
|9.925 新观察|位置(6,6)；快照未列近身候选|候选13，截断=True，cursor=476；下一新命令seq4；[trace:887](evidence/navigation-fifty-combat-trace.jsonl#L887)|
|11.471 新观察|位置(6,6)；快照未列近身候选|候选8，截断=True，cursor=595；下一新命令seq4；[trace:977](evidence/navigation-fifty-combat-trace.jsonl#L977)|
|13.214426…13.214798→26.905 命令|seq4 MoveTo target=105 @(11,13) range=1|Running → Rejected:Blocked；[bot:6593](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L6593) / [trace:1863](evidence/navigation-fifty-combat-trace.jsonl#L1863)；导航 13.231177…13.231549→26.826391…26.826762 终态 15步/90扩展，[host:23169](evidence/navigation-fifty-runtime-10000-002bcc0758374b96af40ac05350b6753.jsonl#L23169)|
|26.923 新观察|位置(6,13)；103:Monster@(7,14)（关联14）|候选1，截断=True，cursor=714；下一新命令seq5；[trace:1864](evidence/navigation-fifty-combat-trace.jsonl#L1864)|
|28.415 新观察|位置(6,13)；103:Monster@(7,14)（关联14）|候选2，截断=True，cursor=833；下一新命令seq5；[trace:1955](evidence/navigation-fifty-combat-trace.jsonl#L1955)|
|30.227 新观察|位置(6,13)；快照未列近身候选|候选15，截断=True，cursor=952；下一新命令seq5；[trace:2060](evidence/navigation-fifty-combat-trace.jsonl#L2060)|
|30.228271…30.228643→44.099 命令|seq5 MoveTo target=183 @(15,12) range=1|Running → Rejected:Blocked；[bot:12660](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L12660) / [trace:2893](evidence/navigation-fifty-combat-trace.jsonl#L2893)；导航 30.242274…30.242645→42.421414…42.421786 终态 13步/99扩展，[host:34442](evidence/navigation-fifty-runtime-10000-002bcc0758374b96af40ac05350b6753.jsonl#L34442)|
|45.881 新观察|位置(13,11)；283:Monster@(12,10)、194:Monster@(14,12)（关联39）|候选16，截断=True，cursor=1044；下一新命令seq6；[trace:2995](evidence/navigation-fifty-combat-trace.jsonl#L2995)|
|47.499 新观察|位置(13,11)；297:Monster@(14,10)（关联11）、294:Monster@(13,12)、194:Monster@(14,12)（关联52）|候选16，截断=True，cursor=1093；下一新命令seq6；[trace:3093](evidence/navigation-fifty-combat-trace.jsonl#L3093)|
|49.208894…49.209266→58.603 命令|seq6 MoveTo target=295 @(18,17) range=1|Running → Rejected:Blocked；[bot:19608](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L19608) / [trace:3738](evidence/navigation-fifty-combat-trace.jsonl#L3738)；导航 49.222829…49.223201→57.997948…57.998320 终态 8步/126扩展，[host:45425](evidence/navigation-fifty-runtime-10000-002bcc0758374b96af40ac05350b6753.jsonl#L45425)|

输出尾部：击杀最后无事件，截至捕获60.009秒无新增；物品最后无事件，截至捕获60.009秒无新增；去重Loot最后无事件，截至捕获60.009秒无新增。指标 [metrics/perRole/15](evidence/navigation-fifty-combat-50.json)。

无时间戳脑状态输出（仅顺序，不充当末尾状态）：`20 Hunt cycles=1 deaths=0 pending=c07df0b521bf4d9ba9dc07e42da5576b:4 ` [service:123](evidence/navigation-fifty-combat-service.log#L123)；`20 Hunt cycles=1 deaths=0 pending= Rejected:Blocked` [service:173](evidence/navigation-fifty-combat-service.log#L173)；`20 Hunt cycles=1 deaths=0 pending= Rejected:Blocked` [service:223](evidence/navigation-fifty-combat-service.log#L223)。

截断边界：最后传输为 seq6 MoveTo，t=58.603，Running → Rejected:Blocked。**最终精确脑 Pending 与 Complete 消费：缺证**。最后已见回执与脑内 Pending 分开保留。

### 角色 22

首次 Hunt：**推断** t=4.900524…4.901022；先前成功到区域的是seq3。精确转移未记录。证据：[trace:612](evidence/navigation-fifty-combat-trace.jsonl#L612), [bot:3743](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L3743), [bot:3744](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L3744), [brain:123](../../BotService/GameplayBrain.cs#L123), [dispatch:52](../../BotService/GameplayDispatch.cs#L52)。

- **事实**：目标54完成移动/Attack/Loot，最后击杀/物品/Loot仅t=12099/13295/13295ms。
- **事实**：随后目标126移动成功但未Attack126，继续移动到60并TimedOut；最后365移动Running且无终态。
- **推断**：一次到达后未交互及下一次超时导致长输出断档；快照/过滤缺证，不能直接归为目标提前死亡。

|t秒 / 类型|行动、观察与后续选择|进展、回执及来源|
|---|---|---|
|-1.869665…-1.869294→-1.846 命令|seq1 Spawn|Succeeded；[bot:1411](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L1411) / [trace:232](evidence/navigation-fifty-combat-trace.jsonl#L232)|
|-1.829 新观察|位置(4,4)；快照未列近身候选|候选0，截断=True，cursor=119；下一新命令seq2；[trace:233](evidence/navigation-fifty-combat-trace.jsonl#L233)|
|0.734362…0.734734→0.751 命令|seq2 Equip target=0|Succeeded；[bot:2367](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L2367) / [trace:388](evidence/navigation-fifty-combat-trace.jsonl#L388)|
|0.766 新观察|位置(4,4)；快照未列近身候选|候选0，截断=True，cursor=238；下一新命令seq3；[trace:389](evidence/navigation-fifty-combat-trace.jsonl#L389)|
|0.767196…0.767568→4.883 命令|seq3 MoveTo target=0 @(12,12) range=6|Running → Succeeded；[bot:2379](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L2379) / [trace:611](evidence/navigation-fifty-combat-trace.jsonl#L611)；导航 0.781662…0.782034→3.685497…3.685869 终态 3步/7扩展，[host:7000](evidence/navigation-fifty-runtime-10000-002bcc0758374b96af40ac05350b6753.jsonl#L7000)|
|4.899 新观察|位置(6,7)；快照未列近身候选|候选0，截断=True，cursor=357；下一新命令seq4；[trace:612](evidence/navigation-fifty-combat-trace.jsonl#L612)|
|6.461 新观察|位置(6,7)；快照未列近身候选|候选13，截断=True，cursor=476；下一新命令seq4；[trace:697](evidence/navigation-fifty-combat-trace.jsonl#L697)|
|6.463159…6.463531→11.628 命令|seq4 MoveTo target=54 @(15,12) range=1|Running → Succeeded；[bot:4265](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L4265) / [trace:985](evidence/navigation-fifty-combat-trace.jsonl#L985)；导航 6.476351…6.476723→10.095203…10.095574 终态 5步/9扩展，[host:11380](evidence/navigation-fifty-runtime-10000-002bcc0758374b96af40ac05350b6753.jsonl#L11380)|
|11.647 新观察|位置(11,8)；68:Monster@(12,7)（关联11）、67:Monster@(12,8)（关联53）、99:Monster@(10,9)（关联31）、54:Monster@(11,9)、61:Monster@(12,9)（关联23）|候选16，截断=True，cursor=593；下一新命令seq5；[trace:986](evidence/navigation-fifty-combat-trace.jsonl#L986)|
|11.647911…11.648283→13.263 命令|seq5 Attack target=54|Running → Succeeded；[bot:6045](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L6045) / [trace:1078](evidence/navigation-fifty-combat-trace.jsonl#L1078)|
|13.279 新观察|位置(11,8)；67:Monster@(12,8)（关联53）、99:Monster@(10,9)、114:Item@(11,9)、81:Monster@(11,9)（关联54）、61:Monster@(12,9)（关联23）|候选13，截断=True，cursor=712；下一新命令seq6；[trace:1079](evidence/navigation-fifty-combat-trace.jsonl#L1079)|
|13.280087…13.280459→13.295 命令|seq6 Loot target=114|Succeeded；[bot:6617](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L6617) / [trace:1080](evidence/navigation-fifty-combat-trace.jsonl#L1080)|
|15.220 新观察|位置(11,8)；67:Monster@(12,8)（关联53）、81:Monster@(11,9)（关联54）、61:Monster@(12,9)（关联23）|候选3，截断=True，cursor=831；下一新命令seq7；[trace:1190](evidence/navigation-fifty-combat-trace.jsonl#L1190)|
|16.617 新观察|位置(11,8)；67:Monster@(12,8)（关联53）、81:Monster@(11,9)（关联54）、61:Monster@(12,9)（关联9）|候选7，截断=True，cursor=950；下一新命令seq7；[trace:1276](evidence/navigation-fifty-combat-trace.jsonl#L1276)|
|18.426 新观察|位置(11,8)；67:Monster@(12,8)（关联53）、81:Monster@(11,9)（关联54）、61:Monster@(12,9)（关联9）|候选16，截断=True，cursor=1040；下一新命令seq7；[trace:1379](evidence/navigation-fifty-combat-trace.jsonl#L1379)|
|18.426822…18.427194→33.680 命令|seq7 MoveTo target=126 @(12,10) range=1|Running → Succeeded；[bot:8464](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L8464) / [trace:2265](evidence/navigation-fifty-combat-trace.jsonl#L2265)；导航 18.441498…18.441870→33.021344…33.021716 终态 17步/99扩展，[host:27621](evidence/navigation-fifty-runtime-10000-002bcc0758374b96af40ac05350b6753.jsonl#L27621)|
|33.699 新观察|位置(11,9)；84:Monster@(11,10)（关联35）|候选16，截断=True，cursor=1095；下一新命令seq8；[trace:2266](evidence/navigation-fifty-combat-trace.jsonl#L2266)|
|33.699798…33.700169→49.270 命令|seq8 MoveTo target=60 @(16,15) range=1|Running → Rejected:TimedOut；[bot:13927](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L13927) / [trace:3193](evidence/navigation-fifty-combat-trace.jsonl#L3193)；导航 33.712322…33.712693→48.813108…48.813480 终态 17步/357扩展，[host:38971](evidence/navigation-fifty-runtime-10000-002bcc0758374b96af40ac05350b6753.jsonl#L38971)|
|49.289 新观察|位置(17,10)；快照未列近身候选|候选16，截断=True，cursor=1190；下一新命令seq9；[trace:3194](evidence/navigation-fifty-combat-trace.jsonl#L3194)|
|51.016 新观察|位置(17,10)；快照未列近身候选|候选9，截断=True，cursor=1309；下一新命令seq9；[trace:3301](evidence/navigation-fifty-combat-trace.jsonl#L3301)|
|52.634 新观察|位置(17,10)；快照未列近身候选|候选0，截断=True，cursor=1428；下一新命令seq9；[trace:3396](evidence/navigation-fifty-combat-trace.jsonl#L3396)|
|54.424 新观察|位置(17,10)；快照未列近身候选|候选0，截断=True，cursor=1547；下一新命令seq9；[trace:3503](evidence/navigation-fifty-combat-trace.jsonl#L3503)|
|56.534 新观察|位置(17,10)；快照未列近身候选|候选16，截断=True，cursor=1666；下一新命令seq9；[trace:3620](evidence/navigation-fifty-combat-trace.jsonl#L3620)|
|58.635536…58.635908→58.650 命令|seq9 MoveTo target=365 @(19,10) range=1|Running；[bot:23000](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L23000) / [trace:3741](evidence/navigation-fifty-combat-trace.jsonl#L3741)；导航 58.649572…58.649943→59.269202…59.269574 终态 1步/2扩展，[host:46306](evidence/navigation-fifty-runtime-10000-002bcc0758374b96af40ac05350b6753.jsonl#L46306)|

输出尾部：击杀最后t=12.099，截至捕获47.910秒无新增；物品最后t=13.295，截至捕获46.714秒无新增；去重Loot最后t=13.295，截至捕获46.714秒无新增。指标 [metrics/perRole/17](evidence/navigation-fifty-combat-50.json)。

无时间戳脑状态输出（仅顺序，不充当末尾状态）：`22 Hunt cycles=1 deaths=0 pending= ` [service:125](evidence/navigation-fifty-combat-service.log#L125)；`22 Hunt cycles=1 deaths=0 pending=0ab135b7c9a2486397a9388f9b188522:7 ` [service:175](evidence/navigation-fifty-combat-service.log#L175)；`22 Hunt cycles=1 deaths=0 pending=0ab135b7c9a2486397a9388f9b188522:8 ` [service:225](evidence/navigation-fifty-combat-service.log#L225)。

截断边界：最后传输为 seq9 MoveTo，t=58.650，Running。**最终精确脑 Pending 与 Complete 消费：缺证**。最后已见回执与脑内 Pending 分开保留。

### 角色 23

首次 Hunt：**推断** t=4.953140…4.953592；先前成功到区域的是seq3。精确转移未记录。证据：[trace:614](evidence/navigation-fifty-combat-trace.jsonl#L614), [bot:3755](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L3755), [bot:3756](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L3756), [brain:123](../../BotService/GameplayBrain.cs#L123), [dispatch:52](../../BotService/GameplayDispatch.cs#L52)。

- **事实**：两次移动Blocked后Attack126/Loot202成功；目标216移动成功后Attack353成功。
- **事实**：三杀仅一物品/一次Loot；最后Attack371仍Running，实际第三杀在t=59159ms。
- **推断**：拾取不足与击杀不足不同；末尾Attack回执不足以解释全部实际击杀，不能按命令成功数计杀。

|t秒 / 类型|行动、观察与后续选择|进展、回执及来源|
|---|---|---|
|-1.702969…-1.702597→-1.688 命令|seq1 Spawn|Succeeded；[bot:1472](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L1472) / [trace:242](evidence/navigation-fifty-combat-trace.jsonl#L242)|
|-1.672 新观察|位置(4,4)；快照未列近身候选|候选0，截断=True，cursor=119；下一新命令seq2；[trace:243](evidence/navigation-fifty-combat-trace.jsonl#L243)|
|-1.670786…-1.670414→-1.657 命令|seq2 Equip target=0|Succeeded；[bot:1484](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L1484) / [trace:244](evidence/navigation-fifty-combat-trace.jsonl#L244)|
|0.799 新观察|位置(4,4)；快照未列近身候选|候选0，截断=True，cursor=238；下一新命令seq3；[trace:391](evidence/navigation-fifty-combat-trace.jsonl#L391)|
|0.799865…0.800237→4.915 命令|seq3 MoveTo target=0 @(12,12) range=6|Running → Succeeded；[bot:2391](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L2391) / [trace:613](evidence/navigation-fifty-combat-trace.jsonl#L613)；导航 0.814040…0.814411→3.685781…3.686153 终态 3步/7扩展，[host:7001](evidence/navigation-fifty-runtime-10000-002bcc0758374b96af40ac05350b6753.jsonl#L7001)|
|4.952 新观察|位置(6,7)；快照未列近身候选|候选0，截断=True，cursor=357；下一新命令seq4；[trace:614](evidence/navigation-fifty-combat-trace.jsonl#L614)|
|6.492 新观察|位置(6,7)；快照未列近身候选|候选13，截断=True，cursor=476；下一新命令seq4；[trace:699](evidence/navigation-fifty-combat-trace.jsonl#L699)|
|6.492961…6.493333→15.235 命令|seq4 MoveTo target=61 @(15,13) range=1|Running → Rejected:Blocked；[bot:4277](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L4277) / [trace:1191](evidence/navigation-fifty-combat-trace.jsonl#L1191)；导航 6.506154…6.506526→14.532227…14.532599 终态 7步/24扩展，[host:14440](evidence/navigation-fifty-runtime-10000-002bcc0758374b96af40ac05350b6753.jsonl#L14440)|
|16.633 新观察|位置(13,7)；67:Monster@(12,8)（关联53）、58:Monster@(13,8)（关联8）、110:Monster@(14,8)（关联29）|候选15，截断=True，cursor=595；下一新命令seq5；[trace:1277](evidence/navigation-fifty-combat-trace.jsonl#L1277)|
|18.459 新观察|位置(13,7)；67:Monster@(12,8)（关联53）、58:Monster@(13,8)（关联8）、110:Monster@(14,8)（关联11）|候选7，截断=True，cursor=714；下一新命令seq5；[trace:1381](evidence/navigation-fifty-combat-trace.jsonl#L1381)|
|18.459575…18.459947→30.288 命令|seq5 MoveTo target=94 @(8,19) range=1|Running → Rejected:Blocked；[bot:8476](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L8476) / [trace:2064](evidence/navigation-fifty-combat-trace.jsonl#L2064)；导航 18.487170…18.487541→29.677231…29.677602 终态 11步/165扩展，[host:25221](evidence/navigation-fifty-runtime-10000-002bcc0758374b96af40ac05350b6753.jsonl#L25221)|
|30.304 新观察|位置(14,9)；72:Monster@(15,9)（关联11）、59:Monster@(13,10)（关联7）、117:Monster@(14,10)（关联31）、155:Monster@(15,10)（关联38）|候选4，截断=True，cursor=833；下一新命令seq6；[trace:2065](evidence/navigation-fifty-combat-trace.jsonl#L2065)|
|31.948 新观察|位置(14,9)；126:Monster@(13,9)（关联22）、59:Monster@(13,10)（关联7）、117:Monster@(14,10)（关联31）、155:Monster@(15,10)（关联38）|候选5，截断=True，cursor=952；下一新命令seq6；[trace:2161](evidence/navigation-fifty-combat-trace.jsonl#L2161)|
|33.730 新观察|位置(14,9)；126:Monster@(13,9)、59:Monster@(13,10)（关联7）、117:Monster@(14,10)（关联31）、155:Monster@(15,10)（关联38）|候选16，截断=True，cursor=1062；下一新命令seq6；[trace:2268](evidence/navigation-fifty-combat-trace.jsonl#L2268)|
|33.731367…33.731739→35.439 命令|seq6 Attack target=126|Running → Succeeded；[bot:13939](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L13939) / [trace:2370](evidence/navigation-fifty-combat-trace.jsonl#L2370)|
|36.957 新观察|位置(14,9)；202:Item@(13,9)、59:Monster@(13,10)（关联7）、155:Monster@(15,10)（关联38）|候选16，截断=True，cursor=1095；下一新命令seq7；[trace:2464](evidence/navigation-fifty-combat-trace.jsonl#L2464)|
|36.958134…36.958505→36.971 命令|seq7 Loot target=202|Succeeded；[bot:15143](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L15143) / [trace:2465](evidence/navigation-fifty-combat-trace.jsonl#L2465)|
|38.799 新观察|位置(14,9)；155:Monster@(15,10)（关联38）|候选16，截断=True，cursor=1169；下一新命令seq8；[trace:2576](evidence/navigation-fifty-combat-trace.jsonl#L2576)|
|38.799993…38.800365→54.440 命令|seq8 MoveTo target=216 @(19,16) range=1|Running → Succeeded；[bot:15832](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L15832) / [trace:3504](evidence/navigation-fifty-combat-trace.jsonl#L3504)；导航 38.813593…38.813965→53.706115…53.706487 终态 18步/135扩展，[host:42536](evidence/navigation-fifty-runtime-10000-002bcc0758374b96af40ac05350b6753.jsonl#L42536)|
|54.456 新观察|位置(19,15)；353:Monster@(20,14)、216:Monster@(18,15)、267:Monster@(18,16)（关联46）、285:Monster@(19,16)（关联24）、269:Monster@(20,16)（关联34）|候选5，截断=True，cursor=1288；下一新命令seq9；[trace:3505](evidence/navigation-fifty-combat-trace.jsonl#L3505)|
|54.458576…54.458948→56.580 命令|seq9 Attack target=353|Running → Succeeded；[bot:21557](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L21557) / [trace:3622](evidence/navigation-fifty-combat-trace.jsonl#L3622)|
|56.597 新观察|位置(19,15)；371:Monster@(18,14)、372:Monster@(20,14)、267:Monster@(18,16)、285:Monster@(19,16)、269:Monster@(20,16)（关联34）|候选5，截断=True，cursor=1407；下一新命令seq10；[trace:3623](evidence/navigation-fifty-combat-trace.jsonl#L3623)|
|58.650277…58.650649→58.666 命令|seq10 Attack target=371|Running；[bot:23006](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L23006) / [trace:3742](evidence/navigation-fifty-combat-trace.jsonl#L3742)|

输出尾部：击杀最后t=59.159，截至捕获0.850秒无新增；物品最后t=36.971，截至捕获23.038秒无新增；去重Loot最后t=36.971，截至捕获23.038秒无新增。指标 [metrics/perRole/18](evidence/navigation-fifty-combat-50.json)。

无时间戳脑状态输出（仅顺序，不充当末尾状态）：`23 Hunt cycles=1 deaths=0 pending=936519a76fd34b1e9569a89e1372d136:4 ` [service:126](evidence/navigation-fifty-combat-service.log#L126)；`23 Hunt cycles=1 deaths=0 pending=936519a76fd34b1e9569a89e1372d136:5 ` [service:176](evidence/navigation-fifty-combat-service.log#L176)；`23 Hunt cycles=1 deaths=0 pending=936519a76fd34b1e9569a89e1372d136:8 ` [service:226](evidence/navigation-fifty-combat-service.log#L226)。

截断边界：最后传输为 seq10 Attack，t=58.666，Running。**最终精确脑 Pending 与 Complete 消费：缺证**。最后已见回执与脑内 Pending 分开保留。

### 角色 32

首次 Hunt：**推断** t=8.725127…8.725551；先前成功到区域的是seq3。精确转移未记录。证据：[trace:819](evidence/navigation-fifty-combat-trace.jsonl#L819), [bot:5014](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L5014), [bot:5015](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L5015), [brain:123](../../BotService/GameplayBrain.cs#L123), [dispatch:52](../../BotService/GameplayDispatch.cs#L52)。

- **事实**：目标84移动TimedOut；随后目标193移动/Attack/Loot成功；最后255移动成功回执在T68966。
- **推断**：最后移动已成功但距截断仅约913ms；没有后续交互证据，不能标作末尾仍在移动。

|t秒 / 类型|行动、观察与后续选择|进展、回执及来源|
|---|---|---|
|-1.208739…-1.208368→-1.193 命令|seq1 Spawn|Succeeded；[bot:1667](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L1667) / [trace:274](evidence/navigation-fifty-combat-trace.jsonl#L274)|
|-1.178 新观察|位置(4,4)；快照未列近身候选|候选0，截断=True，cursor=119；下一新命令seq2；[trace:275](evidence/navigation-fifty-combat-trace.jsonl#L275)|
|-1.176648…-1.176277→-1.163 命令|seq2 Equip target=0|Succeeded；[bot:1679](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L1679) / [trace:276](evidence/navigation-fifty-combat-trace.jsonl#L276)|
|1.412 新观察|位置(4,4)；快照未列近身候选|候选0，截断=True，cursor=238；下一新命令seq3；[trace:424](evidence/navigation-fifty-combat-trace.jsonl#L424)|
|1.413032…1.413404→6.710 命令|seq3 MoveTo target=0 @(12,12) range=6|Running → Succeeded；[bot:2593](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L2593) / [trace:710](evidence/navigation-fifty-combat-trace.jsonl#L710)；导航 1.440400…1.440772→5.677076…5.677448 终态 5步/14扩展，[host:8310](evidence/navigation-fifty-runtime-10000-002bcc0758374b96af40ac05350b6753.jsonl#L8310)|
|8.724 新观察|位置(7,6)；快照未列近身候选|候选0，截断=True，cursor=357；下一新命令seq4；[trace:819](evidence/navigation-fifty-combat-trace.jsonl#L819)|
|10.304 新观察|位置(7,6)；快照未列近身候选|候选16，截断=True，cursor=472；下一新命令seq4；[trace:910](evidence/navigation-fifty-combat-trace.jsonl#L910)|
|10.305107…10.305479→25.434 命令|seq4 MoveTo target=84 @(16,12) range=1|Running → Rejected:TimedOut；[bot:5576](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L5576) / [trace:1782](evidence/navigation-fifty-combat-trace.jsonl#L1782)；导航 10.318231…10.318602→25.386321…25.386693 终态 16步/62扩展，[host:22189](evidence/navigation-fifty-runtime-10000-002bcc0758374b96af40ac05350b6753.jsonl#L22189)|
|25.450 新观察|位置(17,9)；快照未列近身候选|候选16，截断=True，cursor=562；下一新命令seq5；[trace:1783](evidence/navigation-fifty-combat-trace.jsonl#L1783)|
|27.280 新观察|位置(17,9)；快照未列近身候选|候选2，截断=True，cursor=681；下一新命令seq5；[trace:1885](evidence/navigation-fifty-combat-trace.jsonl#L1885)|
|28.789 新观察|位置(17,9)；快照未列近身候选|候选0，截断=True，cursor=800；下一新命令seq5；[trace:1977](evidence/navigation-fifty-combat-trace.jsonl#L1977)|
|30.663 新观察|位置(17,9)；快照未列近身候选|候选1，截断=True，cursor=919；下一新命令seq5；[trace:2084](evidence/navigation-fifty-combat-trace.jsonl#L2084)|
|32.339 新观察|位置(17,9)；快照未列近身候选|候选14，截断=True，cursor=1038；下一新命令seq5；[trace:2184](evidence/navigation-fifty-combat-trace.jsonl#L2184)|
|33.994101…33.994472→37.331 命令|seq5 MoveTo target=193 @(20,11) range=1|Running → Succeeded；[bot:14038](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L14038) / [trace:2487](evidence/navigation-fifty-combat-trace.jsonl#L2487)；导航 34.010646…34.011018→36.297332…36.297703 终态 2步/5扩展，[host:30067](evidence/navigation-fifty-runtime-10000-002bcc0758374b96af40ac05350b6753.jsonl#L30067)|
|39.110 新观察|位置(19,11)；207:Monster@(20,10)（关联48）、193:Monster@(20,11)|候选16，截断=True，cursor=1112；下一新命令seq6；[trace:2595](evidence/navigation-fifty-combat-trace.jsonl#L2595)|
|40.880654…40.881026→42.705 命令|seq6 Attack target=193|Running → Succeeded；[bot:16588](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L16588) / [trace:2809](evidence/navigation-fifty-combat-trace.jsonl#L2809)|
|42.722 新观察|位置(19,11)；250:Monster@(19,10)（关联35）、261:Item@(20,11)|候选16，截断=True，cursor=1190；下一新命令seq7；[trace:2810](evidence/navigation-fifty-combat-trace.jsonl#L2810)|
|42.723669…42.724040→42.737 命令|seq7 Loot target=261|Succeeded；[bot:17274](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L17274) / [trace:2811](evidence/navigation-fifty-combat-trace.jsonl#L2811)|
|44.505 新观察|位置(19,11)；250:Monster@(19,10)（关联35）|候选2，截断=True，cursor=1309；下一新命令seq8；[trace:2915](evidence/navigation-fifty-combat-trace.jsonl#L2915)|
|46.144465…46.144837→59.096 命令|seq8 MoveTo target=255 @(17,22) range=1|Running → Succeeded；[bot:18505](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L18505) / [trace:3767](evidence/navigation-fifty-combat-trace.jsonl#L3767)；导航 46.157062…46.157433→57.170416…57.170788 终态 15步/66扩展，[host:44866](evidence/navigation-fifty-runtime-10000-002bcc0758374b96af40ac05350b6753.jsonl#L44866)|

输出尾部：击杀最后t=41.364，截至捕获18.645秒无新增；物品最后t=42.737，截至捕获17.272秒无新增；去重Loot最后t=42.737，截至捕获17.272秒无新增。指标 [metrics/perRole/27](evidence/navigation-fifty-combat-50.json)。

无时间戳脑状态输出（仅顺序，不充当末尾状态）：`32 Hunt cycles=1 deaths=0 pending=75787d65025d4772beb84d2d7d4db56b:4 ` [service:135](evidence/navigation-fifty-combat-service.log#L135)；`32 Hunt cycles=1 deaths=0 pending= NoCandidatesInSnapshot` [service:185](evidence/navigation-fifty-combat-service.log#L185)；`32 Hunt cycles=1 deaths=0 pending=75787d65025d4772beb84d2d7d4db56b:8 ` [service:235](evidence/navigation-fifty-combat-service.log#L235)。

截断边界：最后传输为 seq8 MoveTo，t=59.096，Running → Succeeded。**最终精确脑 Pending 与 Complete 消费：缺证**。最后已见回执与脑内 Pending 分开保留。

### 角色 37

首次 Hunt：**推断** t=10.553809…10.554259；先前成功到区域的是seq3。精确转移未记录。证据：[trace:924](evidence/navigation-fifty-combat-trace.jsonl#L924), [bot:5662](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L5662), [bot:5663](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L5663), [brain:123](../../BotService/GameplayBrain.cs#L123), [dispatch:52](../../BotService/GameplayDispatch.cs#L52)。

- **事实**：区域移动成功后至新目标139移动首回执之间约15秒；139最终Blocked。
- **事实**：随后Attack283/Loot299成功；最后303移动Blocked。
- **推断**：早期无新命令区间须逐条检查观察/候选；空档原因未直接记录，不能把首次目标命令时间当首次Hunt。

|t秒 / 类型|行动、观察与后续选择|进展、回执及来源|
|---|---|---|
|-0.899873…-0.899502→-0.885 命令|seq1 Spawn|Succeeded；[bot:1784](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L1784) / [trace:293](evidence/navigation-fifty-combat-trace.jsonl#L293)|
|-0.869 新观察|位置(4,4)；快照未列近身候选|候选0，截断=True，cursor=119；下一新命令seq2；[trace:294](evidence/navigation-fifty-combat-trace.jsonl#L294)|
|-0.868147…-0.867776→-0.853 命令|seq2 Equip target=0|Succeeded；[bot:1796](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L1796) / [trace:295](evidence/navigation-fifty-combat-trace.jsonl#L295)|
|1.738 新观察|位置(4,4)；快照未列近身候选|候选0，截断=True，cursor=238；下一新命令seq3；[trace:443](evidence/navigation-fifty-combat-trace.jsonl#L443)|
|1.738968…1.739340→8.849 命令|seq3 MoveTo target=0 @(12,12) range=6|Running → Succeeded；[bot:2708](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L2708) / [trace:827](evidence/navigation-fifty-combat-trace.jsonl#L827)；导航 1.753046…1.753417→7.019818…7.020190 终态 5步/16扩展，[host:9264](evidence/navigation-fifty-runtime-10000-002bcc0758374b96af40ac05350b6753.jsonl#L9264)|
|10.553 新观察|位置(6,7)；快照未列近身候选|候选2，截断=True，cursor=357；下一新命令seq4；[trace:924](evidence/navigation-fifty-combat-trace.jsonl#L924)|
|12.117 新观察|位置(6,7)；快照未列近身候选|候选15，截断=True，cursor=476；下一新命令seq4；[trace:1013](evidence/navigation-fifty-combat-trace.jsonl#L1013)|
|13.921 新观察|位置(6,7)；快照未列近身候选|候选4，截断=True，cursor=595；下一新命令seq4；[trace:1116](evidence/navigation-fifty-combat-trace.jsonl#L1116)|
|15.614 新观察|位置(6,7)；快照未列近身候选|候选2，截断=True，cursor=714；下一新命令seq4；[trace:1215](evidence/navigation-fifty-combat-trace.jsonl#L1215)|
|17.069 新观察|位置(6,7)；快照未列近身候选|候选0，截断=True，cursor=833；下一新命令seq4；[trace:1304](evidence/navigation-fifty-combat-trace.jsonl#L1304)|
|18.848 新观察|位置(6,7)；快照未列近身候选|候选0，截断=True，cursor=952；下一新命令seq4；[trace:1402](evidence/navigation-fifty-combat-trace.jsonl#L1402)|
|20.876 新观察|位置(6,7)；快照未列近身候选|候选16，截断=True，cursor=1067；下一新命令seq4；[trace:1511](evidence/navigation-fifty-combat-trace.jsonl#L1511)|
|22.616 新观察|位置(6,7)；快照未列近身候选|候选16，截断=True，cursor=1142；下一新命令seq4；[trace:1609](evidence/navigation-fifty-combat-trace.jsonl#L1609)|
|24.189347…24.189719→35.953 命令|seq4 MoveTo target=139 @(13,14) range=1|Running → Rejected:Blocked；[bot:10476](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L10476) / [trace:2403](evidence/navigation-fifty-combat-trace.jsonl#L2403)；导航 24.203188…24.203559→35.716587…35.716958 终态 12步/384扩展，[host:29612](evidence/navigation-fifty-runtime-10000-002bcc0758374b96af40ac05350b6753.jsonl#L29612)|
|37.443 新观察|位置(11,9)；快照未列近身候选|候选11，截断=True，cursor=1261；下一新命令seq5；[trace:2494](evidence/navigation-fifty-combat-trace.jsonl#L2494)|
|39.267 新观察|位置(11,9)；快照未列近身候选|候选0，截断=True，cursor=1380；下一新命令seq5；[trace:2604](evidence/navigation-fifty-combat-trace.jsonl#L2604)|
|41.145 新观察|位置(11,9)；快照未列近身候选|候选0，截断=True，cursor=1499；下一新命令seq5；[trace:2715](evidence/navigation-fifty-combat-trace.jsonl#L2715)|
|42.847 新观察|位置(11,9)；快照未列近身候选|候选3，截断=True，cursor=1618；下一新命令seq5；[trace:2818](evidence/navigation-fifty-combat-trace.jsonl#L2818)|
|44.708 新观察|位置(11,9)；283:Monster@(12,10)|候选16，截断=True，cursor=1718；下一新命令seq5；[trace:2926](evidence/navigation-fifty-combat-trace.jsonl#L2926)|
|46.392138…46.392510→48.148 命令|seq5 Attack target=283|Running → Succeeded；[bot:18602](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L18602) / [trace:3130](evidence/navigation-fifty-combat-trace.jsonl#L3130)|
|48.171 新观察|位置(11,9)；299:Item@(12,10)|候选16，截断=True，cursor=1814；下一新命令seq6；[trace:3131](evidence/navigation-fifty-combat-trace.jsonl#L3131)|
|49.862849…49.863220→49.878 命令|seq6 Loot target=299|Succeeded；[bot:19859](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L19859) / [trace:3231](evidence/navigation-fifty-combat-trace.jsonl#L3231)|
|49.896 新观察|位置(11,9)；快照未列近身候选|候选13，截断=True，cursor=1933；下一新命令seq7；[trace:3232](evidence/navigation-fifty-combat-trace.jsonl#L3232)|
|49.897307…49.897679→59.284 命令|seq7 MoveTo target=303 @(14,19) range=1|Running → Rejected:Blocked；[bot:19871](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L19871) / [trace:3779](evidence/navigation-fifty-combat-trace.jsonl#L3779)；导航 49.909453…49.909825→58.894881…58.895253 终态 8步/327扩展，[host:46052](evidence/navigation-fifty-runtime-10000-002bcc0758374b96af40ac05350b6753.jsonl#L46052)|

输出尾部：击杀最后t=46.892，截至捕获13.117秒无新增；物品最后t=49.878，截至捕获10.131秒无新增；去重Loot最后t=49.878，截至捕获10.131秒无新增。指标 [metrics/perRole/32](evidence/navigation-fifty-combat-50.json)。

无时间戳脑状态输出（仅顺序，不充当末尾状态）：`37 Hunt cycles=1 deaths=0 pending= NoCandidatesInSnapshot` [service:140](evidence/navigation-fifty-combat-service.log#L140)；`37 Hunt cycles=1 deaths=0 pending=0bf51a51c3404c2fbd27c7d2ed6ef7d8:4 ` [service:190](evidence/navigation-fifty-combat-service.log#L190)；`37 Hunt cycles=1 deaths=0 pending=0bf51a51c3404c2fbd27c7d2ed6ef7d8:5 ` [service:240](evidence/navigation-fifty-combat-service.log#L240)。

截断边界：最后传输为 seq7 MoveTo，t=59.284，Running → Rejected:Blocked。**最终精确脑 Pending 与 Complete 消费：缺证**。最后已见回执与脑内 Pending 分开保留。

### 角色 39

首次 Hunt：**推断** t=9.021621…9.022085；先前成功到区域的是seq3。精确转移未记录。证据：[trace:836](evidence/navigation-fifty-combat-trace.jsonl#L836), [bot:5120](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L5120), [bot:5121](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L5121), [brain:123](../../BotService/GameplayBrain.cs#L123), [dispatch:52](../../BotService/GameplayDispatch.cs#L52)。

- **事实**：目标91移动Blocked，194移动Unreachable；之后Attack334/Loot361成功。
- **事实**：最后Loot在t=59363ms；紧接393移动Running且无终态。
- **推断**：两段失败导航消耗输出机会，唯一一次拾取接近窗口末端；尾部移动进展仍需与截断区分。

|t秒 / 类型|行动、观察与后续选择|进展、回执及来源|
|---|---|---|
|-0.806032…-0.805660→-0.791 命令|seq1 Spawn|Succeeded；[bot:1820](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L1820) / [trace:299](evidence/navigation-fifty-combat-trace.jsonl#L299)|
|-0.775 新观察|位置(4,4)；快照未列近身候选|候选0，截断=True，cursor=119；下一新命令seq2；[trace:300](evidence/navigation-fifty-combat-trace.jsonl#L300)|
|-0.773804…-0.773433→-0.759 命令|seq2 Equip target=0|Succeeded；[bot:1832](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L1832) / [trace:301](evidence/navigation-fifty-combat-trace.jsonl#L301)|
|1.800 新观察|位置(4,4)；快照未列近身候选|候选0，截断=True，cursor=238；下一新命令seq3；[trace:447](evidence/navigation-fifty-combat-trace.jsonl#L447)|
|1.800843…1.801215→9.005 命令|seq3 MoveTo target=0 @(12,12) range=6|Running → Succeeded；[bot:2732](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L2732) / [trace:835](evidence/navigation-fifty-combat-trace.jsonl#L835)；导航 1.816172…1.816544→7.538808…7.539180 终态 5步/18扩展，[host:9626](evidence/navigation-fifty-runtime-10000-002bcc0758374b96af40ac05350b6753.jsonl#L9626)|
|9.021 新观察|位置(6,6)；快照未列近身候选|候选0，截断=True，cursor=357；下一新命令seq4；[trace:836](evidence/navigation-fifty-combat-trace.jsonl#L836)|
|10.583 新观察|位置(6,6)；快照未列近身候选|候选15，截断=True，cursor=476；下一新命令seq4；[trace:926](evidence/navigation-fifty-combat-trace.jsonl#L926)|
|12.162 新观察|位置(6,6)；快照未列近身候选|候选7，截断=True，cursor=595；下一新命令seq4；[trace:1016](evidence/navigation-fifty-combat-trace.jsonl#L1016)|
|13.951877…13.952249→27.512 命令|seq4 MoveTo target=91 @(13,14) range=1|Running → Rejected:Blocked；[bot:6850](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L6850) / [trace:1900](evidence/navigation-fifty-combat-trace.jsonl#L1900)；导航 13.966559…13.966931→26.487424…26.487795 终态 12步/124扩展，[host:22911](evidence/navigation-fifty-runtime-10000-002bcc0758374b96af40ac05350b6753.jsonl#L22911)|
|27.528 新观察|位置(17,10)；快照未列近身候选|候选0，截断=True，cursor=714；下一新命令seq5；[trace:1901](evidence/navigation-fifty-combat-trace.jsonl#L1901)|
|29.066 新观察|位置(17,10)；快照未列近身候选|候选0，截断=True，cursor=833；下一新命令seq5；[trace:1993](evidence/navigation-fifty-combat-trace.jsonl#L1993)|
|30.819 新观察|位置(17,10)；快照未列近身候选|候选6，截断=True，cursor=952；下一新命令seq5；[trace:2094](evidence/navigation-fifty-combat-trace.jsonl#L2094)|
|32.607 新观察|位置(17,10)；快照未列近身候选|候选16，截断=True，cursor=1040；下一新命令seq5；[trace:2199](evidence/navigation-fifty-combat-trace.jsonl#L2199)|
|32.608606…32.608977→46.455 命令|seq5 MoveTo target=194 @(14,12) range=1|Running → Rejected:Unreachable；[bot:13513](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L13513) / [trace:3030](evidence/navigation-fifty-combat-trace.jsonl#L3030)；导航 32.634956…32.635328→46.000631…46.001003 终态 11步/555扩展，[host:36982](evidence/navigation-fifty-runtime-10000-002bcc0758374b96af40ac05350b6753.jsonl#L36982)|
|46.472 新观察|位置(18,11)；250:Monster@(19,10)（关联35）|候选16，截断=True，cursor=1133；下一新命令seq6；[trace:3031](evidence/navigation-fifty-combat-trace.jsonl#L3031)|
|48.286 新观察|位置(18,11)；250:Monster@(19,10)|候选14，截断=True，cursor=1252；下一新命令seq6；[trace:3136](evidence/navigation-fifty-combat-trace.jsonl#L3136)|
|49.941 新观察|位置(18,11)；250:Monster@(19,10)（关联35）|候选1，截断=True，cursor=1371；下一新命令seq6；[trace:3235](evidence/navigation-fifty-combat-trace.jsonl#L3235)|
|51.500 新观察|位置(18,11)；快照未列近身候选|候选0，截断=True，cursor=1490；下一新命令seq6；[trace:3330](evidence/navigation-fifty-combat-trace.jsonl#L3330)|
|53.174 新观察|位置(18,11)；334:Monster@(19,11)|候选9，截断=True，cursor=1609；下一新命令seq6；[trace:3428](evidence/navigation-fifty-combat-trace.jsonl#L3428)|
|55.033931…55.034303→57.296 命令|seq6 Attack target=334|Running → Succeeded；[bot:21772](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L21772) / [trace:3662](evidence/navigation-fifty-combat-trace.jsonl#L3662)|
|57.313 新观察|位置(18,11)；365:Monster@(19,10)、361:Item@(19,11)、370:Monster@(19,11)|候选16，截断=True，cursor=1690；下一新命令seq7；[trace:3663](evidence/navigation-fifty-combat-trace.jsonl#L3663)|
|59.347475…59.347846→59.363 命令|seq7 Loot target=361|Succeeded；[bot:23264](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L23264) / [trace:3784](evidence/navigation-fifty-combat-trace.jsonl#L3784)|
|59.381 新观察|位置(18,11)；365:Monster@(19,10)（关联22）、370:Monster@(19,11)（关联29）、391:Monster@(17,12)（关联38）|候选16，截断=True，cursor=1785；下一新命令seq8；[trace:3785](evidence/navigation-fifty-combat-trace.jsonl#L3785)|
|59.382434…59.382805→59.409 命令|seq8 MoveTo target=393 @(21,16) range=1|Running；[bot:23276](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L23276) / [trace:3786](evidence/navigation-fifty-combat-trace.jsonl#L3786)；导航 59.408408…59.408779→59.733288…59.733659 最后采样/缺终态 1步/5扩展，[host:46642](evidence/navigation-fifty-runtime-10000-002bcc0758374b96af40ac05350b6753.jsonl#L46642)|

输出尾部：击杀最后t=55.489，截至捕获4.520秒无新增；物品最后t=59.362，截至捕获0.647秒无新增；去重Loot最后t=59.363，截至捕获0.646秒无新增。指标 [metrics/perRole/34](evidence/navigation-fifty-combat-50.json)。

无时间戳脑状态输出（仅顺序，不充当末尾状态）：`39 Hunt cycles=1 deaths=0 pending=3db178761a324ab6895c0f2aea0a5f96:4 ` [service:142](evidence/navigation-fifty-combat-service.log#L142)；`39 Hunt cycles=1 deaths=0 pending= Rejected:Blocked` [service:192](evidence/navigation-fifty-combat-service.log#L192)；`39 Hunt cycles=1 deaths=0 pending=3db178761a324ab6895c0f2aea0a5f96:5 ` [service:242](evidence/navigation-fifty-combat-service.log#L242)。

截断边界：最后传输为 seq8 MoveTo，t=59.409，Running。**最终精确脑 Pending 与 Complete 消费：缺证**。末条移动没有导航终态，不能补写成功、失败或零进展。

### 角色 52

首次 Hunt：**推断** t=17.741035…17.741498；先前成功到区域的是seq4。精确转移未记录。证据：[trace:1340](evidence/navigation-fifty-combat-trace.jsonl#L1340), [bot:8223](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L8223), [bot:8224](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L8224), [brain:123](../../BotService/GameplayBrain.cs#L123), [dispatch:52](../../BotService/GameplayDispatch.cs#L52)。

- **事实**：首条区域移动Blocked，重试成功后才有首次Hunt推断区间。
- **事实**：目标60/167移动Blocked后Attack77/Loot248成功；194移动Blocked，末尾368移动Running且无终态。
- **推断**：区域重试及多次目标移动失败压缩产出窗口；不能从首条区域失败直接推断从未进入Hunt。

|t秒 / 类型|行动、观察与后续选择|进展、回执及来源|
|---|---|---|
|-0.121545…-0.121174→-0.106 命令|seq1 Spawn|Succeeded；[bot:2072](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L2072) / [trace:340](evidence/navigation-fifty-combat-trace.jsonl#L340)|
|-0.091 新观察|位置(4,4)；快照未列近身候选|候选0，截断=True，cursor=119；下一新命令seq2；[trace:341](evidence/navigation-fifty-combat-trace.jsonl#L341)|
|-0.089629…-0.089258→-0.076 命令|seq2 Equip target=0|Succeeded；[bot:2084](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L2084) / [trace:342](evidence/navigation-fifty-combat-trace.jsonl#L342)|
|2.332 新观察|位置(4,4)；快照未列近身候选|候选0，截断=True，cursor=238；下一新命令seq3；[trace:476](evidence/navigation-fifty-combat-trace.jsonl#L476)|
|3.828209…3.828581→12.634 命令|seq3 MoveTo target=0 @(12,12) range=6|Running → Rejected:Blocked；[bot:3437](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L3437) / [trace:1043](evidence/navigation-fifty-combat-trace.jsonl#L1043)；导航 3.844504…3.844875→11.895407…11.895779 终态 7步/20扩展，[host:12620](evidence/navigation-fifty-runtime-10000-002bcc0758374b96af40ac05350b6753.jsonl#L12620)|
|12.650 新观察|位置(5,9)；83:Monster@(6,9)（关联14）|候选11，截断=True，cursor=357；下一新命令seq4；[trace:1044](evidence/navigation-fifty-combat-trace.jsonl#L1044)|
|14.510 新观察|位置(5,9)；83:Monster@(6,9)（关联14）|候选14，截断=True，cursor=476；下一新命令seq4；[trace:1147](evidence/navigation-fifty-combat-trace.jsonl#L1147)|
|15.929 新观察|位置(5,9)；83:Monster@(6,9)（关联14）|候选7，截断=True，cursor=595；下一新命令seq4；[trace:1233](evidence/navigation-fifty-combat-trace.jsonl#L1233)|
|15.929835…15.930207→17.723 命令|seq4 MoveTo target=0 @(12,12) range=6|Running → Succeeded；[bot:7563](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L7563) / [trace:1339](evidence/navigation-fifty-combat-trace.jsonl#L1339)；导航 15.942395…15.942767→16.474555…16.474926 终态 1步/2扩展，[host:15907](evidence/navigation-fifty-runtime-10000-002bcc0758374b96af40ac05350b6753.jsonl#L15907)|
|17.740 新观察|位置(6,8)；快照未列近身候选|候选3，截断=True，cursor=714；下一新命令seq5；[trace:1340](evidence/navigation-fifty-combat-trace.jsonl#L1340)|
|17.741126…17.741498→26.192 命令|seq5 MoveTo target=60 @(18,20) range=1|Running → Rejected:Blocked；[bot:8224](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L8224) / [trace:1824](evidence/navigation-fifty-combat-trace.jsonl#L1824)；导航 17.754022…17.754394→24.844062…24.844434 终态 6步/78扩展，[host:21796](evidence/navigation-fifty-runtime-10000-002bcc0758374b96af40ac05350b6753.jsonl#L21796)|
|27.855 新观察|位置(8,14)；103:Monster@(7,14)（关联14）、97:Monster@(8,15)（关联15）、55:Monster@(9,15)（关联21）|候选7，截断=True，cursor=833；下一新命令seq6；[trace:1920](evidence/navigation-fifty-combat-trace.jsonl#L1920)|
|29.507 新观察|位置(8,14)；55:Monster@(9,15)（关联21）|候选16，截断=True，cursor=941；下一新命令seq6；[trace:2018](evidence/navigation-fifty-combat-trace.jsonl#L2018)|
|29.508339…29.508710→36.331 命令|seq6 MoveTo target=167 @(19,12) range=1|Running → Rejected:Blocked；[bot:12401](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L12401) / [trace:2427](evidence/navigation-fifty-combat-trace.jsonl#L2427)；导航 29.520548…29.520920→35.391746…35.392117 终态 4步/115扩展，[host:29353](evidence/navigation-fifty-runtime-10000-002bcc0758374b96af40ac05350b6753.jsonl#L29353)|
|36.347 新观察|位置(12,14)；204:Monster@(11,13)（关联42）、151:Monster@(11,14)（关联36）、139:Monster@(13,14)（关联50）、169:Monster@(12,15)（关联12）、77:Monster@(13,15)|候选16，截断=True，cursor=992；下一新命令seq7；[trace:2428](evidence/navigation-fifty-combat-trace.jsonl#L2428)|
|37.971 新观察|位置(12,14)；204:Monster@(11,13)（关联42）、151:Monster@(11,14)（关联36）、169:Monster@(12,15)（关联12）、77:Monster@(13,15)|候选16，截断=True，cursor=1063；下一新命令seq7；[trace:2526](evidence/navigation-fifty-combat-trace.jsonl#L2526)|
|39.819 新观察|位置(12,14)；204:Monster@(11,13)（关联42）、101:Monster@(13,13)（关联25）、151:Monster@(11,14)（关联36）、169:Monster@(12,15)（关联12）、77:Monster@(13,15)|候选11，截断=True，cursor=1182；下一新命令seq7；[trace:2636](evidence/navigation-fifty-combat-trace.jsonl#L2636)|
|39.820538…39.820910→41.768 命令|seq7 Attack target=77|Running → Succeeded；[bot:16204](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L16204) / [trace:2752](evidence/navigation-fifty-combat-trace.jsonl#L2752)|
|43.225 新观察|位置(12,14)；101:Monster@(13,13)（关联25）、151:Monster@(11,14)（关联36）、169:Monster@(12,15)（关联12）、248:Item@(13,15)|候选4，截断=True，cursor=1301；下一新命令seq8；[trace:2841](evidence/navigation-fifty-combat-trace.jsonl#L2841)|
|43.225821…43.226192→43.240 命令|seq8 Loot target=248|Succeeded；[bot:17462](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L17462) / [trace:2842](evidence/navigation-fifty-combat-trace.jsonl#L2842)|
|45.176 新观察|位置(12,14)；101:Monster@(13,13)（关联25）、151:Monster@(11,14)（关联36）、169:Monster@(12,15)|候选3，截断=True，cursor=1420；下一新命令seq9；[trace:2956](evidence/navigation-fifty-combat-trace.jsonl#L2956)|
|46.861 新观察|位置(12,14)；101:Monster@(13,13)（关联25）、151:Monster@(11,14)（关联36）、169:Monster@(12,15)|候选12，截断=True，cursor=1539；下一新命令seq9；[trace:3056](evidence/navigation-fifty-combat-trace.jsonl#L3056)|
|46.861776…46.862147→55.691 命令|seq9 MoveTo target=194 @(14,12) range=1|Running → Rejected:Blocked；[bot:18786](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L18786) / [trace:3575](evidence/navigation-fifty-combat-trace.jsonl#L3575)；导航 46.874695…46.875066→53.627206…53.627578 终态 5步/186扩展，[host:42475](evidence/navigation-fifty-runtime-10000-002bcc0758374b96af40ac05350b6753.jsonl#L42475)|
|55.708 新观察|位置(9,10)；快照未列近身候选|候选9，截断=True，cursor=1658；下一新命令seq10；[trace:3576](evidence/navigation-fifty-combat-trace.jsonl#L3576)|
|57.893 新观察|位置(9,10)；快照未列近身候选|候选16，截断=True，cursor=1746；下一新命令seq10；[trace:3697](evidence/navigation-fifty-combat-trace.jsonl#L3697)|
|57.895163…57.895535→59.983 命令|seq10 MoveTo target=368 @(11,14) range=1|Running；[bot:22739](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl#L22739) / [trace:3823](evidence/navigation-fifty-combat-trace.jsonl#L3823)；导航 57.922992…57.923363→59.981300…59.981671 最后采样/缺终态 2步/12扩展，[host:46821](evidence/navigation-fifty-runtime-10000-002bcc0758374b96af40ac05350b6753.jsonl#L46821)|

输出尾部：击杀最后t=40.180，截至捕获19.829秒无新增；物品最后t=43.240，截至捕获16.769秒无新增；去重Loot最后t=43.240，截至捕获16.769秒无新增。指标 [metrics/perRole/47](evidence/navigation-fifty-combat-50.json)。

无时间戳脑状态输出（仅顺序，不充当末尾状态）：`52 Outbound cycles=0 deaths=0 pending= Rejected:Blocked` [service:155](evidence/navigation-fifty-combat-service.log#L155)；`52 Hunt cycles=1 deaths=0 pending=e7f10e66c5b741b9b17da49c4cbb5ddc:6 ` [service:205](evidence/navigation-fifty-combat-service.log#L205)；`52 Hunt cycles=1 deaths=0 pending= ` [service:255](evidence/navigation-fifty-combat-service.log#L255)。

截断边界：最后传输为 seq10 MoveTo，t=59.983，Running。**最终精确脑 Pending 与 Complete 消费：缺证**。末条移动没有导航终态，不能补写成功、失败或零进展。

## T20.2 的具体输入与未闭合项

|输入|本次已有事实|回放需要补齐的判定|
|---|---|---|
|18 两次到达后远行|T29961→seq5、T41627→seq6及全部近身候选/回执关联|实际 claims 及所有者；focus 的过期/刷新；avoided；筛选后可选集合；何时释放认领|
|20 三次Blocked|三条导航全部进展/等待/重规划/终态及回执|占位等待与动态重规划的独立因果；第三拒绝消费至停止可见性的边界|
|37 到区域后无新命令|成功区域移动与下一目标间逐条新观察|预算让出或空候选/认领过滤；不能仅凭时长选一种解释|
|14/19/23/32等边界|输出种类不同、末尾回执与世界输出不同步、32尾部移动已成功|目标缺席不盲攻；到达后目标刷新；唯一Pending；连续三拒绝原规则|

缺证统一保留：首次 Hunt 精确转移；每次决策完整 claims/avoided/focus 和预算原因；全量实际击杀与物品增量事件；截断时精确 Pending/Complete/HaltReason。导航非终态每命令上限96条、终态额外1条，path仅前8步、occupants最多8个、arrivalOccupancy最多9格各4对象。采样缺失不能推成持续占位或无进展；CandidatesTruncated 的快照不代表全场。

## 来源索引与复核

来源行号均为1起；JSON ref.source 对应下表，pointer 对应原始 JSON。归档输出不替代原始证据。diagnostic-fifty 等其他运行没有混入本轮。原始 proxyTail 仅有界尾部，完整关联使用 host/bot JSONL。

|ID/文件|行数 / 字节|SHA256|
|---|---|---|
|[acceptance](evidence/dummy-player-b-acceptance.json)|16713 / 921141|`df246d99dea625e9cff7315831bedfff825bf23216e03cd8be376ab4f4852e35`|
|[investigation](evidence/navigation-investigation.json)|55109 / 1712732|`a894fa33a254843e5bc7a6ac974bf94fdd4872408d9695925c0ef118423de739`|
|[metrics](evidence/navigation-fifty-combat-50.json)|1 / 10129|`5257ab7f59f3624a2141163c78c55d1b3061d56287ad1148b5ab3754dfba5875`|
|[fixture](evidence/navigation-fifty-combat-bots.json)|1 / 8167|`b7ed9b9deee9ebf027c00b4ef1c233bc8823f2b5ad8731aef2472fb12d131547`|
|[trace](evidence/navigation-fifty-combat-trace.jsonl)|3823 / 2434644|`150f6bbfba8ec97b04f8413515f81977d32ba6da60b77bf1c2287d833d952b8a`|
|[host](evidence/navigation-fifty-runtime-10000-002bcc0758374b96af40ac05350b6753.jsonl)|46835 / 15520945|`30ddc6b24e4f02ae707fdad49003c3676968dbcc521863e4c699284f6bad578d`|
|[bot](evidence/navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl)|23515 / 4616374|`4f72b5b838a7f7804c76994e300565d235888b3624d92f83ec481ac6d80a82d8`|
|[service](evidence/navigation-fifty-combat-service.log)|257 / 82988|`39d86627736483c2581829a4ddbaffcc48c2c70e792971978e0532e8715c7b79`|
|[run](evidence/navigation-fifty.txt)|137 / 20719|`9473faba59450f488f03929576d642eac51afe7384ec44c3c8095054c5362e80`|
|[proxyTail](evidence/navigation-fifty-proxy-timeline-649dcc3a3f584008ac46dfeb7949375b.log)|256 / 31873|`4195929c492a825e14cf8b9f32c9d62ba879e06bf5d3ee1b97a210a94c6cf44d`|
|[brain](../../BotService/GameplayBrain.cs)|187 / 13721|`cb3ddaa1e4b89423b9c55c9a415208c2c3ebfcd1652e7e74e0c1ca9c42434da6`|
|[dispatch](../../BotService/GameplayDispatch.cs)|79 / 3870|`4517e76bdd8387046d42b5f6fd0251467a462fe3da2192d964cb3a61682e5753`|
|[scheduler](../../BotService/GameplayScheduler.cs)|100 / 6955|`38daf2eeb5482488c2e2f11a97cffa40547bd0ffc5604e68af3939349207a882`|
|[loadFixture](../../tests/dummy-player/CombatLoadTests.cs)|199 / 15734|`a2c0bd795b85c6f6a093edc6d295fa8b105e6b3e2eece96680b57a5a6c36dd29`|
|[proxyFixture](../../tests/dummy-player/GameplayTests.cs)|801 / 89709|`22afb5f5b4c3658761806b29ddbb8b3d429fe5e5179e30ecaf8a7c738d2eed21`|
|[world](../../Server/Bots/BotGameplayWorld.cs)|393 / 33255|`71009c537b808168a9cde24f1ec8abc5a397cdefddf8ba1bfe69208b4e63bbd8`|

全轮导航：234 start / 225 end，9条缺终态；终态157 Ok、52 Blocked、5 Unreachable、11 TimedOut。319条重规划均为occupancy-wait-expired。仅将这组全轮数字用作完整性核对；12角色的因果结论使用各自来源。客户端3824 begin / 3823 end，存在一条最终未完成请求。

离线复核命令：

```powershell
python tools/analysis/archive_dummy_player_t20_roles.py --check
git diff --check
```

脚本逐项校验 canonical 各原始工件摘要/长度、raw/canonical指标一致、引用源码摘要及基线文本一致、3,823请求关联、48角色Loot去重及共同时间原点、失败集合、170观察、导航计数、命令信封不变、全部行号/JSON pointer可解析，以及生成前后输入摘要不变。`--check` 重建后逐字节比较两份输出，不写文件；无编译或服务运行。
