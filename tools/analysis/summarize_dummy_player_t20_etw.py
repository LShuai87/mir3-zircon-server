#!/usr/bin/env python3
"""Rebuild T20.4 causal ETW report from sealed evidence; never launches a target."""
from __future__ import annotations
import argparse
from collections import Counter
import json
from pathlib import Path
import re
import investigate_dummy_player_t20_startup as shared
import investigate_dummy_player_t20_etw as etw
import summarize_dummy_player_t20_passive as passive

ROOT=shared.ROOT
EVIDENCE=ROOT/'docs/design/evidence/t20.4-etw'
ATTEMPTS=['20261118-080735-ebf90f58','20261118-081511-8e13eb2d']
UNSTARTED='20261118-083357-56dd8394'
SCHEDULER=ROOT/'docs/design/evidence/t20.4-etw-scheduler/20261118-082536-9db34cfc'

def read(path):return json.loads(path.read_text(encoding='utf-8-sig'))
def rows(path):return [json.loads(line) for line in path.read_text(encoding='utf8').splitlines() if line.strip()]
def ms(a,b):return (b-a)/10000

def verify_frozen(directory,m):
 assert m['sourceFilesUnchanged'] and not m['productionBehaviorOrConfigurationChanged'] and not m['t205Executed']
 for rel,digest in m['artifactDigests'].items():assert shared.digest(directory/rel)==digest,(directory,rel)
 actual={str(p.relative_to(directory)) for p in directory.rglob('*') if p.is_file() and p.name!='manifest.json'}
 assert actual==set(m['artifactDigests']),('Unsealed/missing artifact',actual^set(m['artifactDigests']))
 for rel,digest in m['sourceFiles'].items():assert shared.digest(directory/'executed-sources'/rel)==digest,rel
 base=m['baseManifest'];assert shared.digest(ROOT/base['path'])=={k:base[k] for k in ['sha256','bytes']}

def verify(directory):
 m=read(directory/'manifest.json')
 assert m['status']=='captured-awaiting-causal-analysis', (directory,m['status'],m.get('error'))
 verify_frozen(directory,m)
 metas=[read(p) for p in sorted((directory/'calibration').glob('calibration-*.json'))]
 calibration=etw.verify_calibration(directory/'calibration',metas)
 assert calibration==m['calibrationVerified']==read(directory/'calibration/verified.json')
 return m,calibration

def gc_pauses(events,pid):
 pending={};result=[]
 for e in events:
  if e['pid']!=pid:continue
  instance=e['payload'].get('ClrInstanceID')
  if e['name']=='GC/SuspendEEStart':
   assert instance not in pending,('Nested/unmatched pause',pid,e)
   pending[instance]=e
  elif e['name']=='GC/RestartEEStop':
   assert instance in pending,('Missing suspend',pid,e)
   start=pending.pop(instance);a,b=start['qpc'],e['qpc']
   inner=[v for v in events if v['pid']==pid and a<=v['qpc']<=b and v['payload'].get('ClrInstanceID')==instance]
   named=lambda name:[v for v in inner if v['name']==name]
   suspended=named('GC/SuspendEEStop');starts=named('GC/Start');stops=named('GC/Stop')
   heaps=named('GC/GlobalHeapHistory');joins=named('GC/Join')
   value={'beginQpc':a,'endQpc':b,'milliseconds':ms(a,b),'reason':start['payload']['Reason'],'clrInstance':instance,'events':[v for v in inner if v['name'] in ['GC/SuspendEEStart','GC/SuspendEEStop','GC/Start','GC/Stop','GC/RestartEEStart','GC/RestartEEStop','GC/GlobalHeapHistory']], 'heapThreads':sorted({v['tid'] for v in joins}),'joinEvents':len(joins)}
   if starts and stops and suspended:
    assert len(starts)==len(stops)==len(suspended)==1
    value['phasesMilliseconds']={'suspendEE':ms(a,suspended[0]['qpc']),'suspendedToGCStart':ms(suspended[0]['qpc'],starts[0]['qpc']),'gcStartToStop':ms(starts[0]['qpc'],stops[0]['qpc']),'stopToRestart':ms(stops[0]['qpc'],b)}
    value['collection']=starts[0]['payload'];value['heapHistory']=[v['payload'] for v in heaps]
   result.append(value)
 assert not pending,('Trace ends during runtime suspension',pid,pending)
 return result

