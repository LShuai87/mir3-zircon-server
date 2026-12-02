#!/usr/bin/env python3
"""Calibrated CLR/kernel trace; only ETW collector is elevated, fixtures stay normal."""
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
import investigate_dummy_player_t20_startup as shared
import investigate_dummy_player_t20_snapshots as snap

ROOT=shared.ROOT
HERE=ROOT/'tools/analysis/t20_4_etw'
BASE=ROOT/'docs/design/evidence/t20.4-paired-snapshots/20261117-223537-5c2782d3/manifest.json'

def read(path):return json.loads(path.read_text(encoding='utf-8-sig'))
def wait_file(path,seconds):
 deadline=time.monotonic()+seconds
 while not path.exists():
  if time.monotonic()>deadline:raise TimeoutError(str(path))
  time.sleep(.05)
 return read(path)
def stop_capture(directory):
 (directory/'stop').touch()
 result=wait_file(directory/'capture.json',30)
 assert result['error'] is None and not result['timedOut'],result
 return result

def rows(path):return [json.loads(line) for line in path.read_text(encoding='utf8').splitlines() if line.strip()]


def owned_lifetime(events, exe):
    """Match an executable within a PID's events, which may span PID reuse."""
    def matches(event):
        command = event['payload'].get('CommandLine', '').casefold()
        return any(command == prefix or command.startswith(prefix + ' ')
                   for prefix in (str(exe).casefold(), f'"{exe}"'.casefold()))

    start, = [e for e in events if e['name'] == 'Process/Start' and matches(e)]
    key = start['payload']['UniqueProcessKey']
    stop, = [e for e in events if e['name'] == 'Process/Stop' and e['qpc'] > start['qpc']
             and e['payload'].get('UniqueProcessKey') == key]
    own = [e for e in events if start['qpc'] <= e['qpc'] <= stop['qpc']]
    runtime, = [e for e in own if e['name'] == 'Runtime/Start' and matches(e)]
    if any(e is not start and e is not stop and e['name'] in ('Process/Start', 'Process/Stop') for e in own):
        raise RuntimeError(f'Overlapping process boundaries: {exe}')
    return start, runtime, stop, own


def intervals(events,tid):
 result=[];pending=None;ready=None
 for e in sorted(events,key=lambda x:x['qpc']):
  p=e['payload']
  if 'CSwitch' in e['name']:
   if p.get('NewThreadID')==str(tid) and pending:
    result.append({'outQpc':pending['qpc'],'inQpc':e['qpc'],'readyQpc':ready,
     'milliseconds':(e['qpc']-pending['qpc'])/10000,
     'waitReason':pending['payload'].get('OldThreadWaitReason'),
     'state':pending['payload'].get('OldThreadState'),
     'waitMilliseconds':None if ready is None else (ready-pending['qpc'])/10000,
     'readyMilliseconds':None if ready is None else (e['qpc']-ready)/10000})
    pending=None;ready=None
   if p.get('OldThreadID')==str(tid):pending=e;ready=None
  if 'ReadyThread' in e['name'] and p.get('AwakenedThreadID')==str(tid) and pending and ready is None:ready=e['qpc']
 return result

def verify_calibration(directory,metas):
 decode=read(directory/'decode.json');assert decode['eventsLost']==0 and decode['qpcFrequency']==10000000,decode
 events=rows(directory/'events.jsonl');result=[]
 assert {v['pointerBytes'] for v in metas}=={4,8}
 for m in metas:
  own=[e for e in events if e['pid']==m['pid']]
  assert min(e['qpc'] for e in own)<=m['beginQpc'] and max(e['qpc'] for e in own)>=m['endQpc'],'Target boundary missing / circular overwrite'
  clr=[e for e in own if e['provider']=='Microsoft-Windows-DotNETRuntime']
  susp=[e for e in clr if 'SuspendEEStart' in e['name'] and m['gcBegin']<=e['qpc']<=m['gcEnd']]
  restart=[e for e in clr if 'RestartEEStop' in e['name'] and m['gcBegin']<=e['qpc']<=m['gcEnd']]
  assert susp and restart,('Missing calibrated CLR pause events',m['pid'],sorted({e['name'] for e in clr}))
  spans=intervals(events,m['tid']);known={}
  for key in ['sleep','lock']:
   matches=[v for v in spans if m[key+'Begin']<=v['outQpc']<=v['inQpc']<=m[key+'End'] and v['milliseconds']>=200 and v['readyQpc'] is not None]
   assert matches,('Missing calibrated wait/ready/schedule interval',m['pid'],key,spans)
   known[key]=max(matches,key=lambda v:v['milliseconds'])
  result.append({'pid':m['pid'],'tid':m['tid'],'pointerBytes':m['pointerBytes'],'clr':m['clr'],'suspendEvents':susp,'restartEvents':restart,'knownWaits':known})
 return {'passed':True,'bothArchitectures':True,'eventsLost':0,'processes':result}

