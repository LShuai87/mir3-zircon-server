#!/usr/bin/env python3
"""Offline stack attribution with immutable evidence checks; never starts a game."""
from __future__ import annotations
import argparse
import re
from pathlib import Path
import investigate_dummy_player_t20_startup as shared
import investigate_dummy_player_t20_etw as capture
import summarize_dummy_player_t20_affinity as affinity
import summarize_dummy_player_t20_etw as etw
import summarize_dummy_player_t20_passive as passive

ROOT = shared.ROOT

def calibration(directory):
    events = capture.rows(directory/'events.jsonl')
    stacks = capture.rows(directory/'wait-stacks.jsonl')
    metas=[capture.read(p) for p in sorted(directory.glob('calibration-*.json'))]
    verified=capture.verify_calibration(directory,metas)
    assert verified==capture.read(directory/'verified.json')
    result = []
    for meta in metas:
        for phase in ['sleep','lock']:
            waits = [s for s in capture.intervals(events,meta['tid'])
                     if meta[phase+'Begin'] <= s['outQpc'] < s['inQpc'] <= meta[phase+'End']]
            assert waits, (meta['pointerBytes'],phase)
            wait = max(waits,key=lambda s:s['milliseconds'])
            matching = [s for s in stacks if s['oldTid']==meta['tid'] and s['qpc']==wait['outQpc']]
            assert len(matching)==1 and matching[0]['frames'], ('Missing exact known wait stack',phase)
            assert wait['milliseconds'] >= 250, ('Calibration wait too short',phase,wait)
            assert any(f['module'].lower().endswith('ntdll.dll') for f in matching[0]['frames'])
            result.append({'pointerBytes':meta['pointerBytes'],'phase':phase,'wait':wait,'stack':matching[0]})
    assert {v['pointerBytes'] for v in result}=={4,8}
    return result

