#!/usr/bin/env python3
"""Offline verification of full-functional conditional snapshot evidence."""
from __future__ import annotations
import argparse
import json
from pathlib import Path
import re
import investigate_dummy_player_t20_startup as shared

ROOT=shared.ROOT
DEFAULT=ROOT/'docs/design/evidence/t20.4-functional-snapshot-investigation.json'
def read(p):return json.loads(p.read_text(encoding='utf-8-sig'))
def rows(p):return [json.loads(l) for l in p.read_text(encoding='utf-8-sig').splitlines() if l.strip()]
def ms(a,b,f):return (b-a)*1000/f

def captures(directory):
    events=rows(directory/'snapshots.jsonl');ready=events[0]
    assert ready['stage']=='ready' and ready['preLiveTriggerMilliseconds']==2000 and ready['longWaitTriggerMilliseconds']==16000 and ready['maximumDumps']==2
    begins=[e for e in events if e['stage']=='capture-begin'];ends=[e for e in events if e['stage']=='capture-end']
    assert len(begins)==len(ends)<=2
    result=[]
    for a,b in zip(begins,ends):
        assert a['capture']==b['capture'] and b['ok'] and b['win32Error']==0
        p=directory/a['dump'];assert p.name==a['dump']
        with p.open('rb') as stream:assert stream.read(4)==b'MDMP'
        stack=read(p.with_suffix('.stacks.json'))
        threads=[t for r in stack['runtimes'] for t in r['threads']]
        tid=a['trigger']['ThreadId'];main=next((t for t in threads if t['osThreadId']==tid),None)
        result.append({'dump':a['dump'],'trigger':a['trigger'],'ageMilliseconds':a['ageMilliseconds'],'captureMilliseconds':b['elapsedMilliseconds'],'beginQpc':a['qpc'],'endQpc':b['qpc'],'postCaptureLive':b['postCaptureLive'],'mainThread':main,'allManagedThreads':threads})
    return {'terminalStage':events[-1]['stage'],'captures':result,'maximumObserverSampleGapMilliseconds':max((e['gapMilliseconds'] for e in events if e['stage']=='sample'),default=0)}

