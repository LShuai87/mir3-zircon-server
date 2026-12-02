#!/usr/bin/env python3
"""Verify frozen T20.4 snapshot calibration, live probe brackets, and game runs."""
from __future__ import annotations
import argparse
from datetime import datetime
import json
from pathlib import Path
import re
import investigate_dummy_player_t20_startup as shared
from summarize_dummy_player_t20_initialization import PHASES, STARTS, read, rows, ms

ROOT=shared.ROOT
DEFAULT=ROOT/'docs/design/evidence/t20.4-snapshot-investigation.json'

def captures(directory):
    events=rows(directory/'snapshots.jsonl')
    ready=events[0]
    assert ready['stage']=='ready' and ready['pollMilliseconds']==50
    assert ready['initializationTriggerMilliseconds']==2000 and ready['phaseWaitTriggerMilliseconds']==4000 and ready['maximumDumps']==2
    assert events[-1]['stage'] in {'live-complete','target-exited'}
    begin=[e for e in events if e['stage']=='capture-begin'];end=[e for e in events if e['stage']=='capture-end']
    assert len(begin)==len(end)<=2
    result=[]
    for a,b in zip(begin,end):
        assert a['capture']==b['capture'] and b['ok'] and b['win32Error']==0 and b['qpc']>=a['qpc']
        path=directory/a['dump']
        assert path.name==a['dump']
        with path.open('rb') as stream:assert stream.read(4)==b'MDMP'
        stack=read(path.with_suffix('.stacks.json'))
        threads=[t for r in stack['runtimes'] for t in r['threads']]
        target=next(t for t in threads if t['osThreadId']==a['trigger']['ThreadId'])
        result.append({'dump':a['dump'],'dumpIdentity':shared.digest(path),'beginQpc':a['qpc'],'endQpc':b['qpc'],'trigger':a['trigger'],'ageMilliseconds':a['ageMilliseconds'],'collectionMilliseconds':b['elapsedMilliseconds'],'postCaptureLive':b['postCaptureLive'],'targetThread':target,'runtimeVersions':[r['version'] for r in stack['runtimes']]})
    return events,result