def worker_delays(events,pause):
 result=[]
 for tid in pause['heapThreads']:
  for span in etw.intervals(events,tid):
   if span['readyQpc'] is None or not pause['beginQpc']<=span['outQpc']<span['inQpc']<=pause['endQpc']:continue
   switch=next(e for e in events if e['qpc']==span['inQpc'] and e['payload'].get('NewThreadID')==str(tid))
   raw=[e for e in events if (e['qpc']==span['outQpc'] and e['payload'].get('OldThreadID')==str(tid)) or (e['qpc']==span['readyQpc'] and e['payload'].get('AwakenedThreadID')==str(tid))]
   assert len(raw)==2
   result.append({**span,'tid':tid,'cpu':switch['cpu'],'switchOutAndReady':raw,'switchIn':switch})
 return sorted(result,key=lambda v:v['readyMilliseconds'],reverse=True)[:3]

def analyze_run(directory,m,run,index):
 d=directory/run['id'];capture=directory/run.get('capture',m['matrixDeclaredBeforeExecution'][index].get('capture','game'))
 decode=read(capture/'decode.json');cap=read(capture/'capture.json');assert decode['eventsLost']==0 and decode['qpcFrequency']==10000000
 assert cap['error'] is None and not cap['timedOut']
 events=rows(capture/'events.jsonl');assert len(events)==decode['count'];events.sort(key=lambda e:e['qpc'])
 assert (events[0]['qpc'],events[-1]['qpc'])==(decode['firstQpc'],decode['lastQpc'])
 console=(d/'console.txt').read_text(encoding='utf8',errors='replace')
 fw=read(d/'functional-waits.json');assert fw['qpcFrequency']==10000000
 waits=[{**v,'milliseconds':ms(v['beginQpc'],v['endQpc'])} for v in fw['waits']]
 assert fw['exitCode']==run['exitCode']
 live=read(d/'live-events.json');assert live['qpcFrequency']==10000000
 mainids={v['nativeThreadId'] for v in live['events']};assert len(mainids)==1
 tid=next(iter(mainids));spans=etw.intervals(events,tid)
 for span in spans:
  labels=[v for v in live['events'] if v['beginQpc']<=span['outQpc']]
  span['label']=max(labels,key=lambda v:v['beginQpc'])['label'] if labels else 'before-first-live'
 processes=[]
 for pid in decode['targets']:
  own=[v for v in events if v['pid']==pid]
  begin=[v for v in own if v['name']=='Process/Start'];end=[v for v in own if v['name']=='Process/Stop']
  assert len(begin)==len(end)==1,('Missing target lifetime/circular overwrite',pid)
  runtime=[v for v in own if v['name']=='Runtime/Start'];assert len(runtime)==1
  rs,rev=passive.runtime_summary(d,pid)
  assert begin[0]['qpc']<=rs['firstRecordedQpc']<=rs['lastRecordedQpc']<=end[0]['qpc']
  assert all(begin[0]['qpc']<=v['beginQpc']<=v['endQpc']<=end[0]['qpc'] for v in waits) if pid==run['pid'] else True
  processes.append({'pid':pid,'isServer':pid==run['pid'],'lifetimeEvents':begin+end,'runtimeStart':runtime[0], 'runtime':rs,'gcPauses':gc_pauses(events,pid)})
 server=next(v for v in processes if v['isServer']);long=[]
 for pause in server['gcPauses']:
  if pause['milliseconds']<1000:continue
  a,b=pause['beginQpc'],pause['endQpc'];overlap=lambda x,y:max(0,min(x['endQpc'],y['inQpc'])-max(x['beginQpc'],y['outQpc']))
  matched=[{**s,'overlapMilliseconds':overlap(pause,s)/10000} for s in spans if overlap(pause,s)>0]
  primary=max(matched,key=lambda s:s['overlapMilliseconds']) if matched else None
  faults=[v for v in events if v['pid']==run['pid'] and a<=v['qpc']<=b and v['name']=='Memory/HardFault']
  long.append({'pause':pause,'mainThreadInterval':primary,'mainThreadOffCpuOverlapMilliseconds':sum(v['overlapMilliseconds'] for v in matched),'functionalWaits':[{**v,'pauseOverlapMilliseconds':max(0,min(b,v['endQpc'])-max(a,v['beginQpc']))/10000} for v in waits if v['beginQpc']<b and v['endQpc']>a],'workerReadyDelays':worker_delays(events,pause),'hardFaults':{'count':len(faults),'maximumReportedMilliseconds':max((float(v['payload']['ElapsedTimeMSec']) for v in faults),default=0)},'cause':'CLR suspended managed execution for GC; scope is this measured pause only.'})
 samples=[v for v in rows(d/'snapshots.jsonl') if v['stage']=='sample'];assert samples
 restart=next((v for v in waits if v['description']=='explicit run can restart stopped role'),None)
 result={'directory':str(d.relative_to(ROOT)),'capture':str(capture.relative_to(ROOT)),'run':run,'eventsLost':decode['eventsLost'],'eventCount':len(events),'mainNativeThreadId':tid,'originalUntilTimeoutMilliseconds':m['originalUntilMilliseconds'],'thresholdsInWaitRecordsAreCaptureEligibilityOnly':True,'assertionsPassed':int(re.search(r'PASS: (\d+) B gameplay assertions',console).group(1)) if run['exitCode']==0 else None,'failure':passive.failure(d) if run['exitCode']!=0 else None,'waits':waits,'criticalRestart':restart,'longestMainOffCpu':sorted(spans,key=lambda s:s['milliseconds'],reverse=True)[:10],'processes':processes,'longPauses':long,'maximumProgressAgeSample':max(samples,key=lambda v:v['progressAgeMilliseconds']),'maximumObserverSampleGapMilliseconds':max(v['gapMilliseconds'] for v in samples),'noGameDumps':not list(d.glob('*.dmp'))}
 assert result['noGameDumps']
 return result

