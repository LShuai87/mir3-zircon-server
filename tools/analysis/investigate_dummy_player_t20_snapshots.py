#!/usr/bin/env python3
"""T20.4 calibrated, bounded out-of-process snapshots; isolated diagnostics only."""
from __future__ import annotations
import argparse
from datetime import datetime
import json
import os
from pathlib import Path
import shutil
import subprocess
import tempfile
import time
import uuid
import investigate_dummy_player_t20_initialization as init
import investigate_dummy_player_t20_startup as shared

ROOT=shared.ROOT
HERE=ROOT/'tools/analysis/t20_4_snapshot'
DAC=Path(os.environ['WINDIR'])/'Microsoft.NET/Framework64/v4.0.30319/mscordacwks.dll'
FILES=['tools/analysis/investigate_dummy_player_t20_snapshots.py']+[str(p.relative_to(ROOT)) for p in sorted(HERE.iterdir()) if p.is_file()]

def sources():
    return {**init.source_hashes(),**{p:shared.digest(ROOT/p) for p in FILES}}

def run_command(command,log,timeout=180):
    begin=shared.utc()
    with log.open('wb') as stream:
        completed=subprocess.run([str(v) for v in command],cwd=ROOT,stdout=stream,stderr=subprocess.STDOUT,timeout=timeout)
    result={'command':[str(v) for v in command],'startUtc':begin,'endUtc':shared.utc(),'exitCode':completed.returncode}
    if completed.returncode: raise RuntimeError(f'Command failed ({completed.returncode}); see {log}')
    return result

def fixture():
    root=Path(tempfile.gettempdir())/('ZirconBotGameplayTests-'+uuid.uuid4().hex)
    root.mkdir();marker=uuid.uuid4().hex
    (root/'.fixture').write_text(marker,encoding='utf-8')
    (root/'live-state.bin').write_bytes(bytes(512))
    return root,marker

def execute(root,command,dest,tool,env=None):
    dest.mkdir(parents=True,exist_ok=True)
    record={'root':str(root),'command':[str(v) for v in command],'startUtc':shared.utc(),'watchdogExpired':False}
    observer=None;target=None
    try:
        with (dest/'observer-console.txt').open('wb') as out:
            observer=subprocess.Popen([str(tool),'observe',str(root),str(root/'snapshots.jsonl')],stdout=out,stderr=subprocess.STDOUT)
            deadline=time.monotonic()+30
            while not ((root/'snapshots.jsonl').exists() and (root/'snapshots.jsonl').stat().st_size):
                if observer.poll() is not None or time.monotonic()>deadline: raise RuntimeError('Snapshot observer readiness failed')
                time.sleep(.025)
            record['observerReadyUtc']=shared.utc()
            with (dest/'console.txt').open('wb') as log:
                record['fixtureLaunchUtc']=shared.utc();begin=time.monotonic()
                target=subprocess.Popen([str(v) for v in command],cwd=root,env=env,stdout=log,stderr=subprocess.STDOUT)
                record['pid']=target.pid
                shared.write(root/'target-writing.json',{'pid':target.pid})
                (root/'target-writing.json').replace(root/'target.json')
                try:record['exitCode']=target.wait(timeout=180)
                except subprocess.TimeoutExpired:
                    record['watchdogExpired']=True;record['exitCode']=None;shared.stop_owned(root)
                record['wallMilliseconds']=(time.monotonic()-begin)*1000
            try:observer.wait(timeout=15)
            except subprocess.TimeoutExpired:
                observer.terminate();observer.wait(timeout=5);record['observerTerminatedAtBound']=True
            record['observerExitCode']=observer.returncode
            if observer.returncode:raise RuntimeError('Snapshot observer failed')
    except Exception as error:
        record['harnessError']=repr(error);shared.stop_owned(root)
    finally:
        if observer and observer.poll() is None:observer.terminate();observer.wait(timeout=5)
        if target and target.poll() is None:shared.stop_owned(root);target.wait(timeout=5)
        for pattern in ['startup-phases.json','initialization-timings.json','live-events.json','live-state.bin','target.json','snapshots.jsonl','slow-*.dmp','service-*.log','proxy-*.json','proxy-*.log','runtime-trace/*.jsonl']:
            for source in root.glob(pattern):
                target_path=dest/source.relative_to(root);target_path.parent.mkdir(parents=True,exist_ok=True);shutil.copyfile(source,target_path)
        for name in ['bin/Server.exe','bin/Server.exe.config','service/BotService.exe','service/BotService.exe.config']:
            path=root/name
            if path.exists():
                record.setdefault('binariesAndConfigs',{})[name]=shared.digest(path)
                if name.endswith('.config'):
                    target_path=dest/'configs'/name;target_path.parent.mkdir(parents=True,exist_ok=True);shutil.copyfile(path,target_path)
        record['endUtc']=shared.utc();shared.write(dest/'run.json',record)
    print(dest.name+' exit='+str(record.get('exitCode'))+' ms='+str(round(record.get('wallMilliseconds',0)))+' dumps='+str(len(list(dest.glob('*.dmp')))),flush=True)
    return record

