# T20.4 启动／重启 ETW 重测

2026-11-18 固定执行两轮代理启动专项：第一轮失败，第二轮通过。两轮均通过启动、计划重启及 stop-all 后显式重启等待；没有复现原 20 秒 Until 超时。第一轮 plan-restart 内出现 6.223 秒 CLR GC 暂停，同段心跳请求超时，最终触发连接状态断言。T20.4 仍未完成。

原始清单：`docs\design\evidence\t20.4-etw\20261118-084848-c68043fa\manifest.json`；独立离线双进程解码及调度清单：`docs\design\evidence\t20.4-startup-etw-analysis\20261118-085412-18fcc50e\manifest.json`。旧提权启动超时清单原样保留，本次新建清单，没有追加第三轮。

原采集器启动成功，x64/x86 人工 GC、350ms Sleep 和锁等待校准全部通过。原启动夹具未将服务 PID 发布给观察器，自动解码最初只包含 Server；本报告从冻结原 ETL 在独立目录按控制台服务 PID 重新解码，逐项核对两进程 Process/Start、Process/Stop、Runtime/Start、RuntimeTrace 与阶段 QPC。ETW 丢失事件为 0，工件与冻结源码摘要均校验；未改写原清单或原解码。

| 轮次 | Server / BotService PID | 墙钟秒 | 结果 | 初次计划启动 ms | 计划重启 ms | 停止后显式重启 ms |
| --- | --- | ---: | --- | ---: | ---: | ---: |
| 01-startup-proxy-etw | 7356 / 31780 | 22.473 | 连接状态断言失败 | 2133.0394 | 8160.4984 | 2100.1024 |
| 02-startup-proxy-etw | 18548 / 38692 | 19.345 | 通过，27项 | 2098.4152 | 2104.7214 | 2105.6219 |

第一轮完成 12 个阶段等待，最终断言发现 `NotConnected: Timeout; retaining registration/session identity for reconciliation.`。这是心跳请求超时后的连接状态记录；没有 `Session lost:`，不能写成注册或会话身份已经丢失。由于断言失败，第一轮未执行 service-quit 等后续正常退出检查。第二轮完成 13 个阶段与 27 项断言，包括服务退出码为 0 和普通离线清理。

## 暂停与心跳请求因果边界

Server PID 7356 / 主 TID 23028 的 CLR 暂停为 **6223.0000ms**，`SuspendEEStart 4653852084873` → `RestartEEStop 4653914314873`。主线程对应离 CPU 6212.0202ms，其中等待到 Ready 6212.0132ms、Ready 后 0.0070ms。暂停与 plan-restart 同段，分段及全部原始 CLR 事件保存在 JSON。

| 心跳阶段 | QPC |
| --- | ---: |
| client-begin | 4653858749855 |
| client-write-begin | 4653858751059 |
| client-write-end | 4653862344856 |
| client-response-begin | 4653862344926 |
| client-error | 4653899423354 |
| proxy-received | 4653914315136 |
| proxy-forward-begin | 4653914318498 |
| gateway-received | 4653914320108 |
| gateway-queued | 4653914321915 |
| gateway-execute-begin | 4653914466167 |
| gateway-execute-end | 4653914466826 |
| gateway-send-begin | 4653914467302 |
| gateway-send-end | 4653914471831 |
| proxy-forward-end | 4653914471894 |

该请求从 client-begin 到 client-error 为 4067.3499ms，整个客户端请求区间处于上述 Server CLR 暂停内。GC 恢复后，代理才记录收到同一请求，随后网关执行并发送 Ok。代理与网关同处 Server 进程，因此该段服务端托管代码不能运行，可以解释本次客户端超时；不能把最后发送 Ok 写成客户端已成功收到，也不能将这一夹具结果直接外推真实独立代理部署。

| GC TID / CPU / 换入优先级 | Ready 后延迟 ms | 该 CPU 最长占用线程 | 记录优先级 | 占用 ms / 比例 |
| --- | ---: | --- | ---: | --- |
| 24864 / 5 / 15 | 3088.3171 | Zed PID21440/TID31068 | 16 | 3088.3171 / 100.00% |
| 24864 / 5 / 15 | 832.5173 | Zed PID21440/TID31068 | 16 | 832.5173 / 100.00% |
| 2208 / 7 / 11 | 608.9919 | Zed PID21440/TID31068 | 16 | 608.9919 / 100.00% |

全 CPU 暂停窗口相邻 CSwitch 身份断链为 0；同段 Idle 累计 61826.5904 CPU-ms，不能称整机 CPU 耗尽。表中占用是 Ready 区间内该最终换入 CPU 的完整累计。缺少亲和性和其他 CPU 运行资格，不能认定外部线程为唯一根因，未验证 GC 配置修复。

02-startup-proxy-etw 未捕获超过 1000ms 的 Server CLR 暂停；实际最长为 0.0388ms。阈值仅用于展开报告，不改变 Until 期限。

## 验收边界

此次解释的是新的计划重启阶段 GC 暂停与心跳超时。历史约 20 秒计划启动／显式重启 Until、约 55 秒请求空档及旧样本 14～29 秒空档仍无同期完整 CLR／调度证据，不能倒推同因。一次通过也不能覆盖第一轮失败。

生产行为、GC 配置、原 20 秒 Until、地图和导航预算未新增修改；未执行 T20.5 的 1/10/50 负载、部署或真实资产验收，canonical 容量结果保持原样。T20.4、T20 保持未完成，B 不整体放行。