def analyze_scheduler(attempts):
 from summarize_dummy_player_t20_etw_scheduler import analyze
 return analyze(ROOT,SCHEDULER,attempts)

def scheduler_markdown(data):
 out=['','## GC 工作线程与完整 CPU 调度核对','','离线导出复用原 ETL，不启动游戏。校验冻结源码、输入 ETL/清单及全部导出摘要；按 CPU 逐条核对相邻 CSwitch 的线程身份。每段 Ready 区间同时累计其最终换入 CPU 的全部线程占用，避免只依据换入瞬间归因。窗口首段由第一条 CSwitch 的 OldThread 身份回溯至窗口起点，末段使用最后 NewThread；导出保证整个窗口的 CSwitch 均保留。时间表示被调度区间，包含无法从 CSwitch 单独扣除的中断开销。','','| Server PID / 暂停 ms | GC TID / CPU | Ready QPC → 运行 QPC | Ready 后延迟 ms | 该 CPU 最长占用线程 / 优先级 | 占用 ms / Ready 区间比例 |','| --- | --- | --- | ---: | --- | ---: |']
 for a in data['attempts']:
  for r in a['runs']:
   for pause in r['longPauses']:
    for delay in pause['workerReadyDelays']:
     cpu=delay['cpuOccupancy'];top=cpu['threads'][0]
     out.append(f"| {r['run']['pid']} / {pause['pause']['milliseconds']:.4f} | {delay['tid']} / {delay['cpu']} | {delay['readyQpc']} → {delay['inQpc']} | {delay['readyMilliseconds']:.4f} | {top['processName']} {top['pid']}/{top['tid']} / {top['priority']} | {top['milliseconds']:.4f} / {100*top['milliseconds']/delay['readyMilliseconds']:.4f}% |")
 out+=['',f"调度导出：`{data['scheduler']['manifest']}`；事件数与解码记录一致，丢失事件为 0，相邻线程链断裂数为 {data['scheduler']['chainDiscontinuities']}。每个暂停的 16 个 CPU 覆盖、占用汇总和原始换出/Ready/换入事件见结构化证据。",'', '这些样本确认：主线程受 CLR 暂停阻塞；参与 GC Join 的工作线程存在数秒 Ready 延迟，其最终换入 CPU 在对应区间由优先级 16 的 Zed 线程占据。全机仍有大量 Idle，不能称整机 CPU 耗尽。GC 线程在其他 CPU 上运行的资格及亲和性未采集，不能仅据此声称 Zed 是唯一根因或 GCNoAffinitize 已被验证。没有更改、终止外部进程，也没有执行配置修复对照。','']
 return out