def analyze_dumps(dest,tool):
    results=[]
    for dump in sorted(dest.glob('*.dmp')):
        result=run_command([tool,'analyze',dump,dump.with_suffix('.stacks.json'),DAC],dump.with_suffix('.analysis.txt'),120)
        results.append(result)
    return results

def instrument(buildroot,output):
    copies=init.instrument(buildroot,output,checkpoint_detail=True)
    original=(ROOT/'tools/analysis/t20_4_startup/InitializationTiming.cs').read_text(encoding='utf-8-sig')
    original=init.replace_once(original,'        long qpc=Stopwatch.GetTimestamp();','        LiveInitialization.Publish(name,true);\n        long qpc=Stopwatch.GetTimestamp();')
    original=init.replace_once(original,'        if(marks.Count>160) throw new InvalidOperationException("Initialization mark bound exceeded");','        if(marks.Count>160) throw new InvalidOperationException("Initialization mark bound exceeded");\n        LiveInitialization.Publish(name,false);')
    original=init.replace_once(original,'        InitializationTiming.Mark("entry");\n','')
    original=init.replace_once(original,'        int code=1;','        LiveInitialization.Initialize(root); InitializationTiming.Mark("entry");\n        int code=1;')
    original=init.replace_once(original,'InitializationTiming.Save(root,code);','InitializationTiming.Save(root,code); LiveInitialization.Complete();')
    original+='\n'+(HERE/'LiveInitialization.cs').read_text(encoding='utf-8-sig')
    rel='tools/analysis/t20_4_startup/InitializationTiming.cs'
    path=output/'instrumented-sources'/rel;path.parent.mkdir(parents=True,exist_ok=True);path.write_text(original,encoding='utf-8');copies[rel]=path
    harness=copies['tools/analysis/t20_4_startup/StartupHarness.cs']
    text=harness.read_text(encoding='utf-8')
    text=init.replace_once(text,'        try { Until(pump, done, phase, service); passed = true; }','        InitializationTiming.Mark("wait-"+phase+"-begin");\n        try { Until(pump, done, phase, service); passed = true; }')
    text=init.replace_once(text,'            long end = Stopwatch.GetTimestamp();','            long end = Stopwatch.GetTimestamp(); InitializationTiming.Mark("wait-"+phase+"-end");')
    harness.write_text(text,encoding='utf-8')
    return copies

def seal(output,manifest):
    manifest['endUtc']=shared.utc();manifest['sourcesUnchangedThroughoutMatrix']=manifest['sourceFiles']==sources()
    manifest['artifactDigests']={str(p.relative_to(output)):shared.digest(p) for p in sorted(output.rglob('*')) if p.is_file() and p.name!='manifest.json'}
    shared.write(output/'manifest.json',manifest)

