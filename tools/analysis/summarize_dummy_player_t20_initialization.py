#!/usr/bin/env python3
"""Verify and summarize frozen T20.4 initialization diagnostics; never launches games."""
from __future__ import annotations
import argparse
from collections import Counter
from datetime import datetime
import json
from pathlib import Path
import re
import investigate_dummy_player_t20_startup as shared

ROOT=shared.ROOT
OUTPUT=ROOT/'docs/design/evidence/t20.4-initialization-investigation.json'
PHASES=['register','activate','initial-explicit-run','individual-stop','initial-plan-start','suppress-plan-role','plan-reenable','plan-stop','plan-restart','stop-all','explicit-run-after-stop-all','final-stop-all','service-quit']
STARTS={'initial-explicit-run','initial-plan-start','plan-reenable','plan-restart','explicit-run-after-stop-all'}
def read(path):return json.loads(path.read_text(encoding='utf-8-sig'))
def rows(path):return [json.loads(line) for line in path.read_text(encoding='utf-8-sig').splitlines()]
def ms(a,b,f):return (b-a)*1000/f

def analyze(path):
    m=read(path);base=path.parent
    for rel,expected in m['artifactDigests'].items():assert shared.digest(base/rel)==expected,rel
    for rel,expected in m['sourceFiles'].items():assert shared.digest(base/'executed-sources'/rel)==expected,rel
    assert m['sourcesUnchangedThroughoutMatrix'] and all(b['exitCode']==0 for b in m['builds'])
    assert m['phaseWaitMilliseconds']==20000 and m['gcMode']=='Default' and m['gcNoAffinitizeOverride'] is False
    result={'schemaVersion':1,'manifest':{'path':str(path.relative_to(ROOT)),**shared.digest(path)},'kind':m['kind'],'checkpointDetail':m.get('checkpointDetail',False),'analysisTool':{'path':str(Path(__file__).resolve().relative_to(ROOT)),**shared.digest(Path(__file__).resolve())},'artifactDigestsVerified':len(m['artifactDigests']),'executedSourceSnapshotsVerified':len(m['sourceFiles']),'etwStatus':m['etwStatus'],'runs':[],'limitations':m['limitations']}
    allphases=[];allrequests=[]
    for r,declared in zip(m['runs'],m['matrixDeclaredBeforeBuild']):
        assert all(r[k]==declared[k] for k in declared)
        d=base/r['id'];record={k:r[k] for k in ['id','route','diagnostics','exitCode','wallMilliseconds','fixtureLaunchUtc']}
        assert r['exitCode']==0 and not r['watchdogExpired'] and not r.get('harnessError')
        text=(d/'console.txt').read_text(encoding='utf-8-sig')
        assert 'PASS: T20.4 startup diagnostic 27 assertions' in text and len(re.findall(r'^ok ',text,re.M))==28
        assert not any(v in text for v in ['Timeout:','PROXY ERROR:','Session lost:','NotConnected:'])
        runtime=json.loads(next(line.split('STARTUP RUNTIME: ',1)[1] for line in text.splitlines() if line.startswith('STARTUP RUNTIME: ')))
        assert runtime['serverGC'] and runtime['clr']=='4.0.30319.42000' and runtime['processors']==16
        record['runtime']=runtime
        p=read(d/'startup-phases.json');assert p['passed']
        f=p['qpcFrequency'];phases=p['phases'];assert [v['phase'] for v in phases]==PHASES
        assert all(v['passed'] and v['elapsedMilliseconds']<20000 and abs(v['elapsedMilliseconds']-ms(v['beginQpc'],v['endQpc'],f))<1e-6 for v in phases)
        record['phases']=phases;allphases.extend(phases)
        timing=read(d/'initialization-timings.json');assert timing['exitCode']==0 and timing['pid']==runtime['pid'] and timing['qpcFrequency']==f
        marks=timing['marks'];assert marks[0]['name']=='entry' and marks[-1]['name']=='exit'
        assert len({v['name'] for v in marks})==len(marks) and all(a['qpc']<=b['qpc'] for a,b in zip(marks,marks[1:]))
        assert len({v['nativeThreadId'] for v in marks})==1
        byname={v['name']:v for v in marks};entry=marks[0];reg=byname['register-wait-begin']
        intervals=[{'from':a['name'],'to':b['name'],'milliseconds':ms(a['qpc'],b['qpc'],f),'cpuMillisecondsDelta':b['cpuMilliseconds']-a['cpuMilliseconds'],'gcCountsDelta':[b['gc'+str(n)]-a['gc'+str(n)] for n in range(3)]} for a,b in zip(marks,marks[1:])]
        record['initialization']={'marks':marks,'consecutiveIntervals':intervals,'longestIntervals':sorted(intervals,key=lambda v:v['milliseconds'],reverse=True)[:7],'nativeMainThreadId':entry['nativeThreadId'],'launchToEntryMilliseconds':(datetime.fromisoformat(entry['utc'].replace('Z','+00:00'))-datetime.fromisoformat(r['fixtureLaunchUtc'])).total_seconds()*1000,'launchToRegisterWaitMilliseconds':(datetime.fromisoformat(entry['utc'].replace('Z','+00:00'))-datetime.fromisoformat(r['fixtureLaunchUtc'])).total_seconds()*1000+ms(entry['qpc'],reg['qpc'],f),'entryToRegisterWaitMilliseconds':ms(entry['qpc'],reg['qpc'],f),'entryToSetupMilliseconds':ms(entry['qpc'],byname['setup-begin']['qpc'],f),'setupMilliseconds':ms(byname['setup-begin']['qpc'],byname['setup-end']['qpc'],f)}
        record['initialization']['entryToExitMarkMilliseconds']=ms(entry['qpc'],marks[-1]['qpc'],f)
        record['initialization']['exitMarkToProcessReturnApproximateMilliseconds']=r['wallMilliseconds']-record['initialization']['launchToEntryMilliseconds']-record['initialization']['entryToExitMarkMilliseconds']
        record['initialization']['timingLimit']='Marks bracket fixture operations together with JIT and marker Process/CPU/GC queries; marker overhead was not separately measured. Snapshot read brackets are not continuous or atomic thread coverage.'
        record['initialization']['checkpointLogs']=timing.get('checkpointLogs',[])
        record['initialization']['checkpointIntervals']=[{'name':v['name'].removesuffix('-begin'),'milliseconds':ms(v['qpc'],byname[v['name'].removesuffix('-begin')+'-end']['qpc'],f)} for v in marks if re.fullmatch(r'checkpoint-[0-9]+-begin',v['name'])]
        for name in ['bin/Server.exe.config','service/BotService.exe.config']:assert shared.digest(d/'configs'/name)==r['binariesAndConfigs'][name]
        if r['route']=='proxy':assert read(d/'proxy-metrics.json')['faultInjection'] is False
        traces=sorted((d/'runtime-trace').glob('*.jsonl'));assert len(traces)==(2 if r['diagnostics'] else 0)
        if r['diagnostics']:
            obs=rows(d/'observer.jsonl');assert obs[0]['warmupComplete'] and obs[0]['qpcFrequency']==f and obs[0]['threadSuspension'] is False
            samples=obs[1:];assert samples and all(s['stage']=='observer-sample' for s in samples)
            target=[(s,p) for s in samples for p in s['processes'] if p['pid']==runtime['pid']]
            assert target
            init=[(s,p) for s,p in target if p['readBeginQpc']>=entry['qpc'] and p['readEndQpc']<=reg['qpc']]
            main=[(s,p) for s,p in init if any(t['id']==entry['nativeThreadId'] for t in p['threads'])]
            record['observer']={'warmupComplete':True,'maximumStartGapMilliseconds':max(s['gapMilliseconds'] for s in samples),'maximumCollectionMilliseconds':max(s['collectionMilliseconds'] for s in samples),'firstServerReadBeginQpc':target[0][1]['readBeginQpc'],'firstServerReadRelativeToEntryMilliseconds':ms(entry['qpc'],target[0][1]['readBeginQpc'],f),'samplesFullyInsideInitialization':len(init),'mainThreadSamplesFullyInsideInitialization':len(main),'mainThreadStatesInsideInitialization':dict(Counter(t['state']+('/'+str(t['wait']) if t['state']=='Wait' else '') for s,p in main for t in p['threads'] if t['id']==entry['nativeThreadId'])),'maximumBetweenSnapshotBracketsMilliseconds':None}
            covered=sorted((p['readBeginQpc'],p['readEndQpc']) for s,p in init)
            cursor=entry['qpc'];gaps=[]
            for begin,end in covered:gaps.append(ms(cursor,begin,f));cursor=max(cursor,end)
            gaps.append(ms(cursor,reg['qpc'],f));record['observer']['maximumBetweenSnapshotBracketsMilliseconds']=max(gaps)
            events=[];samplers=[]
            for trace in traces:
                values=rows(trace);header=values[0];assert header['qpcFrequency']==f
                assert header['serverGC']==(header['pid']==runtime['pid'])
                samples2=[v for v in values if v['stage']=='runtime-sample'];assert samples2 and all(v['dropped']==0 for v in samples2)
                assert not any(v['stage']=='runtime-limit' for v in values)
                samplers.append({'pid':header['pid'],'serverGC':header['serverGC'],'maximumSampleGapMilliseconds':max(v['gapMilliseconds'] for v in samples2)})
                events.extend(v for v in values if v.get('id'))
            groups={}
            for e in events:groups.setdefault(e['id'],[]).append(e)
            requests=[]
            for id,values in groups.items():
                begin=[v for v in values if v['stage']=='client-begin'];end=[v for v in values if v['stage'] in ['client-end','client-error']]
                if not begin:continue
                assert len(begin)==len(end)==1 and end[0]['stage']=='client-end'
                requests.append({'id':id,'operation':begin[0].get('operation'),'elapsedMilliseconds':ms(begin[0]['qpc'],end[0]['qpc'],f),'stages':sorted(values,key=lambda v:v['qpc'])})
            assert len(requests)==49
            record['requests']=requests;record['runtimeSamplers']=samplers;allrequests.extend(requests)
        result['runs'].append(record)
    result['summary']={'declaredRuns':len(m['matrixDeclaredBeforeBuild']),'actualRuns':len(result['runs']),'successfulRuns':len(result['runs']),'matrixComplete':len(result['runs'])==len(m['matrixDeclaredBeforeBuild']),'startupTransitions':sum(v['phase'] in STARTS for v in allphases),'phaseWaits':len(allphases),'totalFixtureWallMilliseconds':sum(r['wallMilliseconds'] for r in result['runs']),'maximumStartupMilliseconds':max(v['elapsedMilliseconds'] for v in allphases if v['phase'] in STARTS),'tracedRequests':len(allrequests),'maximumTracedRequestMilliseconds':max(r['elapsedMilliseconds'] for r in allrequests) if allrequests else None,'conclusion':'Substage diagnostics only; passing runs and improved snapshot coverage do not prove the historical timeout cause. ETW/calibration remains unavailable. T20.4 unresolved; T20 and B remain unaccepted.'}
    return result

def main():
    parser=argparse.ArgumentParser(description=__doc__);parser.add_argument('--manifest',type=Path,required=True);parser.add_argument('--check',action='store_true');parser.add_argument('--output',type=Path,default=OUTPUT);args=parser.parse_args()
    result=analyze(args.manifest.resolve());content=json.dumps(result,ensure_ascii=False,indent=2)+'\n'
    if args.check:assert args.output.read_text(encoding='utf-8')==content,'Initialization summary drift'
    else:args.output.write_text(content,encoding='utf-8')
    print(json.dumps(result['summary'],ensure_ascii=False,indent=2));print(('CHECKED ' if args.check else 'WROTE ')+str(args.output))
if __name__=='__main__':main()
