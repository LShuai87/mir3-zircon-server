#!/usr/bin/env python3
"""Verify frozen passive/clone evidence and deterministically correlate QPC events."""
from __future__ import annotations
import argparse
from collections import Counter
import hashlib
import json
import re
from pathlib import Path
import investigate_dummy_player_t20_startup as shared
ROOT=shared.ROOT
PASSIVE=ROOT/'docs/design/evidence/t20.4-passive/20261117-224026-0538dfd8'
CLONES=['20261117-225027-b8fed6bc','20261117-225152-2dfb9935','20261117-225438-2fd2d5f6','20261117-225950-15a395a6']
def read(p):return json.loads(p.read_text(encoding='utf-8-sig'))
def rows(p):return [json.loads(line) for line in p.read_text(encoding='utf-8-sig').splitlines() if line.strip()]
def runtime_rows(path):
 # Only tolerate an unterminated final record. Never hide invalid interior lines.
 raw=path.read_bytes();text=raw.decode('utf-8-sig');lines=text.splitlines();events=[];damage=[]
 for number,line in enumerate(lines,1):
  if not line.strip():continue
  try:events.append(json.loads(line))
  except json.JSONDecodeError as error:
   assert number==len(lines) and not raw.endswith((b'\n',b'\r')), (path,number,str(error))
   assert line.startswith('{') and not line.rstrip().endswith('}'), (path,number,'malformed complete record')
   damage.append({'line':number,'characters':len(line),'sha256OfUtf8Line':hashlib.sha256(line.encode('utf8')).hexdigest(),'error':str(error),'rawFinalLine':line,'status':'unterminated-final-record-retained-not-analyzed'})
 return events,{'path':str(path.relative_to(ROOT)),'validRecords':len(events),'unterminatedFinalRecords':damage,'complete':not damage}

def failure(directory):
 text=(directory/'console.txt').read_text(encoding='utf8',errors='replace');lines=text.splitlines()
 index=next(i for i,line in enumerate(lines) if re.match(r'^System\.[A-Za-z0-9_.]*Exception:',line))
 stack=[]
 for line in lines[index+1:]:
  if not line.startswith('   '):break
  stack.append(line)
 return {'exceptionType':lines[index].split(':',1)[0],'message':lines[index],'stack':stack,'consoleLine':index+1,'isUntilTimeout':lines[index].startswith('System.Exception: Timeout:')}

def ms(a,b,f=10000000):return (b-a)*1000/f
def verify(directory):
 m=read(directory/'manifest.json')
 for rel,digest in m['artifactDigests'].items():assert shared.digest(directory/rel)==digest,(directory,rel)
 for rel,digest in m['sourceFiles'].items():assert shared.digest(directory/'executed-sources'/rel)==digest,(directory,rel)
 base=m.get('baseManifest')
 if base:
  path=ROOT/base['path'];assert shared.digest(path)=={k:base[k] for k in ['sha256','bytes']}
 return m

def runtime_summary(directory,pid):
 paths=list((directory/'runtime-trace').glob(f'runtime-{pid}-*.jsonl'));assert len(paths)==1
 events,integrity=runtime_rows(paths[0]);events.sort(key=lambda e:e['qpc']);samples=[e for e in events if e['stage']=='runtime-sample']
 before,after=max(zip(samples,samples[1:]),key=lambda pair:pair[1]['qpc']-pair[0]['qpc'])
 # QPC ordering is essential: the writer drains older queued entries after newer samples.
 return {'path':str(paths[0].relative_to(ROOT)),'pid':pid,'inputIntegrity':integrity,'firstRecordedQpc':events[0]['qpc'],'lastRecordedQpc':events[-1]['qpc'],'firstSampleQpc':samples[0]['qpc'],'lastSampleQpc':samples[-1]['qpc'],'serverGC':next(e['serverGC'] for e in events if e['stage']=='runtime-start'),'eventCount':len(events),'sampleCount':len(samples),'maximumReportedSamplerGapMilliseconds':max(e['gapMilliseconds'] for e in samples),'largestRecordedSampleInterval':{'milliseconds':ms(before['qpc'],after['qpc']),'before':before,'after':after,'cpuDeltaMilliseconds':after['cpuMilliseconds']-before['cpuMilliseconds'],'gcCountDelta':{k:after[k]-before[k] for k in ['gc0','gc1','gc2']}}},events

