#!/usr/bin/env python3
"""Offline paired-dump evidence verification, including failed tool attempts."""
from __future__ import annotations
import argparse
import json
from pathlib import Path
import re
import investigate_dummy_player_t20_startup as shared
ROOT=shared.ROOT
OUTPUT=ROOT/'docs/design/evidence/t20.4-paired-snapshot-investigation.json'
REPORT=ROOT/'docs/design/dummy-player-t20.4-paired-snapshot-investigation.md'
RUNS=['20261117-222118-559a69b0','20261117-222714-d5e8e289','20261117-223047-ffa157e4','20261117-223454-bce4980a','20261117-223537-5c2782d3']
def read(p):return json.loads(p.read_text(encoding='utf-8-sig'))
def rows(p):return [json.loads(l) for l in p.read_text(encoding='utf-8-sig').splitlines() if l.strip()]
def ms(a,b,f=10000000):return (b-a)*1000/f
def verify_manifest(path):
 m=read(path);d=path.parent
 assert m['kind']=='T20.4-paired-functional-snapshots' and m['sourcesUnchangedThroughoutMatrix']
 for rel,digest in m['sourceFiles'].items():assert shared.digest(d/'executed-sources'/rel)==digest,rel
 for rel,digest in m['artifactDigests'].items():assert shared.digest(d/rel)==digest,rel
 for rel,digest in m['instrumentedSources'].items():assert shared.digest(d/rel)==digest,rel
 assert m['originalUntilMilliseconds']==20000 and m['watchdogSecondsPerRun']==180 and m['reservedCriticalPairs']==1
 assert m['gcMode']=='Default' and not m['gcNoAffinitizeOverride']
 assert m['negativeBoundary']['workspaceRootRejected']
 source=(d/'instrumented-sources/GameplayTests.cs').read_text(encoding='utf-8')
 assert 'clock.ElapsedMilliseconds < 20000' in source and 'PairedProgress.Touch(1); pump(); PairedProgress.Touch(2); Thread.Sleep(10); PairedProgress.Touch(3);' in source
 assert 'wait-critical-' in source and all('wait-long-fixed-'+str(i) in source for i in range(1,5))
 return m

def capture_summary(directory):
 events=rows(directory/'snapshots.jsonl');result=[]
 for begin in (e for e in events if e['stage']=='capture-begin'):
  cid=begin['capture'];end=next((e for e in events if e['stage']=='capture-end' and e['capture']==cid),None)
  captures=[]
  # Early tool wrote its result directly; bounded tool uses child logs plus result.
  for role in ['Server','BotService']:
   direct=[e for e in events if e['stage']=='process-capture-end' and e['capture']==cid and e['role']==role]
   bounded=[e for e in events if e['stage']=='bounded-capture-result' and e['capture']==cid and e['role']==role]
   state=(bounded or direct or [None])[0]
   if state is None:continue
   name=f'slow-{cid:02d}-'+('server' if role=='Server' else 'service')+'.dmp'
   path=directory/name;frames=None;threads=[]
   if path.with_suffix('.stacks.json').exists():
    stack=read(path.with_suffix('.stacks.json'));threads=[t for r in stack['runtimes'] for t in r['threads']]
    if role=='Server':frames=next((t for t in threads if t['osThreadId']==begin['trigger']['ThreadId']),None)
   captures.append({'role':role,'dump':name,'bytes':path.stat().st_size if path.exists() else None,'state':state,'mainThread':frames,'allManagedThreads':threads,'analyzable':bool(threads)})
  result.append({**begin,'end':end,'processes':captures})
 samples=[e for e in events if e['stage']=='sample']
 return {'terminalStage':events[-1]['stage'],'captures':result,'maximumObserverGapMilliseconds':max((e['gapMilliseconds'] for e in samples),default=0),'samples':len(samples),'maximumMainProgressAgeSample':max(samples,key=lambda e:e['progressAgeMilliseconds']) if samples else None}

