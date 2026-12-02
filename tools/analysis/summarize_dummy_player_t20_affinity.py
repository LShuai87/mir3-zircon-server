#!/usr/bin/env python3
"""Offline, deterministic verification of the fixed T20.4 affinity comparison."""
from __future__ import annotations
import argparse
from datetime import datetime
import json
from pathlib import Path
import re
import investigate_dummy_player_t20_etw as capture
import investigate_dummy_player_t20_startup as shared
import summarize_dummy_player_t20_etw as etw
import summarize_dummy_player_t20_passive as passive
from summarize_dummy_player_t20_startup_etw import PHASES, overlap

ROOT = shared.ROOT

def affinity_summary(directory, events, pauses):
    samples = passive.rows(directory/'snapshots.jsonl')
    assert samples[0]['stage'] == 'ready' and samples[0]['readOnly']
    assert samples[-1]['stage'] == 'target-exited'
    assert not [s for s in samples if s['stage'] in ['observer-error','watchdog']]
    errors = [s for s in samples if s['stage']=='sample-error']
    snapshots = [s for s in samples if s['stage']=='affinity' and s['role']=='Server']
    assert snapshots
    lookup = {}
    failures = []
    for sample in snapshots:
        assert sample['endQpc'] >= sample['beginQpc']
        for thread in sample['threads']:
            if not thread.get('groupOk') or not thread.get('idealOk') or not thread.get('selectedCpuSetsOk'):
                failures.append({'beginQpc':sample['beginQpc'],'thread':thread})
            if thread.get('groupOk'):
                lookup.setdefault(thread['tid'],[]).append({'beginQpc':sample['beginQpc'],'endQpc':sample['endQpc'],**thread})
    workers = sorted({tid for pause in pauses for tid in pause['heapThreads']})
    summaries = []
    for tid in workers:
        own = lookup.get(tid,[])
        summaries.append({'tid':tid,'samples':len(own),
                          'affinityMasks':sorted({s['affinityMask'] for s in own}),
                          'groups':sorted({s['group'] for s in own}),
                          'selectedCpuSets':sorted({tuple(s['selectedCpuSets']) for s in own}),
                          'relativePriorities':sorted({s['relativePriority'] for s in own}),
                          'firstSampleQpc':min((s['beginQpc'] for s in own),default=None),
                          'lastSampleQpc':max((s['endQpc'] for s in own),default=None)})
    externals = [s for s in samples if s['stage']=='external-observation']
    def pin(mask): return mask>0 and mask&(mask-1)==0
    return {'serverSamples':len(snapshots),'sampleErrors':errors,'apiOrThreadErrors':failures,
            'maximumObserverGapMilliseconds':max(s.get('gapMilliseconds',0) for s in samples),
            'processAffinityMasks':sorted({s['processAffinityMask'] for s in snapshots}),
            'allObservedThreads':[{'tid':tid,'samples':len(own),'affinityMasks':sorted({s['affinityMask'] for s in own})} for tid,own in sorted(lookup.items())],
            'singleCpuThreadsObserved':sum(all(pin(s['affinityMask']) for s in own) for own in lookup.values()),
            'workers':summaries, 'workersObserved':sum(bool(s['samples']) for s in summaries),
            'workersOnlySingleCpuMasks':sum(bool(s['samples']) and all(pin(mask) for mask in s['affinityMasks']) for s in summaries),
            'workersOnlyFullProcessMasks':sum(bool(s['samples']) and set(s['affinityMasks'])==set(v['processAffinityMask'] for v in snapshots) for s in summaries),
            'externalObservations':externals,
            'readOnly':True,'threadSuspension':False,'dumps':False}, lookup

def union_intervals(intervals):
    result = []
    for begin, end in sorted(intervals):
        if end <= begin: continue
        if result and begin <= result[-1][1]: result[-1][1] = max(result[-1][1], end)
        else: result.append([begin, end])
    return result