def main():
    parser=argparse.ArgumentParser(description=__doc__);parser.add_argument('--etw-preflight',type=Path,required=True);args=parser.parse_args()
    etw=json.loads(args.etw_preflight.read_text(encoding='utf-8-sig'))
    starts={r['tool']:r['exitCode'] for r in etw['records'] if r['tool'] in ['logman','wpr']}
    if set(starts)!={'logman','wpr'} or any(v==0 for v in starts.values()):raise RuntimeError('Available ETW must be integrated and calibrated')
    runid=datetime.now().strftime('%Y%m%d-%H%M%S')+'-'+uuid.uuid4().hex[:8]
    output=ROOT/'docs/design/evidence/t20.4-snapshots'/runid;output.mkdir(parents=True)
    buildroot=Path(tempfile.mkdtemp(prefix='ZirconT204Snapshot-build-'))
    matrix=[{'id':'01-proxy-trace-0','route':'proxy','diagnostics':False},{'id':'02-proxy-trace-1','route':'proxy','diagnostics':True}]
    manifest={'schemaVersion':1,'kind':'T20.4-calibrated-snapshot-diagnostic-not-capacity','startUtc':shared.utc(),'gitHead':subprocess.check_output(['git','rev-parse','HEAD'],cwd=ROOT,text=True).strip(),'sourceFiles':sources(),'buildRoot':str(buildroot),'matrixDeclaredBeforeBuild':matrix,'runs':[],'stopOnFirstFailure':True,'phaseWaitMilliseconds':20000,'gcMode':'Default','gcNoAffinitizeOverride':False,'snapshotObserverEnabledInAllRuns':True,'calibration':'Known managed lock wait only; NOT a CLR suspension/scheduler calibration.','etwStatus':'Original failed preflight reused; no ETW captured.','snapshotBounds':{'pollMilliseconds':50,'initializationTriggerMilliseconds':2000,'phaseWaitTriggerMilliseconds':4000,'maximumDumpsPerProcess':2,'watchdogSeconds':180},'limitations':['Snapshot capture may pause the target and perturb later measurements; capture windows are recorded.','No continuous scheduler/CLR events, no proof from missing GC increments.','All runs use live marker bracketing plus an external observer; trace-0 is NOT observer-free.','New fixture identity; passing attempts do not resolve historical timeouts or constitute capacity acceptance.'],'dac':{'path':str(DAC),**shared.digest(DAC)},'status':'preparing'}
    shared.write(output/'manifest.json',manifest);shutil.copyfile(args.etw_preflight,output/'etw-preflight.json')
    for rel in manifest['sourceFiles']:
        dest=output/'executed-sources'/rel;dest.parent.mkdir(parents=True,exist_ok=True);shutil.copyfile(ROOT/rel,dest)
    print('EVIDENCE '+str(output),flush=True)
    try:
        manifest['toolBuild']=run_command(['dotnet','build',HERE/'SnapshotTool.csproj','--configuration','Release','--output',buildroot/'tools','-p:RestoreLockedMode=true',f'-p:BaseIntermediateOutputPath={buildroot / "tool-obj"}/','--nologo','--verbosity','minimal'],output/'tool-build.txt')
        tool=buildroot/'tools/SnapshotTool.exe'
        root,marker=fixture();(root/'bin').mkdir()
        compiler=Path(os.environ['WINDIR'])/'Microsoft.NET/Framework64/v4.0.30319/csc.exe'
        manifest['calibrationBuild']=run_command([compiler,'/nologo','/target:exe','/platform:x64',f'/out:{root / "bin/Server.exe"}','/r:System.Web.Extensions.dll',HERE/'LiveInitialization.cs',HERE/'SnapshotCalibration.cs'],output/'calibration-build.txt')
        manifest['status']='calibrating';shared.write(output/'manifest.json',manifest)
        calibration=execute(root,[root/'bin/Server.exe',root,marker],output/'calibration',tool)
        manifest['calibrationRun']=calibration;shared.write(output/'manifest.json',manifest)
        if calibration.get('exitCode')!=0 or calibration.get('harnessError') or calibration.get('observerExitCode')!=0:raise RuntimeError('Calibration execution failed; game matrix not started')
        manifest['calibrationAnalysis']=analyze_dumps(output/'calibration',tool)
        dumps=list((output/'calibration').glob('*.stacks.json'))
        if len(dumps)!=1:raise RuntimeError('Calibration must capture exactly one known wait')
        stack=json.loads(dumps[0].read_text(encoding='utf-8'))
        log=[json.loads(line) for line in (output/'calibration/snapshots.jsonl').read_text().splitlines()]
        trigger=next(row['trigger'] for row in log if row['stage']=='capture-begin')
        thread=next(t for runtime in stack['runtimes'] for t in runtime['threads'] if t['osThreadId']==trigger['ThreadId'])
        if not any('WaitForCalibrationLock' in (f['method'] or '') for f in thread['frames']):raise RuntimeError('Calibration failed to recover known main-thread wait frame')
        manifest['calibrationVerified']={'triggerThreadId':trigger['ThreadId'],'knownWaitMethodRecovered':True,'nativeSuspensionCalibrated':False}
        copies=instrument(buildroot,output);manifest['instrumentedSources']={str(p.relative_to(output)):shared.digest(p) for p in copies.values()}
        manifest['status']='building-game';shared.write(output/'manifest.json',manifest)
        manifest['builds']=init.build(buildroot,output,copies)
        manifest['buildOutputDigests']={str(p.relative_to(buildroot)):shared.digest(p) for p in sorted(buildroot.rglob('*')) if p.is_file() and p.suffix in {'.exe','.dll','.config','.json'}}
        manifest['status']='running';shared.write(output/'manifest.json',manifest)
        for item in matrix:
            root,marker=fixture()
            for name in ['bin','service']:shutil.copytree(buildroot/name,root/name)
            env=os.environ.copy();env.pop('ZIRCON_BOT_TRACE_DIRECTORY',None)
            if item['diagnostics']:env['ZIRCON_BOT_TRACE_DIRECTORY']=str(root/'runtime-trace')
            record=execute(root,[root/'bin/Server.exe',root,marker,root/'service/BotService.exe',item['route']],output/item['id'],tool,env)
            manifest['runs'].append({**item,**record});shared.write(output/'manifest.json',manifest)
            if record.get('exitCode')!=0 or record.get('observerExitCode')!=0 or record.get('harnessError') or record['watchdogExpired']:break
        # Analyze all retained game dumps only after the serial matrix stops.
        manifest['dumpAnalyses']={r['id']:analyze_dumps(output/r['id'],tool) for r in manifest['runs']}
        manifest['status']='finished' if len(manifest['runs'])==len(matrix) and all(r.get('exitCode')==0 and not r.get('harnessError') for r in manifest['runs']) else 'stopped-on-failure'
    except Exception as error:
        manifest['status']='incomplete';manifest['error']=repr(error);print('RETAINED FAILURE '+repr(error),flush=True)
    finally:seal(output,manifest)
    print('COMPLETE '+str(output/'manifest.json'),flush=True)
    return 0 if manifest['status']=='finished' else 1

if __name__=='__main__':raise SystemExit(main())