def passive():
 m=verify(PASSIVE);assert m['kind']=='T20.4-passive-OS-wait-state' and not m['gameDumpCaptureEnabled']
 d=PASSIVE/'01-full-functional-no-dump';run=read(d/'run.json');events=rows(d/'snapshots.jsonl');samples=[e for e in events if e['stage']=='sample'];cal=rows(PASSIVE/'calibration/snapshots.jsonl')
 assert m['calibrationVerified']['mainWaitStateObserved'] and not any(e['stage']=='capture-begin' for e in cal+events)
 assert not list(d.glob('*.dmp'))
 w=read(d/'functional-waits.json');f=w['qpcFrequency'];waits=[{**e,'milliseconds':ms(e['beginQpc'],e['endQpc'],f)} for e in w['waits']];failed=[e for e in waits if not e['passed']];assert len(failed)==1
 failed=failed[0];within=lambda e:failed['beginQpc']<=e.get('beginQpc',e.get('qpc',0))<=failed['endQpc']
 stale=[e for e in samples if within(e) and e['progressAgeMilliseconds']>=1000]
 osrows=[e for e in events if e['stage']=='os-threads' and within(e) and e['step']==2 and e['progressAgeMilliseconds']>=1000]
 main=[t for e in osrows for t in e['threads'] if t.get('main')];assert main
 states=Counter((t.get('state'),t.get('wait')) for t in main)
 server,ev=runtime_summary(d,run['pid']);service,sev=runtime_summary(d,failed['servicePid'])
 gap=server['largestRecordedSampleInterval'];lastprogress=max(stale,key=lambda e:e['progressAgeMilliseconds'])['progressQpc']
 before=[e for e in ev if e['qpc']<=lastprogress and e['stage']=='gateway-execute-end'];last=before[-1]
 traceid=last['id'];request=sorted([e for e in ev+sev if e.get('id')==traceid],key=lambda e:e['qpc'])
 post=[e for e in ev if lastprogress<e['qpc']<gap['after']['qpc'] and e.get('id')==traceid]
 assert post and all(e['stage'] not in ['gateway-execute-begin'] for e in post)
 start=next(e for e in request if e['stage']=='client-begin');error=next((e for e in request if e['stage']=='client-error'),None)
 progress=read(d/'progress-metrics.json')
 base=read(ROOT/m['baseManifest']['path']);base_run=base['runs'][0]
 assert all(run['binariesAndConfigs'][name]==base_run['binariesAndConfigs'][name] for name in ['bin/Server.exe','service/BotService.exe','bin/Server.exe.config']),'frozen game binaries differ'
 import xml.etree.ElementTree as ET
 from urllib.parse import urlparse
 def config(path):
  values={e.attrib['key']:e.attrib['value'] for e in ET.parse(path).findall('./appSettings/add')}
  endpoint=urlparse(values.pop('Endpoint'));assert endpoint.hostname=='127.0.0.1' and endpoint.path=='/bot/v1/'
  return values
 assert config(d/'configs/service/BotService.exe.config')==config((ROOT/m['baseManifest']['path']).parent/base_run['id']/'configs/service/BotService.exe.config')
 source=(ROOT/m['baseManifest']['path']).parent/'instrumented-sources/GameplayTests.cs'
 assert 'PairedProgress.Touch(1); pump(); PairedProgress.Touch(2); Thread.Sleep(10); PairedProgress.Touch(3);' in source.read_text(encoding='utf8')
 return {'schemaVersion':1,'kind':'T20.4-passive-os-wait-investigation','manifest':str((PASSIVE/'manifest.json').relative_to(ROOT)),'manifestDigest':shared.digest(PASSIVE/'manifest.json'),'verifiedSourceFiles':len(m['sourceFiles']),'verifiedArtifacts':len(m['artifactDigests']),'calibration':m['calibrationVerified'],'run':run,'waits':waits,'failedWait':failed,'failure':failure(d),'criticalRestartReached':any(e['description']=='explicit run can restart stopped role' for e in waits),'noDump':True,'observer':{'sampleCount':len(samples),'maximumGapMilliseconds':max(e['gapMilliseconds'] for e in samples),'maximumStalenessSample':max(stale,key=lambda e:e['progressAgeMilliseconds'])},'osMainThread':{'samples':len(osrows),'states':[{'state':state,'waitReason':reason,'count':n} for (state,reason),n in sorted(states.items())],'firstSampleBeginQpc':osrows[0]['beginQpc'],'lastSampleEndQpc':osrows[-1]['endQpc'],'minimumProgressAgeMilliseconds':min(e['progressAgeMilliseconds'] for e in osrows),'maximumProgressAgeMilliseconds':max(e['progressAgeMilliseconds'] for e in osrows),'minimumCpuMilliseconds':min(t['cpuMilliseconds'] for t in main),'maximumCpuMilliseconds':max(t['cpuMilliseconds'] for t in main)},'runtime':[server,service],'lastRequestBeforeStall':{'id':traceid,'events':request,'clientElapsedUntilErrorMilliseconds':ms(start['qpc'],error['qpc']) if error else None},'progressProbe':{**progress,'totalMilliseconds':progress['TotalQpc']*1000/f,'maximumMilliseconds':progress['MaxQpc']*1000/f},'causalClosure':False,'t205Executed':False,'productionBehaviorOrConfigurationChanged':False}