def analyze(directory,run,manifest,slot_override=None,symbols=None):
    functional = manifest['kind']=='T20.4-functional-blocking-stacks'
    slot = slot_override or directory/run['capture']
    events = capture.rows(slot/'events.jsonl')
    targets = capture.read(slot/'targets.json')
    missing = [{'pid':pid,'event':name} for pid in targets for name in ['Process/Start','Process/Stop','Runtime/Start']
               if sum(e['pid']==pid and e['name']==name for e in events)!=1]
    own=directory/run['id']
    phase_data=capture.read(own/('functional-waits.json' if functional else 'startup-phases.json'))
    raw_phases=phase_data['waits' if functional else 'phases']
    console=(own/'console.txt').read_text(encoding='utf8',errors='replace')
    match=re.search(r'PASS: (?:T20\.4 startup diagnostic )?(\d+)',console)
    observed={'assertionsPassed':int(match[1]) if match else None,'passedUntilCount':sum(v['passed'] for v in raw_phases),'failedUntilCount':sum(not v['passed'] for v in raw_phases)}
    if missing:
        return {'run':run,**observed,'evidenceComplete':False,'missingBoundaries':missing,
                'reason':'EventsLost=0 does not exclude circular overwrite; no complete causal conclusion from this run.'}
    if functional:
        adapted={**run,'capture':str(slot)}
        result = etw.analyze_run(directory,manifest,adapted,manifest['runs'].index(run))
        result['run']=run
        result['phases']=[{**v,'phase':v['description']} for v in result['waits']]
    else:
        result = affinity.analyze_run(directory,run)
    result['evidenceComplete']=True
    stack_decode = capture.read(slot/'stack-decode.json')
    assert stack_decode['eventsLost']==0 and set(stack_decode['targets'])==set(targets)
    rows = capture.rows(slot/'wait-stacks.jsonl')
    assert len(rows)==stack_decode['count'] and sum(bool(s['frames']) for s in rows)==stack_decode['withStacks']
    stacks = {(s['qpc'],s['oldTid']):s for s in rows}
    symbol_rows = capture.rows(symbols/'wait-stacks-symbols.jsonl') if symbols else []
    resolved = {(s['qpc'],s['oldTid']):s for s in symbol_rows}
    if symbols:
        assert len(resolved)==len(rows) and set(resolved)==set(stacks)
        for key, original in stacks.items():
            assert [(v['address'],v['module']) for v in original['frames']]==[(v['address'],v['module']) for v in resolved[key]['frames']]
    assert len(stacks)==len(rows)
    events = capture.rows(slot/'events.jsonl')
    lives = {p['pid'] for p in result['processes']}
    threads = {}
    for e in events:
        if e['name'] in ['Thread/Start','Thread/DCStart'] and e['pid'] in lives:
            threads[e['tid']]=e['pid']
    main = result['mainNativeThreadId']
    service_main = [e for e in events if e['name']=='Thread/Start' and e['pid'] in targets and e['pid']!=run['pid'] and e['payload'].get('ParentProcessID')==str(run['pid']) and e['payload'].get('ParentThreadID')==str(main)]
    selected={main,*[e['tid'] for e in service_main]}
    assert len(selected)>=2, ('Main thread identity incomplete',selected)
    runtime=[]
    for process in result['processes']:
        _,trace=passive.runtime_summary(own,process['pid']);runtime.extend(trace)
    runtime.sort(key=lambda v:v['qpc'])
    # RuntimeTrace records managed thread IDs; the child main native IDs above
    # come independently from ETW parent-thread creation. Program.Main is managed 1.
    pending={};requests=[]
    for event in runtime:
        key=(event['pid'],event.get('id'))
        if event['stage']=='client-begin':
            assert key not in pending;pending[key]=event
        elif event['stage'] in ['client-end','client-error']:
            assert key in pending;begin=pending.pop(key)
            requests.append({'pid':event['pid'],'managedThreadId':begin['thread'],'id':event['id'],'operation':event['operation'],
                'beginQpc':begin['qpc'],'endQpc':event['qpc'],'milliseconds':etw.ms(begin['qpc'],event['qpc']),
                'result':event.get('detail'),'endStage':event['stage']})
    result['httpSummary']={'completed':len(requests),'incompleteAtExit':list(pending.values()),
        'maximumMilliseconds':max((r['milliseconds'] for r in requests),default=0),
        'over1000Milliseconds':[r for r in requests if r['milliseconds']>=1000]}
    waits=[]
    for tid in selected:
        for wait in capture.intervals(events,tid):
            if wait['milliseconds']<50: continue
            stack=stacks.get((wait['outQpc'],tid))
            overlapping=[p for p in result['phases'] if p['beginQpc']<wait['inQpc'] and wait['outQpc']<p['endQpc']]
            if not overlapping: continue
            symbol_stack=resolved.get((wait['outQpc'],tid))
            methods=[f['method'] for f in (symbol_stack or stack or {}).get('frames',[])]
            # A Thread.Sleep entry can itself block on RareDisablePreemptiveGC;
            # classify the innermost proven CLR barrier before its managed entry.
            if any('WaitForGC' in f or 'GCHeap::GarbageCollect' in f or 'RareDisablePreemptiveGC' in f for f in methods): layer='CLR GC synchronization'
            elif any('WaitHandleNative::CorWaitOneNative' in f or 'WaitHandleNative::CorWaitOne' in f for f in methods): layer='CLR WaitHandle wait'
            elif any('AwareLock::Enter' in f for f in methods): layer='CLR monitor entry'
            elif any('ThreadNative::Sleep' in f for f in methods): layer='CLR Thread.Sleep'
            elif any('BotService.Program.Send' in f for f in methods) and any('ws2_32' in f['module'].lower() or 'mswsock' in f['module'].lower() for f in (symbol_stack or stack or {}).get('frames',[])): layer='socket wait in Send/SendCore'
            else: layer='unclassified; inspect exact frames'
            waits.append({'tid':tid,'pid':threads.get(tid),'wait':wait,'stack':stack,
                          'symbolStack':symbol_stack,'layer':layer,
                          'requests':[r for r in requests if r['pid']==threads.get(tid) and r['managedThreadId']==1 and r['beginQpc']<wait['inQpc'] and wait['outQpc']<r['endQpc']],
                          'serverGcOverlaps':[{'beginQpc':g['beginQpc'],'endQpc':g['endQpc'],'milliseconds':g['milliseconds'],
                            'overlapMilliseconds':max(0,min(g['endQpc'],wait['inQpc'])-max(g['beginQpc'],wait['outQpc']))/10000}
                            for process in result['processes'] if process['isServer'] for g in process['gcPauses']
                            if g['beginQpc']<wait['inQpc'] and wait['outQpc']<g['endQpc']],
                          'phases':[p['phase'] for p in overlapping]})
    result['mainThreadWaitStacks']=sorted(waits,key=lambda s:s['wait']['milliseconds'],reverse=True)
    result['stackDecode']=stack_decode
    result['symbolDirectory']=str(symbols.relative_to(ROOT)) if symbols else None
    result['analyzedCapture']=str(slot.relative_to(ROOT))
    result['mainThreadIdentities']={'server':main,'services':[{'pid':e['pid'],'tid':e['tid']} for e in service_main]}
    result.update(observed)
    result['longRequestChains']=[{'request':r,'events':[v for v in runtime if v.get('id')==r['id'] and r['beginQpc']<=v['qpc']<=r['endQpc']]} for r in requests if r['milliseconds']>=1000]
    result['mainWaitStackCoverage']={'intervals':len(waits),'withStack':sum(bool(v['stack'] and v['stack']['frames']) for v in waits),
                                     'minimumMilliseconds':50}
    return result