def analyze(path):
    m=read(path);base=path.parent
    assert m['status']=='finished' and m['sourcesUnchangedThroughoutMatrix']
    assert m['phaseWaitMilliseconds']==20000 and m['gcMode']=='Default' and not m['gcNoAffinitizeOverride']
    assert m['stopOnFirstFailure'] and m['snapshotObserverEnabledInAllRuns']
    for relative,expected in m['artifactDigests'].items():assert shared.digest(base/relative)==expected,relative
    for relative,expected in m['sourceFiles'].items():assert shared.digest(base/'executed-sources'/relative)==expected,relative
    for relative,expected in m['instrumentedSources'].items():assert shared.digest(base/relative)==expected,relative
    assert m['toolBuild']['exitCode']==m['calibrationBuild']['exitCode']==0 and all(b['exitCode']==0 for b in m['builds'])
    calibration=m['calibrationRun'];assert calibration['exitCode']==calibration['observerExitCode']==0 and not calibration.get('harnessError')
    cal_events,cal_captures=captures(base/'calibration');assert len(cal_captures)==1
    cal=cal_captures[0];assert cal['trigger']['Label']=='calibration-lock-wait' and not cal['trigger']['InsideTimingProbe']
    assert cal['postCaptureLive']['Label']=='calibration-lock-wait' and cal['postCaptureLive']['Sequence']==cal['trigger']['Sequence']
    assert cal['targetThread']['error'] is None and any('WaitForCalibrationLock' in (f['method'] or '') for f in cal['targetThread']['frames'])
    stacks=read(base/'calibration'/Path(cal['dump']).with_suffix('.stacks.json'))
    owners=[t for r in stacks['runtimes'] for t in r['threads'] if any('HoldCalibrationLock' in (f['method'] or '') for f in t['frames'])]
    assert len(owners)==1 and owners[0]['error'] is None
    assert m['calibrationVerified']['knownWaitMethodRecovered'] and not m['calibrationVerified']['nativeSuspensionCalibrated']
    result={'schemaVersion':1,'manifest':{'path':str(path.relative_to(ROOT)),**shared.digest(path)},'analysisTool':{'path':str(Path(__file__).resolve().relative_to(ROOT)),**shared.digest(Path(__file__).resolve())},'artifactDigestsVerified':len(m['artifactDigests']),'sourceSnapshotsVerified':len(m['sourceFiles']),'calibration':{'run':calibration,'capture':cal,'holderThread':owners[0],'knownWaitRecovered':True,'clrSuspensionOrSchedulerCalibrated':False},'limitations':m['limitations'],'runs':[]}
    assert len(m['runs'])==len(m['matrixDeclaredBeforeBuild'])==2
    phases_all=[];requests_all=[]
    for record,declared in zip(m['runs'],m['matrixDeclaredBeforeBuild']):
        assert all(record[k]==v for k,v in declared.items())
        assert record['exitCode']==record['observerExitCode']==0 and not record['watchdogExpired'] and not record.get('harnessError')
        d=base/record['id'];text=(d/'console.txt').read_text(encoding='utf-8-sig')
        assert 'PASS: T20.4 startup diagnostic 27 assertions' in text and len(re.findall(r'^ok ',text,re.M))==28
        assert not any(word in text for word in ['Timeout:','PROXY ERROR:','Session lost:','NotConnected:'])
        runtime=json.loads(next(line.split('STARTUP RUNTIME: ',1)[1] for line in text.splitlines() if line.startswith('STARTUP RUNTIME: ')))
        assert runtime['pid']==record['pid'] and runtime['serverGC'] and runtime['runtimeTrace']==record['diagnostics']
        assert record['binariesAndConfigs']['bin/Server.exe']==m['buildOutputDigests']['bin\\Server.exe']
        assert record['binariesAndConfigs']['service/BotService.exe']==m['buildOutputDigests']['service\\BotService.exe']
        for name in ['bin/Server.exe.config','service/BotService.exe.config']:assert shared.digest(d/'configs'/name)==record['binariesAndConfigs'][name]
        phase_data=read(d/'startup-phases.json');assert phase_data['passed']
        f=phase_data['qpcFrequency'];phases=phase_data['phases'];assert [p['phase'] for p in phases]==PHASES
        assert all(p['passed'] and p['elapsedMilliseconds']<20000 and abs(p['elapsedMilliseconds']-ms(p['beginQpc'],p['endQpc'],f))<1e-6 for p in phases)
        phases_all.extend(phases)
        timing=read(d/'initialization-timings.json');marks=timing['marks'];assert timing['exitCode']==0 and timing['pid']==record['pid'] and timing['qpcFrequency']==f
        assert marks[0]['name']=='entry' and marks[-1]['name']=='exit' and len({e['name'] for e in marks})==len(marks)
        assert len({e['nativeThreadId'] for e in marks})==1
        byname={e['name']:e for e in marks};entry=marks[0];register=byname['register-wait-begin']
        live=read(d/'live-events.json');events=live['events'];assert live['qpcFrequency']==f and events[0]['label']=='live-ready' and events[-1]['label']=='complete'
        assert all(a['sequence']+2==b['sequence'] and a['endQpc']<=b['beginQpc'] for a,b in zip(events,events[1:]))
        probes=[];publications=[ms(e['beginQpc'],e['endQpc'],f) for e in events]
        for a,b in zip(events,events[1:]):
            if not a['insideTimingProbe']:continue
            assert not b['insideTimingProbe'] and a['label']==b['label']
            original=byname[a['label']]
            assert a['endQpc']<=original['qpc']<=b['beginQpc'] and original['nativeThreadId']==a['nativeThreadId']==b['nativeThreadId']
            probes.append({'label':a['label'],'beginQpc':a['endQpc'],'endQpc':b['beginQpc'],'milliseconds':ms(a['endQpc'],b['beginQpc'],f)})
        assert len(probes)==len(marks)
        segments=[{'from':a['label'],'to':b['label'],'beginQpc':a['endQpc'],'endQpc':b['beginQpc'],'milliseconds':ms(a['endQpc'],b['beginQpc'],f)} for a,b in zip(events,events[1:]) if not a['insideTimingProbe'] and b['insideTimingProbe']]
        observed,run_captures=captures(d);samples=[e for e in observed if e['stage']=='sample']
        assert observed[0]['qpcFrequency']==f
        validated=[e for e in observed if e['stage']=='target-validated'];assert len(validated)==1 and validated[0]['pid']==record['pid']
        assert all(e['live']['Pid']==record['pid'] and e['live']['ThreadId']==entry['nativeThreadId'] for e in samples if e['live'])
        for sample in samples:
            current=sample['live']
            if current:
                source=next(e for e in events if e['sequence']==current['Sequence'])
                assert source['label']==current['Label'] and source['beginQpc']==current['ChangedQpc'] and source['insideTimingProbe']==current['InsideTimingProbe']
        within=[e for e in samples if entry['qpc']<=e['beginQpc'] and e['endQpc']<=register['qpc'] and e['live']]
        gap_index=max(range(1,len(samples)),key=lambda i:samples[i]['beginQpc']-samples[i-1]['beginQpc'])
        gap_bracket={'beginQpc':samples[gap_index-1]['beginQpc'],'endQpc':samples[gap_index]['beginQpc'],'milliseconds':ms(samples[gap_index-1]['beginQpc'],samples[gap_index]['beginQpc'],f),'previousReadMilliseconds':ms(samples[gap_index-1]['beginQpc'],samples[gap_index-1]['endQpc'],f)}
        launch_to_entry=(datetime.fromisoformat(entry['utc'].replace('Z','+00:00'))-datetime.fromisoformat(record['fixtureLaunchUtc'])).total_seconds()*1000
        run={'id':record['id'],'route':record['route'],'runtimeTrace':record['diagnostics'],'externalObserver':True,'runtime':runtime,'wallMilliseconds':record['wallMilliseconds'],'phases':phases,'initialization':{'launchToEntryMilliseconds':launch_to_entry,'entryToRegisterMilliseconds':ms(entry['qpc'],register['qpc'],f),'launchToRegisterMilliseconds':launch_to_entry+ms(entry['qpc'],register['qpc'],f),'setupMilliseconds':ms(byname['setup-begin']['qpc'],byname['setup-end']['qpc'],f),'markerBrackets':probes,'maximumMarkerBracketMilliseconds':max(p['milliseconds'] for p in probes),'maximumLivePublicationMilliseconds':max(publications),'consecutiveOperationBrackets':segments,'maximumOperationBracketMilliseconds':max(p['milliseconds'] for p in segments),'measurementLimit':'Marker brackets include previous live event enqueue bookkeeping. Operation brackets still include small post-publication bookkeeping/JIT. These are not pure business-call CPU timings.'},'observer':{'sampleCount':len(samples),'maximumSampleStartGapMilliseconds':max(e['gapMilliseconds'] for e in samples),'maximumGapBracket':gap_bracket,'maximumReadBracketMilliseconds':max(ms(e['beginQpc'],e['endQpc'],f) for e in samples),'liveStateReadsInsideInitialization':len(within),'captures':run_captures},'requests':[]}
        traces=sorted((d/'runtime-trace').glob('*.jsonl'));assert len(traces)==(2 if record['diagnostics'] else 0)
        if record['diagnostics']:
            groups={}
            for trace in traces:
                values=rows(trace);assert values[0]['qpcFrequency']==f
                assert values[0]['serverGC']==(values[0]['pid']==record['pid'])
                assert not any(e['stage']=='runtime-limit' or (e['stage']=='runtime-sample' and e['dropped']) for e in values)
                for event in values:
                    if event.get('id'):groups.setdefault(event['id'],[]).append(event)
            for identity,values in groups.items():
                a=[e for e in values if e['stage']=='client-begin'];b=[e for e in values if e['stage'] in ['client-end','client-error']]
                if not a:continue
                assert len(a)==len(b)==1 and b[0]['stage']=='client-end'
                run['requests'].append({'id':identity,'operation':a[0].get('operation'),'milliseconds':ms(a[0]['qpc'],b[0]['qpc'],f),'stages':sorted(values,key=lambda e:e['qpc'])})
            assert len(run['requests'])==49
            requests_all.extend(run['requests'])
        result['runs'].append(run)
    result['summary']={'successfulGameRuns':len(result['runs']),'startupTransitions':sum(p['phase'] in STARTS for p in phases_all),'phaseWaits':len(phases_all),'totalGameWallMilliseconds':sum(r['wallMilliseconds'] for r in result['runs']),'maximumStartupWaitMilliseconds':max(p['elapsedMilliseconds'] for p in phases_all if p['phase'] in STARTS),'gameDumps':sum(len(r['observer']['captures']) for r in result['runs']),'tracedRequests':len(requests_all),'maximumTracedRequestMilliseconds':max(r['milliseconds'] for r in requests_all),'conclusion':'Known lock-wait dump/managed-stack acquisition calibrated. No game slow-stall dump triggered in two fixed attempts; historical cause unresolved. No CLR/scheduler calibration or capacity acceptance. T20.4/T20/B remain unaccepted.'}
    return result

def main():
    parser=argparse.ArgumentParser(description=__doc__);parser.add_argument('--manifest',type=Path,required=True);parser.add_argument('--output',type=Path,default=DEFAULT);parser.add_argument('--check',action='store_true');args=parser.parse_args()
    result=analyze(args.manifest.resolve());content=json.dumps(result,ensure_ascii=False,indent=2)+'\n'
    if args.check:assert args.output.read_text(encoding='utf-8')==content,'Snapshot summary drift'
    else:args.output.write_text(content,encoding='utf-8')
    print(json.dumps(result['summary'],ensure_ascii=False,indent=2));print(('CHECKED ' if args.check else 'WROTE ')+str(args.output))
if __name__=='__main__':main()