def summarize(manifest_path):
    m=read(manifest_path);d=manifest_path.parent
    assert m['kind']=='T20.4-full-functional-conditional-snapshot' and m['status'] in ['finished','stopped-on-failure']
    assert m['sourcesUnchangedThroughoutMatrix']
    for rel,value in m['sourceFiles'].items():assert shared.digest(d/'executed-sources'/rel)==value,rel
    for rel,value in m['artifactDigests'].items():assert shared.digest(d/rel)==value,rel
    for rel,value in m['instrumentedSources'].items():assert shared.digest(d/rel)==value,rel
    assert len(m['matrixDeclaredBeforeBuild'])==len(m['runs'])==1 and m['gcMode']=='Default' and not m['gcNoAffinitizeOverride']
    assert m['phaseWaitMilliseconds']==20000 and m['watchdogSeconds']==180
    source=(d/'instrumented-sources/GameplayTests.cs').read_text()
    assert 'clock.ElapsedMilliseconds < 20000' in source and 'Thread.Sleep(10)' in source
    assert 'if(args.Length==3 || args[3]=="--capacity-only") Capacity();' in source
    assert m['calibrationRun']['exitCode']==0 and m['calibrationRun']['observerExitCode']==0
    cal=captures(d/'calibration');assert len(cal['captures'])==2
    pre,lock=cal['captures'];assert pre['trigger']['Label']=='before-first-live' and pre['trigger']['ThreadId']==0
    assert any('SnapshotCalibration.Run' in (f.get('method') or '') for t in pre['allManagedThreads'] for f in t['frames'])
    assert lock['trigger']['Label']=='calibration-lock-wait' and lock['mainThread']
    assert any('WaitForCalibrationLock' in (f.get('method') or '') for f in lock['mainThread']['frames'])
    assert any('HoldCalibrationLock' in (f.get('method') or '') for t in lock['allManagedThreads'] for f in t['frames'])
    run=m['runs'][0];directory=d/run['id'];capture=captures(directory)
    assert not run.get('harnessError') and run['observerExitCode']==0 and not run['watchdogExpired']
    console=(directory/'console.txt').read_text(encoding='utf-8-sig')
    ok=re.findall(r'^ok ',console,re.M);passed=re.search(r'PASS: (\d+) B gameplay assertions',console)
    if run['exitCode']==0:assert passed
    else:assert 'Timeout:' in console or 'Exception' in console
    waits=read(directory/'functional-waits.json');assert waits['exitCode']==run['exitCode']
    f=waits['qpcFrequency'];events=read(directory/'live-events.json')['events']
    assert events[0]['label']=='live-ready' and events[-1]['label']=='complete'
    for a,b in zip(events,events[1:]):assert b['sequence']==a['sequence']+2 and b['beginQpc']>=a['endQpc']
    summaries=[]
    for w in waits['waits']:
        begin=[e for e in events if e['label']==w['label']];end=[e for e in events if e['label']=='until-end-'+str(w['id'])]
        assert len(begin)==len(end)==1
        assert w['beginQpc']<=begin[0]['beginQpc']<=w['endQpc']<=end[0]['beginQpc']
        summaries.append({**w,'milliseconds':ms(w['beginQpc'],w['endQpc'],f)})
    assert [w['id'] for w in summaries]==list(range(1,len(summaries)+1))
    critical=next((w for w in summaries if w['description']=='explicit run can restart stopped role'),None)
    if run['exitCode']==0:
        assert critical and critical['passed'] and len(summaries)==26 and all(w['passed'] for w in summaries)
    for item in capture['captures']:
        item['overlappingUntilIds']=[w['id'] for w in summaries if w['beginQpc']<=item['beginQpc']<=w['endQpc']]
        item['lastCompletedUntil']=next((w for w in reversed(summaries) if w['endQpc']<item['beginQpc']),None)
    assert 'serverGC=True' in console
    trace=[]
    for p in sorted((directory/'runtime-trace').glob('*.jsonl')):trace.extend(rows(p))
    groups={}
    for e in trace:
        if e.get('id'):groups.setdefault(e['id'],[]).append(e)
    requests=[]
    for identity,group in groups.items():
        begins=[e for e in group if e['stage']=='client-begin'];ends=[e for e in group if e['stage']=='client-end']
        if len(begins)==len(ends)==1:
            a,b=begins[0],ends[0]
            requests.append({'id':identity,'operation':a.get('operation'),'milliseconds':ms(a['qpc'],b['qpc'],f),'beginQpc':a['qpc'],'endQpc':b['qpc'],'stages':sorted(group,key=lambda e:e['qpc'])})
    requests.sort(key=lambda r:r['milliseconds'],reverse=True)
    samples=[e for e in trace if e['stage']=='runtime-sample']
    gaps=[]
    for sample in samples:
        gap=sample['gapMilliseconds'];end=sample['qpc'];begin=end-gap*f/1000
        gaps.append({'pid':sample['pid'],'beginQpcApproximate':begin,'endQpc':end,'milliseconds':gap,'overlappingUntilIds':[w['id'] for w in summaries if w['beginQpc']<=end and w['endQpc']>=begin],'overlappingCaptures':[c['dump'] for c in capture['captures'] if c['beginQpc']<=end and c['endQpc']>=begin]})
    for request in requests:
        request['overlappingCaptures']=[c['dump'] for c in capture['captures'] if c['beginQpc']<=request['endQpc'] and c['endQpc']>=request['beginQpc']]
    errors=[e for e in trace if e['stage'] in ['proxy-error','runtime-error','runtime-limit']]
    longest=max(summaries,key=lambda w:w['milliseconds'])
    return {'schemaVersion':1,'manifest':str(manifest_path.relative_to(ROOT)).replace('\\','/'),'manifestDigest':shared.digest(manifest_path),'analyzerDigest':shared.digest(Path(__file__)),'calibration':cal,'run':{'id':run['id'],'exitCode':run['exitCode'],'wallMilliseconds':run['wallMilliseconds'],'reportedAssertions':int(passed.group(1)) if passed else None,'rawOkLines':len(ok),'waitCount':len(summaries),'longestWait':longest,'historicalRestartWait':critical,'waits':summaries,**capture,'liveEventCount':len(events),'maximumLivePublicationMilliseconds':max(ms(e['beginQpc'],e['endQpc'],f) for e in events),'completeTracedRequests':len(requests),'longestRequests':requests[:10],'maximumRuntimeSamplerGapMilliseconds':max((e['gapMilliseconds'] for e in samples),default=0),'longestRuntimeSamplerGaps':sorted(gaps,key=lambda g:g['milliseconds'],reverse=True)[:5],'runtimeErrorsAndLimits':errors},'conclusion':'Full functional diagnostic only; historical cause unresolved; no CLR/scheduler calibration or capacity acceptance. T20.4/T20/B remain unaccepted.'}

def main():
    parser=argparse.ArgumentParser(description=__doc__);parser.add_argument('--manifest',type=Path,required=True);parser.add_argument('--output',type=Path,default=DEFAULT);parser.add_argument('--check',action='store_true');args=parser.parse_args()
    result=summarize(args.manifest.resolve());text=json.dumps(result,ensure_ascii=False,indent=2)+'\n'
    if args.check:assert args.output.read_text(encoding='utf-8')==text,'Summary bytes differ'
    else:args.output.write_text(text,encoding='utf-8')
    r=result['run'];print(json.dumps({k:r[k] for k in ['exitCode','wallMilliseconds','reportedAssertions','rawOkLines','waitCount','longestWait','historicalRestartWait','completeTracedRequests']},ensure_ascii=False,indent=2));print(('CHECKED ' if args.check else 'WROTE ')+str(args.output))
if __name__=='__main__':main()