def summarize():
 attempts=[]
 for name in ATTEMPTS:
  directory=EVIDENCE/name;m,cal=verify(directory)
  assert len(m['runs'])==len(m['matrixDeclaredBeforeExecution'])
  attempts.append({'manifest':str((directory/'manifest.json').relative_to(ROOT)),'calibration':cal,'collectorPid':m['collectorPid'],'sourceFilesUnchanged':m['sourceFilesUnchanged'],'runs':[analyze_run(directory,m,run,i) for i,run in enumerate(m['runs'])]})
 failed_dir=EVIDENCE/UNSTARTED;failed=read(failed_dir/'manifest.json');verify_frozen(failed_dir,failed)
 assert failed['status']=='stopped-before-game' and failed['scenario']=='startup' and not failed['runs']
 assert 'TimeoutExpired' in failed['error'] and len(failed['matrixDeclaredBeforeExecution'])==2
 unstarted={'manifest':str((failed_dir/'manifest.json').relative_to(ROOT)),'status':failed['status'],'plannedGames':2,'launchedGames':0,'error':failed['error'],'sourceFilesUnchanged':failed['sourceFilesUnchanged'],'builds':failed['startupBuild']}
 scheduler=analyze_scheduler(attempts)
 return {'unstartedStartupAttempt':unstarted,'scheduler':scheduler,'schemaVersion':2,'kind':'T20.4-calibrated-etw-causal-analysis','date':'2026-11-18','attempts':attempts,'measuredRuntimePauseExplained':True,'historicalStartupRestartCauseProved':False,'causalClosure':False,'t205Executed':False,'productionBehaviorOrConfigurationChanged':False,'limitations':['No ETW exists for the frozen historical startup/restart failures; later GC evidence cannot retroactively prove their cause.','A complete process lifetime and zero reported lost events are required together; eventsLost alone does not rule out circular overwrite.','GC worker ready delays and competing CPU occupancy are measured; thread affinity, scheduler policy and a corrective intervention have not been validated.','ETW and RuntimeTrace are diagnostic interventions; these runs are not capacity acceptance.']}