def supplemental(path):
    path=path.resolve();m=capture.read(path)
    assert m['status']=='complete' and m['gameLaunched'] is False
    for rel,digest in m['artifactDigests'].items():assert shared.digest(path.parent/rel)==digest,(path,rel)
    actual={str(p.relative_to(path.parent)) for p in path.parent.rglob('*') if p.is_file() and p.name!='manifest.json'}
    assert actual==set(m['artifactDigests'])
    script=m['script'];assert shared.digest(ROOT/script['path'])=={k:script[k] for k in ['sha256','bytes']}
    if (path.parent/'executed-script.py').exists():assert shared.digest(path.parent/'executed-script.py')=={k:script[k] for k in ['sha256','bytes']}
    original=m['originalManifest'];assert shared.digest(ROOT/original['path'])=={k:original[k] for k in ['sha256','bytes']}
    source=(ROOT/original['path']).parent/m['slot']
    for name,digest in m['sourceArtifacts'].items():assert shared.digest(source/name)==digest
    return m, {'manifest':str(path.relative_to(ROOT)),**shared.digest(path)}

def summarize(paths,recovery_paths=(),symbol_paths=()):
    recoveries={};resolved={};supplements=[]
    for path in recovery_paths:
        m,ref=supplemental(path);assert m['kind']=='T20.4-offline-wait-decode-recovery'
        key=(str((ROOT/m['originalManifest']['path']).resolve()),m['slot'])
        assert key not in recoveries;recoveries[key]=path.resolve().parent;supplements.append(ref)
        resolved[key]=path.resolve().parent
    symbol_calibrations=[]
    for path in symbol_paths:
        m,ref=supplemental(path);assert m['kind']=='T20.4-offline-wait-symbols'
        tool=m['toolManifest'];assert shared.digest(ROOT/tool['path'])=={k:tool[k] for k in ['sha256','bytes']}
        key=(str((ROOT/m['originalManifest']['path']).resolve()),m['slot'])
        assert key not in resolved;resolved[key]=path.resolve().parent;supplements.append(ref)
        if m['slot']=='calibration':
            original=(ROOT/m['originalManifest']['path']).parent/'calibration'
            rows=capture.rows(path.resolve().parent/'wait-stacks-symbols.jsonl')
            by={(r['qpc'],r['oldTid']):r for r in rows}
            for value in calibration(original):
                stack=value['stack'];symbol=by[(stack['qpc'],stack['oldTid'])]
                assert [(v['address'],v['module']) for v in stack['frames']]==[(v['address'],v['module']) for v in symbol['frames']]
                methods=[v['method'] for v in symbol['frames']]
                expected='ThreadNative::Sleep' if value['phase']=='sleep' else 'AwareLock::Enter'
                assert any(expected in v for v in methods),(expected,methods)
                symbol_calibrations.append({**value,'symbolStack':symbol,'verifiedMethod':expected,'export':ref['manifest']})
    assert symbol_calibrations, 'Resolved x86/x64 Sleep and monitor calibration required'
    attempts=[]
    for path in paths:
        path=path.resolve();m=capture.read(path)
        assert m['kind'] in ['T20.4-calibrated-blocking-stacks','T20.4-functional-blocking-stacks']
        if 'artifactDigests' in m: etw.verify_frozen(path.parent,m)
        else:
            assert m['status']=='preparation-failed' and not m['runs']
            for rel, digest in m['sourceFiles'].items(): assert shared.digest(path.parent/'executed-sources'/rel)==digest
        assert m['matrixDeclaredBeforeBuild']==[{k:v for k,v in item.items() if k in {'id','capture','route','noAffinitize','diagnostics'}} for item in m['matrixDeclaredBeforeExecution']] and len(m['matrixDeclaredBeforeBuild']) in [1,2]
        attempt={'manifest':str(path.relative_to(ROOT)), 'digest':shared.digest(path),'status':m['status'],'kind':m['kind'],
                 'error':m.get('error'),'declared':m['matrixDeclaredBeforeExecution'],'runs':[]}
        if (path.parent/'calibration/stack-decode.json').exists():
            attempt['calibration']=calibration(path.parent/'calibration')
        for run in m['runs']:
            key=(str(path),run['capture'])
            attempt['runs'].append(analyze(path.parent,run,m,recoveries.get(key),resolved.get(key)))
        attempts.append(attempt)
    runs=[r for a in attempts for r in a['runs']]
    return {'schemaVersion':1,'kind':'T20.4-wait-stack-evidence','attempts':attempts,
            'totals':{'declared':sum(len(a['declared']) for a in attempts),'started':len(runs),
                'passed':sum(r['run']['exitCode']==0 for r in runs),'failed':sum(r['run']['exitCode']!=0 for r in runs),
                'passedWaitPoints':sum(r['passedUntilCount'] for r in runs),'failedWaitPoints':sum(r['failedUntilCount'] for r in runs),
                'completeCausalCaptures':sum(r['evidenceComplete'] for r in runs)},
            'offlineExports':supplements,'symbolCalibrations':symbol_calibrations,
            'causalClosure':False,'historicalTimeoutCauseProven':False,'t205Executed':False,
            'productionBehaviorOrConfigurationChanged':False,
            'analyzer':{'path':str(Path(__file__).resolve().relative_to(ROOT)),**shared.digest(Path(__file__))}}

