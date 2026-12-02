#!/usr/bin/env python3
"""T20.4: one serial functional attempt; reserved restart budget and paired dumps."""
from __future__ import annotations
import argparse
from datetime import datetime
import json
import os
from pathlib import Path
import shutil
import subprocess
import tempfile
import uuid
import investigate_dummy_player_t20_functional_snapshots as functional
import investigate_dummy_player_t20_snapshots as snap
import investigate_dummy_player_t20_startup as shared
ROOT=shared.ROOT
HERE=ROOT/'tools/analysis/t20_4_paired'
SELF='tools/analysis/investigate_dummy_player_t20_paired_snapshots.py'
def sources():
    return {**functional.sources(),**{str(p.relative_to(ROOT)):shared.digest(p) for p in [ROOT/SELF,*sorted(HERE.glob('*.cs'))]}}
def prepare(output,buildroot):
    directory=functional.prepare(output,buildroot)
    shutil.copyfile(HERE/'SnapshotTool.cs',directory/'SnapshotTool.cs')
    path=directory/'GameplayTests.cs';text=path.read_text(encoding='utf-8')
    text=functional.replace(text,'string label=(startup?"wait-startup-":"wait-long-")+waitId;','string label=(description=="explicit run can restart stopped role"?"wait-critical-":startup?"wait-startup-":"wait-long-")+waitId;')
    text=functional.replace(text,'while (!done() && clock.ElapsedMilliseconds < 20000) { pump(); Thread.Sleep(10); }','while (!done() && clock.ElapsedMilliseconds < 20000) { PairedProgress.Touch(1); pump(); PairedProgress.Touch(2); Thread.Sleep(10); PairedProgress.Touch(3); }')
    text=functional.replace(text,'Process.Start(); Process.BeginOutputReadLine(); Process.BeginErrorReadLine();','Process.Start(); PairedProgress.Service(Process.Id); Process.BeginOutputReadLine(); Process.BeginErrorReadLine();')
    text+='\n'+(HERE/'PairedProgress.cs').read_text(encoding='utf-8');path.write_text(text,encoding='utf-8')
    path=directory/'FunctionalEntry.cs';text=path.read_text()
    text=functional.replace(text,'LiveInitialization.Initialize(root);','LiveInitialization.Initialize(root); PairedProgress.Initialize(root);')
    text=functional.replace(text,'   LiveInitialization.Complete();','   File.WriteAllText(Path.Combine(root,"progress-metrics.json"),Protocol.Json().Serialize(new {qpcFrequency=Stopwatch.Frequency,PairedProgress.Calls,PairedProgress.TotalQpc,PairedProgress.MaxQpc}));\n   LiveInitialization.Complete();')
    path.write_text(text,encoding='utf-8')
    return directory

