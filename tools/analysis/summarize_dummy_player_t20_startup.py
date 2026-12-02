#!/usr/bin/env python3
"""Recompute T20.4 evidence without executing any game process or load."""
from __future__ import annotations
import argparse
from collections import Counter, defaultdict
from datetime import datetime
import hashlib
import json
from pathlib import Path
import re

ROOT=Path(__file__).resolve().parents[2]
OUTPUT=ROOT/'docs/design/evidence/t20.4-startup-investigation.json'
STARTS={'initial-explicit-run','initial-plan-start','plan-reenable','plan-restart','explicit-run-after-stop-all'}
PHASES=['register','activate','initial-explicit-run','individual-stop','initial-plan-start','suppress-plan-role','plan-reenable','plan-stop','plan-restart','stop-all','explicit-run-after-stop-all','final-stop-all','service-quit']

def read(path): return json.loads(path.read_text(encoding='utf-8-sig'))
def rows(path): return [json.loads(line) for line in path.read_text(encoding='utf-8-sig').splitlines()]
def digest(path): return {'sha256':hashlib.sha256(path.read_bytes()).hexdigest(),'bytes':path.stat().st_size}
def delta(a,b,f): return (b-a)*1000.0/f

def analyze(manifest_path):
    manifest=read(manifest_path);base=manifest_path.parent
    assert len(manifest['matrixDeclaredBeforeExecution'])==8 and len(manifest['runs'])==8
    assert manifest['sourcesUnchangedThroughoutMatrix'] is True
    assert manifest['gcMode']=='Default' and manifest['gcNoAffinitizeOverride'] is False
    assert all(build['exitCode']==0 for build in manifest['builds'])
    for rel,expected in manifest['artifactDigests'].items(): assert digest(base/rel)==expected,rel
    snapshots={}
    for rel,expected in manifest['sourceFiles'].items():
        snapshot=base/'executed-sources'/rel
        if snapshot.exists():
            assert digest(snapshot)==expected,rel
            snapshots[rel]={'path':str(snapshot.relative_to(ROOT)),**expected}
        else: assert digest(ROOT/rel)==expected,rel
    result={'schemaVersion':1,'kind':manifest['kind'],'manifest':{'path':str(manifest_path.relative_to(ROOT)),**digest(manifest_path)},'sourceSnapshotCount':len(manifest['sourceFiles']),'executedSourceSnapshots':snapshots,'etwPreflight':read(base/'etw-preflight.json'),'gcMode':'Default','gcNoAffinitizeOverride':False,'runs':[],'limits':manifest['limitations']}
    grouping=Counter();all_phases=[];requests=[];gaps=[]
    binaries=defaultdict(set)
    for run,item in zip(manifest['runs'],manifest['matrixDeclaredBeforeExecution']):
        assert all(run[k]==item[k] for k in item)
        grouping[(run['route'],run['diagnostics'])]+=1
        folder=base/run['id'];text=(folder/'console.txt').read_text(encoding='utf-8-sig',errors='replace')
        phase_document=read(folder/'startup-phases.json');phases=phase_document['phases'];freq=phase_document['qpcFrequency']
        assert phase_document['passed'] and run['exitCode']==0 and not run.get('harnessError') and not run.get('watchdogExpired')
        assert [p['phase'] for p in phases]==PHASES and all(p['passed'] for p in phases)
        assert all(abs(p['elapsedMilliseconds']-delta(p['beginQpc'],p['endQpc'],freq))<1e-6 for p in phases)
        assert all(p['elapsedMilliseconds']<20000 for p in phases)
        assert len(re.findall(r'^ok ',text,re.M))==28
        assert 'PASS: T20.4 startup diagnostic 27 assertions' in text
        assert not any(s in text for s in ['PROXY ERROR:','Timeout:','Session lost:','NotConnected:'])
        runtime=json.loads(next(line.split('STARTUP RUNTIME: ',1)[1] for line in text.splitlines() if line.startswith('STARTUP RUNTIME: ')))
        service_pid=int(re.search(r'^STARTUP SERVICE PID: (\d+)$',text,re.M)[1])
        assert runtime['mode']==run['route'] and runtime['runtimeTrace']==run['diagnostics']
        assert runtime['serverGC'] and runtime['clr']=='4.0.30319.42000' and runtime['processors']==16
        all_phases.extend({'runId':run['id'],**p} for p in phases)
        record={'id':run['id'],'route':run['route'],'diagnostics':run['diagnostics'],'repeat':run['repeat'],'exitCode':run['exitCode'],'wallMilliseconds':run['wallMilliseconds'],'startUtc':run['startUtc'],'endUtc':run['endUtc'],'runtime':runtime,'servicePid':service_pid,'reportedAssertions':27,'successfulCheckLines':28,'phases':phases,'maximumStartupMilliseconds':max(p['elapsedMilliseconds'] for p in phases if p['phase'] in STARTS),'maximumPhaseMilliseconds':max(p['elapsedMilliseconds'] for p in phases)}
        traces=list((folder/'runtime-trace').glob('*.jsonl'))
        assert len(traces)==(2 if run['diagnostics'] else 0)
        events=[];runtime_summaries=[]
        for trace in traces:
            data=rows(trace);header=data[0];f=header['qpcFrequency'];assert f==freq
            samples=[r for r in data if r['stage']=='runtime-sample']
            assert samples and max(s['dropped'] for s in samples)==0 and not any(r['stage']=='runtime-limit' for r in data)
            assert header['serverGC']==(header['pid']==runtime['pid'])
            maximum=max(samples,key=lambda r:r['gapMilliseconds'])
            runtime_summaries.append({'path':str(trace.relative_to(ROOT)),'pid':header['pid'],'serverGC':header['serverGC'],'startUtc':header['utc'],'startQpc':header['qpc'],'lastQpc':max(r.get('qpc',0) for r in data),'samples':len(samples),'maximumSamplerGap':maximum,'collectionCountsAtFirstSample':{k:samples[0][k] for k in ['gc0','gc1','gc2']},'collectionCountsAtLastSample':{k:samples[-1][k] for k in ['gc0','gc1','gc2']}})
            events.extend(data)
        ids=defaultdict(list)
        for event in events:
            if event.get('id'): ids[event['id']].append(event)
        spans=[]
        for traceid,values in ids.items():
            stages=defaultdict(list)
            for value in sorted(values,key=lambda x:x['qpc']): stages[value['stage']].append(value)
            if not stages['client-begin']: continue
            begin=stages['client-begin'][0]
            ending=stages['client-end']+stages['client-error']
            span={'id':traceid,'operation':begin.get('operation'),'role':begin.get('role'),'beginQpc':begin['qpc'],'complete':bool(ending),'stages':sorted(values,key=lambda x:x['qpc'])}
            if ending:
                end=max(ending,key=lambda e:e['qpc']);span['endQpc']=end['qpc'];span['elapsedMilliseconds']=delta(begin['qpc'],end['qpc'],freq);span['result']=end.get('detail');span['error']=end['stage']=='client-error'
            segments=[]
            for left,right in [('client-begin','gateway-received'),('gateway-received','gateway-queued'),('gateway-queued','gateway-execute-begin'),('gateway-execute-begin','gateway-execute-end'),('gateway-execute-end','gateway-send-begin'),('gateway-send-begin','gateway-send-end'),('gateway-send-end','client-end')]:
                if stages[left] and stages[right]:segments.append({'from':left,'to':right,'milliseconds':delta(stages[left][0]['qpc'],stages[right][0]['qpc'],freq)})
            span['segments']=segments;spans.append(span)
        completed=[s for s in spans if s['complete']]
        if run['diagnostics']:
            assert completed and not any(s['error'] for s in completed)
            observer=rows(folder/'observer.jsonl');assert observer[0]['stage']=='observer-start'
            sampled=[r for r in observer if r['stage']=='observer-sample']
            targets=[r for r in sampled if r['processes']]
            assert targets
            coverage=[]
            for pid in [runtime['pid'],service_pid]:
                valid=[r for r in targets if any(p['pid']==pid for p in r['processes'])]
                assert valid
                coverage.append({'pid':pid,'firstSampleQpc':valid[0]['qpc'],'lastSampleQpc':valid[-1]['qpc'],'samples':len(valid),'lastThreadStates':Counter(t['state']+('/'+str(t['wait']) if t['state']=='Wait' else '') for s in valid[-1]['processes'] if s['pid']==pid for t in s['threads'])})
            maxgap=max(sampled,key=lambda x:x['gapMilliseconds'])
            record['observer']={'readyUtc':run['observerReadyUtc'],'launchUtc':run['fixtureLaunchUtc'],'firstTargetSampleQpc':targets[0]['qpc'],'maximumSampleGapMilliseconds':maxgap['gapMilliseconds'],'maximumSampleGapQpc':maxgap['qpc'],'maximumSampleGapUtc':maxgap['utc'],'samples':len(sampled),'targetCoverage':coverage,'terminatedAtBound':run.get('observerTerminatedAtBound',False),'exitCode':run['observerExitCode'],'qpcRepresentsCollectionStartNotAtomicSnapshot':True}
            gaps.append({'runId':run['id'],**record['observer']})
            record['requestSummary']={'attempts':len(spans),'complete':len(completed),'incomplete':len(spans)-len(completed),'clientErrors':sum(s['error'] for s in completed),'maximumMilliseconds':max(s['elapsedMilliseconds'] for s in completed),'slowest':sorted(completed,key=lambda s:s['elapsedMilliseconds'],reverse=True)[:5]}
            requests.extend({'runId':run['id'],**s} for s in completed)
            host=next(r for r in runtime_summaries if r['pid']==runtime['pid'])
            launch=datetime.fromisoformat(run['fixtureLaunchUtc']);start=datetime.fromisoformat(host['startUtc'].replace('Z','+00:00'))
            record['preServiceTiming']={'fixtureLaunchToFirstRuntimeHeaderMilliseconds':(start-launch).total_seconds()*1000,'firstRuntimeHeaderToRegisterWaitBeginMilliseconds':delta(host['startQpc'],phases[0]['beginQpc'],freq),'fixtureLaunchToRegisterWaitBeginMilliseconds':(start-launch).total_seconds()*1000+delta(host['startQpc'],phases[0]['beginQpc'],freq),'note':'Includes process initialization, Setup, world shutdown, config and gateway setup before Service registration wait; no exact substage attribution.'}
        record['runtimeTraces']=runtime_summaries
        if run['route']=='proxy':
            metrics=read(folder/'proxy-metrics.json');assert metrics['faultInjection'] is False and metrics['Requests']>0
            record['proxyMetrics']=metrics
        for name in ['bin/Server.exe','service/BotService.exe','bin/Server.exe.config']: binaries[name].add(run['binariesAndConfigs'][name]['sha256'])
        result['runs'].append(record)
    assert grouping==Counter({('proxy',False):2,('direct',False):2,('proxy',True):2,('direct',True):2})
    assert all(len(v)==1 for v in binaries.values())
    supplement=base/'post-run-tool-review.json'
    result['postRunToolReview']={'path':str(supplement.relative_to(ROOT)),**digest(supplement),'review':read(supplement)}
    validation_folder=base/'post-run-fixture-validation'
    validation_builds=read(validation_folder/'build.json')
    assert len(validation_builds)==2 and all(b['exitCode']==0 for b in validation_builds)
    assert 'Refusing nonfixture path' in (validation_folder/'invalid-root.txt').read_text(encoding='utf-8-sig')
    review=result['postRunToolReview']['review']
    assert review['verification']['invalidRootExitCode']==1 and review['verification']['invalidRootWritesNoPhasesDocument']
    for name,key in [('investigate_dummy_player_t20_startup.py','currentRunnerSha256'),('t20_4_startup/StartupHarness.cs','currentHarnessSha256')]:
        assert digest(ROOT/'tools/analysis'/name)['sha256']==review[key]
    result['postRunFixtureValidationArtifacts']={str(p.relative_to(ROOT)):digest(p) for p in sorted(validation_folder.iterdir()) if p.is_file()}
    for run in manifest['runs']:
        for name in ['bin/Server.exe.config','service/BotService.exe.config']:
            assert digest(base/run['id']/'configs'/name)==run['binariesAndConfigs'][name]
    build_receipt=base/'build-output-digests.json'
    result['buildOutputDigests']={'path':str(build_receipt.relative_to(ROOT)),**digest(build_receipt),'receipt':read(build_receipt)}
    result['configurationCopiesVerified']=16
    result['rawArtifactDigestsVerified']=len(manifest['artifactDigests'])
    result['summary']={'runs':8,'successfulRuns':8,'failedRuns':0,'startupTransitions':sum(p['phase'] in STARTS for p in all_phases),'phaseWaits':len(all_phases),'reportedAssertionsPerRun':27,'successfulCheckLinesPerRun':28,'totalFixtureWallMilliseconds':sum(r['wallMilliseconds'] for r in manifest['runs']),'matrixStartUtc':manifest['runs'][0]['startUtc'],'matrixEndUtc':manifest['runs'][-1]['endUtc'],'maximumStartupMilliseconds':max(p['elapsedMilliseconds'] for p in all_phases if p['phase'] in STARTS),'maximumPhaseMilliseconds':max(p['elapsedMilliseconds'] for p in all_phases),'tracedRequests':len(requests),'maximumTracedRequestMilliseconds':max(r['elapsedMilliseconds'] for r in requests),'slowestTracedRequests':sorted(requests,key=lambda r:r['elapsedMilliseconds'],reverse=True)[:5],'maximumObserverGap':max(gaps,key=lambda g:g['maximumSampleGapMilliseconds']),'sharedBinaryAndServerConfigSha256':{k:next(iter(v)) for k,v in binaries.items()},'conclusion':'No 20-second startup wait failure in 8 focused attempts. Pre-service initialization and observer gaps remain unexplained. ETW unavailable; T20.4 causation is unresolved; T20 and B remain unaccepted.'}
    return result

def main():
    parser=argparse.ArgumentParser(description=__doc__);parser.add_argument('--manifest',type=Path,required=True);parser.add_argument('--check',action='store_true');args=parser.parse_args()
    result=analyze(args.manifest.resolve());content=json.dumps(result,ensure_ascii=False,indent=2)+'\n'
    if args.check: assert OUTPUT.read_text(encoding='utf-8')==content,'T20.4 summary drift'
    else: OUTPUT.write_text(content,encoding='utf-8')
    print(json.dumps({k:v for k,v in result['summary'].items() if k not in ['slowestTracedRequests','maximumObserverGap']},ensure_ascii=False,indent=2))
    print(('CHECKED ' if args.check else 'WROTE ')+str(OUTPUT))

if __name__=='__main__': main()