def thread_window(events, pid, tid, begin, end):
    """Clip waits and union disk/pagefault intervals without double counting."""
    assert begin < end
    def clip(a, b): return max(0, min(end, b) - max(begin, a))
    spans = [s for s in capture.intervals(events, tid) if clip(s['outQpc'], s['inQpc'])]
    assert spans
    assert all(s['outQpc'] <= s['readyQpc'] <= s['inQpc'] for s in spans if s['readyQpc'] is not None)
    assert all(a['inQpc'] <= b['outQpc'] for a,b in zip(spans,spans[1:]))
    io = []
    for event in events:
        if event['pid'] != pid or event['tid'] != tid or event['name'] not in ('DiskIO/Read','DiskIO/Write','Memory/HardFault'): continue
        a = event['qpc'] - round(float(event['payload']['ElapsedTimeMSec'])*10000)
        b = event['qpc']
        if clip(a,b): io.append({'beginQpc':a,'endQpc':b,'overlapMilliseconds':clip(a,b)/10000,'event':event})
    merged = union_intervals((max(begin,v['beginQpc']),min(end,v['endQpc'])) for v in io)
    off = sum(clip(s['outQpc'],s['inQpc']) for s in spans)
    ready = sum(clip(s['readyQpc'],s['inQpc']) for s in spans if s['readyQpc'] is not None)
    unknown = sum(clip(s['outQpc'],s['inQpc']) for s in spans if s['readyQpc'] is None)
    return {'pid':pid,'nativeThreadId':tid,'beginQpc':begin,'endQpc':end,
            'milliseconds':(end-begin)/10000,'offCpuMilliseconds':off/10000,
            'waitBeforeReadyMilliseconds':(off-ready-unknown)/10000,'readyMilliseconds':ready/10000,
            'unclassifiedOffCpuMilliseconds':unknown/10000,
            'onCpuMilliseconds':(end-begin-off)/10000,
            'ioUnionMilliseconds':sum(b-a for a,b in merged)/10000,
            'ioUnionIntervals':merged,'ioEvents':io,'offCpuIntervals':spans,
            'ioOverlapIsNotStackProof':True}


def timeout_cause(directory, run, events, traces, main_tid, service):
    failed = [p for p in run['phases'] if not p['passed']]
    if not failed: return None
    assert len(failed)==1
    phase = failed[0]
    starts = [e for e in events if e['pid']==service and e['name']=='Thread/Start']
    assert starts[0]['payload']['ParentThreadID']==str(main_tid)
    assert starts[0]['payload']['ParentProcessID']==str(run['run']['pid'])
    service_tid = starts[0]['tid']
    errors = [e for e in traces if e['stage']=='client-error' and phase['beginQpc']<=e['qpc']<=phase['endQpc']]
    assert len(errors)==1
    error = errors[0]
    chain = [e for e in traces if e.get('id')==error['id']]
    def one(stage):
        found = [e for e in chain if e['stage']==stage]
        assert len(found)==1, (stage,found)
        return found[0]
    req, headers = [one(s) for s in ('client-begin','client-response-headers')]
    execute_begin, execute_end = [one(s) for s in ('gateway-execute-begin','gateway-execute-end')]
    expired, sent = [one(s) for s in ('gateway-expired','gateway-send-end')]
    assert error['operation']=='ActivateConfiguration' and error['thread']==headers['thread']==1
    assert execute_begin['thread']==execute_end['thread']==1
    assert req['qpc']<execute_begin['qpc']<expired['qpc']<sent['qpc']<execute_end['qpc']<headers['qpc']<error['qpc']<phase['endQpc']
    assert expired['detail']=='Unknown' and not [e for e in chain if e['stage']=='client-end']
    windows = {
        'serverExecute':thread_window(events,run['run']['pid'],main_tid,execute_begin['qpc'],execute_end['qpc']),
        'clientRequest':thread_window(events,service,service_tid,req['qpc'],error['qpc']),
        'clientAfterServerSend':thread_window(events,service,service_tid,sent['qpc'],headers['qpc']),
        'clientAfterHeaders':thread_window(events,service,service_tid,headers['qpc'],error['qpc'])}
    console = (directory/run['run']['id']/'console.txt').read_text(encoding='utf-8-sig')
    logs = [line for line in console.splitlines() if 'Bot checkpoint:' in line or 'Bot gateway slow operation:' in line]
    assert any('commit+backup=6978ms' in line for line in logs)
    assert any('ActivateConfiguration/ 6981ms' in line for line in logs)
    assert not [e for e in events if e['pid'] in (service,run['run']['pid']) and e['name']=='GC/Start']
    assert not [p for v in run['processes'] for p in v['gcPauses'] if overlap(p,phase)]
    return {'failedPhase':phase,'requestId':error['id'],'requestStages':chain,
            'serviceMainThreadStart':starts[0],'windows':windows,'checkpointConsoleLines':logs,
            'gcCollectionsInEitherProcess':0,'gcOverlapWithFailedPhaseMilliseconds':0,
            'unknownSentBeforeCheckpointCompleted':True,'clientConfirmedResponse':False,
            'sessionIdentityLossProved':False,'isHistoricalPlanRestartPhase':False,
            'conclusion':'Natural activate Until timeout: synchronous checkpoint and client OS IO/page-fault waits; no in-window GC pause. Kernel wait stacks and storage latency cause were not captured.'}