def clones():
 attempts=[]
 for runid in CLONES:
  d=ROOT/'docs/design/evidence/t20.4-clones'/runid;m=verify(d)
  a={k:m.get(k) for k in ['kind','status','error','calibrationGate','calibrationVerified','calibrationEvidenceReused','runs','sourcesUnchanged','limitations']};a.update({'id':runid,'manifest':str((d/'manifest.json').relative_to(ROOT)),'manifestDigest':shared.digest(d/'manifest.json'),'verifiedArtifacts':len(m['artifactDigests']),'originalCalibrationCoversRealTargetArchitectures':runid=='20261117-225950-15a395a6','captures':[]})
  reused=m.get('calibrationEvidenceReused')
  if reused:assert shared.digest(ROOT/reused['path']/'manifest.json')=={k:reused[k] for k in ['sha256','bytes']}
  for subdir in ['calibration']+[r['id'] for r in m['runs']]:
   observer=rows(d/subdir/'snapshots.jsonl')
   for result in (e for e in observer if e['stage']=='clone-result'):
    path=d/subdir/result['output'];logs=rows(path);a['captures'].append({'directory':subdir,'result':result,'clone':logs,'errors':[e['error'] for e in logs if e['stage']=='clone-error']})
  for run in a['runs']:
   directory=d/run['id'];run['failure']=failure(directory) if run['exitCode']!=0 else None;w=read(directory/'functional-waits.json');run['waits']=[{**e,'milliseconds':ms(e['beginQpc'],e['endQpc'],w['qpcFrequency'])} for e in w['waits']]
   run['criticalRestartReached']=any(e['description']=='explicit run can restart stopped role' for e in run['waits'])
   events=rows(directory/'snapshots.jsonl');samples=[e for e in events if e['stage']=='sample'];run['maximumStalenessSample']=max(samples,key=lambda e:e['progressAgeMilliseconds'])
   run['progressMetrics']=read(directory/'progress-metrics.json')
   run['runtime']=[runtime_summary(directory,pid)[0] for pid in [run['pid'],next(e['servicePid'] for e in run['waits'] if e['servicePid'])]]
  attempts.append(a)
 return {'schemaVersion':1,'kind':'T20.4-clone-snapshot-investigation','attempts':attempts,'causalClosure':False,'t205Executed':False,'productionBehaviorOrConfigurationChanged':False}