def prepare(repetitions=1,scenario="functional"):
 assert scenario in ("functional","startup")
 assert 1<=repetitions<=3
 runid=datetime.now().strftime('%Y%m%d-%H%M%S')+'-'+uuid.uuid4().hex[:8]
 output=ROOT/'docs/design/evidence/t20.4-etw'/runid;output.mkdir(parents=True)
 toolroot=Path(tempfile.mkdtemp(prefix='ZirconT204Etw-build-'))
 m={'schemaVersion':1,'kind':'T20.4-calibrated-ETW','startUtc':shared.utc(),'status':'preparing',
  'toolRoot':str(toolroot),'baseManifest':{'path':str(BASE.relative_to(ROOT)),**shared.digest(BASE)},
  'scenario':scenario,
  'matrixDeclaredBeforeExecution':[{'id':f'{i:02d}-'+('full-functional-etw' if scenario=='functional' else 'startup-proxy-etw'),'capture':('game' if repetitions==1 else f'game-{i:02d}'),'mode':('--functional-only' if scenario=='functional' else 'proxy'),'diagnostics':True} for i in range(1,repetitions+1)],
  'runs':[],'gcMode':'Default','originalUntilMilliseconds':20000,'gameWatchdogSeconds':180,
  'collectorWatchdogSecondsPerSession':240,'circularMegabytesPerSession':256,
  'privilegeBoundary':'Only fixed-function collector elevated via Windows UAC; calibration and game stay in the controller token.',
  'causalClosure':False,'t205Executed':False,'productionBehaviorOrConfigurationChanged':False}
 shared.write(output/'manifest.json',m)
 try:
  base=read(BASE);buildroot=Path(base['buildRoot'])
  for rel,expected in base['buildOutputDigests'].items():assert shared.digest(buildroot/rel)==expected,rel
  checked=[]
  for rel,expected in base['sourceFiles'].items():
   if not rel.startswith('tools/') and Path(rel).suffix.lower() in {'.cs','.csproj','.config','.props','.targets'}:
    assert shared.digest(ROOT/rel)==expected,('Production/test source differs from frozen binary',rel)
    checked.append(rel)
  m['verifiedBaseProductionAndTestSources']=checked
  m['buildRoot']=str(buildroot)
  sourcefiles=[Path(__file__),*sorted(HERE.glob('*.cs')),*sorted(HERE.glob('*.csproj')),*sorted(HERE.glob('*.json')),
   ROOT/'tools/analysis/t20_4_paired/PassiveTool.cs',ROOT/'tools/analysis/t20_4_snapshot/SnapshotTool.csproj',
   ROOT/'tools/analysis/t20_4_snapshot/packages.lock.json',ROOT/'tools/analysis/t20_4_startup/Test-StartupEtw.ps1']
  if scenario=='startup':
   import investigate_dummy_player_t20_initialization as init
   sourcefiles=sorted(set(sourcefiles)|{ROOT/rel for rel in snap.sources()})
  m['sourceFiles']={str(p.relative_to(ROOT)):shared.digest(p) for p in sourcefiles}
  for p in sourcefiles:
   dest=output/'executed-sources'/p.relative_to(ROOT);dest.parent.mkdir(parents=True,exist_ok=True);shutil.copyfile(p,dest)
  m['toolBuild']=snap.run_command(['dotnet','build',HERE/'EtwTool.csproj','-c','Release','-o',toolroot/'etw','-p:RestoreLockedMode=true','--nologo','--verbosity','minimal'],output/'tool-build.txt')
  observer=toolroot/'observer-source';observer.mkdir()
  shutil.copyfile(ROOT/'tools/analysis/t20_4_paired/PassiveTool.cs',observer/'SnapshotTool.cs')
  for name in ['SnapshotTool.csproj','packages.lock.json']:shutil.copyfile(ROOT/'tools/analysis/t20_4_snapshot'/name,observer/name)
  m['observerBuild']=snap.run_command(['dotnet','build',observer/'SnapshotTool.csproj','-c','Release','-o',toolroot/'observer','-p:RestoreLockedMode=true','--nologo','--verbosity','minimal'],output/'observer-build.txt')
  compiler=Path(os.environ['WINDIR'])/'Microsoft.NET/Framework64/v4.0.30319/csc.exe'
  m['calibrationBuilds']=[]
  for arch in ['x64','x86']:
   m['calibrationBuilds'].append(snap.run_command([compiler,'/nologo','/target:exe','/platform:'+arch,'/out:'+str(toolroot/('Calibration-'+arch+'.exe')),'/r:System.Web.Extensions.dll',HERE/'EtwCalibration.cs'],output/('calibration-build-'+arch+'.txt')))
  if scenario=='startup':
   focus=toolroot/'startup-build';focus.mkdir()
   copies=snap.instrument(focus,output)
   m['instrumentedSources']={str(p.relative_to(output)):shared.digest(p) for p in copies.values()}
   m['startupBuild']=init.build(focus,output,copies)
   m['buildRoot']=str(focus)
   m['startupBuildDigests']={str(p.relative_to(focus)):shared.digest(p) for name in ('bin','service') for p in sorted((focus/name).rglob('*')) if p.is_file()}
  shared.write(output/'repetitions.json',repetitions)
  for directory in [output,output/'calibration',*[output/item['capture'] for item in m['matrixDeclaredBeforeExecution']]]:
   directory.mkdir(exist_ok=True);(directory/'.t204-etw').write_text(uuid.uuid4().hex,encoding='utf8')
  m['toolDigests']={str(p.relative_to(toolroot)):shared.digest(p) for p in sorted(toolroot.rglob('*')) if p.is_file() and not any(v in p.parts for v in ['obj','observer-source'])}
  m['status']='prepared-awaiting-collector'
 except Exception as error:m['status']='preparation-failed';m['error']=repr(error)
 shared.write(output/'manifest.json',m)
 print('PREPARED '+str(output/'manifest.json'),flush=True)
 return output/'manifest.json'