def analyze_run(directory, run):
    own = directory/run['id']
    slot = directory/run['capture']
    cap = etw.read(slot/'capture.json')
    decode = etw.read(slot/'decode.json')
    assert cap['error'] is None and not cap['timedOut']
    assert decode['eventsLost']==0 and decode['qpcFrequency']==10000000
    events = sorted(etw.rows(slot/'events.jsonl'),key=lambda e:e['qpc'])
    assert len(events)==decode['count']
    assert (events[0]['qpc'],events[-1]['qpc'])==(decode['firstQpc'],decode['lastQpc'])
    console = (own/'console.txt').read_text(encoding='utf-8-sig')
    service = int(re.search(r'^STARTUP SERVICE PID: (\d+)$',console,re.M).group(1))
    assert set(decode['targets'])=={run['pid'],service}
    phases = etw.read(own/'startup-phases.json')
    assert phases['qpcFrequency']==10000000 and phases['passed']==(run['exitCode']==0)
    waits = phases['phases']
    assert [p['phase'] for p in waits]==PHASES[:len(waits)]
    assert all(p['passed'] for p in waits[:-1])
    assert all(abs(p['elapsedMilliseconds']-etw.ms(p['beginQpc'],p['endQpc']))<0.00001 for p in waits)
    assert all(a['endQpc']<=b['beginQpc'] for a,b in zip(waits,waits[1:]))
    if phases['passed']: assert len(waits)==len(PHASES) and all(p['passed'] for p in waits)
    processes = []
    for pid in decode['targets']:
        target = [e for e in events if e['pid']==pid]
        begin = [e for e in target if e['name']=='Process/Start']
        end = [e for e in target if e['name']=='Process/Stop']
        runtime = [e for e in target if e['name']=='Runtime/Start']
        assert len(begin)==len(end)==len(runtime)==1,('Incomplete target lifetime',pid)
        assert cap['beginQpc']<=begin[0]['qpc']<end[0]['qpc']<=cap['endQpc']
        summary,_ = passive.runtime_summary(own,pid)
        assert summary['inputIntegrity']['complete']
        assert begin[0]['qpc']<=summary['firstRecordedQpc']<=summary['lastRecordedQpc']<=end[0]['qpc']
        pauses = etw.gc_pauses(events,pid)
        processes.append({'pid':pid,'isServer':pid==run['pid'],'lifetimeEvents':begin+end,
                          'runtimeStart':runtime[0],'runtime':summary,'gcPauses':pauses,
                          'gcCollectionStarts':sum(e['name']=='GC/Start' for e in target)})
    server = next(p for p in processes if p['isServer'])
    assert server['runtime']['serverGC']
    live = etw.read(own/'live-events.json')
    assert live['qpcFrequency']==10000000
    assert live['events'][0]['label']=='live-ready' and live['events'][-1]['label']=='complete'
    mainids = {e['nativeThreadId'] for e in live['events']}
    assert len(mainids)==1
    tid = next(iter(mainids))
    spans = capture.intervals(events,tid)
    traces = []
    for path in sorted((own/'runtime-trace').glob('*.jsonl')):
        records,integrity = passive.runtime_rows(path)
        assert integrity['complete']
        traces.extend(records)
    traces.sort(key=lambda e:e['qpc'])
    requests = []
    for error in [e for e in traces if e['stage']=='client-error']:
        group = [e for e in traces if e.get('id')==error['id']]
        begins = [e for e in group if e['stage']=='client-begin']
        assert len(begins)==1
        requests.append({'id':error['id'],'operation':error['operation'],'detail':error['detail'],
                         'beginQpc':begins[0]['qpc'],'endQpc':error['qpc'],
                         'milliseconds':etw.ms(begins[0]['qpc'],error['qpc']),'stages':group})
    affinity,lookup = affinity_summary(own,events,server['gcPauses'])
    long_pauses = []
    for pause in server['gcPauses']:
        if pause['milliseconds']<1000: continue
        matched = [{**s,'overlapMilliseconds':overlap(pause,{'beginQpc':s['outQpc'],'endQpc':s['inQpc']})} for s in spans]
        matched = [s for s in matched if s['overlapMilliseconds']>0]
        delays = etw.worker_delays(events,pause)
        for delay in delays:
            delay['affinitySamplesDuringReady'] = [s for s in lookup.get(delay['tid'],[]) if delay['readyQpc']<=s['beginQpc']<=s['endQpc']<=delay['inQpc']]
        long_pauses.append({'pause':pause,'mainThreadInterval':max(matched,key=lambda s:s['overlapMilliseconds']) if matched else None,
                            'mainThreadOffCpuOverlapMilliseconds':sum(s['overlapMilliseconds'] for s in matched),
                            'startupPhases':[{**p,'pauseOverlapMilliseconds':overlap(pause,p)} for p in waits if overlap(pause,p)],
                            'failedRequests':[{**r,'pauseOverlapMilliseconds':overlap(pause,r)} for r in requests if overlap(pause,r)],
                            'workerReadyDelays':delays})
    config = (own/'configs/bin/Server.exe.config').read_text(encoding='utf-8-sig')
    assert ('<GCNoAffinitize enabled="true"/>' in config)==run['noAffinitize']
    logs = [line for path in own.glob('service-*.log') for line in path.read_text(encoding='utf-8-sig').splitlines() if 'NotConnected:' in line or 'Session lost:' in line]
    passed = re.search(r'PASS: T20.4 startup diagnostic (\d+) assertions',console)
    assert bool(passed)==(run['exitCode']==0)
    assert run['observerExitCode']==0 and not run['watchdogExpired'] and not run.get('harnessError')
    assert not list(own.glob('*.dmp'))
    result = {'run':run,'mainNativeThreadId':tid,'servicePid':service,'processes':processes,'phases':waits,
            'passed':phases['passed'],'assertionsPassed':int(passed.group(1)) if passed else None,
            'failure':passive.failure(own) if run['exitCode'] else None,'connectionMessages':logs,
            'failedRequests':requests,'longPauses':long_pauses,'eventsLost':decode['eventsLost'],
            'maximumServerGcPauseMilliseconds':max((p['milliseconds'] for p in server['gcPauses']),default=0),
            'affinity':affinity,'longestMainOffCpu':sorted(spans,key=lambda s:s['milliseconds'],reverse=True)[:5]}
    result['timeoutCause'] = timeout_cause(directory,result,events,traces,tid,service)
    return result