def summarize_run(directory,run):
 capture=capture_summary(directory);w=read(directory/'functional-waits.json');f=w['qpcFrequency']
 waits=[{**e,'milliseconds':ms(e['beginQpc'],e['endQpc'],f)} for e in w['waits']]
 console=(directory/'console.txt').read_text(encoding='utf-8-sig',errors='replace');passed=re.search(r'PASS: (\d+) B gameplay assertions',console)
 runtime=[];requests=[]
 for path in sorted((directory/'runtime-trace').glob('*.jsonl')):
  events=rows(path);start=next(e for e in events if e['stage']=='runtime-start');samples=[e for e in events if e['stage']=='runtime-sample']
  runtime.append({'file':path.name,'pid':start['pid'],'serverGC':start['serverGC'],'maximumSamplerGapMilliseconds':max((e['gapMilliseconds'] for e in samples),default=0),'largeGaps':[e for e in samples if e['gapMilliseconds']>=1500]})
  starts={e['id']:e for e in events if e['stage']=='client-begin'}
  for e in events:
   if e['stage']=='client-end' and e.get('id') in starts:
    a=starts[e['id']];requests.append({'id':e['id'],'pid':e['pid'],'operation':a.get('operation'),'beginQpc':a['qpc'],'endQpc':e['qpc'],'milliseconds':ms(a['qpc'],e['qpc'],f)})
 progress=read(directory/'progress-metrics.json')
 return {'id':run['id'],'exitCode':run['exitCode'],'observerExitCode':run['observerExitCode'],'harnessError':run.get('harnessError'),'wallMilliseconds':run['wallMilliseconds'],'assertions':int(passed[1]) if passed else None,'okLines':len(re.findall(r'^ok ',console,re.M)),'waits':waits,'criticalWait':next((e for e in waits if e['description']=='explicit run can restart stopped role'),None),'captures':capture,'runtime':runtime,'longRequests':[r for r in requests if r['milliseconds']>=1000],'completeClientRequests':len(requests),'progress':{**progress,'totalMilliseconds':progress['TotalQpc']*1000/f,'maximumMilliseconds':progress['MaxQpc']*1000/f},'processMetrics':read(directory/'process-metrics.json') if (directory/'process-metrics.json').exists() else None}

def summarize():
 attempts=[]
 for runid in RUNS:
  path=ROOT/'docs/design/evidence/t20.4-paired-snapshots'/runid/'manifest.json';m=verify_manifest(path);d=path.parent
  attempt={'id':runid,'status':m['status'],'error':m.get('error'),'manifest':str(path.relative_to(ROOT)),'manifestDigest':shared.digest(path),'sourceCount':len(m['sourceFiles']),'artifactCount':len(m['artifactDigests']),'calibrationVerified':m.get('calibrationVerified'),'calibration':capture_summary(d/'calibration'),'declaredGameRuns':len(m['matrixDeclaredBeforeBuild']),'actualGameRuns':len(m['runs']),'runs':[summarize_run(d/r['id'],r) for r in m['runs']]}
  attempts.append(attempt)
 return {'schemaVersion':1,'kind':'T20.4-paired-snapshot-investigation','attempts':attempts,'causalClosure':False,'status':'未定位历史长暂停的等待或运行时根因，T20.4未完成；采集诱发失败不能充当原问题复现。','productionBehaviorOrConfigurationChanged':False,'t205Executed':False}