def execute(manifest_path):
 output=manifest_path.resolve().parent;m=read(manifest_path);toolroot=Path(m['toolRoot'])
 assert m['status']=='prepared-awaiting-collector'
 for rel,expected in m['sourceFiles'].items():assert shared.digest(ROOT/rel)==expected,('Source changed after preparation',rel)
 for rel,expected in m['toolDigests'].items():assert shared.digest(toolroot/rel)==expected,rel
 try:
  # This script is deliberately normal-token. A single OS consent prompt starts
  # only the bounded, fixed-function collector; no game or shell runs elevated.
  env=os.environ.copy();env['ZIRCON_T204_ETW_TOOL']=str(toolroot/'etw/EtwTool.exe');env['ZIRCON_T204_ETW_DIR']=str(output)
  ps='$p=Start-Process -FilePath $env:ZIRCON_T204_ETW_TOOL -ArgumentList @("sequence", ("`""+$env:ZIRCON_T204_ETW_DIR+"`"")) -Verb RunAs -WindowStyle Hidden -PassThru; $p.Id'
  m['status']='requesting-collector';shared.write(manifest_path,m)
  request=subprocess.run(['powershell.exe','-NoProfile','-Command',ps],env=env,capture_output=True,text=True,encoding='utf8',errors='replace',timeout=60)
  (output/'collector-launch.txt').write_text(request.stdout+request.stderr,encoding='utf8')
  assert request.returncode==0,('Elevated collector launch failed',request.returncode)
  m['collectorPid']=int(request.stdout.strip());m['status']='calibrating';shared.write(manifest_path,m)
  wait_file(output/'calibration/ready.json',30)
  m['calibrationRuns']=[]
  for arch in ['x64','x86']:
   m['calibrationRuns'].append(snap.run_command([toolroot/('Calibration-'+arch+'.exe'),output/'calibration'],output/('calibration-'+arch+'.txt'),timeout=20))
  m['calibrationCapture']=stop_capture(output/'calibration')
  metas=[read(p) for p in sorted((output/'calibration').glob('calibration-*.json'))]
  assert len(metas)==2
  shared.write(output/'calibration/targets.json',[v['pid'] for v in metas])
  m['calibrationDecode']=snap.run_command([toolroot/'etw/EtwTool.exe','decode',output/'calibration',output/'calibration/targets.json'],output/'calibration-decode.txt',timeout=60)
  m['calibrationVerified']=verify_calibration(output/'calibration',metas)
  shared.write(output/'calibration/verified.json',m['calibrationVerified'])
  m['status']='running';shared.write(manifest_path,m)
  # Each predeclared capture has its own authorization and bounded session.
  for item in m['matrixDeclaredBeforeExecution']:
   capture=item.get('capture','game');capturedir=output/capture
   (output/('game-authorized' if capture=='game' else capture+'-authorized')).touch()
   wait_file(capturedir/'ready.json',30)
   root,marker=snap.fixture();buildroot=Path(m['buildRoot'])
   for name in ['bin','service']:shutil.copytree(buildroot/name,root/name)
   for name in ['bots.example.json','bots.gameplay.example.json']:shutil.copyfile(ROOT/'BotService'/name,root/name)
   env=os.environ.copy();env['ZIRCON_BOT_TRACE_DIRECTORY']=str(root/'runtime-trace')
   dest=output/item['id']
   result=snap.execute(root,[root/'bin/Server.exe',root,marker,root/'service/BotService.exe',item['mode']],dest,toolroot/'observer/SnapshotTool.exe',env)
   for name in ['functional-waits.json','process-metrics.json','progress-metrics.json']:
    if (root/name).exists():shutil.copyfile(root/name,dest/name)
   m['runs'].append({'id':item['id'],'capture':capture,**result});shared.write(manifest_path,m)
   item['captureResult']=stop_capture(capturedir)
   events=rows(dest/'snapshots.jsonl');pids={result['pid']}|{e['servicePid'] for e in events if e.get('servicePid',0)>0}
   shared.write(capturedir/'targets.json',sorted(pids))
   item['decodeResult']=snap.run_command([toolroot/'etw/EtwTool.exe','decode',capturedir,capturedir/'targets.json'],output/(capture+'-decode.txt'),timeout=90)
  m['status']='captured-awaiting-causal-analysis'
 except Exception as error:
  m['status']='stopped-before-game' if not m['runs'] else 'incomplete';m['error']=repr(error)
  print('RETAINED '+repr(error),flush=True)
 finally:
  (output/'cancel').touch()
  for directory in [output/'calibration',*[output/item.get('capture','game') for item in m['matrixDeclaredBeforeExecution']]]:
   (directory/'stop').touch()
   if (directory/'ready.json').exists() and not (directory/'capture.json').exists():
    try:wait_file(directory/'capture.json',30)
    except TimeoutError as error:m['collectorCleanupError']=repr(error)
  m['endUtc']=shared.utc()
  m['sourceFilesUnchanged']=all(shared.digest(ROOT/rel)==expected for rel,expected in m['sourceFiles'].items())
  m['artifactDigests']={str(p.relative_to(output)):shared.digest(p) for p in sorted(output.rglob('*')) if p.is_file() and p.name!='manifest.json'}
  shared.write(manifest_path,m)
 print('COMPLETE '+str(manifest_path),flush=True)
 return 0 if m['status']=='captured-awaiting-causal-analysis' else 1

def main():
 parser=argparse.ArgumentParser(description=__doc__)
 group=parser.add_mutually_exclusive_group(required=True);group.add_argument('--prepare',action='store_true');group.add_argument('--execute',type=Path)
 parser.add_argument('--scenario',choices=['functional','startup'],default='functional')
 parser.add_argument('--repetitions',type=int,choices=range(1,4),default=1,help='Fixed before execution; no adaptive retries')
 args=parser.parse_args()
 if args.prepare:
  path=prepare(args.repetitions,args.scenario);return 0 if read(path)['status']=='prepared-awaiting-collector' else 1
 return execute(args.execute)
if __name__=='__main__':raise SystemExit(main())