def summarize(path):
    directory = path.parent
    manifest = etw.read(path)
    assert manifest['kind']=='T20.4-affinity-startup-comparison'
    assert manifest['status'] in ('captured-awaiting-causal-analysis','incomplete')
    assert len(manifest['matrixDeclaredBeforeExecution']) == 6
    assert 0 < len(manifest['runs']) <= 6
    assert [r['id'] for r in manifest['runs']] == [c['id'] for c in manifest['matrixDeclaredBeforeExecution'][:len(manifest['runs'])]]
    if manifest['status']=='incomplete':
        assert manifest.get('error') and len(manifest['runs']) < 6
        assert all(not (directory/c['capture']/'ready.json').exists() for c in manifest['matrixDeclaredBeforeExecution'][len(manifest['runs']):])
    assert manifest['matrixDeclaredBeforeBuild']==[{k:v for k,v in cell.items() if k not in {'captureResult','decodeResult'}} for cell in manifest['matrixDeclaredBeforeExecution']]
    etw.verify_frozen(directory,manifest)
    metas = [etw.read(p) for p in sorted((directory/'calibration').glob('calibration-*.json'))]
    calibration = capture.verify_calibration(directory/'calibration',metas)
    assert calibration==manifest['calibrationVerified']
    runs = [analyze_run(directory,run) for run in manifest['runs']]
    last_cell = manifest['matrixDeclaredBeforeExecution'][len(runs)-1]
    last_decode = last_cell['decodeResult']
    decode_seconds = (datetime.fromisoformat(last_decode['endUtc'])-datetime.fromisoformat(last_decode['startUtc'])).total_seconds()
    collector = directory/'generated-sources/EtwTool.cs'
    collector_lines = collector.read_text(encoding='utf-8-sig').splitlines()
    timeout_lines = [i for i,line in enumerate(collector_lines,1) if 'clock.Elapsed.TotalSeconds < 120' in line]
    assert len(timeout_lines)==1
    scheduling = {'lastCompletedDecode':last_decode,'lastCompletedDecodeSeconds':decode_seconds,
                  'authorizationWaitSeconds':120,'collectorSource':str(collector.relative_to(ROOT)),
                  'collectorSourceDigest':shared.digest(collector),'authorizationWaitLine':timeout_lines[0],
                  'unstartedCaptureReadyAbsent':all(not (directory/c['capture']/'ready.json').exists() for c in manifest['matrixDeclaredBeforeExecution'][len(runs):]),
                  'collectorExitCodeRecorded':False,
                  'conclusion':'Decode duration exceeds the collector authorization window and is consistent with absent sixth readiness; collector exit code was not recorded.'}
    code = []
    for rel,needle in [('Server/Envir/SEnvir.cs','internal static bool BotCheckpoint()'),('Library/MirDB/Session.cs','public void Commit()'),('Server/Bots/BotManagement.cs','case \"ActivateConfiguration\":'),('Server/Bots/BotGateway.cs','await Task.WhenAny(work.Done.Task, Task.Delay(2100))'),('BotService/Program.cs','var activated = Send(request);'),('BotService/Program.cs','try { response = http.GetResponse(); }')]:
        frozen = directory/'executed-sources'/rel
        lines = frozen.read_text(encoding='utf-8-sig').splitlines()
        hits = [i for i,line in enumerate(lines,1) if needle in line]
        assert len(hits)==1,(rel,needle,hits)
        code.append({'path':str(frozen.relative_to(ROOT)),**shared.digest(frozen),'line':hits[0],'match':needle})
    return {'schemaVersion':1,'kind':'T20.4-affinity-comparison-summary',
            'manifest':str(path.relative_to(ROOT)),'manifestDigest':shared.digest(path),
            'analyzerDigest':shared.digest(Path(__file__)),'calibration':calibration,'predeclaredAttempts':6,
            'sourceEvidence':code,'captureScheduling':scheduling,'completedAttempts':len(runs),'captureStatus':manifest['status'],'captureError':manifest.get('error'),
            'unstartedAttempts':manifest['matrixDeclaredBeforeExecution'][len(runs):],
            'originalUntilMilliseconds':manifest['originalUntilMilliseconds'],'runs':runs,
            'untilTimeoutSymptomReproduced':any(r['failure'] and r['failure']['isUntilTimeout'] for r in runs),
            'historicalStartupRestartCauseProved':False,'causalClosure':False,
            'newActivateTimeoutWaitLayerLocated':any(r['timeoutCause'] is not None for r in runs),
            'gcNoAffinitizeFixValidated':False,'matrixCompleted':len(runs)==6,
            'productionBehaviorOrConfigurationChanged':False,'t205Executed':False,
            'limitations':manifest['limitations']}