def main():
    parser=argparse.ArgumentParser(description=__doc__);parser.add_argument('--etw-preflight',required=True,type=Path);args=parser.parse_args()
    etw=json.loads(args.etw_preflight.read_text(encoding='utf-8-sig'))
    starts={r['tool']:r['exitCode'] for r in etw['records'] if r['tool'] in ['logman','wpr']}
    assert set(starts)=={'logman','wpr'} and all(v!=0 for v in starts.values())
    # A fixed, finite matrix, declared before any build or game. No retries after failures.
    matrix=[{'id':f'{i:02d}-full-functional-paired','diagnostics':True,'mode':'--functional-only'} for i in [1]]
    runid=datetime.now().strftime('%Y%m%d-%H%M%S')+'-'+uuid.uuid4().hex[:8]
    output=ROOT/'docs/design/evidence/t20.4-paired-snapshots'/runid;output.mkdir(parents=True)
    buildroot=Path(tempfile.mkdtemp(prefix='ZirconT204Paired-build-'))
    manifest={'schemaVersion':1,'kind':'T20.4-paired-functional-snapshots','startUtc':shared.utc(),'sourceFiles':sources(),'gitHead':subprocess.check_output(['git','rev-parse','HEAD'],cwd=ROOT,text=True).strip(),'buildRoot':str(buildroot),'matrixDeclaredBeforeBuild':matrix,'runs':[],'status':'preparing','gcMode':'Default','gcNoAffinitizeOverride':False,'originalUntilMilliseconds':20000,'watchdogSecondsPerRun':180,'maximumGeneralPairs':0,'reservedCriticalPairs':1,'criticalDescription':'explicit run can restart stopped role','thresholdMilliseconds':{'critical':1000,'mainProgressStall':1500,'startupWait':4000,'otherUntil':16000,'sectionOrPreLive':2000},'progressStep':{'1':'before pump','2':'after pump, before Sleep(10)','3':'after Sleep(10)'},'etwStatus':'Original failed preflight retained; no scheduler or CLR Suspend events.','limitations':['Full 0x1826 dumps use separate workers bounded at 15s each; incomplete dumps retained. Server then BotService captures are sequential and perturb both processes through normal IPC.','Critical threshold is deliberately below normal restart polling time; a critical capture alone is not a reproduced defect.','Main progress QPC is an independent probe in a temporary fixture; it does not prove thread scheduling or GC.','Diagnostic main-progress touches change the temporary Until body but preserve original predicate, timeout, pump and sleep decisions.','The final attempt is intentionally one bounded run; it cannot establish historical failure cause or capacity acceptance.'],'dac':{'path':str(snap.DAC),**shared.digest(snap.DAC)}}
    shared.write(output/'manifest.json',manifest);shutil.copyfile(args.etw_preflight,output/'etw-preflight.json')
    for rel in manifest['sourceFiles']:
        dest=output/'executed-sources'/rel;dest.parent.mkdir(parents=True,exist_ok=True);shutil.copyfile(ROOT/rel,dest)
    print('EVIDENCE '+str(output),flush=True)
    try:
        directory=prepare(output,buildroot)
        manifest['instrumentedSources']={str(p.relative_to(output)):shared.digest(p) for p in directory.iterdir() if p.is_file()}
        shared.write(output/'manifest.json',manifest)
        manifest['toolBuild']=snap.run_command(['dotnet','build',directory/'SnapshotTool.csproj','--configuration','Release','--output',buildroot/'tools','-p:RestoreLockedMode=true',f'-p:BaseIntermediateOutputPath={buildroot / "tool-obj"}/','--nologo','--verbosity','minimal'],output/'tool-build.txt')
        tool=buildroot/'tools/SnapshotTool.exe'
        # Negative boundary before launching either process.
        invalid=subprocess.run([str(tool),'observe',str(ROOT),str(output/'invalid-root.jsonl')],capture_output=True,text=True)
        assert invalid.returncode!=0 and 'Marked temporary fixture required' in invalid.stderr and not (output/'invalid-root.jsonl').exists()
        manifest['negativeBoundary']={'workspaceRootRejected':True,'exitCode':invalid.returncode}
        root,marker=snap.fixture();(root/'bin').mkdir();(root/'service').mkdir()
        compiler=Path(os.environ['WINDIR'])/'Microsoft.NET/Framework64/v4.0.30319/csc.exe'
        manifest['calibrationBuild']=snap.run_command([compiler,'/nologo','/target:exe','/platform:x64',f'/out:{root / "bin/Server.exe"}','/r:System.Web.Extensions.dll',snap.HERE/'LiveInitialization.cs',HERE/'PairedProgress.cs',HERE/'PairedCalibration.cs'],output/'calibration-build.txt')
        shutil.copyfile(root/'bin/Server.exe',root/'service/BotService.exe')
        manifest['status']='calibrating';shared.write(output/'manifest.json',manifest)
        result=snap.execute(root,[root/'bin/Server.exe',root,marker],output/'calibration',tool);manifest['calibrationRun']=result
        assert result.get('exitCode')==0 and result.get('observerExitCode')==0 and not result.get('harnessError')
        manifest['calibrationAnalysis']=snap.analyze_dumps(output/'calibration',tool)
        events=[json.loads(l) for l in (output/'calibration/snapshots.jsonl').read_text().splitlines()]
        captures=[e for e in events if e['stage']=='capture-begin']
        assert [e['budget'] for e in captures]==['reserved-critical']
        for role in ['server','service']:
            stacks=json.loads((output/f'calibration/slow-01-{role}.stacks.json').read_text())
            assert any('WaitForPairedCalibrationLock' in (f.get('method') or '') for r in stacks['runtimes'] for t in r['threads'] for f in t['frames'])
        manifest['calibrationVerified']={'bothProcessesKnownLockRecovered':True,'reservedCriticalOnlyPolicyVerified':True,'criticalKnownLockLabel':captures[0]['trigger']['Label'],'schedulerOrClrSuspensionCalibrated':False}
        manifest['status']='building-game';shared.write(output/'manifest.json',manifest)
        manifest['builds']=functional.build_game(directory,buildroot,output)
        manifest['buildOutputDigests']={str(p.relative_to(buildroot)):shared.digest(p) for p in sorted(buildroot.rglob('*')) if p.is_file() and p.suffix in {'.exe','.dll','.config','.json'}}
        manifest['status']='running';shared.write(output/'manifest.json',manifest)
        for item in matrix:
            root,marker=snap.fixture()
            for name in ['bin','service']:shutil.copytree(buildroot/name,root/name)
            for name in ['bots.example.json','bots.gameplay.example.json']:shutil.copyfile(ROOT/'BotService'/name,root/name)
            env=os.environ.copy();env['ZIRCON_BOT_TRACE_DIRECTORY']=str(root/'runtime-trace')
            result=snap.execute(root,[root/'bin/Server.exe',root,marker,root/'service/BotService.exe','--functional-only'],output/item['id'],tool,env)
            for name in ['functional-waits.json','process-metrics.json','progress-metrics.json']:
                if (root/name).exists():shutil.copyfile(root/name,output/item['id']/name)
            for capture_log in root.glob('slow-*.capture.jsonl'):shutil.copyfile(capture_log,output/item['id']/capture_log.name)
            manifest['runs'].append({**item,**result});shared.write(output/'manifest.json',manifest)
            if result.get('exitCode')!=0 or result.get('observerExitCode')!=0 or result.get('harnessError'):break
        manifest['status']='analyzing';shared.write(output/'manifest.json',manifest)
        manifest['dumpAnalyses']={r['id']:snap.analyze_dumps(output/r['id'],tool) for r in manifest['runs']}
        manifest['status']='finished' if len(manifest['runs'])==len(matrix) and all(r.get('exitCode')==0 and r.get('observerExitCode')==0 and not r.get('harnessError') for r in manifest['runs']) else 'stopped-on-failure'
    except Exception as error:
        manifest['status']='incomplete';manifest['error']=repr(error);print('RETAINED FAILURE '+repr(error),flush=True)
    finally:
        manifest['endUtc']=shared.utc();manifest['sourcesUnchangedThroughoutMatrix']=manifest['sourceFiles']==sources()
        manifest['artifactDigests']={str(p.relative_to(output)):shared.digest(p) for p in sorted(output.rglob('*')) if p.is_file() and p.name!='manifest.json'}
        shared.write(output/'manifest.json',manifest)
    print('COMPLETE '+str(output/'manifest.json'),flush=True)
    return 0 if manifest['status']=='finished' else 1
if __name__=='__main__':raise SystemExit(main())
