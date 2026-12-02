#!/usr/bin/env python3
"""One clone-snapshot calibration, then at most one fixed functional diagnostic."""
import argparse
from datetime import datetime
import json, os
from pathlib import Path
import shutil, tempfile, uuid
import investigate_dummy_player_t20_snapshots as snap
import investigate_dummy_player_t20_startup as shared
ROOT=shared.ROOT
BASE=ROOT/'docs/design/evidence/t20.4-paired-snapshots/20261117-223537-5c2782d3/manifest.json'
def rows(p):return [json.loads(l) for l in p.read_text(encoding='utf-8-sig').splitlines() if l.strip()]
def collect(root,dest):
 for p in root.glob('clone-*.jsonl'):shutil.copyfile(p,dest/p.name)
 for name in ['functional-waits.json','progress-metrics.json']:
  if (root/name).exists():shutil.copyfile(root/name,dest/name)
def main():
 parser=argparse.ArgumentParser(description=__doc__);parser.add_argument('--calibration-evidence',type=Path);args=parser.parse_args()
 base=json.loads(BASE.read_text(encoding='utf-8'));runid=datetime.now().strftime('%Y%m%d-%H%M%S')+'-'+uuid.uuid4().hex[:8]
 output=ROOT/'docs/design/evidence/t20.4-clones'/runid;output.mkdir(parents=True);toolroot=Path(tempfile.mkdtemp(prefix='ZirconT204Clone-tool-'))
 files=['tools/analysis/investigate_dummy_player_t20_clones.py','tools/analysis/t20_4_paired/CloneTool.cs','tools/analysis/t20_4_paired/CloneCalibration.cs','tools/analysis/t20_4_paired/PairedProgress.cs','tools/analysis/t20_4_snapshot/LiveInitialization.cs','tools/analysis/investigate_dummy_player_t20_snapshots.py','tools/analysis/investigate_dummy_player_t20_startup.py']
 m={'kind':'T20.4-PSS-clone-calibration-and-functional','status':'preparing','startUtc':shared.utc(),'baseManifest':{'path':str(BASE.relative_to(ROOT)),**shared.digest(BASE)},'sourceFiles':{rel:shared.digest(ROOT/rel) for rel in files},'matrixDeclaredBeforeExecution':[{'id':'01-full-functional-clone','mode':'--functional-only'}],'calibrationGate':{'maximumCreationMilliseconds':250,'maximumWorkerMilliseconds':1500,'requiredStacks':['WaitForCloneCalibrationLock','WaitForCloneCalibrationSleep']},'runs':[],'noDump':True,'gcMode':'Default','limitations':['PSS briefly suspends the original process; creation latency measured in calibration and game.','Sequential Server/BotService clones are not simultaneous; no scheduler or CLR event stream.','No retry after calibration or game failure. One diagnostic is not acceptance.']}
 directory=output/'instrumented-sources';directory.mkdir()
 for rel in files:
  dest=output/'executed-sources'/rel;dest.parent.mkdir(parents=True,exist_ok=True);shutil.copyfile(ROOT/rel,dest)
 shutil.copyfile(ROOT/'tools/analysis/t20_4_paired/CloneTool.cs',directory/'SnapshotTool.cs')
 for name in ['SnapshotTool.csproj','packages.lock.json']:shutil.copyfile(snap.HERE/name,directory/name)
 shared.write(output/'manifest.json',m);print('EVIDENCE '+str(output),flush=True)
 try:
  m['build']=snap.run_command(['dotnet','build',directory/'SnapshotTool.csproj','--configuration','Release','--output',toolroot/'tools','-p:RestoreLockedMode=true',f'-p:BaseIntermediateOutputPath={toolroot/"obj"}/','--nologo','--verbosity','minimal'],output/'tool-build.txt')
  m['x86Build']=snap.run_command(['dotnet','build',directory/'SnapshotTool.csproj','--configuration','Release','--output',toolroot/'tools/x86','-p:PlatformTarget=x86','-p:UseAppHost=false','-p:RestoreLockedMode=true',f'-p:BaseIntermediateOutputPath={toolroot/"obj-x86"}/','--nologo','--verbosity','minimal'],output/'tool-build-x86.txt')
  tool=toolroot/'tools/SnapshotTool.exe'
  if args.calibration_evidence:
   prior=args.calibration_evidence.resolve();old=json.loads((prior/'manifest.json').read_text(encoding='utf-8'))
   assert prior.parent==ROOT/'docs/design/evidence/t20.4-clones' and old['kind']==m['kind']
   for rel,h in old['artifactDigests'].items():assert shared.digest(prior/rel)==h,rel
   for rel,h in old['sourceFiles'].items():assert shared.digest(prior/'executed-sources'/rel)==h,rel
   for rel in ['tools/analysis/t20_4_paired/CloneTool.cs','tools/analysis/t20_4_paired/CloneCalibration.cs','tools/analysis/t20_4_paired/PairedProgress.cs','tools/analysis/t20_4_snapshot/LiveInitialization.cs']:assert old['sourceFiles'][rel]==m['sourceFiles'][rel],rel
   shutil.copytree(prior/'calibration',output/'calibration');result=old['calibrationRun'];m['calibrationEvidenceReused']={'path':str(prior.relative_to(ROOT)),**shared.digest(prior/'manifest.json'),'reason':'Corrected expected lock name; no calibration rerun. CloneTool and calibration source identical.'}
  else:
   root,marker=snap.fixture();(root/'bin').mkdir();(root/'service').mkdir()
   compiler=Path(os.environ['WINDIR'])/'Microsoft.NET/Framework64/v4.0.30319/csc.exe'
   m['calibrationBuild']=snap.run_command([compiler,'/nologo','/target:exe','/platform:x64',f'/out:{root / "bin/Server.exe"}','/r:System.Web.Extensions.dll',snap.HERE/'LiveInitialization.cs',ROOT/'tools/analysis/t20_4_paired/PairedProgress.cs',ROOT/'tools/analysis/t20_4_paired/CloneCalibration.cs'],output/'calibration-build.txt')
   m['calibrationX86Build']=snap.run_command([compiler,'/nologo','/target:exe','/platform:x86',f'/out:{root / "service/BotService.exe"}','/r:System.Web.Extensions.dll',snap.HERE/'LiveInitialization.cs',ROOT/'tools/analysis/t20_4_paired/PairedProgress.cs',ROOT/'tools/analysis/t20_4_paired/CloneCalibration.cs'],output/'calibration-build-x86.txt')
   result=snap.execute(root,[root/'bin/Server.exe',root,marker],output/'calibration',tool);collect(root,output/'calibration')
  m['calibrationRun']=result
  events=rows(output/'calibration/snapshots.jsonl');captures=[e for e in events if e['stage']=='clone-result']
  clones={e['output']:rows(output/'calibration'/e['output']) for e in captures}
  failures=[]
  if result.get('exitCode')!=0 or result.get('observerExitCode')!=0:failures.append('calibration process exit')
  if len(captures)!=4:failures.append('expected x64 Server + x86 BotService lock and Sleep captures')
  for e in captures:
   logs=clones[e['output']];expected='WaitForCloneCalibrationLock' if e['capture']==1 else 'WaitForCloneCalibrationSleep'
   methods=[f.get('method') or '' for row in logs if row['stage']=='clone-thread' for f in row['frames']]
   created=[row for row in logs if row['stage']=='clone-created']
   if not e['ok'] or not any(expected in f for f in methods):failures.append(e['output']+': missing known stack')
   arch=next((row for row in logs if row['stage']=='clone-begin'),{})
   expected_arch='x64' if e['role']=='Server' else 'x86'
   if arch.get('targetArchitecture')!=expected_arch or arch.get('workerArchitecture')!=expected_arch:failures.append(e['output']+': architecture calibration mismatch')
   if not created or created[0]['creationMilliseconds']>250 or e['elapsedMilliseconds']>1500:failures.append(e['output']+': capture overhead gate')
  m['calibrationVerified']={'passed':not failures,'failures':failures,'captures':captures};shared.write(output/'manifest.json',m)
  if failures:m['status']='stopped-at-calibration';return 1
  m['status']='running';shared.write(output/'manifest.json',m)
  buildroot=Path(base['buildRoot']);root,marker=snap.fixture()
  for name in ['bin','service']:shutil.copytree(buildroot/name,root/name)
  for name in ['bots.example.json','bots.gameplay.example.json']:shutil.copyfile(ROOT/'BotService'/name,root/name)
  env=os.environ.copy();env['ZIRCON_BOT_TRACE_DIRECTORY']=str(root/'runtime-trace')
  result=snap.execute(root,[root/'bin/Server.exe',root,marker,root/'service/BotService.exe','--functional-only'],output/'01-full-functional-clone',tool,env);collect(root,output/'01-full-functional-clone')
  m['runs'].append({'id':'01-full-functional-clone',**result});m['status']='finished' if result.get('exitCode')==result.get('observerExitCode')==0 and not result.get('harnessError') else 'stopped-on-failure'
  return 0 if m['status']=='finished' else 1
 except Exception as ex:m['status']='incomplete';m['error']=repr(ex);print('RETAINED FAILURE '+repr(ex),flush=True);return 1
 finally:
  m['endUtc']=shared.utc();m['sourcesUnchanged']=all(shared.digest(ROOT/rel)==h for rel,h in m['sourceFiles'].items());m['artifactDigests']={str(p.relative_to(output)):shared.digest(p) for p in sorted(output.rglob('*')) if p.is_file() and p.name!='manifest.json'};shared.write(output/'manifest.json',m);print('COMPLETE '+str(output/'manifest.json'),flush=True)
if __name__=='__main__':raise SystemExit(main())