def markdown(data):
 out=['# T20.4 经校准 ETW 的运行时暂停定因','','日期：2026-11-18。已用 CLR 与调度事件解释本轮实际长停顿；历史启动/重启超时是否同因仍未证明，T20.4 继续未完成。','','[结构化证据](evidence/t20.4-etw-investigation.json) · [离线重建与检查](../../tools/analysis/summarize_dummy_player_t20_etw.py) · [采集入口](../../tools/analysis/investigate_dummy_player_t20_etw.py)','','仅固定功能采集器通过 Windows UAC 提升权限，校准和游戏由普通权限控制器启动。人工 GC、350ms Sleep 和持锁等待在实际 x64/x86 两种 CLR 进程上验证后，才允许启动游戏采集。采集器不执行任意脚本或游戏，独立会话上限 240 秒、环形 256MiB；失败保留且不自动重试。生产源码、默认运行时配置、原 20 秒 Until 均未修改，没有游戏转储。默认配置仍含 gcServer=true；它不是 Workstation GC，也没有增加 GCNoAffinitize。','','首次预登记一次完整功能运行，随后针对已观察到的 GC 暂停再预登记两次独立完整功能运行。两次固定运行不因前一次结果增减；所有尝试保留，未执行 T20.5 的 1/10/50 负载。','','| 采集清单 | 游戏 | 退出 | 墙钟秒 | 断言 | 历史显式重启点 ms |','| --- | --- | ---: | ---: | ---: | ---: |']
 for attempt in data['attempts']:
  for r in attempt['runs']:
   restart=r['criticalRestart'];out.append(f"| [{Path(attempt['manifest']).parent.name}](evidence/t20.4-etw/{Path(attempt['manifest']).parent.name}/manifest.json) | {r['run']['id']} | {r['run']['exitCode']} | {r['run']['wallMilliseconds']/1000:.3f} | {r['assertionsPassed'] or '未通过'} | {format(restart['milliseconds'],'.3f') if restart else '未到达'} |")
 out+=['','每轮同时要求目标进程 Process/Start 与 Process/Stop 完整覆盖、RuntimeTrace 和功能边界落在生命周期内、ETW 丢失事件为 0；人工 GC/已知等待校准从原始事件重新计算。工件、冻结采集源码及基础配对包摘要逐项验证。等待记录中的 thresholdMilliseconds 是取证触发阈值，实际 Until 超时仍是 20000ms。','','| 清单 / 游戏 | PID/TID | CLR 暂停 ms | 主线程离 CPU ms | 等待到 Ready ms | Ready 后调度 ms | 所在功能阶段 |','| --- | --- | ---: | ---: | ---: | ---: | --- |']
 for attempt in data['attempts']:
  for r in attempt['runs']:
   for v in r['longPauses']:
    pause=v['pause'];s=v['mainThreadInterval'];out.append(f"| {Path(attempt['manifest']).parent.name} / {r['run']['id']} | {r['run']['pid']}/{r['mainNativeThreadId']} | {pause['milliseconds']:.4f} | {s['milliseconds']:.4f} | {s['waitMilliseconds']:.4f} | {s['readyMilliseconds']:.4f} | {s['label']} |")
 out+=['','下列 QPC 使用同一 10MHz 时钟。SuspendEEStart 到 RestartEEStop 是实际运行时暂停边界，CSwitch out → ReadyThread → CSwitch in 区分阻塞和恢复调度；UserRequest 本身不足以归因 GC。此处依靠同时段的 CLR 事件完成归因。']
 for attempt in data['attempts']:
  for r in attempt['runs']:
   for v in r['longPauses']:
    out+=['','| 游戏 / QPC | 事件 | PID/TID | 关键字段 |','| --- | --- | --- | --- |']
    for e in v['pause']['events']:
     out.append(f"| {r['run']['pid']} / {e['qpc']} | {e['name']} | {e['pid']}/{e['tid']} | {json.dumps(e['payload'],ensure_ascii=False)} |")
    phases=v['pause'].get('phasesMilliseconds');out+=['',f"PID {r['run']['pid']} 暂停分段（ms）：`{json.dumps(phases,ensure_ascii=False)}`。这是运行时边界分解；不能把 GC/Start 前的间隔误称为尚未暂停，也不能将整个暂停都写成 GC 算法执行时间。GC Join 与堆信息保留在结构化证据中，GC 工作线程调度分解见后表；不能把同步等待总和当作额外墙钟时间。硬缺页在同段有 {v['hardFaults']['count']} 条，单条最长报告 {v['hardFaults']['maximumReportedMilliseconds']:.4f}ms，不能代替对整个暂停的解释。",'']
   if r['failure']:
    fail=r['failure'];failed=[w for w in r['waits'] if not w['passed']]
    out.append(f"PID {r['run']['pid']} 实际终态为 `{fail['exceptionType']}`（Until Timeout={fail['isUntilTimeout']}）；失败等待：`{json.dumps(failed,ensure_ascii=False)}`。保留原失败，不与历史启动 Timeout 混记。")
 out+=scheduler_markdown(data)
 failed=data['unstartedStartupAttempt']
 out+=['','## 原启动点补充专项的执行边界','',f"另预登记两轮启动专项，覆盖计划启动及stop-all后显式重启，保留原20秒Until。隔离构建成功，固定采集器的Windows提权启动在60秒后触发TimeoutExpired；清单状态为 `{failed['status']}`，两轮游戏均未启动，不计作复现、通过或校准失败。没有自动重试该清单。失败原件：`{failed['manifest']}`；错误全文与构建输出保留在清单及原工件中。",'']
 out+=['','收尾进程/会话检查见[独立观察记录](evidence/t20.4-etw-cleanup-observation.json)：检查时两个已知采集器均退出，按本任务命令行过滤没有残留，logman查询退出0且本任务会话命中0。该观察不能代替角色保存与正常退出验收。']
 out+=['','本轮证据将新捕获的长停顿定位到 CLR GC 暂停，排除了该段主线程长时间 Ready 却未获得 CPU 的解释。它不证明历史约 20 秒计划启动、约 55 秒请求空档及旧样本约 14～29 秒空档同因；旧样本缺少同时段 CLR 事件，必须保留未解释状态。没有据此修改 GC、HTTP 超时或业务逻辑，也没有用后续通过覆盖旧失败。','','下一步应继续在原启动/显式重启失败点预置同样的校准采集；若仅在其他玩法阶段复现，就按实际范围报告。若提出运行时配置候选，需另立目标主机、CLR、配置与回滚对照，不能将候选直接写入生产。T20.4 和 T20 保持未完成，B 不整体放行。','']
 return '\n'.join(out)

def main():
 parser=argparse.ArgumentParser(description=__doc__);parser.add_argument('--check',action='store_true');args=parser.parse_args()
 data=summarize();outputs={'docs/design/evidence/t20.4-etw-investigation.json':json.dumps(data,ensure_ascii=False,indent=2)+'\n','docs/design/dummy-player-t20.4-etw-investigation.md':markdown(data)}
 for rel,text in outputs.items():
  path=ROOT/rel
  if args.check:assert path.read_bytes()==text.encode('utf8'),rel
  else:path.write_bytes(text.encode('utf8'))
 print('PASS calibrated ETW frozen evidence and deterministic reports' if args.check else 'WROTE calibrated ETW reports')
if __name__=='__main__':main()
