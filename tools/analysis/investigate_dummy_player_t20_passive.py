#!/usr/bin/env python3
"""One passive OS wait-state attempt, with lock calibration, no game dumps."""
import argparse
from datetime import datetime
import json
import os
from pathlib import Path
import shutil
import subprocess
import tempfile
import uuid
import investigate_dummy_player_t20_paired_snapshots as paired
import investigate_dummy_player_t20_snapshots as snap
import investigate_dummy_player_t20_startup as shared
ROOT=shared.ROOT
BASE=ROOT/'docs/design/evidence/t20.4-paired-snapshots/20261117-223537-5c2782d3/manifest.json'
def main():
 base=json.loads(BASE.read_text(encoding='utf-8'));buildroot=Path(base['buildRoot'])
 runid=datetime.now().strftime('%Y%m%d-%H%M%S')+'-'+uuid.uuid4().hex[:8]
 output=ROOT/'docs/design/evidence/t20.4-passive'/runid;output.mkdir(parents=True)
 toolroot=Path(tempfile.mkdtemp(prefix='ZirconT204Passive-tool-'));directory=output/'instrumented-sources';directory.mkdir()
 shutil.copyfile(paired.HERE/'PassiveTool.cs',directory/'SnapshotTool.cs')
 for name in ['SnapshotTool.csproj','packages.lock.json']:shutil.copyfile(snap.HERE/name,directory/name)
 sources=paired.sources();sources['tools/analysis/investigate_dummy_player_t20_passive.py']=shared.digest(Path(__file__))
 m={'kind':'T20.4-passive-OS-wait-state','status':'preparing','startUtc':shared.utc(),'sourceFiles':sources,'baseManifest':{'path':str(BASE.relative_to(ROOT)),**shared.digest(BASE)},'matrixDeclaredBeforeExecution':[{'id':'01-full-functional-no-dump','mode':'--functional-only'}],'runs':[],'gcMode':'Default','gameDumpCaptureEnabled':False,'expectedProbeIntervalMilliseconds':50,'osThreadSampleIntervalMillisecondsWhenStale':250,'limitations':['OS samples are per-thread sequential, not atomic; WaitReason alone does not identify CLR GC.','No live suspension or dump capture; shared main progress fixture matches frozen base binaries.','Calibrated lock wait does not calibrate scheduling or CLR suspension.']}
 for rel in sources:
  dest=output/'executed-sources'/rel;dest.parent.mkdir(parents=True,exist_ok=True);shutil.copyfile(ROOT/rel,dest)
 shared.write(output/'manifest.json',m);print('EVIDENCE '+str(output),flush=True)
 try:
  m['build']=snap.run_command(['dotnet','build',directory/'SnapshotTool.csproj','--configuration','Release','--output',toolroot/'tools','-p:RestoreLockedMode=true',f'-p:BaseIntermediateOutputPath={toolroot / "obj"}/','--nologo','--verbosity','minimal'],output/'tool-build.txt')
  tool=toolroot/'tools/SnapshotTool.exe'
  calibrationRoot=Path(base['calibrationRun']['root']);root,marker=snap.fixture();(root/'bin').mkdir();(root/'service').mkdir()
  for name in ['bin/Server.exe','service/BotService.exe']:shutil.copyfile(calibrationRoot/name,root/name)
  result=snap.execute(root,[root/'bin/Server.exe',root,marker],output/'calibration',tool);m['calibrationRun']=result
  assert result.get('exitCode')==result.get('observerExitCode')==0
  events=[json.loads(l) for l in (output/'calibration/snapshots.jsonl').read_text().splitlines()]
  osrows=[e for e in events if e['stage']=='os-threads'];assert osrows and not any(e['stage']=='capture-begin' for e in events)
  assert any(t.get('main') and t.get('state')=='Wait' for e in osrows for t in e['threads'])
  m['calibrationVerified']={'mainWaitStateObserved':True,'osSnapshots':len(osrows),'noCapture':True}
  m['status']='running';shared.write(output/'manifest.json',m)
  root,marker=snap.fixture()
  for name in ['bin','service']:shutil.copytree(buildroot/name,root/name)
  for name in ['bots.example.json','bots.gameplay.example.json']:shutil.copyfile(ROOT/'BotService'/name,root/name)
  env=os.environ.copy();env['ZIRCON_BOT_TRACE_DIRECTORY']=str(root/'runtime-trace')
  result=snap.execute(root,[root/'bin/Server.exe',root,marker,root/'service/BotService.exe','--functional-only'],output/'01-full-functional-no-dump',tool,env)
  for name in ['functional-waits.json','process-metrics.json','progress-metrics.json']:
   if (root/name).exists():shutil.copyfile(root/name,output/'01-full-functional-no-dump'/name)
  m['runs'].append({'id':'01-full-functional-no-dump',**result});m['status']='finished' if result.get('exitCode')==result.get('observerExitCode')==0 and not result.get('harnessError') else 'stopped-on-failure'
 except Exception as error:m['status']='incomplete';m['error']=repr(error);print('RETAINED FAILURE '+repr(error),flush=True)
 finally:
  m['endUtc']=shared.utc();m['artifactDigests']={str(p.relative_to(output)):shared.digest(p) for p in sorted(output.rglob('*')) if p.is_file() and p.name!='manifest.json'};shared.write(output/'manifest.json',m)
 print('COMPLETE '+str(output/'manifest.json'),flush=True)
 return 0 if m['status']=='finished' else 1
if __name__=='__main__':raise SystemExit(main())