def render(data):
 a,b,c=data['attempts'][:3];final=data['attempts'][-1];r=final['runs'][0] if final['runs'] else None
 lines=['# T20.4 双进程同步取证与采集开销控制','','日期：2026-11-17。**T20.4 定因仍未完成。** 本轮补齐了独立 BotService 转储路径及历史重启点专用额度，保留采集失败和校准失败。没有证据支持修改生产 GC、超时、地图或玩法。','','- [结构化结果](evidence/t20.4-paired-snapshot-investigation.json)；[运行入口](../../tools/analysis/investigate_dummy_player_t20_paired_snapshots.py)；[离线核验](../../tools/analysis/summarize_dummy_player_t20_paired_snapshots.py)。','- Server 与 BotService 按顺序转储，不能称为同一时刻快照。QPC 记录每段干预窗口。','- 原 Until 的 20 秒、done/pump/Sleep(10) 决策保留；主线程进度探针只编译到临时测试副本。step 1 为 pump 前，2 为 pump 后、Sleep 前，3 为 Sleep 后。','- 通用捕获与 critical 捕获分别计数；critical 绑定原描述 `explicit run can restart stopped role`，1000ms 阈值仅保证该阶段可取证，不能当成异常阈值。','','| 尝试 | 游戏执行 | 结果 |','| --- | ---: | --- |']
 for attempt in data['attempts']:
  lines.append(f"| [{attempt['id']}](evidence/t20.4-paired-snapshots/{attempt['id']}/manifest.json) | {attempt['actualGameRuns']}/{attempt['declaredGameRuns']} | {attempt['status']}；{attempt['error'] or '无工具终止异常'} |")
 lines+=['','首次尝试校准能恢复双进程已知锁。游戏在 `independent process travels and kills actual wild monster` 超时，50.027秒退出1。通用触发前主线程已停在 step2 达1552.395ms，Server 转储主线程为 Thread.Sleep；随后 BotService 转储用时36321.441ms并报0x80070005，工件缺system-info，离线解析失败。等待总计43512.036ms，重启点未到达。该失败有重大采集干预，不能直接认定为历史超时同因。','','第二次使用轻量0x1864转储及独立工作进程3秒上限。校准本身退出0，转储约0.25秒，但自定义方法名缺失，已知锁恢复断言失败，游戏矩阵未启动。此失败也完整保留。','','第三次保留完整0x1826内存与独立工作进程，期望3秒超时；但观察器实际恢复耗时11020.093ms，不能声称墙钟硬上限已满足。触发在Setup，转储残缺。之后低HP返回等待30037.405ms失败；其末尾主线程step2已陈旧29302.939ms，外部观察器仍约每62ms读到同一值，Server采样器也间隔29352.422ms。这是发生在dump结束之后的新长空档；没有同步栈，不能简单全部归因采集。第四次将游戏通用额度设为0，但旧校准仍期待通用样本而失败，未构建游戏；第五次校准同步改成critical已知锁，仅在历史重启点允许一对完整转储，工作进程期望等待15秒（实际仍受调度和退出影响），再开始一次游戏。']
 if r:
  lines+=['',f"最终单次游戏退出{r['exitCode']}，墙钟{r['wallMilliseconds']/1000:.3f}秒，最终PASS汇总={r['assertions']}，原日志{r['okLines']}条ok，记录{len(r['waits'])}个Until；独立观察器退出{r['observerExitCode']}。"]
  if r['criticalWait']:lines.append(f"历史显式重启等待{r['criticalWait']['milliseconds']:.3f}ms，passed={r['criticalWait']['passed']}。")
  lines+=['','实际游戏未触发转储；未到达历史重启点。'] if not r['captures']['captures'] else ['','| 捕获 | 触发 | 采集结果 |','| --- | --- | --- |']
  for pair in r['captures']['captures']:
   result='；'.join(f"{p['role']}: ok={p['state']['ok']}, {p['state']['elapsedMilliseconds']:.3f}ms, 可解析={p['analyzable']}" for p in pair['processes'])
   lines.append(f"| {pair['capture']} / {pair['budget']} | {pair['trigger']['Label']} / {pair['reason']} | {result} |")
  lines+=['',f"主线程探针{r['progress']['Calls']}次，总计{r['progress']['totalMilliseconds']:.3f}ms，单次最长{r['progress']['maximumMilliseconds']:.3f}ms；这些只度量已返回的发布调用，不覆盖线程未被调度的时段。"]
  stale=r['captures']['maximumMainProgressAgeSample']
  lines.append(f"外部观察器记录主线程进度最长陈旧{stale['progressAgeMilliseconds']:.3f}ms，step={stale['step']}，阶段{stale['live']['Label']}；本次无dump，不能归因本次dump干预，也不能据此认定CLR原因。")
  lines.append('')
  for runtime in r['runtime']:lines.append(f"- PID {runtime['pid']}，serverGC={runtime['serverGC']}，采样器最长间隔{runtime['maximumSamplerGapMilliseconds']:.3f}ms。须与采集窗口关联，不能单凭间隔或GC计数判定暂停原因。")
 lines+=['','后续已执行[无转储 OS 等待状态分析](dummy-player-t20.4-passive-os-wait-investigation.md)与[克隆快照校准/诊断](dummy-player-t20.4-clone-snapshot-investigation.md)。无dump仍有约14秒空档；克隆在主线程进度陈旧时取得Sleep栈。两轮后续玩法终态为NullReferenceException，不能混写为本报告的Timeout。真实x86 BotService校准未通过，未启动追加游戏，T20.4仍未定因。']
 lines+=['','离线核验逐项复核源码快照、临时编译源、全部工件摘要及字节数；失败/残缺转储保持原样。完整结果中的栈、请求与QPC供进一步定因。ETW原失败预检仍为Access denied / 0xc5585011，未获取CLR Suspend/Restart或调度事件。已知锁校准不等于CLR暂停校准。','','T20.4 的完成条件仍是对主要空档取得足够同步证据，定位具体等待或运行时层；本轮没有满足。首次采集诱发失败、之后采集成功或功能通过都不等价于修复。T20/B不放行；未执行T20.5、未部署、未改变canonical容量结果。','']
 return '\n'.join(lines)

def main():
 p=argparse.ArgumentParser(description=__doc__);p.add_argument('--check',action='store_true');a=p.parse_args();data=summarize()
 outputs={OUTPUT:json.dumps(data,ensure_ascii=False,indent=2)+'\n',REPORT:render(data)}
 for path,text in outputs.items():
  if a.check:assert path.read_bytes()==text.encode('utf-8'),str(path)
  else:path.write_bytes(text.encode('utf-8'))
 print('PASS paired evidence digests and deterministic report' if a.check else 'WROTE paired investigation report')
if __name__=='__main__':main()
