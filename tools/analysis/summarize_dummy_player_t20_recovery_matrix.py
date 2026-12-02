#!/usr/bin/env python3
"""Verify and summarize immutable T20.4 matrix receipts; --check is read only."""
import argparse
import collections
import json
from pathlib import Path
import shutil
import subprocess
import zipfile
import investigate_dummy_player_t20_startup as shared
import investigate_dummy_player_t20_etw as etw

ROOT=shared.ROOT
BASE=ROOT/'docs/design/evidence/t20.4-recovery-matrix'
FINAL=BASE/'20261118-115725-aae7c74e'
RECOVERY=BASE/'20261118-120100-etw-recovery'
OUT=BASE/'verification'


def verify_artifacts(directory, manifest):
    for rel, expected in manifest['evidenceFiles'].items():
        assert shared.digest(directory/rel)==expected, ('Evidence changed', directory, rel)


def archive(path, root, expected, check):
    if not path.exists() and not check:
        with zipfile.ZipFile(path,'x',zipfile.ZIP_DEFLATED,compresslevel=6) as z:
            for rel, digest in expected.items():
                assert shared.digest(root/rel)==digest, ('Archive input drift',rel)
                z.write(root/rel,rel.replace('\\','/'))
    import hashlib
    with zipfile.ZipFile(path) as z:
        assert set(z.namelist())=={r.replace('\\','/') for r in expected}
        for rel,value in expected.items():
            data=z.read(rel.replace('\\','/'))
            assert {'sha256':hashlib.sha256(data).hexdigest(),'bytes':len(data)}==value
    return shared.digest(path)