def markdown(data):
    out = ['# T20.4 线程亲和性、直连对照与 activate 超时取证', '',
           '日期：2026-11-18。预登记六轮，实际启动五轮：四轮通过，一轮在 activate 阶段触发原 20000ms Until 超时，第六轮未启动。矩阵状态 incomplete，不能作为完整的三组配对实验。', '',
           '本次把新复现的主要空档定位到同步检查点提交，以及客户端 OS I/O／硬缺页等待；Server 没有出现实际 GC 收集。历史 plan-start／restart 的 20 秒失败是否同因仍未证明，T20.4 保持未完成。', '',
           f"原始清单：`{data['manifest']}`。原 20 秒 Until、24×24 地图、导航预算和功能断言保持原值；默认 GC 代理、默认 GC 直连、临时 GCNoAffinitize 代理各计划两轮，第二组逆序。仅采集器提升权限，Server 与 BotService 保持普通权限。人工 GC、350ms Sleep 和锁等待在真实 x64／x86 CLR 校准通过。", '',
           '## 实际运行与证据完整性', '',
           '| 轮次 | 退出码 | 墙钟秒 | activate ms | 初次计划启动 ms | 计划重启 ms | 显式重启 ms | 最长 Server CLR 暂停 ms |',
           '| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |']
    for r in data['runs']:
        phases = {p['phase']:p['elapsedMilliseconds'] for p in r['phases']}
        def value(key): return f'{phases[key]:.4f}' if key in phases else '未到达'
        out.append(f"| {r['run']['id']} | {r['run']['exitCode']} | {r['run']['wallMilliseconds']/1000:.3f} | {value('activate')} | {value('initial-plan-start')} | {value('plan-restart')} | {value('explicit-run-after-stop-all')} | {r['maximumServerGcPauseMilliseconds']:.4f} |")
    for r in data['unstartedAttempts']:
        out.append(f"| {r['id']} | 未启动 | — | — | — | — | — | — |")
    out += ['', '五次实际运行的双进程生命周期、runtime 日志首尾和阶段记录均完整，ETW 丢失事件均为 0。失败轮保留控制台、阶段 QPC、请求关联 ID、线程调度、I/O／硬缺页、线程亲和性、冻结源码／包及摘要。四次通过不抵消第五次失败。', '',
            f"采集错误：`{data['captureError']}`。原执行器在各轮间离线解码 ETL；第五轮解码耗时 120.35 秒，超过采集器等待下一轮授权的 120 秒期限，与随后没有 game-06/ready.json 的记录吻合，第六轮没有目标进程。未留采集器退出码，因此不把推定的退出码写作实测值；结构化证据保留解码起止时间及冻结采集器的超时条件行。未启动不记为游戏失败或通过。", '',
            '后续执行器已将离线解码移到全部采集结束之后，并检查解码退出码及服务 PID；该调整仅修正取证编排，未用于重跑本矩阵。已执行脚本的冻结副本与 incomplete 清单保持原样。', '',
            '## 新复现的 20 秒超时', '']
    failed = [r for r in data['runs'] if r['timeoutCause']]
    for r in failed:
        c = r['timeoutCause']
        phase = c['failedPhase']
        out += [f"轮次 `{r['run']['id']}`，Server PID {r['run']['pid']}／主线程 {r['mainNativeThreadId']}，BotService PID {r['servicePid']}／主线程 {c['serviceMainThreadStart']['tid']}。服务主线程的 ETW Thread/Start 父进程／线程与 Server 启动调用对应，运行时记录确认客户端与服务端执行均为 managed thread 1。", '',
                f"原 Until 在 `{phase['phase']}` 阶段耗时 {phase['elapsedMilliseconds']:.4f}ms 后失败；异常为 `Timeout: activate`。后续计划启动、计划重启与 stop-all 后显式重启均未到达。关联请求 `{c['requestId']}` 为 ActivateConfiguration。", '',
                '| 事件 | 相对 activate 阶段开始 ms | 说明 |', '| --- | ---: | --- |']
        notes = {'gateway-expired':'已被主线程认领，超过 2100ms 后返回 Unknown',
                 'gateway-send-end':'服务端发送 API 完成，不证明客户端已收到',
                 'gateway-execute-end':'同步检查点结束后执行返回',
                 'client-response-headers':'GetResponse API 返回的记录点，不是线上首包时间',
                 'client-error':'RequestCanceled，未完成响应确认'}
        for e in c['requestStages']:
            out.append(f"| {e['stage']} | {(e['qpc']-phase['beginQpc'])/10000:.4f} | {notes.get(e['stage'],'')} |")
        out.append(f"| Until 失败 | {phase['elapsedMilliseconds']:.4f} | 原超时阈值未改 |")
        out += ['', '控制台检查点及慢操作原行：', '', '```text', *c['checkpointConsoleLines'], '```', '',
                '| 同步窗口 | 墙钟 ms | 主线程离 CPU ms | 已知 Ready 前等待 ms | Ready 后延迟 ms | 未知等待／Ready 划分 ms | CPU 上 ms | DiskIO／HardFault 区间并集 ms |',
                '| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |']
        for name,w in c['windows'].items():
            out.append(f"| {name} | {w['milliseconds']:.4f} | {w['offCpuMilliseconds']:.4f} | {w['waitBeforeReadyMilliseconds']:.4f} | {w['readyMilliseconds']:.4f} | {w['unclassifiedOffCpuMilliseconds']:.4f} | {w['onCpuMilliseconds']:.4f} | {w['ioUnionMilliseconds']:.4f} |")
        out += ['', '区间按同一 QPC 时钟裁剪；DiskIO 与同一次硬缺页可重叠，表中取并集，不把二者相加。结构化证据保留全部匹配事件与上下文切换区间，可复核区间起止和缺失 Ready 的部分。', '',
                'Server Execute 共约 6981ms，checkpoint 日志的 commit+backup 为 6978ms。主线程约 6971ms 离 CPU，Ready 后延迟只有约 0.27ms；其中约 1712ms 与同线程 DiskIO／HardFault 直接重叠，写路径包括 Database/Users.db。其余等待缺少原生栈，不能把全部 6978ms 都归为磁盘写入。最长一次等待约 2675ms，记录 WaitReason 数值 27，未找到可直接匹配的 I/O。', '',
                '服务端发送完成到 GetResponse 返回间隔约 13857ms，客户端主线程约 13731ms 离 CPU，约 10963ms 与读取／硬缺页区间重叠。单次约 1107ms 硬缺页还与对应读请求及离 CPU 区间吻合；GetResponse 返回后到 RequestCanceled 的约 1196ms 也几乎全部有 I/O／硬缺页区间覆盖。缺少文件名的事件不能据此认定具体模块、杀毒软件或底层存储故障原因。', '',
                '本轮两进程均没有 GC/Start，失败阶段没有 CLR 暂停重叠，因而这一次失败不能归因于 GC。日志为 NotConnected: RequestCanceled，并明确保留注册／会话身份，没有 Session lost 记录。Unknown 已发送不代表客户端收到或激活已确认；不应重放结果不确定的状态变更指令。', '']
    out += ['## 同步调用链与冻结源码', '',
            '以下位置取自实际执行构建的冻结源码，每个位置及文件 SHA-256 均由分析器核验：', '']
    for item in data['sourceEvidence']:
        out.append(f"- `{item['path']}:{item['line']}`：`{item['match']}`。")
    out += ['', 'ActivateConfiguration 校验配置并更新候选对象后，在 Server 主线程同步执行 checkpoint；BotCheckpoint 调用 Session.Save(false) 与 Session.Commit()，Commit 继续保存系统／用户数据、备份和文件替换。成功提交后 coordinator 才返回 Ok。网关等待 2100ms 后，对已经认领的未完成工作返回 Unknown；BotService 仅在取得 Ok 且 digest 匹配后更新本地活动配置。客户端 HTTP 的 4000ms 配置不是操作系统挂起／缺页下整个调用耗时的严格上界。', '',
            '现有证据未证明某段锁实现错误、持久化语义错误或可以安全异步提交。修改持久化顺序或重放 Unknown 会改变状态与资产一致性，不能作为这轮定因的最小修复。', '',
            '## 线程亲和性观察与候选配置边界', '',
            '进程外探针每 100ms 查询 GetThreadGroupAffinity、GetThreadIdealProcessorEx、GetThreadSelectedCpuSets 及优先级；不暂停线程、不抓转储、不修改调度。下表的单 CPU 线程仅表示抽样掩码，不能凭掩码认定其为 GC 工作线程。GC 线程身份需要同一轮 ETW GC/Join；本次 Server 没有实际收集，身份观测数均为 0。', '',
            '| 轮次 | Server 抽样数 | 仅观测到单 CPU 掩码的线程数 | 以 GC/Join 识别的工作线程数 | API／线程读取错误数 | 最大观察器间隔 ms |',
            '| --- | ---: | ---: | ---: | ---: | ---: |']
    for r in data['runs']:
        a = r['affinity']
        out.append(f"| {r['run']['id']} | {a['serverSamples']} | {a['singleCpuThreadsObserved']} | {a['workersObserved']} | {len(a['apiOrThreadErrors'])+len(a['sampleErrors'])} | {a['maximumObserverGapMilliseconds']:.4f} |")
    out += ['', '五轮 Server 均没有 GC/Start；表中的极短 Server CLR 暂停出现在进程关闭阶段。前四轮 BotService 各有 2 次 GC/Start，失败轮两进程均无 GC/Start；不能将 Server 无收集扩大为整个矩阵双进程无收集。两个临时 GCNoAffinitize 样本通过没有覆盖实际 GC 失败条件，默认配置也有通过样本，且矩阵少一轮，不能计算配置修复收益。历史 Zed 高优先级占用、历史 GC Ready 延迟与本轮掩码不可拼成同一次完整因果事件。', '',
            '## 验收状态与下一步', '',
            '本次复现原 20 秒 Until 机制，主要等待层有同期证据，但失败位于 activate。历史初次计划启动／重启的 20 秒超时及既有 14～55 秒空档仍未逐段对应；本次不回填历史同因结论。T20.4、T20 保持未完成，B 不整体放行。', '',
            '继续取证需针对原 plan-start／restart 失败阶段补同次 CLR、调度与有界原生等待栈；对同步提交的剩余等待，需同时保留文件／存储延迟证据才能进一步定因。若比较 GCNoAffinitize，须有实际可比收集和同次 GC 线程运行资格，空收集窗口的通过不满足条件。既定失败与 incomplete 矩阵保留，不追加重试来筛选通过样本。', '',
            '本次只执行 T20.4 启动专项，未执行 T20.5 容量、部署、真实资产或长稳验收。生产行为与 GC 配置未新增修改，原地图、导航预算、容量门槛及 canonical 容量结果保持原样。', '',
            '离线复核与清理观察分别保存于 `evidence/t20.4-affinity-verification.json`、`evidence/t20.4-affinity-cleanup-observation.json`；离线通过只表示证据及生成文档可复核。']
    return '\n'.join(out)+'\n'

def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--manifest',type=Path,required=True)
    parser.add_argument('--check',action='store_true')
    args = parser.parse_args()
    data = summarize(args.manifest.resolve())
    dest = ROOT/'docs/design/evidence/t20.4-affinity-investigation.json'
    report = ROOT/'docs/design/dummy-player-t20.4-affinity-investigation.md'
    if args.check:
        assert etw.read(dest)==data
        assert report.read_text(encoding='utf8')==markdown(data)
        print('VERIFIED affinity evidence and deterministic report',flush=True)
    else:
        assert not dest.exists() and not report.exists(), 'Use new output names; retain existing reports'
        rendered = markdown(data)
        shared.write(dest,data)
        report.write_text(rendered,encoding='utf8')
        print('WROTE '+str(report),flush=True)

if __name__=='__main__': main()
