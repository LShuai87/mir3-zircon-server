#!/usr/bin/env python3
"""T20.4 kernel blocking stacks and bounded predeclared full functional attempts.

Only the collector is elevated. Each target stays at the user's normal token.
Default production GC configuration; no scheduling changes or dump capture.
"""
from __future__ import annotations
import argparse
from datetime import datetime
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import tempfile
import uuid
import investigate_dummy_player_t20_etw as etw
import investigate_dummy_player_t20_initialization as init
import investigate_dummy_player_t20_snapshots as snap
import investigate_dummy_player_t20_startup as shared

ROOT = shared.ROOT
HERE = ROOT / 'tools/analysis/t20_4_wait_stacks'

def verify_stacks(directory, metas):
    rows = etw.rows(directory/'wait-stacks.jsonl')
    checks = []
    for meta in metas:
        for phase in ['sleep','lock']:
            matches = [row for row in rows if row['oldTid']==meta['tid'] and meta[phase+'Begin']<=row['qpc']<=meta[phase+'End'] and row['frames']]
            assert matches, ('Missing known blocking stack',meta['pointerBytes'],phase)
            assert any(any(frame['module'].lower().endswith('ntdll.dll') for frame in row['frames']) for row in matches), ('Missing ntdll mapping',phase)
            checks.append({'pointerBytes':meta['pointerBytes'],'tid':meta['tid'],'phase':phase,'matchingStacks':len(matches)})
    return checks