def passive_md(d):
 w=d['failedWait'];exc=d['failure'];os=d['osMainThread'];srv,svc=d['runtime'];gap=srv['largestRecordedSampleInterval'];probe=d['progressProbe'];req=d['lastRequestBeforeStall']
 out=['# T20.4 无转储 OS 等待状态与请求关联','','日期：2026-11-17。**本轮定位了采样时的线程等待状态及最后一条请求的执行边界，尚未定位历史长停顿根因，T20.4 未完成。**','','- [结构化报告](evidence/t20.4-passive-os-wait-investigation.json)；[冻结清单](evidence/t20.4-passive/20261117-224026-0538dfd8/manifest.json)。','- [运行入口](../../tools/analysis/investigate_dummy_player_t20_passive.py)；[确定性摘要及摘要校验](../../tools/analysis/summarize_dummy_player_t20_passive.py)。','',f"仅执行一次预登记完整功能诊断，夹具退出 {d['run']['exitCode']}、观察器退出 {d['run']['observerExitCode']}，墙钟 {d['run']['wallMilliseconds']/1000:.3f} 秒。前六个 Until 通过，第七个 `{w['description']}` 失败，耗时 {w['milliseconds']:.3f}ms，退出异常为 `{exc['exceptionType']}`；不是原 20 秒 Until 的 Timeout。未到达历史 `explicit run can restart stopped role`。全程没有游戏转储；已知锁校准有 {d['calibration']['osSnapshots']} 个 OS 线程快照，能观察到主线程等待。",'', '| 等待 | 结果 | 耗时 ms |','| --- | --- | ---: |']
 out[-3:]=['','失败栈位于冻结 GameplayTests.cs 第 708 行的 done 条件、Until 第 616 行。`P` 是 `character.Player`；角色引用已不可用。没有同步移除原因事件，不能直接认定租约过期。未改 Until 条件、20 秒阈值或角色存续断言。','','| 等待 | 结果 | 耗时 ms |','| --- | --- | ---: |']
 for e in d['waits']:out.append(f"| {e['description']} | {'通过' if e['passed'] else '失败'} | {e['milliseconds']:.3f} |")
 out+=['',f"失败阶段主线程在 {os['samples']} 个 OS 采样中均为 `Wait / UserRequest`，进度停在 step=2，陈旧范围 {os['minimumProgressAgeMilliseconds']:.3f}–{os['maximumProgressAgeMilliseconds']:.3f}ms；这些采样中该线程 CPU 均为 {os['minimumCpuMilliseconds']:.3f}ms。step=2 的发布位置在 `pump()` 返回后、`Thread.Sleep(10)` 前；该边界能缩小观察范围，不能证明所有空档都耗在 Sleep 内，也不能将 UserRequest 等同于 CLR GC 或业务锁。",'',f"Server 两个相邻已记录采样之间相隔 {gap['milliseconds']:.3f}ms（报告 gap={srv['maximumReportedSamplerGapMilliseconds']:.3f}ms），GC0/1/2 计数变化为 {gap['gcCountDelta']}，进程 CPU 增加 {gap['cpuDeltaMilliseconds']:.3f}ms。BotService 本轮最长已报告采样间隔 {svc['maximumReportedSamplerGapMilliseconds']:.3f}ms。有 GC 发生不等于已度量 GC 暂停时长，不能把整个约 14 秒都归因 GC。",'',f"最后一条关联请求 `{req['id']}` 是角色 3 的 Command。服务端已执行完成，且 gateway-send-end 与 proxy-forward-end 仍在主线程进度最后发布后的亚毫秒范围内发生。客户端最后记录到 client-response-begin，随后约 {req['clientElapsedUntilErrorMilliseconds']:.3f}ms 报 Timeout。proxy-forward-end 在源码中位于向 BotService 写出最终响应之前，因此该日志不能证明 BotService 已收到响应；完整链条按事件自身 QPC 排序如下。",'', '| QPC | PID | 阶段 |','| ---: | ---: | --- |']
 for e in req['events']:out.append(f"| {e['qpc']} | {e['pid']} | {e['stage']} |")
 out+=['',f"主线程进度发布 {probe['Calls']} 次，已返回调用合计 {probe['totalMilliseconds']:.3f}ms、最长 {probe['maximumMilliseconds']:.3f}ms。这些数字不覆盖未返回或未调度时间。外部观察器最长采样间隔 {d['observer']['maximumGapMilliseconds']:.3f}ms；OS 线程状态按线程顺序读取，不是同一时刻的原子进程快照。",'','离线校验冻结的源码、全部工件 SHA-256/字节数、基础配对清单、二进制及 Server 配置一致性；BotService 配置仅临时 loopback 端口不同，其余 appSettings 一致；不回写原始样本。运行保留默认 GC 配置，Server 的实际 runtime-start 为 serverGC=True，BotService 为 False。默认配置与实际 GC 模式分开记录。','', '该证据排除了“本轮 dump 干预造成这段空档”的解释，也显示该 Command 的 coordinator 执行已经结束；仍不能排除后续响应写出、CLR 等待或 OS 调度问题，更不能据此证明历史启动/重启超时同因。ETW 仍缺 Suspend/Restart 和调度事件。','', '后续克隆快照校准与有界诊断见 [克隆快照报告](dummy-player-t20.4-clone-snapshot-investigation.md)。T20.4/T20 继续未完成，B 不整体放行；未执行 T20.5，未部署，未改 canonical 容量结果。','']
 return '\n'.join(out)