def markdown(data):
    lines=['# T20.4 原生等待栈取证','','日期：2026-11-18。T20.4定因尚未完成；本轮通过不回填历史启动／重启超时。','',
        '本轮增加可校准的原生切出栈，把进程外等待观察细化到CLR同步、socket请求和主循环节拍／退避等待。只处理T20.4诊断；目标进程保持普通权限，只有固定采集器提权。生产源码与GC配置、20000ms Until、地图、导航预算和容量门槛保持原样。','',
        '## 执行与证据完整性','','所有构建／提权／采集失败均列入下表。声明的轮次包括未启动部分，未启动不计作游戏通过。游戏检查通过与同步证据完整性分别报告。','',
        '| 清单 | 状态 | 声明／实际游戏轮次 |','| --- | --- | --- |']
    for attempt in data['attempts']:
        path=attempt['manifest'].replace('\\','/')
        lines.append(f"| [{Path(attempt['manifest']).parent.name}]({path.removeprefix('docs/design/')}) | {attempt['status']} | {len(attempt['declared'])}／{len(attempt['runs'])} |")
    totals=data['totals']
    lines += ['',f"累计声明 {totals['declared']} 轮，实际游戏 {totals['started']} 轮，退出0 {totals['passed']} 轮、失败 {totals['failed']} 轮；等待点通过 {totals['passedWaitPoints']}、失败 {totals['failedWaitPoints']}。完整同步证据 {totals['completeCausalCaptures']} 轮。不同夹具的断言数独立列示，不合并成容量验收成绩。",'',
        '| 清单／游戏 | 墙钟 ms | 断言通过 | 等待点通过／失败 | 同步证据完整 | ≥50ms主线程有栈／总段数 |','| --- | ---: | ---: | --- | --- | --- |']
    for attempt in data['attempts']:
        for run in attempt['runs']:
            cell=run['run'];coverage=run.get('mainWaitStackCoverage',{})
            count=f"{coverage['withStack']}/{coverage['intervals']}" if coverage else '不作完整归因'
            lines.append(f"| {Path(attempt['manifest']).parent.name}／{cell['id']} | {cell['wallMilliseconds']:.3f} | {run['assertionsPassed']} | {run['passedUntilCount']}／{run['failedUntilCount']} | {run['evidenceComplete']} | {count} |")
    lines += ['', '首次启动采样使用256MiB环形文件，代理轮虽丢失事件数为0，仍缺少两进程Process/Start及Runtime/Start，证明开头已被环形覆盖；不把该轮当作完整因果证据。后续完整功能采样采用1024MiB环形文件和栈压缩，并逐一检查Server、原BotService及替换进程的完整起止／CLR边界。ETW的EventsLost=0不能单独证明完整。','']
    for attempt in data['attempts']:
        if attempt['error']:
            lines += [f"清单 `{Path(attempt['manifest']).parent.name}` 工具失败保留：`{attempt['error']}`。",'']
    lines += ['完整功能首轮的原解码超过180秒上限，原清单保留incomplete。独立恢复目录校验并复制同一ETL，仅放宽离线解码时限；不重新启动游戏、不更改原清单或原部分输出。恢复输入、输出和脚本摘要单独封存。后续执行器将离线解码移到所有采集结束后，使用600秒解码上限；游戏Until仍为20000ms。','',
        '## 校准与栈归属','','每组采集先验证真实x64／x86 CLR的人工GC、350ms Sleep及锁等待。离线按OldThreadID和完全相同的切出QPC，将已知等待与BlockingStack()匹配。切换事件的新线程／当前线程栈不能归给旧线程。符号来自捕获模块身份所匹配的Microsoft PDB；只解析跟踪中实际出现的OS／CLR模块。','',
        '| 架构 | 已知等待 | 实测 ms | 验证到的方法 |','| --- | --- | ---: | --- |']
    for value in data['symbolCalibrations']:
        lines.append(f"| {value['pointerBytes']*8}位 | {value['phase']} | {value['wait']['milliseconds']:.4f} | `{value['verifiedMethod']}` |")
    lines += ['', '游戏符号输出与无符号输出逐条校验切出QPC、TID及每个栈地址／模块；符号解析只补充名称。表中覆盖范围是与功能等待阶段重叠的Server及全部BotService主线程离CPU区间，最小50ms；不是对全机所有等待栈的完整率声明。','']
    for attempt in data['attempts']:
        for run in attempt['runs']:
            lines += [f"## {Path(attempt['manifest']).parent.name}／{run['run']['id']}",'']
            if not run['evidenceComplete']:
                lines += [f"退出 {run['run']['exitCode']}。缺失边界：`{run['missingBoundaries']}`。仅确认夹具结果，不对覆盖前的等待作归因。",''];continue
            identities=run['mainThreadIdentities'];http=run['httpSummary']
            lines += [f"Server PID {run['run']['pid']}／主TID {identities['server']}；服务主线程 `{identities['services']}`。完成HTTP调用 {http['completed']}，最长 {http['maximumMilliseconds']:.4f}ms；退出时未闭合请求 {len(http['incompleteAtExit'])}。退出时未闭合请求保留在JSON，不补造返回。",'',
                '| PID | Server GC | 收集次数 | GC暂停最长 ms |','| --- | --- | ---: | ---: |']
            for process in run['processes']:
                pauses=[v for v in process['gcPauses'] if v['reason']=='SuspendForGC']
                lines.append(f"| {process['pid']} | {process['runtime']['serverGC']} | {process.get('gcCollectionStarts',len(pauses))} | {max((v['milliseconds'] for v in pauses),default=0):.4f} |")
            lines += ['', '| 阶段 | 耗时 ms | 通过 |','| --- | ---: | --- |']
            for phase in run['phases']:
                name=phase['phase']
                if name in ['activate','initial-plan-start','explicit-run-after-stop-all'] or any(v in name for v in ['activates B configuration','explicit plan retries','explicit run can restart']):
                    duration=phase.get('milliseconds',phase.get('elapsedMilliseconds'))
                    lines.append(f"| {name} | {duration:.4f} | {phase['passed']} |")
            lines += ['', '| 主线程PID/TID | 离CPU ms | Ready后 ms | 直接栈层 | 同段请求数 | Server GC重叠 ms |','| --- | ---: | ---: | --- | ---: | ---: |']
            selected={}
            for wait in run['mainThreadWaitStacks']:
                selected.setdefault(wait['layer'],wait)
            for layer,wait in selected.items():
                span=wait['wait'];overlap=sum(v['overlapMilliseconds'] for v in wait['serverGcOverlaps'])
                lines.append(f"| {wait['pid']}/{wait['tid']} | {span['milliseconds']:.4f} | {span['readyMilliseconds'] if span['readyMilliseconds'] is not None else '缺失'} | {layer} | {len(wait['requests'])} | {overlap:.4f} |")
            for layer,wait in selected.items():
                span=wait['wait']
                frames=(wait['symbolStack'] or wait['stack'] or {}).get('frames',[])
                methods=[v['method'] for v in reversed(frames) if v['method'] and any(k in v['method'] for k in ['BotService.','BotDiagnostics.','Server.Bots.','GameplayTests.','RareDisable','ThreadNative::Sleep','Thread::UserSleep','CLREventBase::WaitEx','WaitHandleNative','Thread::DoAppropriateWait','NtWait'])]
                lines += ['',f"代表栈 `{layer}`：`{' → '.join(methods)}`。QPC切出／Ready／切入：`{span['outQpc']} / {span['readyQpc']} / {span['inQpc']}`。",'']
            for chain in run['longRequestChains']:
                request=chain['request']
                lines += [f"慢请求 `{request['id']}`，{request['operation']}，{request['milliseconds']:.4f}ms，终态 `{request['endStage']}/{request['result']}`。QPC关联链如下（同一10MHz时钟）：",'',
                    '| QPC | PID | 阶段 | 结果 |','| --- | --- | --- | --- |']
                for event in chain['events']:
                    lines.append(f"| {event['qpc']} | {event['pid']} | {event['stage']} | {event.get('detail') or ''} |")
                lines += ['']
    lines += ['## 当前结论与未闭环项','',
        '已解析的约2秒BotService等待包含Program.Main → WaitHandleNative::CorWaitOneNative，且同段无该主线程进行中的HTTP请求。冻结源码Program.cs的主循环末尾调用Quit.WaitOne(GameplayCadence.Delay(...))，GameplayDispatch.cs给无租约／无待启动任务或失败退避分支返回2000ms及以上；因此这些段属于既有主循环节拍／退避路径。单凭WaitReason=UserRequest无法作此区分。该结果不解释历史20秒空档。','',
        '完整功能首轮Server的一段1448.6532ms CLR暂停与主线程1448.5554ms离CPU相符，栈包含RareDisablePreemptiveGC、BotRuntimeTrace.Event和BotGateway.Pump。同期服务主线程在SendCore／socket路径等待1086.9295ms，请求232831038022441da0ea4094a67de4b1在服务端恢复后收到并执行，最终返回Ok。此处同步运行时、调度、请求及原生栈共同解释本次短暂停；栈停在诊断入口不证明诊断锁或业务锁造成GC。','',
        '随后两轮完整功能还观察到1600.0414ms、1195.9027ms及855.2799ms的Server GC暂停。主线程分别离CPU1584.7506ms、1180.7929ms及839.4971ms，栈虽经过ThreadNative::Sleep／Thread::UserSleep，实际阻塞入口仍是Thread::RareDisablePreemptiveGC → CLREventBase::WaitEx → NtWaitForSingleObject，不能把这些长段当作夹具主动Sleep相同时长。前两段对应的Command请求分别1603.4822ms／1198.8715ms，最终Ok；同线程socket离CPU1602.7351ms／1198.0214ms，均覆盖完整Server GC暂停。','',
        '历史activate超时的6981ms同步执行（其中commit+backup日志为6978ms）与客户端13730ms离CPU，以及更早plan-start／restart的20秒失败和14～55秒空档，不能由本轮通过或短GC倒推同因。本轮未形成可复现的生产代码缺陷，未据此改GC、异步化持久化、放宽超时或改变Unknown重放。历史原件保留，T20.4与T20继续未完成，B不整体放行。','',
        '下一步闭环仍要求原失败窗口的同步等待栈；若主要段再次位于持久化，则把文件I/O／硬缺页与具体等待入口关联。若再次位于GC，则按已建立的CLR边界及GC线程调度分解。若持续不能复现，只能保留实际尝试与未解释风险，不能把诊断通过写成根因修复。','',
        '离线复核入口：`python -X utf8 tools/analysis/summarize_dummy_player_t20_wait_stacks.py --manifest <每次原清单> --recovery <恢复清单> --symbols <每次符号清单> --check`。所有摘要、缺失边界、校准栈及完整等待列表见[evidence/t20.4-wait-stack-investigation.json](evidence/t20.4-wait-stack-investigation.json)。','']
    command=['python','-X','utf8','tools/analysis/summarize_dummy_player_t20_wait_stacks.py']
    for attempt in data['attempts']:command += ['--manifest',attempt['manifest'].replace('\\','/')]
    for export in data['offlineExports']:
        kind=capture.read(ROOT/export['manifest'])['kind']
        command += ['--recovery' if kind=='T20.4-offline-wait-decode-recovery' else '--symbols',export['manifest'].replace('\\','/')]
    lines += ['完整只读复核命令：','','```powershell',' '.join(command+['--check']),'```','']
    return '\n'.join(lines)

def main():
    p=argparse.ArgumentParser(description=__doc__);p.add_argument('--manifest',type=Path,action='append',required=True);p.add_argument('--recovery',type=Path,action='append',default=[]);p.add_argument('--symbols',type=Path,action='append',default=[]);p.add_argument('--check',action='store_true');a=p.parse_args()
    data=summarize(a.manifest,a.recovery,a.symbols);out=ROOT/'docs/design/evidence/t20.4-wait-stack-investigation.json';report=ROOT/'docs/design/dummy-player-t20.4-wait-stack-investigation.md'
    if a.check:
        assert capture.read(out)==data
        assert report.read_text(encoding='utf8')==markdown(data)
        print('PASS: frozen stack evidence and report match')
    else:
        assert not out.exists() and not report.exists(), 'Refusing overwrite'
        shared.write(out,data);report.write_text(markdown(data),encoding='utf8')
    return 0
if __name__=='__main__':raise SystemExit(main())