def prepare(repetitions=1):
    assert 1<=repetitions<=2
    output = ROOT / 'docs/design/evidence/t20.4-functional-wait-stacks' / (datetime.now().strftime('%Y%m%d-%H%M%S') + '-' + uuid.uuid4().hex[:8])
    output.mkdir(parents=True)
    toolroot = Path(tempfile.mkdtemp(prefix='ZirconT204WaitStacks-build-'))
    matrix = [{'id': f'{index:02d}-{route}-default-gc', 'capture': 'game' if repetitions==1 else f'game-{index:02d}',
               'route': route, 'noAffinitize': False, 'diagnostics': True}
              for index, route in enumerate(['proxy']*repetitions, 1)]
    files = {ROOT / rel for rel in snap.sources()}
    files.update([Path(__file__), ROOT/'tools/analysis/investigate_dummy_player_t20_etw.py',
                  ROOT/'tools/analysis/t20_4_etw/EtwTool.cs', ROOT/'tools/analysis/t20_4_etw/EtwTool.csproj',
                  ROOT/'tools/analysis/t20_4_etw/packages.lock.json', HERE/'EtwCalibration.cs'])
    files.update(p for p in HERE.iterdir() if p.is_file())
    files.add(ROOT/'tools/analysis/t20_4_paired/PassiveTool.cs')
    files.add(ROOT/'tools/analysis/investigate_dummy_player_t20_wait_stacks.py')
    files.update(p for p in (ROOT/'tools/analysis/t20_4_affinity').glob('*') if p.is_file())
    manifest = {'schemaVersion': 1, 'kind': 'T20.4-functional-blocking-stacks', 'status': 'preparing',
                'startUtc': shared.utc(), 'toolRoot': str(toolroot), 'matrixDeclaredBeforeBuild': matrix,
                'matrixDeclaredBeforeExecution': matrix, 'runs': [], 'originalUntilMilliseconds': 20000,
                'phaseWaitMilliseconds': 20000, 'gameWatchdogSeconds': 180,
                'collectorCircularMegabytes':1024, 'stackCompression':True,
                'sourceFiles': {str(p.relative_to(ROOT)): shared.digest(p) for p in sorted(files)},
                'baseManifest': {'path': str(etw.BASE.relative_to(ROOT)), **shared.digest(etw.BASE)},
                'productionBehaviorOrConfigurationChanged': False, 't205Executed': False,
                'causalClosure': False, 'faultInjection': False,
                'observer': {'pollMilliseconds': 100, 'readOnly': True, 'threadSuspension': False, 'dumps': False},
                'limitations': ['Local diagnostic comparison only; not a capacity or deployment acceptance.',
                                'Affinity is sampled; unobserved changes between samples cannot be excluded.',
                                'Blocking stacks identify entry paths; kernel/device latency still requires separate proof.',
                                'Passing new runs cannot retroactively prove historical timeouts.']}
    shared.write(output/'manifest.json', manifest)
    print('EVIDENCE ' + str(output), flush=True)
    try:
        baseline = etw.read(etw.BASE)
        for rel, expected in baseline['sourceFiles'].items():
            if not rel.startswith('tools/') and Path(rel).suffix.lower() in {'.cs','.csproj','.config','.props','.targets'}:
                assert shared.digest(ROOT/rel) == expected, ('Production/test source drift', rel)
        for rel in manifest['sourceFiles']:
            dest = output/'executed-sources'/rel
            dest.parent.mkdir(parents=True, exist_ok=True)
            shutil.copyfile(ROOT/rel, dest)
        collector = toolroot/'collector-source'
        collector.mkdir()
        original = (HERE/'EtwTool.cs').read_text(encoding='utf-8-sig')
        (collector/'EtwTool.cs').write_text(original, encoding='utf8')
        generated = output/'generated-sources'
        generated.mkdir()
        shutil.copyfile(collector/'EtwTool.cs', generated/'EtwTool.cs')
        for name in ['EtwTool.csproj','packages.lock.json']:
            shutil.copyfile(HERE/name, collector/name)
        manifest['collectorBuild'] = snap.run_command(['dotnet','build',collector/'EtwTool.csproj','-c','Release','-o',toolroot/'etw','-p:RestoreLockedMode=true','--nologo','--verbosity','minimal'], output/'collector-build.txt')
        observer = toolroot/'observer-source'
        observer.mkdir()
        shutil.copyfile(ROOT/'tools/analysis/t20_4_paired/PassiveTool.cs',observer/'SnapshotTool.cs')
        for name in ['SnapshotTool.csproj','packages.lock.json']:
            shutil.copyfile(ROOT/'tools/analysis/t20_4_snapshot'/name,observer/name)
        manifest['observerBuild'] = snap.run_command(['dotnet','build',observer/'SnapshotTool.csproj','-c','Release','-o',toolroot/'observer','-p:RestoreLockedMode=true','--nologo','--verbosity','minimal'],output/'observer-build.txt')
        compiler = Path(os.environ['WINDIR'])/'Microsoft.NET/Framework64/v4.0.30319/csc.exe'
        manifest['calibrationBuilds'] = [snap.run_command([compiler,'/nologo','/target:exe','/platform:'+arch,'/out:'+str(toolroot/('Calibration-'+arch+'.exe')),'/r:System.Web.Extensions.dll',HERE/'EtwCalibration.cs'],output/('calibration-build-'+arch+'.txt')) for arch in ['x64','x86']]
        focus = Path(baseline['buildRoot'])
        for rel, expected in baseline['buildOutputDigests'].items():
            assert shared.digest(focus/rel) == expected, ('Frozen functional binary drift', rel)
        manifest['buildRoot'] = str(focus)
        manifest['buildOutputDigests'] = baseline['buildOutputDigests']
        manifest['functionalBinaryIsFrozenBase'] = True
        shared.write(output/'repetitions.json', len(matrix))
        for directory in [output, output/'calibration', *[output/item['capture'] for item in matrix]]:
            directory.mkdir(exist_ok=True)
            (directory/'.t204-etw').write_text(uuid.uuid4().hex, encoding='utf8')
        manifest['toolDigests'] = {str(p.relative_to(toolroot)): shared.digest(p) for p in sorted(toolroot.rglob('*')) if p.is_file() and not any(part in {'obj','observer-obj','collector-source','observer-source'} for part in p.parts)}
        manifest['status'] = 'prepared-awaiting-collector'
    except Exception as error:
        manifest['status'] = 'preparation-failed'
        manifest['error'] = repr(error)
    shared.write(output/'manifest.json', manifest)
    print('PREPARED ' + str(output/'manifest.json'), flush=True)
    return output/'manifest.json'