def clone_md(d):
 out=['# T20.4 进程克隆快照校准与有界诊断','','日期：2026-11-17。**T20.4 仍未完成。** 使用 ClrMD `CreateSnapshotAndAttach` 读取冻结的 Windows PSS 克隆，避免对正在运行且未暂停的 CLR 直接做不受支持的栈读取。创建克隆仍会短暂干预原进程，实际窗口与开销保留。','','- [结构化结果](evidence/t20.4-clone-snapshot-investigation.json)；[运行入口](../../tools/analysis/investigate_dummy_player_t20_clones.py)；[采集实现](../../tools/analysis/t20_4_paired/CloneTool.cs)。','- 校准门禁：每次克隆创建 ≤250ms，工作进程墙钟 ≤1500ms，恢复已知锁和已知 Sleep 方法边界；未通过则不运行游戏。','- Server 与 BotService 顺序采集，工作进程期望等待上限 4000ms；该设置不能当作 OS 调度下的严格墙钟保证。','- 原 Until 20 秒与玩法不变，不输出全量 dump。每次游戏最多一次通用陈旧进度配对和一次历史重启点专用配对。','']
 for a in d['attempts']:
  out += [f"尝试 `{a['id']}`：{a['status']}；原门禁记录通过={a['calibrationVerified'].get('passed') if a['calibrationVerified'] else None}。",'']
  out += [f"该轮原校准覆盖实际 Server x64 / BotService x86 组合={a['originalCalibrationCoversRealTargetArchitectures']}。早期校准的两个进程均为 x64，不能证明真实 x86 BotService 可读。",'']
  if a['error']:out += [f"工具错误：`{a['error']}`。",'']
  if a['calibrationVerified'] and a['calibrationVerified']['failures']:out += ['校准门禁失败：'+ '；'.join(a['calibrationVerified']['failures'])+'。','']
  out+=['| 场景 | 进程 | 创建克隆 ms | 工作进程 ms | 结果 |','| --- | --- | ---: | ---: | --- |']
  for c in a['captures']:
   r=c['result'];create=next((e for e in c['clone'] if e['stage']=='clone-created'),None);out.append(f"| {c['directory']} / {r['capture']} | {r['role']} | {create['creationMilliseconds'] if create else '无'} | {r['elapsedMilliseconds']:.3f} | ok={r['ok']} |")
  out+=['']
  for run in a['runs']:
   out += [f"游戏退出 {run['exitCode']}、观察器退出 {run['observerExitCode']}，墙钟 {run['wallMilliseconds']/1000:.3f} 秒；记录 {len(run['waits'])} 个 Until，历史显式重启点已到达={run['criticalRestartReached']}；失败异常 `{run['failure']['exceptionType']}`，不是原 20 秒 Until 的 Timeout。",'']
   for w in run['waits']:
    if not w['passed'] or w['description']=='explicit run can restart stopped role':out += [f"`{w['description']}`：{w['milliseconds']:.3f}ms，passed={w['passed']}。",'']
   stale=run['maximumStalenessSample'];out += [f"观察到主线程进度最大陈旧 {stale['progressAgeMilliseconds']:.3f}ms，step={stale['step']}、阶段 {stale['live']['Label'] if stale.get('live') else '无'}。",'']
   for rt in run['runtime']:
    integrity=rt['inputIntegrity'];tail=ms(rt['lastRecordedQpc'],run['waits'][-1]['endQpc'])
    out += [f"PID {rt['pid']} 的 runtime 日志保留 {integrity['validRecords']} 条有效记录；未完成末行 {len(integrity['unterminatedFinalRecords'])} 条，最后有效事件至失败结束相隔 {tail:.3f}ms。已记录相邻 sample 最大间隔 {rt['largestRecordedSampleInterval']['milliseconds']:.3f}ms、sample 自报最大 gap {rt['maximumReportedSamplerGapMilliseconds']:.3f}ms。两者只描述留存采样，不覆盖尾部缺证窗口；不能作为没有长暂停的证据。",'']
    for damage in integrity['unterminatedFinalRecords']:out += [f"原日志第 {damage['line']} 行未完成：{damage['characters']} 字符，错误 `{damage['error']}`；原件与摘要保留，未分析该条，未跳过任何中间坏行。",'']
   for c in [c for c in a['captures'] if c['directory']==run['id']]:
    r=c['result'];threads=[e for e in c['clone'] if e['stage']=='clone-thread'];selected=[t for t in threads if (t['osThreadId']==r['trigger']['ThreadId'] if r['role']=='Server' else t['managedThreadId']==1)]
    out += [f"捕获 {r['capture']} / {r['role']}，触发 `{r['trigger']['Label']}`：",'']
    if c['errors']:out += ['采集失败：`'+c['errors'][0].splitlines()[0]+'`；没有取得该进程的可用栈。','']
    for t in selected:
     out += [f"主线程 native TID={t['osThreadId']}、GCMode={t['gcMode']}、原始 CLR state={t['state']}；栈边界：",'','```text']+[f.get('method') or f.get('display') or f.get('kind') for f in t['frames']]+['```','']
 out += ['事实边界：本轮前五个等待通过，低 HP 返回条件在冻结源码第 707 行因角色引用不可用失败。服务日志有 NotConnected/Timeout，但没有同步角色移除原因事件，不把空引用直接归因为租约过期。Server 主线程进度在取证前已经陈旧 1555ms；PSS 创建 30.961ms，整个 Server 工作进程 404.735ms。快照证明那个采集点处于 Sleep，不能把后续总计约 14.7 秒陈旧时间都算作 Sleep、GC 或快照干预。运行时写线程在快照中位于 JavaScriptSerializer/Dictionary.Initialize，属于分配边界；这也不能代替 GC Suspend/Restart 事件。','', '第四次使用真实位数组合校准，x86 目标和 x86 worker 的位数匹配，克隆创建 84.764ms 后未能在等待上限内完成读取。观察器记录 timedOut=True，退出与清理后共 8073.836ms；该值显式说明 4000ms 不是墙钟硬上限。没有恢复 x86 锁栈，也没有完成两进程 Sleep 校准；门禁失败后没有启动游戏。','', '首次校准恢复双进程锁栈，Sleep 位于 CLR 辅助帧且没有可识别方法名；门禁失败后未启动游戏。第二次给人工 Sleep 增加 NoInlining 命名包装，实际恢复出锁与 Sleep 栈；校验器仍匹配旧锁方法名而误报失败。第三次修正匹配规则，逐项校验第二次冻结工件及工具/夹具源码一致性后复用校准证据，没有重跑校准，也没有覆写前两次失败记录。','', '已知锁/Sleep 校准只验证对应栈与采集开销，不校准 CLR 暂停/恢复或 OS 调度。克隆点瞬时栈和原始 CLR state 不能单独证明整个空档同因。新证据不覆盖历史失败，不修改运行时或超时配置。T20.4/T20 未完成，B 不整体放行，未运行 T20.5。','', '当前继续执行的前置条件：取得有权限的隔离采集窗口，先用 `tools/analysis/t20_4_startup/Test-StartupEtw.ps1 -OutputDirectory <新的目录>` 验证 CLR 与 WPR 采集可用性。成功启动仍须人工 GC/已知等待校准事件，再把有界 ETW 接入游戏启动前后。现有 startup/initialization runner 会拒绝把成功预检当成无 ETW 继续运行，不能直接重跑以跳过集成。需要 CLR Suspend/Restart 的起止/原因与目标 TID 的 CSwitch/ReadyThread/等待时间；本地低权限替代路径尚未满足这些条件。','']
 return '\n'.join(out)

def main():
 p=argparse.ArgumentParser(description=__doc__);p.add_argument('--check',action='store_true');args=p.parse_args();a=passive();b=clones()
 outputs={'docs/design/evidence/t20.4-passive-os-wait-investigation.json':json.dumps(a,ensure_ascii=False,indent=2)+'\n','docs/design/dummy-player-t20.4-passive-os-wait-investigation.md':passive_md(a),'docs/design/evidence/t20.4-clone-snapshot-investigation.json':json.dumps(b,ensure_ascii=False,indent=2)+'\n','docs/design/dummy-player-t20.4-clone-snapshot-investigation.md':clone_md(b)}
 for rel,text in outputs.items():
  path=ROOT/rel
  if args.check:assert path.read_bytes()==text.encode('utf-8'),rel
  else:path.write_bytes(text.encode('utf-8'))
 print('PASS passive/clone frozen evidence and deterministic reports' if args.check else 'WROTE passive/clone reports')
if __name__=='__main__':main()