def summarize(check):
    m=etw.read(FINAL/'manifest.json')
    recovery=etw.read(RECOVERY/'manifest.json')
    verify_artifacts(FINAL,m)
    verify_artifacts(RECOVERY,recovery)
    assert len(m['runs'])==8
    assert [(r['id'],r['route'],r['diagnostics'],r['repeat']) for r in m['runs']]==[(r['id'],r['route'],r['diagnostics'],r['repeat']) for r in m['matrixDeclaredBeforeBuild']]
    assert len({r['serverPid'] for r in m['runs']})==8 and len({r['servicePid'] for r in m['runs']})==8
    assert not m['host']['gcEnvironmentOverrides']
    assert m['sourceHashesVerifiedAfterRuns']
    assert all(shared.digest(ROOT/rel)==digest for rel,digest in m['sources'].items())
    source=etw.read(ROOT/'docs/design/evidence/t20.4-recovery-fix/final-sources.json')
    assert all(shared.digest(ROOT/r['path'])['sha256']==r['sha256'] for r in source['sources'])
    assert recovery['baseManifestUnchanged'] and not recovery['runs']
    assert 'TimeoutExpired' in m['etwPreflightError'] and 'Collector launch error' in recovery['error']
    if not check: OUT.mkdir(exist_ok=True)
    archives={'sources.zip':archive(OUT/'sources.zip',ROOT,m['sources'],check),
              'fixture-build.zip':archive(OUT/'fixture-build.zip',Path(m['buildRoot']),m['frozenBuildFiles'],check)}
    results=[]
    for r in m['runs']:
        dest=FINAL/r['id']
        assert r['passed'] and r['exitCode']==0 and r['frozenInputsVerified']
        assert r['runtime']['serverGC'] and r['runtime']['runtimeTrace']==r['diagnostics']
        phases=r['phaseResult']['phases']; assert len(phases)==12
        assert all(p['passed'] and p['elapsedMilliseconds']<20000 for p in phases)
        log=(dest/'console.txt').read_text(encoding='utf-8-sig')
        assert 'PASS: T20.4 startup diagnostic 26 assertions' in log
        rows=[]
        for p in (dest/'runtime-trace').glob('*.jsonl'):
            rows.extend(etw.rows(p))
        result={'id':r['id'],'passed':True,'route':r['route'],'diagnostics':r['diagnostics'],
                'wallMilliseconds':r['wallMilliseconds'],'assertions':26,'phaseMilliseconds':{p['phase']:p['elapsedMilliseconds'] for p in phases}}
        if r['diagnostics']:
            starts=[v for v in rows if v['stage']=='runtime-start']
            assert {v['pid'] for v in starts}=={r['serverPid'],r['servicePid']}
            assert len(starts)==2 and all(v['qpcFrequency']==10000000 for v in starts)
            samples=[v for v in rows if v['stage']=='runtime-sample']
            assert max(v['dropped'] for v in samples)==0
            assert not any(v['stage']=='runtime-limit' for v in rows)
            request_joins=[]
            for begin in [v for v in rows if v['stage']=='client-begin']:
                joined=sorted([v for v in rows if v.get('id')==begin['id']],key=lambda v:v['qpc'])
                ends=[v for v in joined if v['stage'] in ('client-end','client-error')]
                assert len(ends)==1 and ends[0]['stage']=='client-end' and ends[0]['detail']=='Ok'
                stages=collections.Counter(v['stage'] for v in joined)
                for stage in ('gateway-received','gateway-queued','gateway-execute-begin','gateway-execute-end','gateway-send-begin','gateway-send-end'):
                    assert stages[stage]==1, (r['id'], begin['operation'],stage)
                request_joins.append({'id':begin['id'],'operation':begin['operation'],'milliseconds':(ends[0]['qpc']-begin['qpc'])/10000})
            checkpoints=[];pending={}
            for v in rows:
                if v['stage']=='fixture-checkpoint-begin': pending[v['pid']]=v['qpc']
                if v['stage']=='fixture-checkpoint-end':
                    assert v['detail']=='True'
                    checkpoints.append((v['qpc']-pending.pop(v['pid']))/10000)
            assert not pending
            inputs=[v for v in rows if v['stage']=='fixture-input']
            assert any(a['detail']=='stop-all' and b['detail']=='run' for a,b in zip(inputs,inputs[1:]))
            result['diagnostic']={'requests':len(request_joins),'requestJoins':request_joins,
                'maxRequestMilliseconds':max(v['milliseconds'] for v in request_joins),
                'checkpointMilliseconds':checkpoints,'maxSamplerGapMilliseconds':max(v['gapMilliseconds'] for v in samples),
                'droppedRecords':0,'etwAvailable':False}
        else:
            assert not rows
        results.append(result)
    subprocess.run(['git','diff','--check'],cwd=ROOT,check=True)
    return {'result':'8/8 functional matrix passed; ETW blocked by launch timeout and canceled elevation; T20.4 remains incomplete',
            'functionalRuns':8,'functionalPasses':8,'phaseWaitsPassed':96,'assertionsPassed':208,
            'startTransitionsPassed':40,'totalFixtureWallMilliseconds':sum(r['wallMilliseconds'] for r in m['runs']),
            'sourceHashesVerified':len(m['sources']),'priorRecoverySelectedSourceHashesVerified':len(source['sources']),
            'frozenBuildFiles':len(m['frozenBuildFiles']),'archives':archives,
            'verificationTools':{str(p.relative_to(ROOT)):shared.digest(p) for p in (Path(__file__).resolve(),
              ROOT/'tools/analysis/recover_dummy_player_t20_recovery_etw.py')},
            'mainManifest':{'path':str((FINAL/'manifest.json').relative_to(ROOT)),**shared.digest(FINAL/'manifest.json')},
            'etwRecoveryManifest':{'path':str((RECOVERY/'manifest.json').relative_to(ROOT)),**shared.digest(RECOVERY/'manifest.json')},
            'etwCapturedRuns':0,'etwCalibrated':False,'longHistoricalPauseResolved':False,
            'thresholdsUnchanged':m['limits'],'runs':results,'t205Executed':False}


if __name__=='__main__':
    parser=argparse.ArgumentParser();parser.add_argument('--check',action='store_true');args=parser.parse_args()
    result=summarize(args.check)
    data=(json.dumps(result,ensure_ascii=False,indent=2)+'\n').encode('utf8')
    output=OUT/'summary.json'
    if args.check: assert output.read_bytes()==data, 'Summary changed'
    else: output.write_bytes(data)
    print('PASS: 8 runs / 96 waits / 208 assertions / frozen sources and binaries / immutable evidence verified; ETW incomplete')