def execute(path):
    path = path.resolve()
    output = path.parent
    m = etw.read(path)
    toolroot = Path(m['toolRoot'])
    assert m['status'] == 'prepared-awaiting-collector'
    for rel, expected in m['sourceFiles'].items():
        assert shared.digest(ROOT/rel) == expected, rel
    for rel, expected in m['toolDigests'].items():
        assert shared.digest(toolroot/rel) == expected, rel
    try:
        env = os.environ.copy()
        env['ZIRCON_T204_ETW_TOOL'] = str(toolroot/'etw/EtwTool.exe')
        env['ZIRCON_T204_ETW_DIR'] = str(output)
        ps = '$p=Start-Process -FilePath $env:ZIRCON_T204_ETW_TOOL -ArgumentList @("sequence", ("`""+$env:ZIRCON_T204_ETW_DIR+"`"")) -Verb RunAs -WindowStyle Hidden -PassThru; $p.Id'
        m['status'] = 'requesting-collector'
        shared.write(path,m)
        request = subprocess.run(['powershell.exe','-NoProfile','-Command',ps],env=env,capture_output=True,text=True,encoding='utf8',errors='replace',timeout=60)
        (output/'collector-launch.txt').write_text(request.stdout+request.stderr,encoding='utf8')
        assert request.returncode == 0, ('Collector launch failed', request.returncode)
        m['collectorPid'] = int(request.stdout.strip())
        m['status'] = 'calibrating'
        shared.write(path,m)
        etw.wait_file(output/'calibration/ready.json',30)
        m['calibrationRuns'] = [snap.run_command([toolroot/('Calibration-'+arch+'.exe'),output/'calibration'],output/('calibration-'+arch+'.txt'),timeout=20) for arch in ['x64','x86']]
        m['calibrationCapture'] = etw.stop_capture(output/'calibration')
        metas = [etw.read(p) for p in sorted((output/'calibration').glob('calibration-*.json'))]
        assert len(metas) == 2
        shared.write(output/'calibration/targets.json',[v['pid'] for v in metas])
        m['calibrationDecode'] = snap.run_command([toolroot/'etw/EtwTool.exe','decode',output/'calibration',output/'calibration/targets.json'],output/'calibration-decode.txt',timeout=90)
        m['calibrationStackDecode'] = snap.run_command([toolroot/'etw/EtwTool.exe','stacks',output/'calibration',output/'calibration/targets.json'], output/'calibration-stacks.txt', timeout=60)
        assert m['calibrationStackDecode']['exitCode'] == 0
        m['calibrationStackVerified'] = verify_stacks(output/'calibration',metas)
        m['calibrationVerified'] = etw.verify_calibration(output/'calibration',metas)
        shared.write(output/'calibration/verified.json',m['calibrationVerified'])
        m['status'] = 'running'
        shared.write(path,m)
        for item in m['matrixDeclaredBeforeExecution']:
            capture = output/item['capture']
            (output/(item['capture']+'-authorized')).touch()
            etw.wait_file(capture/'ready.json',30)
            root,marker = snap.fixture()
            for name in ['bin','service']:
                shutil.copytree(Path(m['buildRoot'])/name,root/name)
            for name in ['bots.example.json','bots.gameplay.example.json']:
                shutil.copyfile(ROOT/'BotService'/name,root/name)
            if item['noAffinitize']:
                config = root/'bin/Server.exe.config'
                text = config.read_text(encoding='utf-8-sig')
                text = init.replace_once(text, '</runtime>', '<GCNoAffinitize enabled="true"/></runtime>')
                config.write_text(text,encoding='utf8')
            env = os.environ.copy()
            env['ZIRCON_BOT_TRACE_DIRECTORY'] = str(root/'runtime-trace')
            dest = output/item['id']
            result = snap.execute(root,[root/'bin/Server.exe',root,marker,root/'service/BotService.exe','--functional-only'],dest,toolroot/'observer/SnapshotTool.exe',env)
            for name in ['functional-waits.json','process-metrics.json','progress-metrics.json']:
                if (root/name).exists(): shutil.copyfile(root/name,dest/name)
            m['runs'].append({'id':item['id'],'capture':item['capture'],'route':item['route'],'noAffinitize':item['noAffinitize'],**result})
            shared.write(path,m)
            item['captureResult'] = etw.stop_capture(capture)
            if result['exitCode']!=0:
                m['stoppedAfterGameFailure']=item['id']
                (output/'cancel').touch()
                break
        # Keep offline decoding outside the collector's 120s authorization wait.
        # A slow decode must not prevent the next predeclared capture from starting.
        for item, result in zip(m['matrixDeclaredBeforeExecution'],m['runs']):
            capture = output/item['capture']
            dest = output/item['id']
            samples = etw.rows(dest/'snapshots.jsonl')
            targets = sorted({result['pid']} | {v['servicePid'] for v in samples if v.get('servicePid',0)>0})
            assert len(targets) >= 2, 'Missing functional service PID'
            shared.write(capture/'targets.json',targets)
            item['decodeResult'] = snap.run_command([toolroot/'etw/EtwTool.exe','decode',capture,capture/'targets.json'],output/(item['capture']+'-decode.txt'),timeout=600)
            assert item['decodeResult']['exitCode']==0, ('Decode failed',item['id'])
            item['stackDecodeResult'] = snap.run_command([toolroot/'etw/EtwTool.exe','stacks',capture,capture/'targets.json'],output/(item['capture']+'-stacks.txt'),timeout=300)
            assert item['stackDecodeResult']['exitCode'] == 0, ('Stack decode failed',item['id'])
        m['status'] = 'captured-awaiting-causal-analysis'
    except Exception as error:
        m['status'] = 'incomplete' if m['runs'] else 'stopped-before-game'
        m['error'] = repr(error)
        print('RETAINED ' + repr(error),flush=True)
    finally:
        (output/'cancel').touch()
        for directory in [output/'calibration',*[output/item['capture'] for item in m['matrixDeclaredBeforeExecution']]]:
            (directory/'stop').touch()
            if (directory/'ready.json').exists() and not (directory/'capture.json').exists():
                try: etw.wait_file(directory/'capture.json',30)
                except TimeoutError as error: m['collectorCleanupError'] = repr(error)
        m['endUtc'] = shared.utc()
        m['sourceFilesUnchanged'] = all(shared.digest(ROOT/rel) == expected for rel,expected in m['sourceFiles'].items())
        m['artifactDigests'] = {str(p.relative_to(output)):shared.digest(p) for p in sorted(output.rglob('*')) if p.is_file() and p.name!='manifest.json'}
        shared.write(path,m)
    print('COMPLETE ' + str(path),flush=True)
    return 0 if m['status'] == 'captured-awaiting-causal-analysis' else 1

def main():
    parser = argparse.ArgumentParser(description=__doc__)
    group = parser.add_mutually_exclusive_group(required=True)
    group.add_argument('--prepare',action='store_true')
    group.add_argument('--execute',type=Path)
    parser.add_argument('--repetitions',type=int,choices=[1,2],default=1)
    args = parser.parse_args()
    if args.prepare:
        return 0 if etw.read(prepare(args.repetitions))['status'] == 'prepared-awaiting-collector' else 1
    return execute(args.execute)

if __name__ == '__main__':
    raise SystemExit(main())
